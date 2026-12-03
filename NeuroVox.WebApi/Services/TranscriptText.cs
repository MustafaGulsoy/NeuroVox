using System.Text;
using System.Text.RegularExpressions;

namespace NeuroVox.WebApi.Services
{
    public record DiffOp(string Kind, string? From, string? To);   // Kind: sub | del | ins
    public record ReplaceResult(string Text, int Count, List<string> Samples);

    // Pure text helpers for transcripts: Turkish-aware find/replace and a word-level diff (ASR text vs. corrected text).
    public static class TranscriptText
    {
        /// <summary>Lower-cases with Turkish rules (I->ı, İ->i) and strips punctuation, so "Kız," equals "kız".</summary>
        public static string Norm(string w) => Regex.Replace(w.Replace("I", "ı").Replace("İ", "i").ToLowerInvariant(), @"[^\p{L}\p{N}]", "");

        public static List<string> Words(string? text) =>
            (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => Norm(w).Length > 0).ToList();

        /// <summary>Case-insensitive pattern with Turkish rules: i/İ and ı/I are different letters, so the two pairs are never mixed
        /// (RegexOptions.IgnoreCase would fold I to i, hence every letter is spelled out as a [lower upper] class).</summary>
        private static string Pattern(string find, bool matchCase)
        {
            var sb = new StringBuilder();
            foreach (var ch in find)
            {
                if (matchCase || !char.IsLetter(ch)) { sb.Append(Regex.Escape(ch.ToString())); continue; }
                var (lo, up) = ch switch { 'i' or 'İ' => ('i', 'İ'), 'ı' or 'I' => ('ı', 'I'), _ => (char.ToLowerInvariant(ch), char.ToUpperInvariant(ch)) };
                sb.Append('[').Append(lo).Append(up).Append(']');
            }
            return sb.ToString();
        }

        public static ReplaceResult Replace(string text, string find, string with, bool wholeWord = true, bool matchCase = false)
        {
            if (string.IsNullOrEmpty(find) || string.IsNullOrEmpty(text)) return new ReplaceResult(text, 0, []);
            var p = Pattern(find, matchCase);
            if (wholeWord) p = $@"(?<![\p{{L}}\p{{N}}]){p}(?![\p{{L}}\p{{N}}])";
            var rx = new Regex(p, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            var samples = new List<string>();
            var count = 0;
            var result = rx.Replace(text, m =>
            {
                count++;
                if (samples.Count < 3)
                {
                    var s = Math.Max(0, m.Index - 25); var e = Math.Min(text.Length, m.Index + m.Length + 25);
                    samples.Add((s > 0 ? "…" : "") + text[s..e].Replace('\n', ' ') + (e < text.Length ? "…" : ""));
                }
                return with;
            });
            return new ReplaceResult(result, count, samples);
        }

        /// <summary>Word-level alignment of the recognizer text (a) against the corrected text (b): substitutions, deletions (words the recognizer invented), insertions (words it missed).</summary>
        public static List<DiffOp> Diff(string? a, string? b)
        {
            var x = Words(a); var y = Words(b);
            var d = new int[x.Count + 1, y.Count + 1];
            for (var i = 0; i <= x.Count; i++) d[i, 0] = i;
            for (var j = 0; j <= y.Count; j++) d[0, j] = j;
            for (var i = 1; i <= x.Count; i++)
                for (var j = 1; j <= y.Count; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (Norm(x[i - 1]) == Norm(y[j - 1]) ? 0 : 1));
            var ops = new List<DiffOp>();
            int p = x.Count, q = y.Count;
            while (p > 0 || q > 0)
            {
                var same = p > 0 && q > 0 && Norm(x[p - 1]) == Norm(y[q - 1]);
                if (same && d[p, q] == d[p - 1, q - 1]) { p--; q--; }
                else if (p > 0 && d[p, q] == d[p - 1, q] + 1) { ops.Add(new DiffOp("del", Norm(x[p - 1]), null)); p--; }   // a dropped/invented word beats a substitution when both fit
                else if (q > 0 && d[p, q] == d[p, q - 1] + 1) { ops.Add(new DiffOp("ins", null, Norm(y[q - 1]))); q--; }
                else { ops.Add(new DiffOp("sub", Norm(x[p - 1]), Norm(y[q - 1]))); p--; q--; }
            }
            ops.Reverse();
            return ops;
        }

        /// <summary>Word error rate of the recognizer text against the corrected text (reference).</summary>
        public static double Wer(string? asr, string? corrected)
        {
            var refWords = Words(corrected).Count;
            return refWords == 0 ? 0 : (double)Diff(asr, corrected).Count / refWords;
        }
    }
}
