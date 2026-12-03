using BaseAuth.Application.CustomAttributes;
using BaseAuth.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeuroVox.Domain.Entities;
using NeuroVox.Domain.Enums;
using NeuroVox.Persistence.Contexts;
using NeuroVox.WebApi.Background;
using NeuroVox.WebApi.Services;

namespace NeuroVox.WebApi.Controllers
{
    // Model training runs on the shared AI job queue (Kaggle kernels); the artifacts land in ModelStorage.
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class TrainingController(NeuroVoxDbContext db, AnalysisQueue queue) : ControllerBase
    {
        [HttpPost]
        [AuthorizeDefinition(Menu = "NeuroVox", Definition = "Post Training", ActionType = ActionType.Writing)]
        public async Task<IActionResult> Start([FromQuery] string target = "conversion")
        {
            if (target is not ("conversion" or "ace")) return BadRequest(new { title = "target must be conversion or ace" });
            if (HttpContext.Items["customerid"] is not Guid customerId) return BadRequest(new { title = "customerid missing" });
            if (await db.TrainingRuns.AnyAsync(r => !r.RowIsDeleted && (r.Status == AnalysisStatus.Queued || r.Status == AnalysisStatus.Running)))
                return Conflict(new { title = "a training run is already queued or running" });
            var run = new TrainingRun { Id = Guid.NewGuid(), CustomerId = customerId, RequestedBy = User.Identity?.Name, Target = target };
            db.TrainingRuns.Add(run);
            await db.SaveChangesAsync();
            await queue.EnqueueAsync(run.Id, JobKind.Training);
            return Accepted(new { id = run.Id });
        }

        /// <summary>How far the data is from what each analysis needs: counts against thresholds, so it is clear what to collect next.</summary>
        [HttpGet("readiness")]
        [AuthorizeDefinition(Menu = "NeuroVox", Definition = "Get TrainingReadiness", ActionType = ActionType.Reading)]
        public async Task<IActionResult> Readiness()
        {
            if (HttpContext.Items["customerid"] is not Guid customerId) return BadRequest(new { title = "customerid missing" });
            var recs = await db.SpeechRecordings.AsNoTracking().Where(r => !r.RowIsDeleted)
                .Select(r => new { r.Id, r.AnalysisStatus, r.TranscriptSource, r.DoctorSegmentsSource, r.RecordingDurationSeconds }).ToListAsync();
            var visits = await TrainingSetBuilder.LoadVisitsAsync(db, customerId);
            var participants = await db.Participants.CountAsync(p => !p.RowIsDeleted && p.ConsentGivenAt != null && p.ConsentWithdrawnAt == null);
            var annotated = await db.TherapistAnnotations.Where(a => !a.RowIsDeleted && a.SubmittedAt != null).Select(a => a.RecordingId).Distinct().CountAsync();
            var manualRecs = recs.Where(r => r.TranscriptSource == "manual").ToList();
            var labelled = visits.Where(v => v.OutcomeLabel != null).ToList();
            var aceVisits = visits.Where(v => v.Features.ContainsKey("ace_total")).ToList();
            object Need(string key, string label, double have, double need, string unit, string why) =>
                new { key, label, have = Math.Round(have, 1), need, unit, ready = have >= need, why };
            return Ok(new
            {
                participants, visits = visits.Count, recordings = recs.Count,
                analyzed = recs.Count(r => r.AnalysisStatus == AnalysisStatus.Completed),
                manualTranscripts = manualRecs.Count, manualDoctorRanges = recs.Count(r => r.DoctorSegmentsSource == "manual"),
                annotatedRecordings = annotated, aceVisits = aceVisits.Count,
                converters = labelled.Where(v => v.OutcomeLabel == 1).Select(v => v.ParticipantId).Distinct().Count(),
                stableMci = labelled.Where(v => v.OutcomeLabel == 0).Select(v => v.ParticipantId).Distinct().Count(),
                audioHours = Math.Round(recs.Sum(r => r.RecordingDurationSeconds) / 3600, 2),
                needs = new[]
                {
                    Need("wer", "Transkript doğruluğu (WER) ölçümü", manualRecs.Count, 20, "elle düzeltilmiş kayıt", "Whisper ayarlarını ve motorları sayıyla karşılaştırmak için"),
                    Need("diarization", "Konuşmacı ayrımı doğrulama", recs.Count(r => r.DoctorSegmentsSource == "manual"), 10, "elle işaretlenmiş kayıt", "otomatik ayrımın doğruluğunu ölçmek için"),
                    Need("finetune", "Whisper ince ayarı", manualRecs.Sum(r => r.RecordingDurationSeconds) / 3600, 5, "saat düzeltilmiş ses", "Türkçe afazi konuşmasına uyarlama için"),
                    Need("ace", "ACE-III skor tahmini", aceVisits.Count, 30, "ACE-III'lü ziyaret", "konuşmadan bilişsel skoru tahmin etmek için"),
                    Need("conversion", "Alzheimer'a dönüşüm tahmini", labelled.Select(v => v.ParticipantId).Distinct().Count(), 50, "sonucu bilinen katılımcı", "iki sınıflı (dönüşen / kararlı MCI) model için"),
                }
            });
        }

        /// <summary>Corrected transcripts with their audio, for fine-tuning a recognizer (services/neurovox_ai/finetune). Only consented participants; pseudonymous (recording id, no participant data).</summary>
        [HttpGet("stt-dataset")]
        [AuthorizeDefinition(Menu = "NeuroVox", Definition = "Get TrainingSttDataset", ActionType = ActionType.Reading)]
        public async Task<IActionResult> SttDataset([FromServices] AudioStorage audio)
        {
            var rows = await (from r in db.SpeechRecordings.AsNoTracking()
                              join v in db.StudyVisits on r.VisitId equals v.Id
                              join p in db.Participants on v.ParticipantId equals p.Id
                              where !r.RowIsDeleted && r.TranscriptSource == "manual" && r.TranscriptText != null && r.AudioFilePath != null
                                    && p.ConsentGivenAt != null && p.ConsentWithdrawnAt == null
                              select new { r.Id, r.AudioFilePath, r.TranscriptText, r.RecordingDurationSeconds, r.DoctorSegmentsJson, r.DoctorSegmentsSource }).ToListAsync();
            var tmp = Path.GetTempFileName();
            var fs = new FileStream(tmp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
            using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                var manifest = new System.Text.StringBuilder();
                foreach (var r in rows)
                {
                    var path = audio.Resolve(r.AudioFilePath!);
                    if (!System.IO.File.Exists(path)) continue;
                    var name = $"audio/{r.Id:N}{Path.GetExtension(path)}";
                    var entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.NoCompression);
                    await using (var es = entry.Open()) await using (var src = System.IO.File.OpenRead(path)) await src.CopyToAsync(es);
                    manifest.AppendLine(System.Text.Json.JsonSerializer.Serialize(new
                    {
                        audio = name, text = r.TranscriptText, duration = r.RecordingDurationSeconds,
                        // doctor ranges (seconds) to cut out of the audio: the text is the patient's words only
                        exclude = r.DoctorSegmentsSource == "manual" ? DoctorSegments.Parse(r.DoctorSegmentsJson).Select(s => new[] { s.Start, s.End }) : Array.Empty<double[]>()
                    }));
                }
                var me = zip.CreateEntry("manifest.jsonl");
                await using (var ms = me.Open()) await ms.WriteAsync(System.Text.Encoding.UTF8.GetBytes(manifest.ToString()));
            }
            fs.Position = 0;
            return File(fs, "application/zip", $"neurovox-stt-dataset-{DateTime.UtcNow:yyyyMMdd}.zip");
        }

        [HttpGet]
        [AuthorizeDefinition(Menu = "NeuroVox", Definition = "Get Training", ActionType = ActionType.Reading)]
        public async Task<IActionResult> List()
        {
            var runs = await db.TrainingRuns.AsNoTracking().Where(r => !r.RowIsDeleted)
                .OrderByDescending(r => r.RowCreatedDate).Take(20).ToListAsync();
            return Ok(runs.Select(r => new
            {
                r.Id, r.Target, r.Status, r.Error, r.SampleCount, r.RequestedBy, r.RowCreatedDate, r.StartedAt, r.FinishedAt,
                Report = r.ReportJson is null ? (System.Text.Json.JsonElement?)null : System.Text.Json.JsonDocument.Parse(r.ReportJson).RootElement.Clone()
            }));
        }
    }
}
