using System.IO;
using System.Linq;
using NUnit.Framework;

namespace PhotoToPose.Editor.Tests
{
    public class PoseEstimatorTests
    {
        private const string Point = "{\"x\":0,\"y\":0,\"z\":0,\"visibility\":0,\"presence\":1}";
        private const string Version = "\"schemaVersion\":1";
        private const string ImagePoint = "{\"x\":0.2,\"y\":0.3,\"visibility\":1,\"presence\":0.5}";

        internal static string V2(string first = ImagePoint, int count = 33)
        {
            var image = string.Join(",", Enumerable.Repeat(first, 1)
                .Concat(Enumerable.Repeat(ImagePoint, count - 1)));
            return Success().Replace(Version, "\"schemaVersion\":2,\"imageLandmarks\":[" + image + "]");
        }

        internal static string Success(int count = 33)
        {
            return "{\"worldLandmarks\":[" + string.Join(",", Enumerable.Repeat(Point, count)) +
                   "]," + Version + "}";
        }

        private static void Reject(string json)
        {
            Assert.IsFalse(PoseEstimator.TryParse(json, out var pose, out var error));
            Assert.IsNull(pose);
            Assert.AreEqual("INVALID_RESPONSE", error);
        }

        [Test]
        public void PreservesOrderZerosAndConfidenceEndpoints()
        {
            var json = Success().Replace(Point + "],",
                "{\"presence\":0,\"z\":1.25,\"visibility\":1,\"y\":-3E+1,\"x\":2e-2}],");
            Assert.IsTrue(PoseEstimator.TryParse(json + "\r\n", out var pose, out var error));
            Assert.IsNull(error);
            Assert.AreEqual(1, pose.SchemaVersion);
            Assert.IsFalse(pose.HasImageLandmarks);
            Assert.IsNull(pose.ImageLandmarks);
            Assert.AreEqual(33, pose.WorldLandmarks.Count);
            var first = pose.WorldLandmarks[0];
            var last = pose.WorldLandmarks[32];
            CollectionAssert.AreEqual(new float[] { 0, 0, 0, 0, 1 },
                new[] { first.X, first.Y, first.Z, first.Visibility, first.Presence });
            CollectionAssert.AreEqual(new float[] { 0.02f, -30, 1.25f, 1, 0 },
                new[] { last.X, last.Y, last.Z, last.Visibility, last.Presence });
        }

        [TestCase("NO_PERSON")]
        [TestCase("MODEL_ERROR")]
        [TestCase("INVALID_IMAGE")]
        public void RecognizesV2Failure(string code)
        {
            var json = "{\"schemaVersion\":2,\"errorCode\":\"" + code + "\"}";
            Assert.IsFalse(PoseEstimator.TryParse(json, out var pose, out var error));
            Assert.IsNull(pose);
            Assert.AreEqual(code, error);
        }

        [Test]
        public void V2KeepsOrderAndUnclampedCoordinates()
        {
            var first = "{\"x\":-0.5,\"y\":1.25,\"visibility\":0,\"presence\":1}";
            Assert.IsTrue(PoseEstimator.TryParse(V2(first), out var pose, out var error));
            Assert.IsNull(error);
            Assert.AreEqual(2, pose.SchemaVersion);
            Assert.IsTrue(pose.HasImageLandmarks);
            Assert.AreEqual(33, pose.ImageLandmarks.Count);
            Assert.AreEqual(33, pose.WorldLandmarks.Count);
            Assert.AreEqual(-.5f, pose.ImageLandmarks[0].X);
            Assert.AreEqual(1.25f, pose.ImageLandmarks[0].Y);
            Assert.AreEqual(.2f, pose.ImageLandmarks[32].X);
        }

        [Test]
        public void StrictV2Shape()
        {
            Reject(V2().Replace("\"schemaVersion\":2", Version));
            Reject(V2().Replace("\"schemaVersion\":2", "\"schemaVersion\":3"));
            Reject(V2().Replace("\"imageLandmarks\"", "\"other\""));
            Reject(V2().Replace("\"worldLandmarks\"", "\"other\""));
            Reject(V2().Replace("\"schemaVersion\":2", "\"schemaVersion\":2,\"errorCode\":\"NO_PERSON\""));
            Reject(V2(count: 32));
            Reject(V2(count: 34));
            Reject(V2("null"));
            Reject(V2(ImagePoint.Replace("\"x\":", "\"x\":0,\"x\":")));
            Reject(V2(ImagePoint.Replace("\"x\":", "\"z\":0,\"x\":")));
            Reject(V2(ImagePoint.Replace("\"x\":0.2,", "")));
        }

        [TestCase("NaN")]
        [TestCase("Infinity")]
        [TestCase("\"number\"")]
        [TestCase("true")]
        [TestCase("null")]
        [TestCase("1e-46")]
        [TestCase("-1e-400")]
        [TestCase("340282346638528859811704183484516925441")]
        public void RejectsInvalidImageNumbers(string value) =>
            Reject(V2(ImagePoint.Replace("0.2", value)));

        [Test]
        public void V2ChecksExactLimitsBeforeRounding()
        {
            Reject(V2(ImagePoint.Replace("0.5", "-0.01")));
            Reject(V2(ImagePoint.Replace("0.5", "1.0000000000000001")));
            Reject(V2(ImagePoint.Replace("\"visibility\":1", "\"visibility\":1.0000000000000001")));
            const string max = "340282346638528859811704183484516925440";
            Assert.IsTrue(PoseEstimator.TryParse(V2(ImagePoint.Replace("0.2", max)
                .Replace("0.3", "-" + max)), out var pose, out _));
            Assert.AreEqual(float.MaxValue, pose.ImageLandmarks[0].X);
            Assert.AreEqual(float.MinValue, pose.ImageLandmarks[0].Y);
        }

        [TestCase("NO_PERSON")]
        [TestCase("INVALID_IMAGE")]
        [TestCase("MODEL_ERROR")]
        public void RecognizesFailure(string code)
        {
            var json = "{" + Version + ",\"errorCode\":\"" + code + "\"}";
            Assert.IsFalse(PoseEstimator.TryParse(json, out var pose, out var error));
            Assert.IsNull(pose);
            Assert.AreEqual(code, error);
        }

        [TestCase(0)]
        [TestCase(32)]
        [TestCase(34)]
        public void RejectsCount(int count) => Reject(Success(count));

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" \t\n")]
        [TestCase("{")]
        [TestCase("{\"schemaVersion\":1}")]
        [TestCase("{\"schemaVersion\":1,\"errorCode\":\"OTHER\"}")]
        [TestCase("{\"schemaVersion\":1,\"errorCode\":\"NO_PERSON\",}")]
        public void RejectsInvalidResponse(string json) => Reject(json);

        [TestCase("x")]
        [TestCase("y")]
        [TestCase("z")]
        [TestCase("visibility")]
        [TestCase("presence")]
        public void RejectsMissingField(string key)
        {
            var fields = Point.Trim('{', '}').Split(',').Where(f => !f.StartsWith("\"" + key + "\""));
            Reject(Success().Replace(Point, "{" + string.Join(",", fields) + "}"));
        }

        [TestCase("null")]
        [TestCase("true")]
        [TestCase("\"0\"")]
        [TestCase("NaN")]
        [TestCase("Infinity")]
        [TestCase("-Infinity")]
        [TestCase("3.5e38")]
        [TestCase("-1e100")]
        [TestCase("1e400")]
        [TestCase("01")]
        [TestCase(".5")]
        [TestCase("1.")]
        [TestCase("0,\"x\":1")]
        [TestCase("0,\"\\u0078\":1")]
        public void RejectsInvalidCoordinate(string value) =>
            Reject(Success().Replace("\"x\":0", "\"x\":" + value));

        [Test]
        public void AcceptsExactConfidenceEndpointsWithExponents()
        {
            string json = Success().Replace("\"visibility\":0", "\"visibility\":-0.0e5")
                .Replace("\"presence\":1", "\"presence\":100.0e-2");
            Assert.IsTrue(PoseEstimator.TryParse(json, out _, out _));
        }

        [Test]
        public void RejectsRoundedConfidenceWithEscapedKey()
        {
            Reject(Success().Replace("\"presence\":1", "\"\\u0070resence\":0.10000000000000001e1"));
        }

        [TestCase("3.4028234663852887e38")]
        [TestCase("-3.4028234663852887e38")]
        [TestCase("340282346638528859811704183484516925441")]
        [TestCase("-1e-400")]
        public void RejectsCoordinatesRoundedIntoRange(string value)
        {
            foreach (string axis in new[] { "x", "y", "z" })
                Reject(Success().Replace($"\"{axis}\":0", $"\"{axis}\":{value}"));
        }

        [TestCase("340282346638528859811704183484516925440", float.MaxValue)]
        [TestCase("-3.40282346638528859811704183484516925440e38", float.MinValue)]
        public void AcceptsExactCoordinateLimits(string value, float expected)
        {
            string json = Success().Replace("\"x\":0", "\"x\":" + value);
            Assert.IsTrue(PoseEstimator.TryParse(json, out var pose, out _));
            Assert.AreEqual(expected, pose.WorldLandmarks[0].X);
        }

        [TestCase("-0.01")]
        [TestCase("1e-400")]
        [TestCase("-1e-400")]
        [TestCase("1.0000000000000001")]
        [TestCase("1.00000001")]
        public void RejectsConfidence(string value)
        {
            Reject(Success().Replace("\"visibility\":0", "\"visibility\":" + value));
            Reject(Success().Replace("\"presence\":1", "\"presence\":" + value));
        }

        [TestCase("2")]
        [TestCase("1.0")]
        [TestCase("\"1\"")]
        [TestCase("1,\"schemaVersion\":1")]
        [TestCase("1,\"errorCode\":\"NO_PERSON\"")]
        public void RejectsInvalidHeader(string value) =>
            Reject(Success().Replace(Version, "\"schemaVersion\":" + value));

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("\t")]
        public void BlankScriptPathResolvesPackageEstimator(string scriptPath)
        {
            string resolved = PoseEstimator.ResolveEstimatorScript(scriptPath);
            Assert.AreEqual(PoseEstimator.ResolveEstimatorScript(), resolved);
            Assert.IsFalse(string.IsNullOrWhiteSpace(resolved));
            Assert.IsTrue(File.Exists(resolved));
            StringAssert.EndsWith("estimate_pose.py", resolved.Replace('\\', '/'));
        }

        [Test]
        public void ExplicitScriptPathIsPreserved()
        {
            string custom = Path.Combine(Path.GetTempPath(), "custom estimate_pose.py");
            Assert.AreEqual(custom, PoseEstimator.ResolveEstimatorScript(custom));
        }

        [Test]
        public void RejectsIncompleteAndTrailingData()
        {
            Reject(Success().Replace("," + Version, ""));
            Reject(Success().Replace(Point, "null"));
            Reject(Success().Replace(Point, "{}"));
            Reject(Success() + "{}");
            Reject(Success() + "garbage");
            Reject(Success() + "/* comment */");
            Reject(Success().Replace("}]", "},]"));
        }
    }
}
