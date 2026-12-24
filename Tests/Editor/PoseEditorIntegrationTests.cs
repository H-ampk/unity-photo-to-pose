using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Bone = UnityEngine.HumanBodyBones;
using Object = UnityEngine.Object;

namespace PhotoToPose.Editor.Tests
{
    public class PoseEditorIntegrationTests
    {
        private const string Pref = "com.h-ampk.photo-to-pose.editor.v1.";
        private PoseEditorWindow window;
        private string folder;
        private string python;
        private string stub;
        private string image;
        private string slowImage;
        private string model;
        private GameObject avatar;
        private Avatar humanoid;
        private readonly List<Object> generated = new List<Object>();

        private const string StubSource =
            "import json, os, sys, time\n" +
            "def arg(name):\n" +
            "    if name in sys.argv:\n" +
            "        i = sys.argv.index(name)\n" +
            "        if i + 1 < len(sys.argv):\n" +
            "            return sys.argv[i + 1]\n" +
            "    return None\n" +
            "mode = os.environ.get('PHOTO_TO_POSE_WINDOW', 'success')\n" +
            "image = arg('--image')\n" +
            "model = arg('--model')\n" +
            "version = arg('--schema-version')\n" +
            "def pt(x,y,z):\n" +
            "    return {'x':x,'y':y,'z':z,'visibility':1,'presence':1}\n" +
            "def pose(raised):\n" +
            "    world = [pt(0,0,-0.05) for _ in range(33)]\n" +
            "    def s(i,x,y,z): world[i] = pt(x,y,z)\n" +
            "    s(0,0,-0.72,-0.12); s(2,0.05,-0.71,-0.11); s(5,-0.05,-0.71,-0.11)\n" +
            "    s(7,0.08,-0.7,-0.04); s(8,-0.08,-0.7,-0.04)\n" +
            "    s(11,0.22,-0.5,-0.06); s(12,-0.22,-0.5,-0.06)\n" +
            "    s(13,0.48,-0.5,-0.06); s(14,-0.48,-0.5,-0.06)\n" +
            "    s(15,0.74,-0.5,-0.06); s(16,-0.74,-0.5,-0.06)\n" +
            "    s(23,0.1,0,0); s(24,-0.1,0,0)\n" +
            "    s(25,0.12,0.42,0); s(26,-0.12,0.42,0)\n" +
            "    s(27,0.12,0.86,0); s(28,-0.12,0.86,0)\n" +
            "    s(29,0.12,0.9,0.04); s(30,-0.12,0.9,0.04)\n" +
            "    s(31,0.12,0.88,-0.1); s(32,-0.12,0.88,-0.1)\n" +
            "    if raised:\n" +
            "        s(13,0.22,-0.85,-0.08); s(15,0.22,-1.15,-0.08)\n" +
            "    image_pts = [{'x':0.2+i*0.01,'y':0.3,'visibility':1,'presence':1} for i in range(33)]\n" +
            "    if mode == 'low':\n" +
            "        for i in (11,12,23,24):\n" +
            "            world[i]['visibility'] = 0.1\n" +
            "            world[i]['presence'] = 0.1\n" +
            "    if mode == 'partial':\n" +
            "        world[13]['visibility'] = 0.1\n" +
            "        world[13]['presence'] = 0.1\n" +
            "    return {'schemaVersion':2,'worldLandmarks':world,'imageLandmarks':image_pts}\n" +
            "if version != '2' or not image or not model or not os.path.isfile(image) or not os.path.isfile(model):\n" +
            "    sys.stdout.buffer.write(b'{\"schemaVersion\":2,\"errorCode\":\"INVALID_IMAGE\"}\\n'); sys.exit(1)\n" +
            "if mode == 'sleep' or 'slow' in os.path.basename(image):\n" +
            "    time.sleep(float(os.environ.get('PHOTO_TO_POSE_WINDOW_SLEEP', '6')))\n" +
            "if mode == 'no_person':\n" +
            "    sys.stdout.buffer.write(b'{\"schemaVersion\":2,\"errorCode\":\"NO_PERSON\"}\\n'); sys.exit(1)\n" +
            "if mode == 'model':\n" +
            "    sys.stdout.buffer.write(b'{\"schemaVersion\":2,\"errorCode\":\"MODEL_ERROR\"}\\n'); sys.exit(1)\n" +
            "if mode == 'invalid_json':\n" +
            "    sys.stdout.buffer.write(b'{not-json\\n'); sys.exit(0)\n" +
            "payload = pose(mode == 'raised')\n" +
            "sys.stdout.buffer.write((json.dumps(payload)+'\\n').encode('utf-8')); sys.exit(0)\n";

        private VisualElement Root => window.rootVisualElement;
        private SkeletonOverlay Overlay => Root.Q<SkeletonOverlay>("skeleton");

        [SetUp]
        public void SetUp()
        {
            python = FindPython();
            Assume.That(python, Is.Not.Null.And.Not.Empty, "Python executable was not found.");
            EditorPrefs.DeleteKey(Pref + "python");
            EditorPrefs.DeleteKey(Pref + "model");
            Undo.ClearAll();
            PoseApplier.ClearBaselines();
            PoseEstimator.ResetTestHooks();
            PythonRunner.ResetLifecycle();
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "success");
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW_SLEEP", "6");
            folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
                "統合 test " + Guid.NewGuid().ToString("N"))).FullName;
            stub = Path.Combine(folder, "window stub.py");
            image = Photo("pose.png");
            slowImage = Photo("slow pose.png");
            model = Path.Combine(folder, "model.task");
            File.WriteAllText(stub, StubSource, new UTF8Encoding(false));
            File.WriteAllBytes(model, new byte[] { 1, 2, 3, 4 });
            window = ScriptableObject.CreateInstance<PoseEditorWindow>();
            window.CreateGUI();
            window.TestEstimatorScript = stub;
            window.TestTimeoutSeconds = 20;
            Root.Q<TextField>("python").value = python;
            Root.Q<TextField>("model").value = model;
        }

        [TearDown]
        public void TearDown()
        {
            PoseEstimator.InvalidateEstimate();
            PythonRunner.KillAll();
            PoseEstimator.ResetTestHooks();
            PythonRunner.ResetLifecycle();
            PoseApplier.ClearBaselines();
            Undo.ClearAll();
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", null);
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW_SLEEP", null);
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_CHECK", null);
            EditorPrefs.DeleteKey(Pref + "python");
            EditorPrefs.DeleteKey(Pref + "model");
            if (window) Object.DestroyImmediate(window);
            if (avatar) Object.DestroyImmediate(avatar);
            if (humanoid) Object.DestroyImmediate(humanoid);
            foreach (var asset in generated)
                if (asset) Object.DestroyImmediate(asset);
            generated.Clear();
            try { if (folder != null && Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (IOException) { }
        }

        [Test]
        public void ImageAndPathsEnableEstimateWithoutAvatar()
        {
            window.SelectImage(image);
            Assert.IsTrue(Root.Q<Button>("estimate").enabledSelf);
            Assert.IsFalse(Root.Q<Button>("apply").enabledSelf);
            Assert.IsFalse(Root.Q<Button>("reset").enabledSelf);
            Assert.IsTrue(Root.Q<Button>("check").enabledSelf);
        }

        [UnityTest]
        public IEnumerator EstimateShowsOverlayWithoutChangingAvatar()
        {
            var animator = CreateHumanoid();
            window.SelectAnimator(animator);
            window.SelectImage(image);
            var before = animator.GetBoneTransform(Bone.LeftUpperArm).localRotation;
            yield return Run(window.EstimateAsync());
            Assert.IsNotNull(window.CurrentPose);
            Assert.IsTrue(Overlay.HasData);
            Assert.IsTrue(Root.Q<Button>("apply").enabledSelf);
            Assert.AreEqual(0f, Quaternion.Angle(before, animator.GetBoneTransform(Bone.LeftUpperArm).localRotation), 0.01f);
        }

        [UnityTest]
        public IEnumerator ApplyResetUndoAndRepeatedApply()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "raised");
            var animator = CreateHumanoid();
            window.SelectAnimator(animator);
            window.SelectImage(image);
            var arm = animator.GetBoneTransform(Bone.LeftUpperArm);
            var rest = arm.localRotation;
            yield return Run(window.EstimateAsync());
            window.Apply();
            var posed = arm.localRotation;
            Assert.Greater(Quaternion.Angle(rest, posed), 5f);
            Assert.IsTrue(Root.Q<Button>("reset").enabledSelf);
            StringAssert.Contains("Pose applied", Root.Q<Label>("apply-status").text);
            window.Apply();
            Assert.AreEqual(0f, Quaternion.Angle(posed, arm.localRotation), 0.2f);
            Undo.PerformUndo();
            Assert.AreEqual(0f, Quaternion.Angle(posed, arm.localRotation), 0.2f);
            Undo.PerformUndo();
            Assert.AreEqual(0f, Quaternion.Angle(rest, arm.localRotation), 0.2f);
            Undo.PerformRedo();
            Assert.Greater(Quaternion.Angle(rest, arm.localRotation), 5f);
            window.ResetPose();
            Assert.AreEqual(0f, Quaternion.Angle(rest, arm.localRotation), 0.2f);
            Assert.IsFalse(Root.Q<Button>("reset").enabledSelf);
            Undo.PerformUndo();
            Assert.Greater(Quaternion.Angle(rest, arm.localRotation), 5f);
        }

        [UnityTest]
        public IEnumerator FailureClearsPreviousPose()
        {
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            Assert.IsTrue(Overlay.HasData);
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "no_person");
            yield return Run(window.EstimateAsync());
            Assert.IsNull(window.CurrentPose);
            Assert.IsFalse(Overlay.HasData);
            StringAssert.Contains("No person", Root.Q<Label>("estimate-error").text);
            Assert.IsFalse(Root.Q<Button>("apply").enabledSelf);
        }

        [UnityTest]
        public IEnumerator CancelKeepsPreviousPoseAndIgnoresLateResult()
        {
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            var previous = window.CurrentPose;
            Assert.IsNotNull(previous);
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "sleep");
            var pending = window.EstimateAsync();
            yield return WaitUntil(() => window.IsEstimating, 5);
            Assert.IsTrue(Root.Q<Button>("cancel").enabledSelf);
            Assert.IsFalse(Root.Q<Button>("estimate").enabledSelf);
            window.Cancel();
            yield return Run(pending);
            Assert.AreSame(previous, window.CurrentPose);
            Assert.IsTrue(Overlay.HasData);
            Assert.IsFalse(window.IsEstimating);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
        }

        [UnityTest]
        public IEnumerator ImageChangeDuringEstimateDropsStaleResult()
        {
            window.SelectImage(slowImage);
            var pending = window.EstimateAsync();
            yield return WaitUntil(() => window.IsEstimating, 5);
            window.SelectImage(image);
            yield return Run(pending);
            Assert.IsNull(window.CurrentPose);
            Assert.IsFalse(Overlay.HasData);
            yield return Run(window.EstimateAsync());
            Assert.IsNotNull(window.CurrentPose);
        }

        [UnityTest]
        public IEnumerator TargetChangeDuringEstimateDoesNotApply()
        {
            var first = CreateHumanoid();
            window.SelectAnimator(first);
            window.SelectImage(slowImage);
            var pending = window.EstimateAsync();
            yield return WaitUntil(() => window.IsEstimating, 5);
            var second = CreateHumanoid("Other");
            var before = second.GetBoneTransform(Bone.LeftUpperArm).localRotation;
            window.SelectAnimator(second);
            yield return Run(pending);
            Assert.IsNull(window.CurrentPose);
            StringAssert.Contains("discarded", Root.Q<Label>("estimate-error").text);
            Assert.AreEqual(0f, Quaternion.Angle(before, second.GetBoneTransform(Bone.LeftUpperArm).localRotation), 0.01f);
        }

        [UnityTest]
        public IEnumerator ConsecutiveEstimatesKeepLatestResult()
        {
            window.SelectImage(slowImage);
            var first = window.EstimateAsync();
            yield return WaitUntil(() => window.IsEstimating, 5);
            window.Cancel();
            yield return Run(first);
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            Assert.IsNotNull(window.CurrentPose);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
        }

        [UnityTest]
        public IEnumerator LowConfidenceAndInvalidJsonShowGuidance()
        {
            window.SelectImage(image);
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "low");
            yield return Run(window.EstimateAsync());
            StringAssert.Contains("confidence", Root.Q<Label>("estimate-error").text);
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "invalid_json");
            yield return Run(window.EstimateAsync());
            StringAssert.Contains("invalid result", Root.Q<Label>("estimate-error").text);
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "model");
            yield return Run(window.EstimateAsync());
            StringAssert.Contains("model", Root.Q<Label>("estimate-error").text.ToLowerInvariant());
        }

        [Test]
        public void MissingPythonAndInvalidHumanoidMessages()
        {
            Root.Q<TextField>("python").value = "";
            window.SelectImage(image);
            Assert.IsFalse(Root.Q<Button>("estimate").enabledSelf);
            StringAssert.Contains("python.exe", PoseEditorWindow.DescribeEstimateError("PYTHON_MISSING"));
            StringAssert.Contains("Humanoid", PoseEditorWindow.DescribeEstimateError("INVALID_HUMANOID"));
            StringAssert.Contains("timed out", PoseEditorWindow.DescribeEstimateError("TIMEOUT"));
        }

        [UnityTest]
        public IEnumerator ResetRemainsAvailableAfterImageChange()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "raised");
            var animator = CreateHumanoid();
            window.SelectAnimator(animator);
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            window.Apply();
            Assert.IsTrue(Root.Q<Button>("reset").enabledSelf);
            window.SelectImage(Photo("other.png"));
            Assert.IsNull(window.CurrentPose);
            Assert.IsTrue(Root.Q<Button>("reset").enabledSelf);
            window.ResetPose();
            Assert.IsFalse(PoseApplier.HasBaseline(animator));
        }

        [UnityTest]
        public IEnumerator CancelThenImmediatelyReestimates()
        {
            window.SelectImage(slowImage);
            var first = window.EstimateAsync();
            yield return WaitUntil(() => window.IsEstimating, 5);
            window.Cancel();
            window.SelectImage(image);
            var second = window.EstimateAsync();
            yield return Run(first);
            yield return Run(second);
            Assert.IsNotNull(window.CurrentPose);
            Assert.IsFalse(window.IsEstimating);
            Assert.AreEqual(0, PythonRunner.ActiveCount);
        }

        [UnityTest]
        public IEnumerator ImageChangeClearsEstimatedEnvironment()
        {
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            StringAssert.Contains("Pose estimated", Root.Q<Label>("environment").text);
            window.SelectImage(Photo("other.png"));
            Assert.IsNull(window.CurrentPose);
            Assert.IsFalse(Overlay.HasData);
            StringAssert.DoesNotContain("Pose estimated", Root.Q<Label>("environment").text);
            Assert.IsFalse(Root.Q<Button>("apply").enabledSelf);
            window.SelectImage(null);
            StringAssert.DoesNotContain("Pose estimated", Root.Q<Label>("environment").text);
            window.SelectImage(Path.Combine(folder, "missing.png"));
            StringAssert.DoesNotContain("Pose estimated", Root.Q<Label>("environment").text);
            Assert.IsFalse(Root.Q<Button>("estimate").enabledSelf);
        }

        [UnityTest]
        public IEnumerator ReopenWindowAndReapplyKeepsRest()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "raised");
            var animator = CreateHumanoid();
            window.SelectAnimator(animator);
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            window.Apply();
            var posed = animator.GetBoneTransform(Bone.LeftUpperArm).localRotation;
            Object.DestroyImmediate(window);
            window = ScriptableObject.CreateInstance<PoseEditorWindow>();
            window.CreateGUI();
            window.TestEstimatorScript = stub;
            window.TestTimeoutSeconds = 20;
            Root.Q<TextField>("python").value = python;
            Root.Q<TextField>("model").value = model;
            window.SelectAnimator(animator);
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            window.Apply();
            Assert.AreEqual(0f, Quaternion.Angle(posed, animator.GetBoneTransform(Bone.LeftUpperArm).localRotation), 0.2f);
            Assert.IsTrue(Root.Q<Button>("reset").enabledSelf);
        }

        [UnityTest]
        public IEnumerator TwoHumanoidsKeepSeparateApplyAndReset()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "raised");
            var first = CreateHumanoid("First");
            var firstArm = first.GetBoneTransform(Bone.LeftUpperArm);
            var firstRest = firstArm.localRotation;
            var secondGo = new GameObject("Second");
            generated.Add(secondGo);
            var secondAvatar = PoseEditorWindowTests.BuildHumanoid(secondGo);
            generated.Add(secondAvatar);
            var second = secondGo.AddComponent<Animator>();
            second.avatar = secondAvatar;
            var secondArm = second.GetBoneTransform(Bone.LeftUpperArm);
            var secondRest = secondArm.localRotation;
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            window.SelectAnimator(first);
            window.Apply();
            Assert.Greater(Quaternion.Angle(firstRest, firstArm.localRotation), 5f);
            Assert.AreEqual(0f, Quaternion.Angle(secondRest, secondArm.localRotation), 0.01f);
            window.SelectAnimator(second);
            Assert.IsNotNull(window.CurrentPose);
            window.Apply();
            Assert.Greater(Quaternion.Angle(secondRest, secondArm.localRotation), 5f);
            window.ResetPose();
            Assert.AreEqual(0f, Quaternion.Angle(secondRest, secondArm.localRotation), 0.2f);
            Assert.Greater(Quaternion.Angle(firstRest, firstArm.localRotation), 5f);
            window.SelectAnimator(first);
            window.ResetPose();
            Assert.AreEqual(0f, Quaternion.Angle(firstRest, firstArm.localRotation), 0.2f);
        }

        [UnityTest]
        public IEnumerator UndoRedoClearsApplyStatusAndUpdatesReset()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "raised");
            var animator = CreateHumanoid();
            window.SelectAnimator(animator);
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            window.Apply();
            StringAssert.Contains("Pose applied", Root.Q<Label>("apply-status").text);
            Undo.PerformUndo();
            Assert.AreEqual(DisplayStyle.None, Root.Q("apply-status").style.display.value);
            Assert.IsFalse(Root.Q<Button>("reset").enabledSelf);
            Undo.PerformRedo();
            Assert.IsTrue(Root.Q<Button>("reset").enabledSelf);
        }

        [UnityTest]
        public IEnumerator PartialLowConfidenceWarnsAndSkips()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "partial");
            var animator = CreateHumanoid();
            window.SelectAnimator(animator);
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            Assert.IsNotNull(window.CurrentPose);
            StringAssert.Contains("left arm", Root.Q<Label>("environment").text);
            StringAssert.Contains("left arm", Root.Q<Label>("apply-status").text);
            var rest = animator.GetBoneTransform(Bone.LeftUpperArm).localRotation;
            window.Apply();
            StringAssert.Contains("LeftUpperArm", Root.Q<Label>("apply-status").text);
            StringAssert.Contains("low confidence", Root.Q<Label>("apply-status").text);
            Assert.AreEqual(0f, Quaternion.Angle(rest, animator.GetBoneTransform(Bone.LeftUpperArm).localRotation), 0.2f);
        }

        [UnityTest]
        public IEnumerator OptionalBonesHumanoidAppliesAndResets()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "raised");
            var animator = CreateOptionalHumanoid();
            window.SelectAnimator(animator);
            window.SelectImage(image);
            yield return Run(window.EstimateAsync());
            var rest = animator.GetBoneTransform(Bone.LeftUpperArm).localRotation;
            window.Apply();
            Assert.Greater(Quaternion.Angle(rest, animator.GetBoneTransform(Bone.LeftUpperArm).localRotation), 5f);
            window.ResetPose();
            Assert.AreEqual(0f, Quaternion.Angle(rest, animator.GetBoneTransform(Bone.LeftUpperArm).localRotation), 0.2f);
        }

        [UnityTest]
        public IEnumerator PrefabInstanceApplyAndResetRecordsOverrides()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "raised");
            var source = CreateHumanoid();
            string path = "Assets/PoseWindow-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var prefab = PrefabUtility.SaveAsPrefabAsset(source.gameObject, path);
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                generated.Add(instance);
                var animator = instance.GetComponent<Animator>();
                animator.avatar = source.avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                window.SelectAnimator(animator);
                window.SelectImage(image);
                yield return Run(window.EstimateAsync());
                var rest = animator.GetBoneTransform(Bone.LeftUpperArm).localRotation;
                var before = OverrideKeys(instance);
                window.Apply();
                Assert.Greater(Quaternion.Angle(rest, animator.GetBoneTransform(Bone.LeftUpperArm).localRotation), 5f);
                Assert.IsTrue(PrefabUtility.HasPrefabInstanceAnyOverrides(instance, false));
                window.ResetPose();
                Assert.AreEqual(0f, Quaternion.Angle(rest, animator.GetBoneTransform(Bone.LeftUpperArm).localRotation), 0.2f);
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [UnityTest]
        public IEnumerator PrefabResetAfterWindowReopenRestoresOverrides()
        {
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_WINDOW", "raised");
            var source = CreateHumanoid();
            string path = "Assets/PoseWindowReopen-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var prefab = PrefabUtility.SaveAsPrefabAsset(source.gameObject, path);
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                generated.Add(instance);
                var animator = instance.GetComponent<Animator>();
                animator.avatar = source.avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                window.SelectAnimator(animator);
                window.SelectImage(image);
                yield return Run(window.EstimateAsync());
                var rest = animator.GetBoneTransform(Bone.LeftUpperArm).localRotation;
                var before = OverrideKeys(instance);
                window.Apply();
                Assert.Greater(Quaternion.Angle(rest, animator.GetBoneTransform(Bone.LeftUpperArm).localRotation), 5f);
                Object.DestroyImmediate(window);
                window = ScriptableObject.CreateInstance<PoseEditorWindow>();
                window.CreateGUI();
                window.TestEstimatorScript = stub;
                window.TestTimeoutSeconds = 20;
                Root.Q<TextField>("python").value = python;
                Root.Q<TextField>("model").value = model;
                window.SelectAnimator(animator);
                Assert.IsTrue(Root.Q<Button>("reset").enabledSelf);
                window.ResetPose();
                Assert.AreEqual(0f, Quaternion.Angle(rest, animator.GetBoneTransform(Bone.LeftUpperArm).localRotation), 0.2f);
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [UnityTest]
        public IEnumerator EnvironmentCheckCanBeCancelled()
        {
            string check = Path.Combine(folder, "check stub.py");
            File.WriteAllText(check,
                "import os, sys, time\n" +
                "if os.environ.get('PHOTO_TO_POSE_CHECK') == 'sleep':\n" +
                "    time.sleep(6)\n" +
                "sys.stdout.write('ok')\n");
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_CHECK", "sleep");
            window.TestCheckArguments = new[] { check };
            var pending = window.CheckEnvironmentAsync();
            yield return WaitUntil(() => window.IsChecking && PythonRunner.ActiveCount > 0, 8);
            Assert.IsTrue(Root.Q<Button>("cancel").enabledSelf);
            int pid = PythonRunner.LastProcessId;
            window.Cancel();
            yield return Run(pending);
            yield return WaitUntil(() => PythonRunner.ActiveCount == 0, 8);
            Assert.IsFalse(window.IsChecking);
            Assert.IsFalse(IsAlive(pid));
            Environment.SetEnvironmentVariable("PHOTO_TO_POSE_CHECK", null);
        }

        [UnityTest]
        public IEnumerator ClosingWindowStopsEnvironmentCheck()
        {
            string check = Path.Combine(folder, "check stub.py");
            File.WriteAllText(check,
                "import os, sys, time\n" +
                "time.sleep(6)\n" +
                "sys.stdout.write('ok')\n");
            window.TestCheckArguments = new[] { check };
            var pending = window.CheckEnvironmentAsync();
            yield return WaitUntil(() => window.IsChecking && PythonRunner.ActiveCount > 0, 8);
            int pid = PythonRunner.LastProcessId;
            Object.DestroyImmediate(window);
            window = null;
            yield return Run(pending);
            yield return WaitUntil(() => PythonRunner.ActiveCount == 0, 8);
            Assert.IsFalse(IsAlive(pid));
        }

        [UnityTest]
        public IEnumerator EnvironmentCheckReloadEquivalentRestoresControls()
        {
            string check = Path.Combine(folder, "check stub.py");
            File.WriteAllText(check,
                "import os, sys, time\n" +
                "time.sleep(6)\n" +
                "sys.stdout.write('ok')\n");
            window.TestCheckArguments = new[] { check };
            window.SelectImage(image);
            var pending = window.CheckEnvironmentAsync();
            yield return WaitUntil(() => window.IsChecking && PythonRunner.ActiveCount > 0, 8);
            Assert.IsTrue(Root.Q<Button>("cancel").enabledSelf);
            Assert.IsFalse(Root.Q<Button>("check").enabledSelf);
            InvokeWindow("OnDisable");
            SetWindowField("checking", true);
            SetWindowField("estimating", false);
            InvokeWindow("OnEnable");
            window.CreateGUI();
            window.TestEstimatorScript = stub;
            window.TestTimeoutSeconds = 20;
            window.TestCheckArguments = new[] { check };
            Root.Q<TextField>("python").value = python;
            Root.Q<TextField>("model").value = model;
            window.SelectImage(image);
            Assert.IsFalse(window.IsChecking);
            Assert.IsFalse(window.IsEstimating);
            Assert.IsTrue(Root.Q<Button>("check").enabledSelf);
            Assert.IsTrue(Root.Q<Button>("estimate").enabledSelf);
            Assert.IsFalse(Root.Q<Button>("cancel").enabledSelf);
            Assert.IsTrue(Root.Q<Button>("browse").enabledSelf);
            yield return Run(pending);
            yield return WaitUntil(() => PythonRunner.ActiveCount == 0, 8);
            Assert.IsFalse(window.IsChecking);
            Assert.IsTrue(Root.Q<Button>("check").enabledSelf);
        }

        [UnityTest]
        public IEnumerator StaleEnvironmentCheckDoesNotClearNewCheck()
        {
            string check = Path.Combine(folder, "check stub.py");
            File.WriteAllText(check,
                "import os, sys, time\n" +
                "time.sleep(6)\n" +
                "sys.stdout.write('ok')\n");
            window.TestCheckArguments = new[] { check };
            var first = window.CheckEnvironmentAsync();
            yield return WaitUntil(() => window.IsChecking && PythonRunner.ActiveCount > 0, 8);
            InvokeWindow("OnDisable");
            InvokeWindow("OnEnable");
            window.CreateGUI();
            window.TestEstimatorScript = stub;
            window.TestTimeoutSeconds = 20;
            window.TestCheckArguments = new[] { check };
            window.TestCheckTimeoutSeconds = 20;
            Root.Q<TextField>("python").value = python;
            Root.Q<TextField>("model").value = model;
            var second = window.CheckEnvironmentAsync();
            yield return WaitUntil(() => window.IsChecking && PythonRunner.ActiveCount > 0, 8);
            yield return Run(first);
            Assert.IsTrue(window.IsChecking);
            Assert.IsFalse(Root.Q<Button>("check").enabledSelf);
            Assert.IsTrue(Root.Q<Button>("cancel").enabledSelf);
            window.Cancel();
            yield return Run(second);
            yield return WaitUntil(() => PythonRunner.ActiveCount == 0, 8);
            Assert.IsFalse(window.IsChecking);
        }

        [UnityTest]
        public IEnumerator ClosingWindowStopsEstimatorProcess()
        {
            window.SelectImage(slowImage);
            var pending = window.EstimateAsync();
            yield return WaitUntil(() => window.IsEstimating && PythonRunner.ActiveCount > 0, 8);
            int pid = PythonRunner.LastProcessId;
            Object.DestroyImmediate(window);
            window = null;
            yield return Run(pending);
            yield return WaitUntil(() => PythonRunner.ActiveCount == 0, 8);
            Assert.IsFalse(IsAlive(pid));
        }

        [Test]
        public void SkipReasonsAreRecorded()
        {
            var animator = CreateHumanoid();
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            var landmarks = new PoseData.Landmark[33];
            for (int i = 0; i < 33; i++)
                landmarks[i] = new PoseData.Landmark(0, 0, 0, 1, 1);
            landmarks[11] = new PoseData.Landmark(.22f, -.5f, -.06f, .1f, 1);
            var imageLandmarks = new PoseData.ImageLandmark[33];
            for (int i = 0; i < 33; i++)
                imageLandmarks[i] = new PoseData.ImageLandmark(.2f, .3f, 1, 1);
            var pose = new PoseData(2, landmarks, imageLandmarks);
            Assert.IsFalse(PoseRetargeter.TrySolve(pose, map, rest, out _));
            landmarks[11] = new PoseData.Landmark(.22f, -.5f, -.06f, 1, 1);
            landmarks[12] = new PoseData.Landmark(-.22f, -.5f, -.06f, 1, 1);
            landmarks[13] = new PoseData.Landmark(.48f, -.5f, -.06f, .1f, 1);
            landmarks[23] = new PoseData.Landmark(.1f, 0, 0, 1, 1);
            landmarks[24] = new PoseData.Landmark(-.1f, 0, 0, 1, 1);
            pose = new PoseData(2, landmarks, imageLandmarks);
            Assume.That(PoseRetargeter.TrySolve(pose, map, rest, out var solution));
            Assert.IsTrue(solution.WasSkipped(Bone.LeftUpperArm));
            Assert.IsTrue(solution.TryGetSkipReason(Bone.LeftUpperArm, out var reason));
            Assert.AreEqual(PoseSkipReason.LowConfidence, reason);
            Assert.IsTrue(solution.TryGetSkipReason(Bone.LeftHand, out reason));
            Assert.AreEqual(PoseSkipReason.Unsupported, reason);
        }

        private Animator CreateHumanoid(string name = "Root")
        {
            if (avatar) Object.DestroyImmediate(avatar);
            if (humanoid) Object.DestroyImmediate(humanoid);
            avatar = new GameObject(name);
            humanoid = PoseEditorWindowTests.BuildHumanoid(avatar);
            var animator = avatar.AddComponent<Animator>();
            animator.avatar = humanoid;
            return animator;
        }

        private Animator CreateOptionalHumanoid()
        {
            if (avatar) Object.DestroyImmediate(avatar);
            if (humanoid) Object.DestroyImmediate(humanoid);
            avatar = new GameObject("Optional");
            var human = new List<HumanBone>();
            var skeleton = new List<SkeletonBone>();
            Transform Add(string name, string parent, float x, float y, float z = 0)
            {
                var bone = parent == null ? avatar.transform : new GameObject(name).transform;
                if (parent != null)
                {
                    bone.SetParent(avatar.GetComponentsInChildren<Transform>()
                        .First(t => t.name == parent), false);
                    human.Add(new HumanBone { boneName = name, humanName = name,
                        limit = new HumanLimit { useDefaultValues = true } });
                }
                bone.localPosition = new Vector3(x, y, z);
                skeleton.Add(new SkeletonBone { name = name, position = bone.localPosition,
                    rotation = Quaternion.identity, scale = Vector3.one });
                return bone;
            }

            Add("Optional", null, 0, 0);
            Add("Hips", "Optional", 0, 1);
            Add("Spine", "Hips", 0, .2f);
            Add("Chest", "Spine", 0, .15f);
            Add("UpperChest", "Chest", 0, .1f);
            Add("Neck", "UpperChest", 0, .12f);
            Add("Head", "Neck", 0, .15f);
            foreach (var side in new[] { "Left", "Right" })
            {
                int sign = side == "Left" ? -1 : 1;
                Add(side + "UpperLeg", "Hips", sign * .1f, 0);
                Add(side + "LowerLeg", side + "UpperLeg", 0, -.45f);
                Add(side + "Foot", side + "LowerLeg", 0, -.45f);
                Add(side + "Toes", side + "Foot", 0, -.05f, .15f);
                Add(side + "Shoulder", "UpperChest", sign * .08f, .05f);
                Add(side + "UpperArm", side + "Shoulder", sign * .12f, 0);
                Add(side + "LowerArm", side + "UpperArm", sign * .3f, 0);
                Add(side + "Hand", side + "LowerArm", sign * .25f, 0);
            }
            humanoid = AvatarBuilder.BuildHumanAvatar(avatar, new HumanDescription
                { human = human.ToArray(), skeleton = skeleton.ToArray() });
            var animator = avatar.AddComponent<Animator>();
            animator.avatar = humanoid;
            return animator;
        }

        private string Photo(string name)
        {
            string path = Path.Combine(folder, name);
            var texture = new Texture2D(16, 24, TextureFormat.RGB24, false);
            try
            {
                File.WriteAllBytes(path, texture.EncodeToPNG());
                return path;
            }
            finally { Object.DestroyImmediate(texture); }
        }

        private static IEnumerator Run(Task task, double seconds = 25)
        {
            var started = DateTime.UtcNow;
            while (!task.IsCompleted && (DateTime.UtcNow - started).TotalSeconds < seconds)
                yield return null;
            Assert.IsTrue(task.IsCompleted, "Operation did not complete.");
            Assert.IsFalse(task.IsFaulted, task.Exception?.GetBaseException().Message);
        }

        private static IEnumerator WaitUntil(Func<bool> condition, double seconds)
        {
            var started = DateTime.UtcNow;
            while (!condition() && (DateTime.UtcNow - started).TotalSeconds < seconds)
                yield return null;
            Assert.IsTrue(condition());
        }

        private static string[] OverrideKeys(GameObject instance)
        {
            var modifications = PrefabUtility.GetPropertyModifications(instance) ?? Array.Empty<PropertyModification>();
            return modifications.Select(item =>
                    (item.target ? item.target.name : "") + "|" + item.propertyPath + "|" + item.value + "|" +
                    (item.objectReference ? item.objectReference.name : ""))
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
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

        private void SetWindowField(string name, object value)
        {
            var field = typeof(PoseEditorWindow).GetField(name,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(field, name);
            field.SetValue(window, value);
        }

        private void InvokeWindow(string name)
        {
            var method = typeof(PoseEditorWindow).GetMethod(name,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(method, name);
            method.Invoke(window, null);
        }
    }
}
