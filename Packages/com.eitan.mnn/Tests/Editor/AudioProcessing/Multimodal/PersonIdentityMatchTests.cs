using System;
using System.Threading;
using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public sealed class PersonIdentityMatchTests
    {
        private sealed class Models : IMNNTargetSpeechModels
        {
            public float[] Encode(float[] audio, CancellationToken token) => audio[0] > 0 ? new[] { 1f, 0f } : new[] { 0f, 1f };
            public float[] ExtractVisual(float[] audio, MNNVisualSpeechFrames frames, CancellationToken token) => audio;
            public void EnrollReference(float[] audio, CancellationToken token) { }
            public float[] ExtractReference(float[] audio, CancellationToken token) => audio;
            public float[][] Separate(float[] audio, CancellationToken token) => new[] { audio, new float[audio.Length] };
            public void Dispose() { }
        }
        [Test] public void RecognitionUsesCurrentUtteranceInsteadOfCachedTargetAndDoesNotChangeIt()
        {
            var people = new[] {
                new MNNInteractionIdentity { id = "lin", voice = new[] { 1f, 0f } },
                new MNNInteractionIdentity { id = "chen", voice = new[] { 0f, 1f } } };
            using (var session = new MNNTargetSpeechSession(new MNNInteractionSettings { identities = people }, new MNNAcousticSettings(), new Models()))
            {
                session.RestoreTargetIdentityAsync(new[] { 1f, 0f }).GetAwaiter().GetResult();
                var audio = new float[8000]; for (int i = 0; i < audio.Length; ++i) audio[i] = -.1f;
                Assert.AreEqual("chen", session.RecognizePersonAsync(audio, CancellationToken.None).GetAwaiter().GetResult());
                CollectionAssert.AreEqual(new[] { 1f, 0f }, session.CaptureTargetIdentityAsync().GetAwaiter().GetResult());
                Assert.IsNull(session.RecognizePersonAsync(new float[8000], CancellationToken.None).GetAwaiter().GetResult());
                TestContext.WriteLine("cached target=lin; current utterance=chen; recognition=chen; anchor unchanged; silence=unknown");
            }
        }
        [Test] public void OptionalRecognitionDoesNotRequireRestrictingAdmission()
        {
            var settings = new MNNInteractionSettings { visualPresence = true, requirePresenceForVoice = false,
                identities = new[] { new MNNInteractionIdentity { id = "lin", face = new float[512], voice = new[] { 1f, 0f } } } };
            Assert.True(settings.UsesFaceIdentity); Assert.True(settings.UsesVoiceIdentity);
            Assert.False(settings.RequiresPresenceForVoice);
            settings.recognizePeople = false;
            Assert.False(settings.UsesFaceIdentity); Assert.False(settings.UsesVoiceIdentity);
        }
    }
}
