using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace PhotoToPose.Editor.Tests
{
    public class SkeletonOverlayTests
    {
        private PoseEditorWindow window;
        private string path;
        private readonly Vector2[] points = Enumerable.Range(0, 33)
            .Select(i => new Vector2((i % 6 + 1) / 7f, (i / 6 + 1) / 7f)).ToArray();
        private readonly float[] scores = Enumerable.Repeat(1f, 33).ToArray();
        private Toggle Toggle => window.rootVisualElement.Q<Toggle>("show-skeleton");
        private SkeletonOverlay Overlay => window.rootVisualElement.Q<SkeletonOverlay>();

        [SetUp]
        public void SetUp()
        {
            path = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid() + ".png");
            var image = new Texture2D(40, 80, TextureFormat.RGB24, false);
            try { File.WriteAllBytes(path, image.EncodeToPNG()); }
            finally { Object.DestroyImmediate(image); }
            window = ScriptableObject.CreateInstance<PoseEditorWindow>();
            window.CreateGUI();
        }

        [TearDown]
        public void TearDown()
        {
            if (window) Object.DestroyImmediate(window);
            File.Delete(path);
        }

        [TestCase(100, 200, 75, 0, 50, 100)]
        [TestCase(400, 100, 0, 25, 200, 50)]
        [TestCase(100, 100, 50, 0, 100, 100)]
        public void FitAndMap(int w, int h, int x, int y, int width, int height)
        {
            var fit = SkeletonOverlay.Fit(new Rect(0, 0, 200, 100), w, h);
            Assert.AreEqual(new Rect(x, y, width, height), fit);
            Assert.AreEqual(new Vector2(x + width * .25f, y + height * .75f),
                Rect.NormalizedToPoint(fit, new Vector2(.25f, .75f)));
        }

        [Test]
        public void ParsedPoseControlsOverlay()
        {
            window.SelectImage(path);
            foreach (string first in new[] {
                "{\"x\":0.2,\"y\":0.3,\"visibility\":0.49,\"presence\":1}",
                "{\"x\":0.2,\"y\":0.3,\"visibility\":1,\"presence\":0.49}",
                "{\"x\":-0.1,\"y\":0.3,\"visibility\":1,\"presence\":1}" })
            {
                Assert.IsTrue(window.TrySetPoseResponse(PoseEstimatorTests.V2(first), out _, out _));
                Assert.IsTrue(Toggle.enabledSelf && Toggle.value);
                Assert.IsFalse(Overlay.IsPointVisible(0));
                Assert.IsTrue(Overlay.IsPointVisible(1));
            }
        }

        [TestCase(null)]
        [TestCase("bad")]
        [TestCase("{\"schemaVersion\":2,\"errorCode\":\"NO_PERSON\"}")]
        public void FailedResponseClearsOverlay(string response)
        {
            window.SelectImage(path);
            Assert.IsTrue(window.TrySetPoseResponse(PoseEstimatorTests.V2(), out _, out _));
            Assert.IsFalse(window.TrySetPoseResponse(response, out _, out _));
            Assert.IsFalse(Toggle.enabledSelf || Toggle.value || Overlay.HasData);
        }

        [Test]
        public void WorldOnlySuccessClearsOverlay()
        {
            window.SelectImage(path);
            var json = PoseEstimatorTests.V2();
            Assert.IsTrue(window.TrySetPoseResponse(json, out _, out _));
            Assert.IsTrue(window.TrySetPoseResponse(PoseEstimatorTests.Success(), out _, out _));
            Assert.IsFalse(Toggle.enabledSelf || Toggle.value || Overlay.HasData);
        }

        [Test]
        public void NoDataAndToggle()
        {
            window.Show();
            window.SetImageLandmarks(points, scores);
            Assert.IsFalse(Toggle.enabledSelf);
            window.SelectImage(path);
            Assert.IsFalse(Toggle.enabledSelf);
            window.SetImageLandmarks(points, scores);
            Assert.IsTrue(Toggle.enabledSelf && Toggle.value);
            Toggle.value = false;
            Assert.AreEqual(DisplayStyle.None, Overlay.style.display.value);
            Toggle.value = true;
            Assert.AreEqual(DisplayStyle.Flex, Overlay.style.display.value);
            window.Close();
        }

        [TestCase(32)]
        [TestCase(34)]
        public void InvalidCountClearsPrevious(int count)
        {
            window.SelectImage(path);
            window.SetImageLandmarks(points, scores);
            window.SetImageLandmarks(new Vector2[count], scores);
            Assert.IsFalse(Overlay.HasData);
            window.SetImageLandmarks(points, new float[count]);
            Assert.IsFalse(Toggle.enabledSelf);
        }

        [Test]
        public void NonFiniteAndFailure()
        {
            window.SelectImage(path);
            var invalid = (Vector2[])points.Clone();
            invalid[5] = new Vector2(float.NaN, 0);
            window.SetImageLandmarks(invalid, scores);
            Assert.IsFalse(Overlay.HasData);
            var badScores = (float[])scores.Clone();
            badScores[7] = float.PositiveInfinity;
            window.SetImageLandmarks(points, badScores);
            Assert.IsFalse(Overlay.HasData);
            window.SetImageLandmarks(points, scores);
            window.SetImageLandmarks(null, null);
            Assert.IsFalse(Toggle.value || Toggle.enabledSelf || Overlay.HasData);
        }

        [Test]
        public void ReplaceAndClear()
        {
            window.SelectImage(path);
            window.SetImageLandmarks(points, scores);
            window.SelectImage(path);
            Assert.IsFalse(Overlay.HasData);
            window.SetImageLandmarks(points, scores);
            window.SelectImage(null);
            Assert.IsFalse(Overlay.HasData);
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ResizeWithSyntheticPose()
        {
            window.Show();
            var scroll = window.rootVisualElement.Q<ScrollView>();
            scroll.style.width = 320;
            yield return null;
            window.SelectImage(path);
            window.SetImageLandmarks(points, scores);
            for (int i = 0; i < 5; i++) yield return null;
            float initial = Overlay.layout.width;
            Assert.Greater(initial, 0);
            scroll.style.width = 530;
            for (int i = 0; i < 5; i++) yield return null;
            Assert.Greater(Overlay.layout.width, initial);
            Assert.AreEqual(Overlay.layout.height / 2, Overlay.layout.width, 1);
            window.Close();
        }
    }
}
