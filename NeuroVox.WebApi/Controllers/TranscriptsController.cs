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
    // Transcript history, find/replace across recordings and the recognizer's error statistics.
    // Every action here needs an auth."Endpoints" row: see deploy/endpoint-delete-annotations.sql.
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class TranscriptsController(NeuroVoxDbContext db, AnalysisQueue queue, ISpeechAnalysisClient ai) : ControllerBase
    {
        [HttpGet("{recordingId:guid}/revisions")]
        [AuthorizeDefinition(Menu = "NeuroVox", Definition = "Get SpeechRecordingRevisions", ActionType = ActionType.Reading)]
        public async Task<IActionResult> Revisions(Guid recordingId)
        {
            var list = await db.TranscriptRevisions.AsNoTracking().Where(r => r.RecordingId == recordingId && !r.RowIsDeleted)
                .OrderByDescending(r => r.RowCreatedDate).Take(100).ToListAsync();
            var lastAsr = list.Where(r => r.Source == "asr").Select(r => r.Text).FirstOrDefault();
            return Ok(list.Select(r => new
            {
                r.Id, r.Source, r.Model, r.Author, r.Note, r.Text, At = r.RowCreatedDate,
                // How far this version is from what the recognizer heard (word error rate): the size of the human correction.
                Wer = r.Source != "asr" && lastAsr is not null ? Math.Round(TranscriptText.Wer(lastAsr, r.Text), 3) : (double?)null
            }));
        }

        [HttpPost("{recordingId:guid}/revisions/{revisionId:guid}/restore")]
        [AuthorizeDefinition(Menu = "NeuroVox", Definition = "Post SpeechRecordingRestore", ActionType = ActionType.Writing)]
        public async Task<IActionResult> Restore(Guid recordingId, Guid revisionId)
        {
            var rev = await db.TranscriptRevisions.FirstOrDefaultAsync(r => r.Id == revisionId && r.RecordingId == recordingId && !r.RowIsDeleted);
            var rec = await db.SpeechRecordings.FirstOrDefaultAsync(r => r.Id == recordingId && !r.RowIsDeleted);
            if (rev is null || rec is null) return NotFound();
            rec.TranscriptText = rev.Text;
            rec.TranscriptSource = rev.Source == "asr" ? "faster-whisper" : "manual";   // restoring the recognizer text re-opens it to automatic updates
            db.TranscriptRevisions.Add(new TranscriptRevision { Id = Guid.NewGuid(), CustomerId = rec.CustomerId, RecordingId = rec.Id, Text = rev.Text, Source = "restore", Author = User.Identity?.Name, Note = $"geri yüklendi: {rev.Source} {rev.RowCreatedDate:dd.MM.yyyy HH:mm}" });
            await db.SaveChangesAsync();
            return Ok(new { rec.Id, rec.TranscriptText, rec.TranscriptSource });
        }

        public class SegmentRequest { public double Start { get; set; } public double End { get; set; } public bool Apply { get; set; } }
        private record Word(double S, double E, string W, double? P);

        /// <summary>Transcribes one stretch again (with context) and shows what comes out; with Apply the new words replace the old ones in that stretch.
        /// A hand-corrected transcript is never overwritten: its text no longer lines up with the word times, so the suggestion is only shown.</summary>
        [HttpPost("{recordingId:guid}/segment")]
        [AuthorizeDefinition(Menu = "NeuroVox", Definition = "Post SpeechRecordingSegment", ActionType = ActionType.Writing)]
        public async Task<IActionResult> Segment(Guid recordingId, [FromBody] SegmentRequest body)
        {
            var rec = await db.SpeechRecordings.FirstOrDefaultAsync(r => r.Id == recordingId && !r.RowIsDeleted);
            if (rec is null || string.IsNullOrWhiteSpace(rec.AudioFilePath)) return NotFound();
            if (body.End - body.Start is < 0.5 or > 120) return BadRequest(new { title = "parça 0,5 ile 120 saniye arasında olmalı" });
            var res = await ai.SegmentAsync(rec.CustomerId, rec.AudioFilePath, body.Start, body.End);
            if (res is not { } j) return StatusCode(503, new { title = "AI sunucusu hazır değil; birkaç dakika sonra tekrar deneyin" });
            var text = j.GetProperty("text").GetString() ?? "";
            var jo = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
            var fresh = System.Text.Json.JsonSerializer.Deserialize<List<Word>>(j.GetProperty("words").GetRawText(), jo) ?? [];
            var applied = false;
            if (body.Apply)
            {
                if (rec.TranscriptSource == "manual" || rec.TranscriptWordsJson is null) return Conflict(new { title = "elle düzeltilmiş metne otomatik uygulanamaz; öneriyi kopyalayın" });
                var words = System.Text.Json.JsonSerializer.Deserialize<List<Word>>(rec.TranscriptWordsJson, jo) ?? [];
                words = words.Where(w => (w.S + w.E) / 2 is var m && (m < body.Start || m >= body.End)).Concat(fresh).OrderBy(w => w.S).ToList();
                var doctor = DoctorSegments.Parse(rec.DoctorSegmentsJson) ?? [];
                rec.TranscriptWordsJson = System.Text.Json.JsonSerializer.Serialize(words, jo);
                rec.TranscriptText = string.Join(' ', words.Where(w => !doctor.Any(d => d.Start <= (w.S + w.E) / 2 && (w.S + w.E) / 2 < d.End)).Select(w => w.W));
                db.TranscriptRevisions.Add(new TranscriptRevision { Id = Guid.NewGuid(), CustomerId = rec.CustomerId, RecordingId = rec.Id, Text = rec.TranscriptText, Source = "segment", Author = User.Identity?.Name,
                    Model = j.TryGetProperty("stt_model_version", out var v) ? v.GetString() : null, Note = $"parça yeniden çözümlendi: {body.Start:0.0}–{body.End:0.0} sn" });
                await db.SaveChangesAsync();
                applied = true;
            }
            return Ok(new { text, words = fresh.Count, applied });
        }

        public class ReplaceRequest
        {
            public string Find { get; set; } = "";
            public string Replace { get; set; } = "";
            public bool WholeWord { get; set; } = true;
            public bool MatchCase { get; set; }
            public bool Apply { get; set; }              // false = preview only
            public bool Reanalyze { get; set; }          // queue re-analysis so the measurements follow the new text
            public List<Guid>? RecordingIds { get; set; }   // null = all recordings of the institution
        }

        [HttpPost("replace")]
        [AuthorizeDefinition(Menu = "NeuroVox", Definition = "Post SpeechRecordingReplace", ActionType = ActionType.Writing)]
        public async Task<IActionResult> Replace([FromBody] ReplaceRequest body)
        {
            if (string.IsNullOrWhiteSpace(body.Find)) return BadRequest(new { title = "aranan metin boş" });
            if (body.Find.Length > 200 || body.Replace.Length > 200) return BadRequest(new { title = "metin çok uzun" });
            var q = db.SpeechRecordings.Where(r => !r.RowIsDeleted && r.TranscriptText != null);
            if (body.RecordingIds is { Count: > 0 }) q = q.Where(r => body.RecordingIds.Contains(r.Id));
            var recs = await q.ToListAsync();

            var hits = new List<(SpeechRecording Rec, ReplaceResult Res)>();
            foreach (var r in recs)
            {
                var res = TranscriptText.Replace(r.TranscriptText!, body.Find, body.Replace, body.WholeWord, body.MatchCase);
                if (res.Count > 0) hits.Add((r, res));
            }
            if (body.Apply)
            {
                var requeue = new List<Guid>();
                foreach (var (r, res) in hits)
                {
                    r.TranscriptText = res.Text;
                    r.TranscriptSource = "manual";
                    db.TranscriptRevisions.Add(new TranscriptRevision { Id = Guid.NewGuid(), CustomerId = r.CustomerId, RecordingId = r.Id, Text = res.Text, Source = "bulk", Author = User.Identity?.Name,
                        Note = $"toplu değiştirme: \"{body.Find}\" → \"{body.Replace}\" ({res.Count}×)" });
                    if (body.Reanalyze && !string.IsNullOrWhiteSpace(r.AudioFilePath) && r.AnalysisStatus is not (AnalysisStatus.Queued or AnalysisStatus.Running))
                    { r.AnalysisStatus = AnalysisStatus.Queued; r.AnalysisError = null; requeue.Add(r.Id); }
                }
                await db.SaveChangesAsync();
                foreach (var id in requeue) await queue.EnqueueAsync(id);
            }
            return Ok(new
            {
                applied = body.Apply, recordings = hits.Count, replacements = hits.Sum(h => h.Res.Count),
                items = hits.Take(200).Select(h => new { id = h.Rec.Id, count = h.Res.Count, samples = h.Res.Samples })
            });
        }

        /// <summary>Where the recognizer goes wrong: the words that humans changed between the recognizer text and the corrected text, most frequent first.</summary>
        [HttpGet("corrections")]
        [AuthorizeDefinition(Menu = "NeuroVox", Definition = "Get SpeechRecordingCorrections", ActionType = ActionType.Reading)]
        public async Task<IActionResult> Corrections()
        {
            var revs = await db.TranscriptRevisions.AsNoTracking().Where(r => !r.RowIsDeleted && r.Text != null)
                .Select(r => new { r.RecordingId, r.Source, r.Text, r.RowCreatedDate }).ToListAsync();
            var pairs = revs.GroupBy(r => r.RecordingId).Select(g =>
            {
                var asr = g.Where(r => r.Source == "asr").OrderByDescending(r => r.RowCreatedDate).FirstOrDefault();
                var fix = g.Where(r => r.Source is "manual" or "bulk" or "restore").OrderByDescending(r => r.RowCreatedDate).FirstOrDefault();
                return asr is null || fix is null ? null : new { g.Key, Asr = asr.Text, Fix = fix.Text };
            }).Where(p => p is not null).Select(p => p!).ToList();

            var ops = pairs.SelectMany(p => TranscriptText.Diff(p.Asr, p.Fix).Select(o => (p.Key, Op: o))).ToList();
            var top = ops.GroupBy(x => (x.Op.Kind, x.Op.From, x.Op.To))
                .Select(g => new { kind = g.Key.Kind, from = g.Key.From, to = g.Key.To, count = g.Count(), recordings = g.Select(x => x.Key).Distinct().Count() })
                .OrderByDescending(x => x.count).Take(50).ToList();
            var perRecording = pairs.Select(p => new { id = p.Key, wer = Math.Round(TranscriptText.Wer(p.Asr, p.Fix), 3), words = TranscriptText.Words(p.Fix).Count }).ToList();
            var totalWords = perRecording.Sum(p => p.words);
            return Ok(new
            {
                recordings = pairs.Count,
                // micro-averaged: total word edits over total reference words
                wer = totalWords == 0 ? (double?)null : Math.Round(ops.Count / (double)totalWords, 3),
                substitutions = ops.Count(o => o.Op.Kind == "sub"), deletions = ops.Count(o => o.Op.Kind == "del"), insertions = ops.Count(o => o.Op.Kind == "ins"),
                top, perRecording
            });
        }
    }
}
