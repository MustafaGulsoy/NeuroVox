using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using NeuroVox.Domain.Entities;
using NeuroVox.Domain.Enums;
using NeuroVox.Persistence.Contexts;
using NeuroVox.WebApi.Services;

namespace NeuroVox.WebApi.Background
{
    public enum JobKind { Analysis, Training }

    public class AnalysisQueue
    {
        private readonly Channel<(JobKind Kind, Guid Id)> _channel = Channel.CreateUnbounded<(JobKind, Guid)>();
        private readonly HashSet<(JobKind, Guid)> _queued = [];   // waiting in the channel (or for a retry): pressing "analyze" again must not pile up copies
        private readonly object _gate = new();

        public ValueTask EnqueueAsync(Guid id, JobKind kind = JobKind.Analysis)
        {
            lock (_gate) if (!_queued.Add((kind, id))) return ValueTask.CompletedTask;
            return _channel.Writer.WriteAsync((kind, id));
        }

        /// <summary>Puts the job back after a delay; until then it counts as queued, so repeated sends are absorbed.</summary>
        public void EnqueueLater(Guid id, JobKind kind, TimeSpan delay, CancellationToken ct)
        {
            lock (_gate) if (!_queued.Add((kind, id))) return;
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(delay, ct); await _channel.Writer.WriteAsync((kind, id), ct); }
                catch (OperationCanceledException) { }
            }, CancellationToken.None);
        }

        public async IAsyncEnumerable<(JobKind Kind, Guid Id)> ReadAllAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var job in _channel.Reader.ReadAllAsync(ct))
            {
                lock (_gate) _queued.Remove(job);
                yield return job;
            }
        }
    }

    // Analysis and training jobs share one queue. A job runs when an AI host is free (one job per host, so several Kaggle
    // kernels work in parallel); until then it stays Queued and is retried -- nothing fails just because Kaggle is offline.
    // ponytail: in-memory queue (jobs are re-queued from the DB on restart); move to a broker if you run several API replicas.
    public class RecordingAnalysisWorker(IServiceScopeFactory scopes, AnalysisQueue queue, AiHostPool pool, ModelStorage models, ILogger<RecordingAnalysisWorker> log) : BackgroundService
    {
        private static readonly TimeSpan WaitForHost = TimeSpan.FromSeconds(20);
        public const string WaitingText = "Bekliyor: AI sunucusu (Kaggle kernel) hazır değil veya meşgul";
        private readonly SemaphoreSlim _slots = new(4);
        private readonly HashSet<(JobKind, Guid)> _inflight = [], _rerun = [];
        private readonly object _gate = new();

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            using (var scope = scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NeuroVoxDbContext>();
                var pending = await db.SpeechRecordings.IgnoreQueryFilters()
                    .Where(r => (r.AnalysisStatus == AnalysisStatus.Queued || r.AnalysisStatus == AnalysisStatus.Running) && !r.RowIsDeleted)
                    .Select(r => r.Id).ToListAsync(ct);
                foreach (var id in pending) await queue.EnqueueAsync(id);
                var runs = await db.TrainingRuns.IgnoreQueryFilters()
                    .Where(r => (r.Status == AnalysisStatus.Queued || r.Status == AnalysisStatus.Running) && !r.RowIsDeleted)
                    .Select(r => r.Id).ToListAsync(ct);
                foreach (var id in runs) await queue.EnqueueAsync(id, JobKind.Training);
            }

            await foreach (var job in queue.ReadAllAsync(ct))
            {
                lock (_gate) if (!_inflight.Add(job)) { _rerun.Add(job); continue; }   // sent again while running: run once more when this run ends
                await _slots.WaitAsync(ct);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var done = job.Kind == JobKind.Analysis ? await RunAsync(job.Id, ct) : await RunTrainingAsync(job.Id, ct);
                        if (!done) queue.EnqueueLater(job.Id, job.Kind, WaitForHost, ct);   // no free host: look again shortly, without blocking other jobs
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        log.LogError(ex, "{Kind} job crashed for {Id}", job.Kind, job.Id);
                        await MarkFailedAsync(job.Kind, job.Id, ex.Message);
                    }
                    finally
                    {
                        bool again;
                        lock (_gate) { _inflight.Remove(job); again = _rerun.Remove(job); }
                        _slots.Release();
                        if (again) await queue.EnqueueAsync(job.Id, job.Kind);
                    }
                }, CancellationToken.None);
            }
        }

        private async Task MarkFailedAsync(JobKind kind, Guid id, string error)
        {
            error = error.Length > 500 ? error[..500] : error;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NeuroVoxDbContext>();
            if (kind == JobKind.Training)
            {
                var run = await db.TrainingRuns.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == id);
                if (run is null) return;
                run.Status = AnalysisStatus.Failed; run.Error = error; run.FinishedAt = DateTime.UtcNow;
            }
            else
            {
                var rec = await db.SpeechRecordings.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == id);
                if (rec is null) return;
                rec.AnalysisStatus = AnalysisStatus.Failed;
                rec.AnalysisError = error;
            }
            await db.SaveChangesAsync();
        }

        private async Task<bool> RunTrainingAsync(Guid id, CancellationToken ct)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NeuroVoxDbContext>();
            var client = scope.ServiceProvider.GetRequiredService<ISpeechAnalysisClient>();
            var run = await db.TrainingRuns.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == id && !r.RowIsDeleted, ct);
            if (run is null || run.Status is AnalysisStatus.Completed or AnalysisStatus.Failed) return true;

            // Fresh data at execution time; too little data fails fast without occupying a kernel.
            var ace = run.Target == "ace";
            var set = ace ? await TrainingSetBuilder.BuildAceAsync(db, run.CustomerId) : await TrainingSetBuilder.BuildAsync(db, run.CustomerId);
            run.SampleCount = set.Rows;
            if (ace ? (set.Rows < 10 || set.Classes < 5) : (set.Rows < 10 || set.Classes < 2))
            {
                run.Status = AnalysisStatus.Failed; run.FinishedAt = DateTime.UtcNow;
                run.Error = ace ? $"Yetersiz veri: ACE-III'lü {set.Rows} ziyaret, {set.Classes} katılımcı (en az 10 ziyaret ve 5 katılımcı gerekir)"
                                : $"Yetersiz veri: {set.Rows} ziyaret satırı, {set.Classes} sınıf (en az 10 satır ve 2 sınıf gerekir)";
                await db.SaveChangesAsync(ct);
                return true;
            }

            using var lease = await pool.TryLeaseAsync(run.CustomerId, ct);
            if (lease is null)
            {
                if (run.Error != WaitingText) { run.Status = AnalysisStatus.Queued; run.Error = WaitingText; await db.SaveChangesAsync(ct); }
                return false;
            }
            run.Status = AnalysisStatus.Running; run.StartedAt ??= DateTime.UtcNow; run.Error = null;
            await db.SaveChangesAsync(ct);

            var (zip, err) = await client.TrainAsync(lease.Host, set.Csv);
            if (zip is null)
            {
                run.Status = AnalysisStatus.Failed; run.Error = err; run.FinishedAt = DateTime.UtcNow;
            }
            else
            {
                if (ace)
                {
                    // ACE regression is an analysis, not the prediction model: only the report is kept, `current` (conversion model) stays untouched.
                    using var za = new System.IO.Compression.ZipArchive(new MemoryStream(zip));
                    using var rd = new StreamReader(za.GetEntry("report.json")!.Open());
                    run.ReportJson = rd.ReadToEnd();
                }
                else
                {
                    var saved = models.Save(run.CustomerId, run.Id, zip);
                    run.ArtifactPath = saved.RelativePath; run.ReportJson = saved.Report;
                }
                run.Status = AnalysisStatus.Completed; run.Error = null; run.FinishedAt = DateTime.UtcNow;
            }
            await db.SaveChangesAsync(ct);
            return true;
        }

        /// <returns>false when no AI host was free and the job should be retried.</returns>
        private async Task<bool> RunAsync(Guid id, CancellationToken ct)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NeuroVoxDbContext>();
            var client = scope.ServiceProvider.GetRequiredService<ISpeechAnalysisClient>();

            var rec = await db.SpeechRecordings.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == id && !r.RowIsDeleted, ct);
            if (rec is null || string.IsNullOrWhiteSpace(rec.AudioFilePath)) return true;

            using var lease = await pool.TryLeaseAsync(rec.CustomerId, ct);
            if (lease is null)
            {
                if (rec.AnalysisError != WaitingText) { rec.AnalysisStatus = AnalysisStatus.Queued; rec.AnalysisError = WaitingText; await db.SaveChangesAsync(ct); }
                return false;
            }
            rec.AnalysisStatus = AnalysisStatus.Running;
            rec.AnalysisError = null;
            await db.SaveChangesAsync(ct);

            AnalysisResult? result;
            // Therapist-set doctor ranges win; without them the host detects the doctor automatically.
            var manual = rec.DoctorSegmentsSource == "manual" ? DoctorSegments.Parse(rec.DoctorSegmentsJson) : null;
            try { result = await client.AnalyzeAsync(lease.Host, rec.AudioFilePath, rec.CustomerId, rec.VisitId, rec.Id, manual, rec.ExpectedSpeakers,
                    rec.TranscriptSource == "manual" ? rec.TranscriptText : null); }   // a hand-corrected text feeds the measurements too
            catch (HttpRequestException)
            {
                // A fresh Kaggle tunnel can take minutes to resolve: stay queued and retry instead of failing the recording.
                // ponytail: no retry cap; a dead host stops heartbeating (3 min) and the job then waits for the next kernel.
                rec.AnalysisStatus = AnalysisStatus.Queued; rec.AnalysisError = WaitingText;
                await db.SaveChangesAsync(ct);
                return false;
            }
            if (result is null)
            {
                rec.AnalysisStatus = AnalysisStatus.Failed;
                rec.AnalysisError = "AI service unavailable or rejected the request";
                await db.SaveChangesAsync(ct);
                return true;
            }

            // History: the recognizer's text is kept on every run (also when a manual text exists), so errors can be compared later.
            var asrText = result.AsrTranscript ?? result.Transcript;
            if (!string.IsNullOrWhiteSpace(asrText))
            {
                var lastAsr = await db.TranscriptRevisions.IgnoreQueryFilters().Where(r => r.RecordingId == rec.Id && r.Source == "asr" && !r.RowIsDeleted)
                    .OrderByDescending(r => r.RowCreatedDate).Select(r => new { r.Text, r.Model }).FirstOrDefaultAsync(ct);
                if (lastAsr is null || lastAsr.Text != asrText || lastAsr.Model != result.SttModelVersion)
                    db.TranscriptRevisions.Add(new TranscriptRevision { Id = Guid.NewGuid(), CustomerId = rec.CustomerId, RecordingId = rec.Id, Text = asrText, Source = "asr", Model = result.SttModelVersion,
                        Note = rec.DoctorSegmentsSource is { } ds ? "doktor: " + ds : null });
            }

            if (!string.IsNullOrWhiteSpace(result.Transcript) && rec.TranscriptSource != "manual")   // a hand-corrected transcript is never overwritten by a re-run
            {
                rec.TranscriptText = result.Transcript;
                rec.TranscriptSource = "faster-whisper";
                rec.TranscriberVersion = result.SttModelVersion;
                rec.SpeechDurationSeconds = result.SpeechDurationSeconds;
            }

            if (result.Words is { Count: > 0 }) rec.TranscriptWordsJson = System.Text.Json.JsonSerializer.Serialize(result.Words, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));   // timing only, independent of a hand-corrected transcript

            if (result.Speakers is not null) rec.SpeakerTurnsJson = System.Text.Json.JsonSerializer.Serialize(result.Speakers, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

            if (manual is null && result.DoctorSource == "auto")   // auto result is only a suggestion for the therapist to correct
            {
                rec.DoctorSegmentsJson = DoctorSegments.ToJson(result.DoctorSegments ?? []);
                rec.DoctorSegmentsSource = "auto";
            }

            var participantId = await db.StudyVisits.IgnoreQueryFilters()
                .Where(v => v.Id == rec.VisitId).Select(v => v.ParticipantId).FirstOrDefaultAsync(ct);

            // Re-analysis replaces earlier automatic measurements instead of duplicating them.
            var old = await db.FeatureMeasurements.IgnoreQueryFilters()
                .Where(m => m.RecordingId == rec.Id && m.Layer == MeasurementLayer.AutomaticMeasurement && !m.RowIsDeleted).ToListAsync(ct);
            old.ForEach(m => m.RowIsDeleted = true);

            var names = result.Measurements.Select(m => m.FeatureName).Distinct().ToList();
            var defs = await db.FeatureDefinitions.Where(d => names.Contains(d.FeatureName)).ToListAsync(ct);

            foreach (var m in result.Measurements)
            {
                var version = m.DefinitionVersion ?? "1.0";
                var def = defs.FirstOrDefault(d => d.FeatureName == m.FeatureName && d.AlgorithmVersion == version);
                if (def is null)
                {
                    def = new FeatureDefinition
                    {
                        Id = Guid.NewGuid(),
                        FeatureName = m.FeatureName,
                        Definition = $"Auto-documented candidate feature '{m.FeatureName}'. Definition pending research-team approval.",
                        AlgorithmVersion = version,
                        ValidationStatus = FeatureValidationStatus.EXPERIMENTAL,
                        FlaggedForResearchTeamApproval = true,
                        Layer = MeasurementLayer.AutomaticMeasurement,
                        Implementation = "neurovox-ai"
                    };
                    db.FeatureDefinitions.Add(def);
                    defs.Add(def);
                }
                db.FeatureMeasurements.Add(new FeatureMeasurement
                {
                    Id = Guid.NewGuid(),
                    CustomerId = rec.CustomerId,
                    ParticipantId = participantId,
                    VisitId = rec.VisitId,
                    RecordingId = rec.Id,
                    FeatureDefinitionId = def.Id,
                    FeatureName = m.FeatureName,
                    Layer = MeasurementLayer.AutomaticMeasurement,
                    NumericValue = m.NumericValue,
                    TextValue = m.TextValue,
                    IsCandidateAnnotation = m.IsCandidateAnnotation,
                    SoftwareVersion = m.SoftwareVersion,
                    ModelVersion = m.ModelVersion,
                    DefinitionVersion = m.DefinitionVersion
                });
            }

            rec.AnalysisStatus = AnalysisStatus.Completed;
            rec.AnalysisError = null;
            rec.AnalyzedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return true;
        }
    }
}
