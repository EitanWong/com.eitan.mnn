using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MNN.Unity.Editor;
using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public class SenseVoiceTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void MeasureEightSecondFeatureExtraction(bool senseVoice)
        {
            var samples = new float[8 * 16000];
            for (int i = 0; i < samples.Length; ++i)
                samples[i] = (i % 29 - 14) / 100f + (i % 7) / 20f;
            Func<float[]> extract = senseVoice
                ? () => MNNSenseVoiceFeatures.Extract(samples, out _, default)
                : () => MNNKaldiFeatures.Extract(samples, out _, default);
            var reference = extract();
            Assert.That(reference.Length, Is.EqualTo(senseVoice ? 133 * 560 : 800 * 80));
            var times = new double[11];
            float[] result = null;
            for (int i = 0; i < times.Length; ++i)
            {
                long start = Stopwatch.GetTimestamp();
                result = extract();
                times[i] = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(times);
            CollectionAssert.AreEqual(reference, result);
            TestContext.WriteLine($"{(senseVoice ? "SenseVoice" : "Kaldi")}: median_ms={times[5]:F3}; max_ms={times[10]:F3}; feature_count={result.Length}");
        }

        [Test]
        public void FeaturesRetainBothEdgesUsingTheTrainingFrontend()
        {
            var samples = new float[2576];
            for (int i = 0; i < samples.Length; ++i) samples[i] = (i % 29 - 14) / 100f + (i % 7) / 20f;
            var features = MNNSenseVoiceFeatures.Extract(samples, out int frames, default);
            Assert.AreEqual(3, frames, "14 fbank frames require three centered LFR windows, including the tail.");
            // Independent kaldi-native-fbank + FunASR 7/6 LFR + published model CMVN.
            int[] indices = { 0, 79, 80, 239, 240, 319, 320, 559, 560, 639, 640, 1119, 1120, 1359, 1360, 1439, 1440, 1679 };
            float[] expected = { 0.64674741f, 1.66936219f, 0.64674741f, 1.66936219f, 0.64674741f, 1.66936219f, 0.541116893f, 1.66976094f, 0.100158811f, 1.66976094f, 0.409323096f, 1.66988194f, 0.504504323f, 1.66978395f, 0.620444477f, 1.66939175f, 0.457950056f, 1.67013097f };
            for (int i = 0; i < indices.Length; ++i)
                Assert.AreEqual(expected[i], features[indices[i]], .0003f, "feature " + indices[i]);
        }

        [TestCase(0), TestCase(24885)]
        public void MissingOrRepeatedPrefixMetadataCannotConsumeTheFirstSpokenWord(int secondPrefix)
        {
            var result = Decode(new[] { 24885, secondPrefix, 24993, 25016, 3, 3, 0, 4 });
            Assert.AreEqual("hello world", result.Text);
            CollectionAssert.AreEqual(new[] { 3, 4 }, result.TokenIds);
            Assert.That(result.Timestamps, Is.EqualTo(new[] { 0f, .18f }).Within(.000001f));
        }

        [Test]
        public void RichEventTokensCannotLeakIntoPlainTranscriptionOrEraseRepeatedWords()
        {
            var result = Decode(new[] { 24885, 25004, 24993, 25016, 3, 24995, 3, 0, 4 });
            Assert.AreEqual("hello hello world", result.Text);
            CollectionAssert.AreEqual(new[] { 3, 3, 4 }, result.TokenIds);
        }

        [Test]
        public void SpeechCtcStartsIndependentlyOfTheLastMetadataPrediction()
        {
            var result = Decode(new[] { 24885, 25004, 24993, 3, 3, 0, 3, 4 });
            Assert.AreEqual("hello hello world", result.Text);
            CollectionAssert.AreEqual(new[] { 3, 3, 4 }, result.TokenIds);
        }

        [Test]
        public void DecoderValidatesPrefixIdsAndHonorsCancellation()
        {
            Assert.Throws<InvalidDataException>(() => Decode(new[] { -1, 25004, 24993, 25016, 3 }));
            Assert.Throws<OperationCanceledException>(() => MNNSenseVoiceRecognizer.Decode(new[] { 0, 0, 0, 0, 3 },
                new[] { "", "", "", "hello" }, new System.Threading.CancellationToken(true)));
        }

        private static MNNSpeechRecognition Decode(int[] path)
        {
            var tokens = Enumerable.Range(0, 25055).Select(i => i >= 24884 ? "<|metadata|>" : "token" + i).ToArray();
            tokens[3] = "▁hello"; tokens[4] = "▁world";
            return MNNSenseVoiceRecognizer.Decode(path, tokens, default);
        }

        [Test]
        public void CausalWindowsKeepTheParaformerAdvanceContract()
        {
            var samples = new float[2576];
            for (int i = 0; i < samples.Length; ++i) samples[i] = (i % 29 - 14) / 100f + (i % 7) / 20f;
            var features = MNNSenseVoiceFeatures.Extract(samples, out int frames, default, centerLfr: false);
            Assert.AreEqual(2, frames);
            Assert.AreEqual(.6467474f, features[0], .0003f);
            Assert.AreEqual(.5411169f, features[80], .0003f);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LongUtteranceMatchesIndependentlyExtractedWindows(bool centered)
        {
            const int inputFrames = 43;
            var samples = new float[(inputFrames - 1) * 160 + 400];
            for (int i = 0; i < samples.Length; ++i)
                samples[i] = (i % 29 - 14) / 100f + (i % 7) / 20f;
            var whole = MNNSenseVoiceFeatures.Extract(samples, out int frames, default, centered);
            Assert.That(frames, Is.EqualTo(centered ? 8 : 7));
            var pcm = new float[400 + 6 * 160];
            for (int f = 0; f < frames; ++f)
                for (int window = 0; window < 7; ++window)
                {
                    int source = Math.Max(0, Math.Min(inputFrames - 1, f * 6 + window - (centered ? 3 : 0)));
                    int first = Math.Min(source, inputFrames - 7);
                    Array.Copy(samples, first * 160, pcm, 0, pcm.Length);
                    var isolated = MNNSenseVoiceFeatures.Extract(pcm, out _, default, centerLfr: false);
                    CollectionAssert.AreEqual(isolated.Skip((source - first) * 80).Take(80),
                        whole.Skip(f * 560 + window * 80).Take(80));
                }
        }

        [Test]
        public void OnlyThePinnedProviderProfilesAreAdvertised()
        {
            foreach (var provider in new[] {MNNModelSource.ModelScope, MNNModelSource.HuggingFace})
            {
                var model = new MNNRemoteModel {id = MNNSenseVoiceModel.Repository, name = "SenseVoiceSmall-MNN", provider = provider, repositoryId = MNNSenseVoiceModel.Repository};
                typeof(MNNModelCatalog).GetMethod("ApplyArtifactEvidence", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(null, new object[] {model, MNNSenseVoiceModel.Paths});
                Assert.AreEqual(provider == MNNModelSource.ModelScope, model.runtimeAvailable);
                Assert.AreEqual("SpeechRecognition", model.category);
                if (provider == MNNModelSource.ModelScope) Assert.AreEqual(MNNSenseVoiceModel.Sizes.Sum(), model.fileSize);
            }
            var hf = new MNNRemoteModel {id = "hf:" + MNNSenseVoiceModel.HuggingFaceRepository, name = "sensevoice_mnn", provider = MNNModelSource.HuggingFace, repositoryId = MNNSenseVoiceModel.HuggingFaceRepository};
            typeof(MNNModelCatalog).GetMethod("ApplyArtifactEvidence", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                .Invoke(null, new object[] {hf, MNNSenseVoiceModel.HuggingFacePaths});
            Assert.True(hf.runtimeAvailable);
            Assert.AreEqual(MNNSenseVoiceModel.HuggingFaceRevision, hf.revision);
            Assert.AreEqual(MNNSenseVoiceModel.HuggingFaceSizes.Sum(), hf.fileSize);
            Assert.False(MNNSenseVoiceModel.IsRepository("other/sensevoice_mnn"));
        }

        [Test]
        public void RejectsInvalidProfileAndShortFeaturesBeforeNativeInference()
        {
            string directory = Path.Combine("TestArtifacts~", "SenseVoiceTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                Assert.False(MNNSenseVoiceModel.IsComplete(directory));
                Assert.Throws<ArgumentException>(() => MNNSenseVoiceRecognizer.Load(directory, new MNNSenseVoiceConfig {language = "invalid"}));
                Assert.Throws<FileNotFoundException>(() => MNNSenseVoiceModel.Prepare(directory));
                Assert.Throws<ArgumentOutOfRangeException>(() => MNNSenseVoiceRecognizer.Load(directory, threadCount: 0));
                Assert.Throws<ArgumentException>(() => MNNSenseVoiceFeatures.Extract(new float[100], out _, default));
            }
            finally {Directory.Delete(directory, true);}
        }
    }
}
