using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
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
        private string outputStub;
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

        private const string OutputStubSource =
            "import os, sys, threading\n" +
            "mode = os.environ.get('PHOTO_TO_POSE_OUTPUT', 'utf8')\n" +
            "limit_out = 1024 * 1024\n" +
            "limit_err = 64 * 1024\n" +
            "if mode == 'stdout_overflow':\n" +
            "    sys.stdout.buffer.write(b'x' * (limit_out + 64))\n" +
            "    sys.stdout.buffer.flush()\n" +
            "    sys.exit(0)\n" +
            "if mode == 'stderr_overflow':\n" +
            "    sys.stderr.buffer.write(b'e' * (limit_err + 4096))\n" +
            "    sys.stderr.buffer.flush()\n" +
            "    sys.stdout.buffer.write(b'ok-stderr')\n" +
            "    sys.exit(0)\n" +
            "if mode == 'both_overflow':\n" +
            "    def err():\n" +
            "        sys.stderr.buffer.write(b'e' * (limit_err + 200000))\n" +
            "        sys.stderr.buffer.flush()\n" +
            "    worker = threading.Thread(target=err)\n" +
            "    worker.start()\n" +
            "    sys.stdout.buffer.write(('x' * (limit_out + 128)).encode('ascii'))\n" +
            "    sys.stdout.buffer.flush()\n" +
            "    worker.join()\n" +
            "    sys.exit(0)\n" +
            "if mode == 'utf8_boundary':\n" +
            "    text = '\\u3042\\u3044\\u3046' * 4000\n" +
            "    sys.stdout.buffer.write(text.encode('utf-8'))\n" +
            "    sys.stdout.buffer.flush()\n" +
            "    sys.stderr.buffer.write(('\\u6f22' * 3000).encode('utf-8'))\n" +
            "    sys.stderr.buffer.flush()\n" +
            "    sys.exit(0)\n" +
            "if mode == 'utf8_overflow':\n" +
            "    chunk = ('\\u3042' * 1000).encode('utf-8')\n" +
            "    written = 0\n" +
            "    while written <= limit_out:\n" +
            "        sys.stdout.buffer.write(chunk)\n" +
            "        written += len(chunk)\n" +
            "    sys.stdout.buffer.flush()\n" +
            "    sys.exit(0)\n" +
            "sys.stdout.buffer.write(b'ok')\n" +
            "sys.exit(0)\n";

        [SetUp]
        public void SetUp()
        {
            python = FindPython();
            Assume.That(python, Is.Not.Null.And.Not.Empty, "Python executable was not found.");
            root = Path.Combine(Path.GetTempPath(), "姿勢 runner " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            stub = Path.Combine(root, "stub cli.py");
            outputStub = Path.Combine(root, "output cli.py");
            image = Path.Combine(root, "画像 1.png");
            slowImage = Path.Combine(root, "slow 画像.png");
            model = Path.Combine(root, "model 1.task");
            File.WriteAllText(stub, StubSource, new UTF8Encoding(false));
            File.WriteAllText(outputStub, OutputStubSource, new UTF8Encoding(false));
            File.WriteAllBytes(image, new byte[] { 1, 2, 3 });
            File.WriteAllBytes(slowImage, new byte[] { 1, 2, 3 });
            File.WriteAllBytes(model, new byte[] { 4, 5, 6 });
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "success");
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB_SLEEP", "8");
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_OUTPUT", "utf8");
            PoseEstimator.ResetTestHooks();
            PythonRunner.ResetLifecycle();
        }

        [TearDown]
        public void TearDown()
        {
            PoseEstimator.ResetTestHooks();
            PythonRunner.ResetLifecycle();
            PoseEstimator.CancelEstimate();
            PythonRunner.KillAll();
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", null);
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB_SLEEP", null);
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_OUTPUT", null);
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

        [Test]
        public void SchemaV2FitsStdoutLimit()
        {
            Assert.Greater(PythonRunner.StdoutByteLimit, 12 * 1024);
            Assert.AreEqual(1024 * 1024, PythonRunner.StdoutByteLimit);
            Assert.AreEqual(64 * 1024, PythonRunner.StderrByteLimit);
        }

        [UnityTest]
        public IEnumerator KillAllAfterStartBeforeTrackReleasesProcess()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "sleep");
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            PythonRunner.TestHoldAfterStart = () =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            };

            var task = RunStub();
            yield return WaitUntil(() => entered.IsSet && PythonRunner.LastProcessId != 0, 5);
            int pid = PythonRunner.LastProcessId;
            Assert.AreEqual(0, PythonRunner.ActiveCount);
            Assert.IsTrue(IsAlive(pid));
            PythonRunner.KillAll();
            release.Set();
            yield return Wait(task);
            Assert.AreNotEqual(PythonRunStatus.Completed, task.Result.Status);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
            Assert.IsFalse(IsAlive(pid));
        }

        [UnityTest]
        public IEnumerator ShutdownRejectsConcurrentAndLaterStarts()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "sleep");
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            PythonRunner.TestHoldAfterStart = () =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            };

            var first = RunStub();
            yield return WaitUntil(() => entered.IsSet && PythonRunner.LastProcessId != 0, 5);
            int pid = PythonRunner.LastProcessId;
            Assert.AreEqual(0, PythonRunner.ActiveCount);
            Assert.IsTrue(IsAlive(pid));

            var shutdown = Stopwatch.StartNew();
            PythonRunner.Shutdown();
            shutdown.Stop();
            Assert.Less(shutdown.Elapsed.TotalSeconds, 5);
            Assert.IsFalse(first.IsCompleted);
            Assert.IsFalse(IsAlive(pid));

            release.Set();
            yield return Wait(first);
            Assert.AreEqual(PythonRunStatus.StartFailed, first.Result.Status);
            Assert.IsFalse(IsAlive(pid));

            PythonRunner.TestHoldAfterStart = null;
            int last = PythonRunner.LastProcessId;
            var second = RunStub();
            yield return Wait(second);
            Assert.AreEqual(PythonRunStatus.StartFailed, second.Result.Status);
            Assert.AreEqual(last, PythonRunner.LastProcessId);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
            Assert.IsTrue(PythonRunner.IsShuttingDown);
        }

        [UnityTest]
        public IEnumerator ShutdownStopsConcurrentStartsBeforeWorkersResume()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "sleep");
            using var release = new ManualResetEventSlim(false);
            int enteredCount = 0;
            PythonRunner.TestHoldAfterStart = () =>
            {
                Interlocked.Increment(ref enteredCount);
                release.Wait(TimeSpan.FromSeconds(10));
            };

            var runs = new[] { RunStub(), RunStub(), RunStub() };
            yield return WaitUntil(() => Volatile.Read(ref enteredCount) == 3 && PythonRunner.ManagedProcessIds.Length == 3, 8);
            int[] pids = PythonRunner.ManagedProcessIds;
            Assert.AreEqual(3, pids.Length);
            foreach (int pid in pids)
                Assert.IsTrue(IsAlive(pid));

            PythonRunner.Shutdown();
            foreach (var run in runs)
                Assert.IsFalse(run.IsCompleted);
            foreach (int pid in pids)
                Assert.IsFalse(IsAlive(pid));

            release.Set();
            foreach (var run in runs)
            {
                yield return Wait(run);
                Assert.AreEqual(PythonRunStatus.StartFailed, run.Result.Status);
            }

            Assert.AreEqual(0, PythonRunner.ActiveCount);
            Assert.IsTrue(PythonRunner.IsShuttingDown);
        }

        [UnityTest]
        public IEnumerator ShutdownDuringStartFailureDoesNotHang()
        {
            var failed = PythonRunner.RunAsync(
                "missing-python-xyz.exe",
                new List<string> { stub, "--image", image, "--model", model, "--schema-version", "2" },
                TimeSpan.FromSeconds(5),
                CancellationToken.None);
            PythonRunner.Shutdown();
            yield return Wait(failed, 8);
            Assert.AreEqual(PythonRunStatus.StartFailed, failed.Result.Status);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
            Assert.IsTrue(PythonRunner.IsShuttingDown);

            PythonRunner.Shutdown();
            var later = RunStub();
            yield return Wait(later);
            Assert.AreEqual(PythonRunStatus.StartFailed, later.Result.Status);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
        }

        [Test]
        public void ShutdownCanBeCalledRepeatedly()
        {
            PythonRunner.Shutdown();
            PythonRunner.Shutdown();
            PythonRunner.KillAll();
            Assert.IsTrue(PythonRunner.IsShuttingDown);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
        }

        [UnityTest]
        public IEnumerator StdoutOverflowIsRejectedWithoutDeadlock()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_OUTPUT", "stdout_overflow");
            var run = RunOutput();
            yield return Wait(run, 20);
            Assert.AreEqual(PythonRunStatus.Completed, run.Result.Status);
            Assert.IsTrue(run.Result.StdoutExceeded);
            Assert.AreEqual("", run.Result.Stdout);
            Assert.IsFalse(IsAlive(run.Result.ProcessId));

            var estimate = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 20, scriptPath: outputStub);
            yield return Wait(estimate, 20);
            AssertFailure(estimate.Result, "INVALID_RESPONSE");
        }

        [UnityTest]
        public IEnumerator StderrOverflowStillCompletes()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_OUTPUT", "stderr_overflow");
            var run = RunOutput();
            yield return Wait(run, 20);
            Assert.AreEqual(PythonRunStatus.Completed, run.Result.Status);
            Assert.IsFalse(run.Result.StdoutExceeded);
            Assert.AreEqual("ok-stderr", run.Result.Stdout);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
            Assert.IsFalse(IsAlive(run.Result.ProcessId));
        }

        [UnityTest]
        public IEnumerator ConcurrentStdoutAndStderrOverflowDoesNotDeadlock()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_OUTPUT", "both_overflow");
            var run = RunOutput();
            yield return Wait(run, 20);
            Assert.AreEqual(PythonRunStatus.Completed, run.Result.Status);
            Assert.IsTrue(run.Result.StdoutExceeded);
            Assert.AreEqual("", run.Result.Stdout);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
            Assert.IsFalse(IsAlive(run.Result.ProcessId));
        }

        [UnityTest]
        public IEnumerator Utf8ReadsAcrossBufferBoundaries()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_OUTPUT", "utf8_boundary");
            var run = RunOutput();
            yield return Wait(run, 20);
            Assert.AreEqual(PythonRunStatus.Completed, run.Result.Status);
            Assert.IsFalse(run.Result.StdoutExceeded);
            Assert.AreEqual(Repeat("あいう", 4000), run.Result.Stdout);
        }

        [UnityTest]
        public IEnumerator Utf8OverflowDoesNotKeepPartialText()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_OUTPUT", "utf8_overflow");
            var run = RunOutput();
            yield return Wait(run, 20);
            Assert.IsTrue(run.Result.StdoutExceeded);
            Assert.AreEqual("", run.Result.Stdout);
            Assert.IsFalse(IsAlive(run.Result.ProcessId));
        }

        [UnityTest]
        public IEnumerator CancelsImmediatelyAfterInference()
        {
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            PoseEstimator.TestHoldAfterRun = () =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            };

            var task = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 15, scriptPath: stub);
            yield return WaitUntil(() => entered.IsSet, 10);
            PoseEstimator.CancelEstimate();
            release.Set();
            yield return Wait(task);
            AssertFailure(task.Result, "CANCELLED");
            Assert.IsFalse(task.Result.Success);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
        }

        [UnityTest]
        public IEnumerator CancelsWhileWaitingForMainThreadDelivery()
        {
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            PoseEstimator.TestHoldBeforeMainThreadPost = () =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            };

            var task = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 15, scriptPath: stub);
            yield return WaitUntil(() => entered.IsSet, 10);
            Assert.IsFalse(task.IsCompleted);
            PoseEstimator.CancelEstimate();
            release.Set();
            yield return Wait(task);
            AssertFailure(task.Result, "CANCELLED");
            Assert.IsNull(task.Result.Pose);
        }

        [UnityTest]
        public IEnumerator ConsecutiveHoldDiscardsOlderResult()
        {
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            PoseEstimator.TestHoldAfterRun = () =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            };

            var first = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 15, scriptPath: stub);
            yield return WaitUntil(() => entered.IsSet, 10);
            PoseEstimator.ResetTestHooks();
            var second = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 15, scriptPath: stub);
            release.Set();
            yield return Wait(first);
            yield return Wait(second);
            Assert.IsTrue(first.Result.Discarded);
            Assert.AreEqual("STALE", first.Result.ErrorCode);
            Assert.IsFalse(first.Result.Success);
            Assert.IsTrue(second.Result.Success);
        }

        [UnityTest]
        public IEnumerator RestartsAfterCancel()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "sleep");
            var cancelled = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 15, scriptPath: stub);
            yield return WaitUntil(() => PythonRunner.ActiveCount > 0 && PythonRunner.LastProcessId != 0, 5);
            int pid = PythonRunner.LastProcessId;
            PoseEstimator.CancelEstimate();
            yield return Wait(cancelled);
            AssertFailure(cancelled.Result, "CANCELLED");
            Assert.IsFalse(IsAlive(pid));

            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_STUB", "success");
            var next = PoseEstimator.EstimateAsync(python, image, model, timeoutSeconds: 15, scriptPath: stub);
            yield return Wait(next);
            Assert.IsTrue(next.Result.Success);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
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

        private Task<PythonRunResult> RunStub()
        {
            return PythonRunner.RunAsync(
                python,
                new List<string> { stub, "--image", image, "--model", model, "--schema-version", "2" },
                TimeSpan.FromSeconds(15),
                CancellationToken.None);
        }

        private Task<PythonRunResult> RunOutput()
        {
            return PythonRunner.RunAsync(
                python,
                new List<string> { outputStub },
                TimeSpan.FromSeconds(20),
                CancellationToken.None);
        }

        private static IEnumerator Wait(Task<PoseEstimateResult> task, double seconds = 30)
        {
            var started = DateTime.UtcNow;
            while (!task.IsCompleted && (DateTime.UtcNow - started).TotalSeconds < seconds)
                yield return null;
            Assert.IsTrue(task.IsCompleted, "Estimate did not complete.");
            Assert.IsFalse(task.IsFaulted, task.Exception?.GetBaseException().Message);
        }

        private static IEnumerator Wait(Task<PythonRunResult> task, double seconds = 30)
        {
            var started = DateTime.UtcNow;
            while (!task.IsCompleted && (DateTime.UtcNow - started).TotalSeconds < seconds)
                yield return null;
            Assert.IsTrue(task.IsCompleted, "Python run did not complete.");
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

        private static string Repeat(string value, int count)
        {
            var builder = new StringBuilder(value.Length * count);
            for (int i = 0; i < count; i++)
                builder.Append(value);
            return builder.ToString();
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
