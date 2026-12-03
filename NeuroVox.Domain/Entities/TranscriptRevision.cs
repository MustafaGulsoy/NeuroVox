using NeuroVox.Domain.Entities.Common;

namespace NeuroVox.Domain.Entities
{
    // Every version a recording's transcript has had: what the speech recognizer produced ("asr") and each human change
    // ("manual", "bulk" = find/replace, "restore"). Lets the team see past states and where the recognizer is wrong.
    public class TranscriptRevision : BaseEntity
    {
        public Guid CustomerId { get; set; }
        public Guid RecordingId { get; set; }
        public string? Text { get; set; }
        public string Source { get; set; } = "manual";
        public string? Model { get; set; }    // recognizer name/version for "asr"
        public string? Author { get; set; }
        public string? Note { get; set; }
    }
}
