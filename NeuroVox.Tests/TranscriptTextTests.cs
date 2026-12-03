using NeuroVox.WebApi.Services;
using Xunit;

namespace NeuroVox.Tests
{
    public class TranscriptTextTests
    {
        [Fact]
        public void Replace_is_whole_word_and_keeps_Turkish_i_pairs_apart()
        {
            var r = TranscriptText.Replace("Kız geldi, kızıl kız. KIZ!", "kız", "çocuk");
            Assert.Equal(3, r.Count);                       // Kız, kız, KIZ (I -> ı keeps ı); "kızıl" is another word
            Assert.Equal("çocuk geldi, kızıl çocuk. çocuk!", r.Text);
            Assert.Equal(0, TranscriptText.Replace("kiz", "kız", "x").Count);
            Assert.Equal(1, TranscriptText.Replace("İyi gün", "iyi", "güzel").Count);   // İ matches i
        }

        [Fact]
        public void Diff_and_wer_count_substitutions_deletions_insertions()
        {
            var ops = TranscriptText.Diff("araba düşmüş düşmüş kaza", "araba düşmüş kaza olmuş");
            Assert.Contains(ops, o => o.Kind == "del" && o.From == "düşmüş");
            Assert.Contains(ops, o => o.Kind == "ins" && o.To == "olmuş");
            Assert.Equal(2, ops.Count);
            Assert.Equal(0.5, TranscriptText.Wer("araba düşmüş düşmüş kaza", "araba düşmüş kaza olmuş"));
            var sub = TranscriptText.Diff("Çınar, bak", "çınar bak");   // punctuation/case only: no edit
            Assert.Empty(sub);
        }
    }
}
