using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NeuroVox.Domain.Enums;
using NeuroVox.Persistence.Contexts;

namespace NeuroVox.WebApi.Services
{
    public record TrainingSet(string Csv, int Rows, int Classes);

    /// <summary>One study visit: mean automatic speech measurements over its recordings plus the visit's ACE-III scores (ace_*).</summary>
    public record VisitFeatures(Guid ParticipantId, string ParticipantCode, Guid VisitId, string VisitType, BaselineDiagnosis? Diagnosis,
        int? OutcomeLabel, Dictionary<string, double> Features);

    // The tenant is explicit (IgnoreQueryFilters + CustomerId) because background jobs have no request tenant.
    public static class TrainingSetBuilder
    {
        /// <summary>Consented, not-excluded participants only. Label: ConversionToAD=1, StableMCI=0; other outcomes have none (null).</summary>
        public static async Task<List<VisitFeatures>> LoadVisitsAsync(NeuroVoxDbContext db, Guid customerId, Guid? onlyVisit = null)
        {
            var outcomes = await db.ClinicalOutcomes.IgnoreQueryFilters().AsNoTracking()
                .Where(o => o.CustomerId == customerId && !o.RowIsDeleted && (o.OutcomeType == OutcomeType.ConversionToAD || o.OutcomeType == OutcomeType.StableMCI))
                .OrderByDescending(o => o.DiagnosisDate)
                .Select(o => new { o.ParticipantId, o.OutcomeType })
                .ToListAsync();
            var label = outcomes.GroupBy(o => o.ParticipantId)
                .ToDictionary(g => g.Key, g => g.First().OutcomeType == OutcomeType.ConversionToAD ? 1 : 0);

            // An assessed participant who fails the inclusion/exclusion criteria never enters analysis.
            var participants = await db.Participants.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.CustomerId == customerId && !p.RowIsDeleted && p.ConsentGivenAt != null && p.ConsentWithdrawnAt == null
                    && !(p.EligibilityAssessedAt != null && !(p.Diagnosis != null && p.WillingFollowUp6Months == true && p.AdequateVisionHearing == true
                        && p.SevereMentalIllness != true && p.SevereNeurologicalDeficit != true && p.LanguageBarrier != true)))
                .ToDictionaryAsync(p => p.Id, p => new { p.ParticipantCode, p.Diagnosis });
            var visits = await db.StudyVisits.IgnoreQueryFilters().AsNoTracking()
                .Where(v => v.CustomerId == customerId && !v.RowIsDeleted && (onlyVisit == null || v.Id == onlyVisit)).ToDictionaryAsync(v => v.Id);

            var measurements = await db.FeatureMeasurements.IgnoreQueryFilters().AsNoTracking()
                .Where(m => m.CustomerId == customerId && !m.RowIsDeleted && m.Layer == MeasurementLayer.AutomaticMeasurement && m.NumericValue != null
                    && m.FeatureName != "nlp_backend" && m.FeatureName != "text_source" && m.FeatureName != "patient_gain_db" && (onlyVisit == null || m.VisitId == onlyVisit))
                .Select(m => new { m.VisitId, m.ParticipantId, m.FeatureName, Value = m.NumericValue!.Value })
                .ToListAsync();
            var aces = (await db.AceAssessments.IgnoreQueryFilters().AsNoTracking()
                    .Where(a => a.CustomerId == customerId && !a.RowIsDeleted && (onlyVisit == null || a.VisitId == onlyVisit)).ToListAsync())
                .GroupBy(a => a.VisitId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.AssessmentDate).First());

            // Human annotations as features: how often the therapists marked each category per minute of speech (mean over raters who submitted).
            var minutes = (await db.SpeechRecordings.IgnoreQueryFilters().AsNoTracking().Where(r => r.CustomerId == customerId && !r.RowIsDeleted && (onlyVisit == null || r.VisitId == onlyVisit))
                .Select(r => new { r.VisitId, r.RecordingDurationSeconds }).ToListAsync()).GroupBy(r => r.VisitId).ToDictionary(g => g.Key, g => g.Sum(r => r.RecordingDurationSeconds) / 60.0);
            var annotations = (await db.TherapistAnnotations.IgnoreQueryFilters().AsNoTracking()
                    .Where(a => a.CustomerId == customerId && !a.RowIsDeleted && a.SubmittedAt != null && (onlyVisit == null || a.VisitId == onlyVisit))
                    .Select(a => new { a.VisitId, a.AnnotatorId, a.Category }).ToListAsync())
                .GroupBy(a => a.VisitId).ToDictionary(g => g.Key, g => g.ToList());

            var result = new List<VisitFeatures>();
            foreach (var byVisit in measurements.GroupBy(m => m.VisitId))
            {
                var pid = byVisit.First().ParticipantId;
                if (!participants.TryGetValue(pid, out var p) || !visits.TryGetValue(byVisit.Key, out var visit)) continue;
                var f = byVisit.GroupBy(m => m.FeatureName).ToDictionary(g => g.Key, g => g.Average(m => m.Value));
                if (aces.TryGetValue(byVisit.Key, out var ace))
                {
                    void Add(string n, int? v) { if (v is { } x) f[n] = x; }
                    Add("ace_total", ace.TotalScore); Add("ace_attention", ace.AttentionScore); Add("ace_memory", ace.MemoryScore);
                    Add("ace_fluency", ace.FluencyScore); Add("ace_language", ace.LanguageScore); Add("ace_visuospatial", ace.VisuospatialScore);
                }
                if (annotations.TryGetValue(byVisit.Key, out var an) && minutes.TryGetValue(byVisit.Key, out var min) && min > 0)
                {
                    var raters = an.Select(a => a.AnnotatorId).Distinct().Count();
                    foreach (var c in an.GroupBy(a => a.Category))
                        f["ann_" + c.Key.ToString().ToLowerInvariant() + "_per_min"] = c.Count() / (double)raters / min;
                }
                result.Add(new VisitFeatures(pid, p.ParticipantCode, byVisit.Key, visit.VisitType.ToString(), p.Diagnosis,
                    label.TryGetValue(pid, out var y) ? y : null, f));
            }
            return result;
        }

        /// <summary>CSV for services/neurovox_pipeline/train.py: one row per labelled visit; features = speech means + ACE-III scores.</summary>
        public static async Task<TrainingSet> BuildAsync(NeuroVoxDbContext db, Guid customerId)
        {
            var labelled = (await LoadVisitsAsync(db, customerId)).Where(v => v.OutcomeLabel != null).ToList();
            var features = labelled.SelectMany(v => v.Features.Keys).Distinct().OrderBy(n => n).ToList();
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(',', new[] { "participant_code", "visit_id", "visit_type", "outcome_label" }.Concat(features.Select(Csv))));
            foreach (var v in labelled)
            {
                var cells = new List<string> { Csv(v.ParticipantCode), v.VisitId.ToString(), v.VisitType, v.OutcomeLabel!.Value.ToString(CultureInfo.InvariantCulture) };
                cells.AddRange(features.Select(f => v.Features.TryGetValue(f, out var x) ? x.ToString("R", CultureInfo.InvariantCulture) : ""));
                sb.AppendLine(string.Join(',', cells));
            }
            return new TrainingSet(sb.ToString(), labelled.Count, labelled.Select(v => v.OutcomeLabel).Distinct().Count());
        }

        /// <summary>CSV for ACE-III total score regression: one row per visit that has an ACE-III total; features = speech/annotation measures only (no ace_* columns: that would leak the target).</summary>
        public static async Task<TrainingSet> BuildAceAsync(NeuroVoxDbContext db, Guid customerId)
        {
            var rows = (await LoadVisitsAsync(db, customerId)).Where(v => v.Features.ContainsKey("ace_total") && v.Features.Keys.Any(k => !k.StartsWith("ace_"))).ToList();
            var features = rows.SelectMany(v => v.Features.Keys).Where(k => !k.StartsWith("ace_")).Distinct().OrderBy(n => n).ToList();
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(',', new[] { "participant_code", "visit_id", "visit_type", "ace_target" }.Concat(features.Select(Csv))));
            foreach (var v in rows)
            {
                var cells = new List<string> { Csv(v.ParticipantCode), v.VisitId.ToString(), v.VisitType, v.Features["ace_total"].ToString("R", CultureInfo.InvariantCulture) };
                cells.AddRange(features.Select(f => v.Features.TryGetValue(f, out var x) ? x.ToString("R", CultureInfo.InvariantCulture) : ""));
                sb.AppendLine(string.Join(',', cells));
            }
            return new TrainingSet(sb.ToString(), rows.Count, rows.Select(v => v.ParticipantId).Distinct().Count());   // Classes = participants here
        }

        // Quoted + formula-neutralised: this file is opened in spreadsheets.
        private static string Csv(string v)
        {
            if (v.Length > 0 && "=+-@".Contains(v[0])) v = "'" + v;
            return v.Contains(',') || v.Contains('"') || v.Contains('\n') ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
        }
    }
}
