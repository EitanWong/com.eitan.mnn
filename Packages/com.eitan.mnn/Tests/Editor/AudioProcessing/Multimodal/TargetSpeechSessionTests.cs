using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace MNN.Unity.Tests
{
    public sealed class TargetSpeechSessionTests
    {
        private const int Count = 16000;
        private static readonly CancellationToken Token = CancellationToken.None;

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(4)]
        [Category("Integration")]
        public void InstalledVisualTargetModelsFeedRecognizableSpeechToAsr(int targetThreads)
        {
            string directory = Environment.GetEnvironmentVariable("SIRIAI_TEST_MODELS");
            string fixture = Environment.GetEnvironmentVariable("SIRIAI_TEST_TARGET_FIXTURE");
            if (!Directory.Exists(directory) || !Directory.Exists(fixture))
                Assert.Ignore("Set SIRIAI_TEST_MODELS and SIRIAI_TEST_TARGET_FIXTURE to the installed models and synchronized replay fixture.");
            MNNRuntime.Initialize();
            const int firstFrame = 20, frameCount = 20;
            var input = MNNWaveAudio.Read(Path.Combine(fixture, "input.wav"), out int rate);
            Assert.AreEqual(16000, rate);
            var speech = new float[frameCount * 640];
            Array.Copy(input, firstFrame * 640, speech, 0, speech.Length);
            using var vad = MNNRealtimeVoiceActivity.Load(Path.Combine(directory, "Silero-v5-MNN"), 1, MNNBackendType.CPU);
            var frame = new float[512];
            bool started = false, ended = false;
            for (int offset = 0; offset < speech.Length + 16000; offset += frame.Length)
            {
                Array.Clear(frame, 0, frame.Length);
                if (offset < speech.Length) Array.Copy(speech, offset, frame, 0, Math.Min(frame.Length, speech.Length - offset));
                var update = vad.ProcessFrame(frame, 0);
                started |= update.SpeechStarted;
                ended |= update.SpeechEnded;
            }
            Assert.True(started && ended, "The installed VAD must signal both ends of the recording.");
            using var target = MNNTargetSpeechSession.Load(directory,
                new MNNInteractionSettings { visualPresence = true, audioVisualSpeech = true, targetThreadCount = targetThreads },
                new MNNAcousticSettings());
            const double origin = 10;
            string track = ReplayCamera(directory, fixture, target.VisualFrames, origin, firstFrame, frameCount);
            long captureStart = (long)((origin + firstFrame / 25.0) * Stopwatch.Frequency);
            var output = target.PrepareVoiceAsync(speech, captureStart, track, Token).GetAwaiter().GetResult();
            TestContext.WriteLine("VAD started=" + started + "; ended=" + ended + "; track=" + track + "; " + target.Diagnostics);
            Assert.NotNull(output);
            Assert.AreEqual(speech.Length, output.Length, "The extractor must preserve the sample clock.");
            var warmTimes = new double[5];
            for (int i = 0; i < warmTimes.Length; ++i)
            {
                long startedAt = Stopwatch.GetTimestamp();
                // A new PCM timestamp bypasses turn-window reuse while staying aligned to these crops.
                var replay = target.PrepareVoiceAsync(speech, captureStart + i + 1, track, Token).GetAwaiter().GetResult();
                warmTimes[i] = (Stopwatch.GetTimestamp() - startedAt) * 1000.0 / Stopwatch.Frequency;
                CollectionAssert.AreEqual(output, replay);
            }
            Array.Sort(warmTimes);
            TestContext.WriteLine($"Target extraction threads={targetThreads}; median_ms={warmTimes[2]:F3}; max_ms={warmTimes[4]:F3}");
            using var turn = MNNSmartTurn.Load(Path.Combine(directory, "SmartTurn-v3.2-MNN"), 2);
            TestContext.WriteLine("Smart Turn probability: " + turn.Predict(output, 16000).CompletionProbability);
            using var asr = MNNSpeechRecognizer.Load(Path.Combine(directory, "wo105090--SenseVoiceSmall-MNN"), 2, MNNBackendType.Auto);
            string source = asr.Transcribe(speech, 16000);
            string transcript = asr.Transcribe(output, 16000);
            TestContext.WriteLine("Source ASR: " + source);
            TestContext.WriteLine("Target ASR: " + transcript);
            Assert.IsNotEmpty(transcript);
        }

        private static string ReplayCamera(string models, string fixture, MNNVisualSpeechBuffer destination, double start, int firstFrame, int count)
        {
            using var vision = MNNFacePresenceSource.Load(Path.Combine(models, "budaoshou--InsightFace-Det500M-MNN"), threadCount: 2);
            int crops = 0, speaking = 0;
            string track = null;
            vision.TargetFaceCaptured += (pixels, at, current) =>
            {
                destination.Add(pixels, at, current);
                if (at < start + firstFrame / 25.0) return;
                if (track != null) Assert.AreEqual(track, current, "Do not join different targets into one recognition window.");
                track = current; ++crops;
            };
            var texture = new Texture2D(2, 2);
            try
            {
                for (int i = 0; i < firstFrame + count; ++i)
                {
                    string file = Path.Combine(fixture, "frames", (i + 1).ToString("D4") + ".jpg");
                    Assert.True(ImageConversion.LoadImage(texture, File.ReadAllBytes(file)));
                    var image = MNNFaceCameraComponent.ReadImage(texture.GetPixels32(), texture.width, texture.height, 0, false, 480);
                    double at = start + i / 25.0;
                    if (i % 4 == 0) vision.Process(image, at, Token);
                    vision.CaptureTargetFace(image, at);
                    if (i >= firstFrame && vision.Activity.GetState(at) == MNNVisualSpeechActivityState.Speaking) ++speaking;
                }
                TestContext.WriteLine("SCRFD selected track=" + track + "; crop callbacks=" + crops + "; camera frames=" + count +
                    "; visual speech frames=" + speaking);
                Assert.NotNull(track);
                Assert.That(crops, Is.GreaterThanOrEqualTo(count - 1), "Keep the live crops on the audio clock.");
                Assert.Greater(speaking, 0, "The live mouth-motion path must admit speech on real frames.");
                return track;
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
        }
        private static float[] Source(int frequency, float gain)
        {
            var result = new float[Count];
            for (int i = 0; i < Count; ++i) result[i] = gain * (float)Math.Sin(2 * Math.PI * frequency * i / Count);
            return result;
        }
        private static float[] Mix(float[] a, float[] b)
        {
            var result = new float[a.Length];
            for (int i = 0; i < result.Length; ++i) result[i] = a[i] + b[i];
            return result;
        }

        private sealed class Models : IMNNTargetSpeechModels
        {
            internal float[] Target = Source(200, .6f), Other = Source(347, .1f), Enrolled;
            internal int VisualCalls, ReferenceCalls, SeparationCalls, DisposeCalls;
            internal bool ThrowVisual, CopyVisual, WrongLength;
            public float[] ExtractVisual(float[] audio, MNNVisualSpeechFrames frames, CancellationToken token)
            { ++VisualCalls; if (ThrowVisual) throw new InvalidOperationException("model failed"); return WrongLength ? new float[1] : CopyVisual ? (float[])audio.Clone() : (float[])Target.Clone(); }
            public void EnrollReference(float[] target, CancellationToken token) => Enrolled = (float[])target.Clone();
            public float[] ExtractReference(float[] audio, CancellationToken token) { ++ReferenceCalls; return (float[])Target.Clone(); }
            public float[][] Separate(float[] audio, CancellationToken token)
            { ++SeparationCalls; return new[] { (float[])Target.Clone(), (float[])Other.Clone() }; }
            public float[] Encode(float[] audio, CancellationToken token)
            {
                double target = 0, other = 0;
                for (int i = 0; i < audio.Length; ++i)
                {
                    target += audio[i] * Math.Sin(2 * Math.PI * 200 * i / Count);
                    other += audio[i] * Math.Sin(2 * Math.PI * 347 * i / Count);
                }
                return Math.Abs(target) > Math.Abs(other) ? new[] { 1f, 0f } : new[] { 0f, 1f };
            }
            public void Dispose() => ++DisposeCalls;
        }

        [Test]
        public void VoiceAllowListRejectsUnknownAndBlockedSpeakers()
        {
            var models = new Models();
            var settings = new MNNInteractionSettings { separateSpeakers = true, voiceRecognition = true,
                identities = new[] { new MNNInteractionIdentity { id = "allowed", voice = new[] { 1f, 0f } },
                    new MNNInteractionIdentity { id = "blocked", allowed = false, voice = new[] { 0f, 1f } } } };
            using (var session = new MNNTargetSpeechSession(settings, new MNNAcousticSettings(), models))
            {
                Assert.IsNotNull(session.PrepareVoiceAsync(Mix(models.Target, models.Other), 0, null, Token).GetAwaiter().GetResult());
                models.Target = Source(200, .1f); models.Other = Source(347, .6f);
                Assert.IsNull(session.PrepareVoiceAsync(Mix(models.Target, models.Other), 0, null, Token).GetAwaiter().GetResult());
            }
        }

        [Test]
        public void DeniedVoiceCannotInteractWhenTheAllowListIsOff()
        {
            var models = new Models();
            var settings = new MNNInteractionSettings { separateSpeakers = true,
                identities = new[] { new MNNInteractionIdentity { id = "blocked", allowed = false, voice = new[] { 1f, 0f } } } };
            using (var session = new MNNTargetSpeechSession(settings, new MNNAcousticSettings(), models))
            {
                Assert.IsNull(session.PrepareVoiceAsync(Mix(models.Target, models.Other), 0, null, Token).GetAwaiter().GetResult());
                Assert.False(session.IsVoiceAllowedAsync(models.Target, Token).GetAwaiter().GetResult(), "An explicit recording cannot bypass a blocked voice.");
                Assert.True(session.IsVoiceAllowedAsync(models.Other, Token).GetAwaiter().GetResult());
            }
        }

        [Test]
        public void AllSilentRecordingCannotEnrollOrSubmit()
        {
            var models = new Models();
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { separateSpeakers = true }, new MNNAcousticSettings(), models))
            {
                Assert.IsNull(session.PrepareVoiceAsync(new float[48000], 0, null, Token).GetAwaiter().GetResult());
                Assert.AreEqual(0, models.VisualCalls + models.SeparationCalls + models.ReferenceCalls);
                Assert.IsNull(session.CaptureTargetIdentityAsync(Token).GetAwaiter().GetResult());
            }
        }

        [Test]
        public void TrailingSilentWindowDoesNotDiscardCompletedSpeech()
        {
            var models = new Models { CopyVisual = true };
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { visualPresence = true, audioVisualSpeech = true }, new MNNAcousticSettings(), models))
            {
                for (int i = 0; i < 60; ++i) session.VisualFrames.Add(new float[112 * 112], 10 + i / 25.0, "a");
                var audio = new float[48000];
                Array.Copy(Source(200, .6f), audio, Count);
                var result = session.PrepareVoiceAsync(audio, 10 * Stopwatch.Frequency, "a", Token).GetAwaiter().GetResult();
                TestContext.WriteLine("completed speech accepted=" + (result != null));
                Assert.IsNotNull(result, "An all-silent final window must preserve the preceding speech and its sample clock.");
                Assert.That(result, Is.EqualTo(audio));
                Assert.AreEqual(1, models.VisualCalls, "Silence needs no target-model inference.");
            }
        }

        [Test]
        public void AutomaticPickupAcceptsANewVisibleSpeakerOnTheNextTurnWithoutRegistration()
        {
            var models = new Models();
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { visualPresence = true, audioVisualSpeech = true }, new MNNAcousticSettings(), models))
            {
                for (int i = 0; i < 25; ++i) session.VisualFrames.Add(new float[112 * 112], 10 + i / 25.0, "a");
                Assert.IsNotNull(session.PrepareVoiceAsync(Mix(models.Target, models.Other), 10 * Stopwatch.Frequency, "a", Token).GetAwaiter().GetResult());
                models.Target = Source(347, .6f);
                for (int i = 0; i < 25; ++i) session.VisualFrames.Add(new float[112 * 112], 12 + i / 25.0, "b");
                var result = session.PrepareVoiceAsync(Mix(models.Target, models.Other), 12 * Stopwatch.Frequency, "b", Token).GetAwaiter().GetResult();
                TestContext.WriteLine("next speaker accepted=" + (result != null));
                Assert.That(result, Is.EqualTo(models.Target));
            }
        }

        [Test]
        public void MicrophoneRestartRetainsTargetEvenWhenAnotherVoiceBecomesDominant()
        {
            var settings = new MNNInteractionSettings { separateSpeakers = true };
            float[] identity;
            var firstModels = new Models();
            using (var first = new MNNTargetSpeechSession(settings, new MNNAcousticSettings(), firstModels))
            {
                Assert.IsNotNull(first.PrepareVoiceAsync(Mix(firstModels.Target, firstModels.Other), 0, null, Token).GetAwaiter().GetResult());
                identity = first.CaptureTargetIdentityAsync(Token).GetAwaiter().GetResult();
            }
            var nextModels = new Models { Target = Source(200, .1f), Other = Source(347, .6f) };
            using (var next = new MNNTargetSpeechSession(settings, new MNNAcousticSettings(), nextModels))
            {
                next.RestoreTargetIdentityAsync(identity, Token).GetAwaiter().GetResult();
                identity[0] = 0; // Caller mutation cannot replace the restored anchor.
                var target = next.PrepareVoiceAsync(Mix(nextModels.Target, nextModels.Other), 0, null, Token).GetAwaiter().GetResult();
                Assert.That(target, Is.EqualTo(nextModels.Target));
            }
        }

        [Test]
        public void RestoredIdentityCanRebuildReferenceWithoutEnablingRepeatedSeparation()
        {
            var settings = new MNNInteractionSettings { automaticSpeakerSelection = false, referenceSpeaker = true, separateSpeakers = false };
            var models = new Models();
            using (var session = new MNNTargetSpeechSession(settings, new MNNAcousticSettings(), models))
            {
                session.RestoreTargetIdentityAsync(new[] { 1f, 0f }, Token).GetAwaiter().GetResult();
                var target = session.PrepareVoiceAsync(Mix(models.Target, models.Other), 0, null, Token).GetAwaiter().GetResult();
                Assert.That(target, Is.EqualTo(models.Target));
                Assert.That(models.Enrolled, Is.EqualTo(models.Target));
                session.PrepareVoiceAsync(Mix(models.Target, models.Other), 2 * Stopwatch.Frequency, null, Token).GetAwaiter().GetResult();
                Assert.AreEqual(1, models.SeparationCalls);
                Assert.AreEqual(1, models.ReferenceCalls);
            }
        }

        [Test]
        public void AllEnabledUsesRealVisualTargetOnceAndEnrollsOnlyItsIsolatedVoice()
        {
            var models = new Models();
            var settings = new MNNInteractionSettings { automaticSpeakerSelection = false, visualPresence = true, audioVisualSpeech = true, referenceSpeaker = true, separateSpeakers = true };
            using (var session = new MNNTargetSpeechSession(settings, new MNNAcousticSettings(), models))
            {
                long ticks = 10 * Stopwatch.Frequency;
                for (int i = 0; i < 25; ++i) session.VisualFrames.Add(new float[112 * 112], 10 + i / 25.0, "a");
                var result = session.PrepareVoiceAsync(Mix(models.Target, models.Other), ticks, "a", Token).GetAwaiter().GetResult();
                Assert.That(result, Is.EqualTo(models.Target));
                Assert.That(models.Enrolled, Is.EqualTo(models.Target));
                Assert.That(models.VisualCalls, Is.EqualTo(1));
                Assert.That(models.ReferenceCalls + models.SeparationCalls, Is.Zero, "Already isolated speech must not run redundant models.");
                result = session.PrepareVoiceAsync(Mix(models.Target, models.Other), ticks, "a", Token).GetAwaiter().GetResult();
                Assert.That(result, Is.EqualTo(models.Target));
                Assert.That(models.VisualCalls, Is.EqualTo(1), "Repeated endpoint decisions reuse unchanged target windows.");
                result = session.PrepareVoiceAsync(Mix(models.Target, models.Other), ticks + Stopwatch.Frequency * 2, "a", Token).GetAwaiter().GetResult();
                Assert.That(result, Is.EqualTo(models.Target));
                Assert.That(models.ReferenceCalls, Is.EqualTo(1), "A matching enrolled target can use the reference fallback when frames are missing.");
            }
            Assert.That(models.DisposeCalls, Is.EqualTo(1));
        }

        [Test]
        public void VisualModeNeverEnrollsFromAnUnconditionedMixtureOrAnotherTrack()
        {
            var models = new Models();
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { automaticSpeakerSelection = false, visualPresence = true, audioVisualSpeech = true, referenceSpeaker = true, separateSpeakers = true }, new MNNAcousticSettings(), models))
            {
                var mixture = Mix(models.Target, models.Other);
                Assert.That(session.PrepareVoiceAsync(mixture, 10 * Stopwatch.Frequency, "a", Token).GetAwaiter().GetResult(), Is.Null);
                Assert.That(models.SeparationCalls, Is.Zero);
                Assert.That(models.Enrolled, Is.Null);
                for (int i = 0; i < 25; ++i) session.VisualFrames.Add(new float[112 * 112], 10 + i / 25.0, "a");
                Assert.That(session.PrepareVoiceAsync(mixture, 10 * Stopwatch.Frequency, "a", Token).GetAwaiter().GetResult(), Is.EqualTo(models.Target));
                Assert.That(session.PrepareVoiceAsync(mixture, 10 * Stopwatch.Frequency, "b", Token).GetAwaiter().GetResult(), Is.Null);
                Assert.That(models.ReferenceCalls, Is.Zero);
            }
        }

        [Test]
        public void VisualReacquisitionKeepsTheSameVoiceAndRejectsAReplacementPerson()
        {
            var models = new Models();
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { automaticSpeakerSelection = false, visualPresence = true, audioVisualSpeech = true, referenceSpeaker = true }, new MNNAcousticSettings(), models))
            {
                for (int i = 0; i < 25; ++i) session.VisualFrames.Add(new float[112 * 112], 10 + i / 25.0, "a");
                var enrolled = session.PrepareVoiceAsync(Mix(models.Target, models.Other), 10 * Stopwatch.Frequency, "a", Token).GetAwaiter().GetResult();
                for (int i = 0; i < 25; ++i) session.VisualFrames.Add(new float[112 * 112], 12 + i / 25.0, "b");
                models.Target = Source(347, .6f);
                Assert.That(session.PrepareVoiceAsync(Mix(models.Target, models.Other), 12 * Stopwatch.Frequency, "b", Token).GetAwaiter().GetResult(), Is.Null);
                Assert.That(models.Enrolled, Is.EqualTo(enrolled), "A new geometry track must not replace the enrolled person.");
                models.Target = Source(200, .6f);
                Assert.That(session.PrepareVoiceAsync(Mix(models.Target, models.Other), 12 * Stopwatch.Frequency, "b", Token).GetAwaiter().GetResult(), Is.EqualTo(enrolled));
            }
        }

        [Test]
        public void AudioOnlyLocksMainSpeakerEvenWhenBystanderBecomesLouder()
        {
            var models = new Models();
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { automaticSpeakerSelection = false, separateSpeakers = true }, new MNNAcousticSettings(), models))
            {
                Assert.That(session.PrepareVoiceAsync(Mix(models.Target, models.Other), 0, null, Token).GetAwaiter().GetResult(), Is.EqualTo(models.Target));
                models.Target = Source(200, .1f); models.Other = Source(347, .7f);
                Assert.That(session.PrepareVoiceAsync(Mix(models.Target, models.Other), 0, null, Token).GetAwaiter().GetResult(), Is.EqualTo(models.Target));
                models.Target = Source(347, .1f);
                Assert.That(session.PrepareVoiceAsync(Mix(models.Target, models.Other), 0, null, Token).GetAwaiter().GetResult(), Is.Null);
            }
        }

        [Test]
        public void EqualStrengthBootstrapRejectsAmbiguity()
        {
            var models = new Models { Other = Source(347, .6f), Target = Source(200, .6f) };
            var mixture = Mix(models.Target, models.Other);
            for (int i = 0; i < Count; ++i) { mixture[i] *= .5f; models.Target[i] *= .5f; models.Other[i] *= .5f; }
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { automaticSpeakerSelection = false, separateSpeakers = true }, new MNNAcousticSettings(), models))
                Assert.That(session.PrepareVoiceAsync(mixture, 0, null, Token).GetAwaiter().GetResult(), Is.Null);
        }

        [Test]
        public void ModelFailurePropagatesAndNeverFallsBackToMixture()
        {
            var models = new Models { ThrowVisual = true };
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { automaticSpeakerSelection = false, visualPresence = true, audioVisualSpeech = true }, new MNNAcousticSettings(), models))
            {
                for (int i = 0; i < 25; ++i) session.VisualFrames.Add(new float[112 * 112], 10 + i / 25.0, "a");
                Assert.Throws<InvalidOperationException>(() => session.PrepareVoiceAsync(Mix(models.Target, models.Other), 10 * Stopwatch.Frequency, "a", Token).GetAwaiter().GetResult());
                Assert.That(models.ReferenceCalls + models.SeparationCalls, Is.Zero);
            }
        }

        [Test]
        public void OverlappingWindowsPreserveLongUtteranceLengthAndBoundaries()
        {
            var models = new Models { CopyVisual = true };
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { automaticSpeakerSelection = false, visualPresence = true, audioVisualSpeech = true }, new MNNAcousticSettings(), models))
            {
                for (int i = 0; i < 100; ++i) session.VisualFrames.Add(new float[112 * 112], 10 + i / 25.0, "a");
                var audio = new float[64000];
                for (int i = 0; i < audio.Length; ++i) audio[i] = .1f * (float)Math.Sin(2 * Math.PI * 200 * i / 16000);
                var result = session.PrepareVoiceAsync(audio, 10 * Stopwatch.Frequency, "a", Token).GetAwaiter().GetResult();
                Assert.That(result.Length, Is.EqualTo(audio.Length));
                for (int i = 0; i < audio.Length; ++i) Assert.That(result[i], Is.EqualTo(audio[i]).Within(1e-7), "sample " + i);
                Assert.That(models.VisualCalls, Is.EqualTo(3));
            }
        }

        [Test]
        public void MalformedExtractionCannotEnrollOrPoisonNextAttempt()
        {
            var models = new Models { WrongLength = true };
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { automaticSpeakerSelection = false, visualPresence = true, audioVisualSpeech = true, referenceSpeaker = true }, new MNNAcousticSettings(), models))
            {
                for (int i = 0; i < 25; ++i) session.VisualFrames.Add(new float[112 * 112], 10 + i / 25.0, "a");
                Assert.Throws<InvalidOperationException>(() => session.PrepareVoiceAsync(Mix(models.Target, models.Other), 10 * Stopwatch.Frequency, "a", Token).GetAwaiter().GetResult());
                Assert.That(models.Enrolled, Is.Null);
                models.WrongLength = false;
                Assert.That(session.PrepareVoiceAsync(Mix(models.Target, models.Other), 10 * Stopwatch.Frequency, "a", Token).GetAwaiter().GetResult(), Is.EqualTo(models.Target));
            }
        }
    }
}
