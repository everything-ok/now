using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests of the audio normalisation that the local recognizer applies
    /// to the captured samples.
    ///
    /// A microphone that is turned down delivers samples that are far
    /// smaller than the ones the model was trained on. Without the
    /// normalisation the recognizer produces garbled text, which looks
    /// like an accuracy problem but is not one.
    /// </summary>
    public class LocalAsrAudioTests
    {
        [Fact]
        public void AQuietSignal_IsRaisedToTheTargetLevel()
        {
            // A sine wave at 1/50 of the nominal level.
            var samples = new float[1600];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (float)(0.02 * Math.Sin(i * 0.05));

            double before = Rms(samples);
            LocalAsrEngine.NormalizeForTest(samples);
            double after = Rms(samples);

            Assert.True(before < after, $"expected the level to rise ({before} -> {after})");
            Assert.True(after > 0.03 && after < 0.12,
                $"expected the level to land near the target, got {after}");
        }

        [Fact]
        public void ALoudSignal_IsNotAmplified()
        {
            var samples = new float[1600];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (float)(0.5 * Math.Sin(i * 0.05));

            double before = Rms(samples);
            LocalAsrEngine.NormalizeForTest(samples);
            double after = Rms(samples);

            Assert.Equal(before, after, 5);
        }

        [Fact]
        public void ASilentBlock_IsLeftAlone()
        {
            // The noise floor must not be amplified: the recognizer
            // would then hallucinate words out of the noise.
            var samples = new float[1600];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (float)(0.0005 * Math.Sin(i * 0.05));

            double before = Rms(samples);
            LocalAsrEngine.NormalizeForTest(samples);
            double after = Rms(samples);

            Assert.Equal(before, after, 6);
        }

        [Fact]
        public void TheSignal_NeverClips()
        {
            // A very quiet signal with a single loud peak.
            var samples = new float[1600];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (float)(0.001 * Math.Sin(i * 0.05));
            samples[800] = 0.9f;

            LocalAsrEngine.NormalizeForTest(samples);

            foreach (float sample in samples)
            {
                Assert.True(sample >= -1.0f && sample <= 1.0f,
                    $"sample out of range: {sample}");
            }
        }

        [Fact]
        public void AnEmptyBlock_IsHandled()
        {
            var samples = Array.Empty<float>();
            LocalAsrEngine.NormalizeForTest(samples);
            Assert.Empty(samples);
        }

        private static double Rms(float[] samples)
        {
            double sum = 0;
            foreach (float sample in samples)
                sum += (double)sample * sample;
            return Math.Sqrt(sum / samples.Length);
        }
    }
}
