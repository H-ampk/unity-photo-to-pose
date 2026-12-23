using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace PhotoToPose.Editor.Tests
{
    public class PythonRunnerTests
    {
        private string root;
        private string python;
        private string stub;
        private string image;
        private string model;
        private string slowImage;

        private const string StubSource =
            "import json, os, sys, time\n" +
            "def arg(name):\n" +
            "    if name in sys.argv:\n" +
            "        i = sys.argv.index(name)\n" +
            "        if i + 1 < len(sys.argv):\n" +
            "            return sys.argv[i + 1]\n" +
            "    return None\n" +
            "mode = os.environ.get('PHOTO_TO_POSE_STUB', 'success')\n" +
            "image = arg('--image')\n" +
            "model = arg('--model')\n" +
            "version = arg('--schema-version')\n" +
            "world = {'x':0,'y':0,'z':0,'visibility':1,'presence':1}\n" +
            "pixel = {'x':0.2,'y':0.3,'visibility':1,'presence':1}\n" +
            "def success():\n" +
            "    payload = {'schemaVersion':2,'worldLandmarks':[world]*33,'imageLandmarks':[pixel]*33}\n" +
            "    sys.stdout.buffer.write((json.dumps(payload)+'\\n').encode('utf-8'))\n" +
            "if version != '2' or not image or not model or not os.path.isfile(image) or not os.path.isfile(model):\n" +
            "    sys.stdout.buffer.write(b'{\"schemaVersion\":2,\"errorCode\":\"INVALID_IMAGE\"}\\n')\n" +
            "    sys.exit(1)\n" +
            "if mode == 'sleep' or 'slow' in os.path.basename(image):\n" +
            "    time.sleep(float(os.environ.get('PHOTO_TO_POSE_STUB_SLEEP', '8')))\n" +
            "if mode == 'stderr':\n" +
            "    sys.stderr.write('x' * 300000)\n" +
            "    sys.stderr.flush()\n" +
            "    success(); sys.exit(0)\n" +
            "if mode == 'invalid_json':\n" +
            "    sys.stdout.buffer.write(b'{not-json\\n'); sys.exit(0)\n" +
            "if mode == 'mismatch_exit':\n" +
            "    success(); sys.exit(1)\n" +
            "if mode == 'mismatch_json':\n" +
            "    sys.stdout.buffer.write(b'{\"schemaVersion\":2,\"errorCode\":\"NO_PERSON\"}\\n'); sys.exit(0)\n" +
            "if mode == 'crash':\n" +
            "    sys.exit(3)\n" +
            "if mode == 'no_person':\n" +
            "    sys.stdout.buffer.write(b'{\"schemaVersion\":2,\"errorCode\":\"NO_PERSON\"}\\n'); sys.exit(1)\n" +
            "success(); sys.exit(0)\n";

        [SetUp]
        public void SetUp()
        {
            python = FindPython();
            Assume.That(python, Is.Not.Null.And.Not.Empty, "Python executable was not found.");
            root = Path.Combine(Path.GetTempPath(), "姿勢 runner " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            stub = Path.Combine(root, "stub cli.py");
            image = Path.Combine(root, "画像 1.png");
            slowImage = Path.Combine(root, "slow 画像.png");
            model = Path.Combine(root, "model 1.task");
            File.WriteAllText(stub, StubSource, new UTF8Encoding(false));
            File.WriteAllBytes(image, new byte[] { 1, 2, 3 });
            File.WriteAllBytes(slowImage, new byte[] { 1, 2, 3 });
            File.WriteAllBytes(model, new byte[] { 4, 5, 6 });
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "success");
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB_SLEEP", "8");
        }

        [TearDown]
        public void TearDown()
        {
            PoseEstimator.CancelEstimate();
            PythonRunner.KillAll();
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", null);
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB_SLEEP", null);
            try { if (root != null && Directory.Exists(root)) Directory.Delete(root, true); }
            catch (IOException) { }
            Assert.AreEqual(0, PythonRunner.ActiveCount);
        }

        [UnityTest]
        public IEnumerator SucceedsWithUnicodeAndSpaces()
        {
            var task = PoseEstimator.EstimateAsync(python, image, model, scriptPath: stub);
            yield return Wait(task);
            Assert.IsTrue(task.Result.Success);
            Assert.AreEqual(2, task.Result.Pose.SchemaVersion);
            Assert.IsTrue(task.Result.Pose.HasImageLandmarks);
            Assert.AreEqual(33, task.Result.Pose.WorldLandmarks.Count);
            Assert.IsTrue(PythonRunner.IsMainThread);
        }

        [UnityTest]
        public IEnumerator ReadsLargeStderrWithoutDeadlock()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "stderr");
            var task = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 15, scriptPath: stub);
            yield return Wait(task);
            Assert.IsTrue(task.Result.Success);
        }

        [UnityTest]
        public IEnumerator RejectsInvalidJson()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "invalid_json");
            var task = PoseEstimator.EstimateAsync(python, image, model, scriptPath: stub);
            yield return Wait(task);
            AssertFailure(task.Result, "INVALID_RESPONSE");
        }

        [UnityTest]
        public IEnumerator RejectsExitCodeMismatch()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "mismatch_exit");
            var first = PoseEstimator.EstimateAsync(python, image, model, scriptPath: stub);
            yield return Wait(first);
            AssertFailure(first.Result, "INVALID_RESPONSE");

            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "mismatch_json");
            var second = PoseEstimator.EstimateAsync(python, image, model, scriptPath: stub);
            yield return Wait(second);
            AssertFailure(second.Result, "INVALID_RESPONSE");
        }

        [UnityTest]
        public IEnumerator ReportsCliFailure()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "no_person");
            var task = PoseEstimator.EstimateAsync(python, image, model, scriptPath: stub);
            yield return Wait(task);
            AssertFailure(task.Result, "NO_PERSON");
        }

        [UnityTest]
        public IEnumerator TimesOutAndReleasesProcess()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "sleep");
            var task = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 0.4, scriptPath: stub);
            yield return Wait(task);
            AssertFailure(task.Result, "TIMEOUT");
            Assert.AreEqual(0, PythonRunner.ActiveCount);
            Assert.IsFalse(IsAlive(PythonRunner.LastProcessId));
        }

        [UnityTest]
        public IEnumerator CancelsAndReleasesProcess()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "sleep");
            var task = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 15, scriptPath: stub);
            yield return WaitUntil(() => PythonRunner.ActiveCount > 0 && PythonRunner.LastProcessId != 0, 5);
            int pid = PythonRunner.LastProcessId;
            PoseEstimator.CancelEstimate();
            yield return Wait(task);
            AssertFailure(task.Result, "CANCELLED");
            Assert.AreEqual(0, PythonRunner.ActiveCount);
            Assert.IsFalse(IsAlive(pid));
        }

        [UnityTest]
        public IEnumerator MissingPythonIsProcessError()
        {
            string missing = Path.Combine(root, "missing python.exe");
            var task = PoseEstimator.EstimateAsync(missing, image, model, scriptPath: stub);
            yield return Wait(task);
            AssertFailure(task.Result, "PROCESS_ERROR");
        }

        [UnityTest]
        public IEnumerator ConsecutiveRunsKeepLatestResult()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB_SLEEP", "3");
            var first = PoseEstimator.EstimateAsync(python, slowImage, model, timeoutSeconds: 15, scriptPath: stub);
            yield return WaitUntil(() => PythonRunner.ActiveCount > 0, 5);
            var second = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 15, scriptPath: stub);
            yield return Wait(first);
            yield return Wait(second);
            Assert.IsTrue(first.Result.Discarded);
            Assert.AreEqual("STALE", first.Result.ErrorCode);
            Assert.IsTrue(second.Result.Success);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
        }

        [UnityTest]
        public IEnumerator EditorRemainsResponsiveDuringRun()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "sleep");
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB_SLEEP", "1.2");
            var task = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 15, scriptPath: stub);
            int frames = 0;
            var started = DateTime.UtcNow;
            while (!task.IsCompleted && (DateTime.UtcNow - started).TotalSeconds < 10)
            {
                frames++;
                yield return null;
            }
            Assert.IsTrue(task.IsCompleted);
            Assert.Greater(frames, 5);
            Assert.IsTrue(task.Result.Success);
        }

        [UnityTest]
        public IEnumerator CrashWithoutJsonIsInvalidResponse()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "crash");
            var task = PoseEstimator.EstimateAsync(python, image, model, scriptPath: stub);
            yield return Wait(task);
            AssertFailure(task.Result, "INVALID_RESPONSE");
        }

        [UnityTest]
        public IEnumerator RealInferenceWhenEnvironmentIsConfigured()
        {
            string realPython = Environment.GetEnvironmentVariable("PHOTO_TO_POSE_PYTHON");
            string realImage = Environment.GetEnvironmentVariable("POSE_IMAGE");
            string realModel = Environment.GetEnvironmentVariable("POSE_MODEL");
            if (string.IsNullOrEmpty(realPython) || string.IsNullOrEmpty(realImage) || string.IsNullOrEmpty(realModel) ||
                !File.Exists(realPython) || !File.Exists(realImage) || !File.Exists(realModel))
                Assert.Ignore("Set PHOTO_TO_POSE_PYTHON, POSE_IMAGE and POSE_MODEL for real inference.");

            var task = PoseEstimator.EstimateAsync(realPython, realImage, realModel, timeoutSeconds: 60);
            yield return Wait(task, 70);
            Assert.IsTrue(task.Result.Success, task.Result.ErrorCode);
            Assert.AreEqual(2, task.Result.Pose.SchemaVersion);
            Assert.AreEqual(33, task.Result.Pose.WorldLandmarks.Count);
            Assert.AreEqual(33, task.Result.Pose.ImageLandmarks.Count);
        }

        private static IEnumerator Wait(Task<PoseEstimateResult> task, double seconds = 30)
        {
            var started = DateTime.UtcNow;
            while (!task.IsCompleted && (DateTime.UtcNow - started).TotalSeconds < seconds)
                yield return null;
            Assert.IsTrue(task.IsCompleted, "Estimate did not complete.");
            Assert.IsFalse(task.IsFaulted, task.Exception?.GetBaseException().Message);
        }

        private static IEnumerator WaitUntil(Func<bool> condition, double seconds)
        {
            var started = DateTime.UtcNow;
            while (!condition() && (DateTime.UtcNow - started).TotalSeconds < seconds)
                yield return null;
            Assert.IsTrue(condition());
        }

        private static void AssertFailure(PoseEstimateResult result, string code)
        {
            Assert.IsFalse(result.Success);
            Assert.IsNull(result.Pose);
            Assert.AreEqual(code, result.ErrorCode);
        }

        private static string FindPython()
        {
            string configured = Environment.GetEnvironmentVariable("PHOTO_TO_POSE_PYTHON");
            if (!string.IsNullOrEmpty(configured) && File.Exists(configured))
                return configured;

            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string folder in path.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                string candidate = Path.Combine(folder.Trim(), "python.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private static bool IsAlive(int pid)
        {
            if (pid == 0) return false;
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
