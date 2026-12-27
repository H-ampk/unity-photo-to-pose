using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PhotoToPose.Editor.Tests
{
    public class PoseEditorWindowTests
    {
        internal static Avatar BuildHumanoid(GameObject root)
        {
            var human = new System.Collections.Generic.List<HumanBone>();
            var skeleton = new System.Collections.Generic.List<SkeletonBone>();
            void Add(string name, string parent, float x, float y)
            {
                var bone = parent == null ? root.transform : new GameObject(name).transform;
                if (parent != null)
                {
                    bone.SetParent(root.GetComponentsInChildren<Transform>()
                        .First(t => t.name == parent), false);
                    human.Add(new HumanBone { boneName = name, humanName = name,
                        limit = new HumanLimit { useDefaultValues = true } });
                }
                bone.localPosition = new Vector3(x, y, 0);
                skeleton.Add(new SkeletonBone { name = name, position = bone.localPosition,
                    rotation = Quaternion.identity, scale = Vector3.one });
            }

            Add(root.name, null, 0, 0);
            Add("Hips", root.name, 0, 1);
            Add("Spine", "Hips", 0, .2f);
            Add("Chest", "Spine", 0, .25f);
            Add("Head", "Chest", 0, .3f);
            foreach (var side in new[] { "Left", "Right" })
            {
                int sign = side == "Left" ? -1 : 1;
                Add(side + "UpperLeg", "Hips", sign * .1f, 0);
                Add(side + "LowerLeg", side + "UpperLeg", 0, -.45f);
                Add(side + "Foot", side + "LowerLeg", 0, -.45f);
                Add(side + "UpperArm", "Chest", sign * .2f, .1f);
                Add(side + "LowerArm", side + "UpperArm", sign * .3f, 0);
                Add(side + "Hand", side + "LowerArm", sign * .3f, 0);
            }
            return AvatarBuilder.BuildHumanAvatar(root, new HumanDescription
                { human = human.ToArray(), skeleton = skeleton.ToArray() });
        }

        [Test]
        public void ValidHumanoid()
        {
            go = new GameObject("Root");
            var avatar = BuildHumanoid(go);
            try
            {
                var animator = go.AddComponent<Animator>();
                animator.avatar = avatar;
                window.SelectAnimator(animator);
                Assert.AreEqual("Humanoid", Status);
                Assert.AreEqual("✓", Root.Q<Label>("status-icon").text);
                Assert.IsTrue(Root.Q("avatar-state").ClassListContains("valid"));
                Assert.IsFalse(Root.Q<Button>("apply").enabledSelf);
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        private PoseEditorWindow window;
        private string folder;
        private GameObject go;
        private VisualElement Root => window.rootVisualElement;
        private Texture Preview => Root.Q<Image>("preview").image;
        private string Status => Root.Q<Label>("status").text;

        [SetUp]
        public void SetUp()
        {
            UnityEditor.EditorPrefs.DeleteKey("com.h-ampk.photo-to-pose.editor.v1.python");
            UnityEditor.EditorPrefs.DeleteKey("com.h-ampk.photo-to-pose.editor.v1.model");
            folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
                "画像 test " + Guid.NewGuid().ToString("N"))).FullName;
            window = ScriptableObject.CreateInstance<PoseEditorWindow>();
            window.CreateGUI();
        }

        [TearDown]
        public void TearDown()
        {
            if (go) Object.DestroyImmediate(go);
            if (window) Object.DestroyImmediate(window);
            Directory.Delete(folder, true);
        }

        private string Photo(string extension = ".png")
        {
            string path = Path.Combine(folder, "参考 " + new string('x', 100) + extension);
            var texture = new Texture2D(16, 24, TextureFormat.RGB24, false);
            try
            {
                File.WriteAllBytes(path, extension == ".png" ?
                    texture.EncodeToPNG() : texture.EncodeToJPG());
                return path;
            }
            finally { Object.DestroyImmediate(texture); }
        }

        [Test]
        public void InitialUi()
        {
            Assert.AreEqual("Photo to Pose", window.titleContent.text);
            Assert.IsTrue(Root.Q<ScrollView>().styleSheets.count > 0);
            Assert.AreEqual(typeof(Animator), Root.Q<ObjectField>().objectType);
            Assert.AreEqual("No avatar selected", Status);
            Assert.IsNull(Preview);
            Assert.AreEqual(DisplayStyle.None, Root.Q("progress").style.display.value);
            foreach (var id in new[] { "estimate", "apply", "reset", "cancel", "check" })
                Assert.IsFalse(Root.Q<Button>(id).enabledSelf);
        }

        [Test]
        public void ConfiguredPathsHideLinkAfterRebuild()
        {
            window.CreateGUI();
            Assert.AreEqual(1, Root.Query<Button>("setup-link").ToList().Count);
            Root.Q<TextField>("python").SetValueWithoutNotify("python.exe");
            Root.Q<TextField>("model").SetValueWithoutNotify("pose.task");
            window.RefreshEnvironment();
            Assert.AreEqual(DisplayStyle.None, Root.Q("setup-link").style.display.value);
            Assert.AreEqual(DisplayStyle.Flex, Root.Q("environment").style.display.value);
            Assert.IsInstanceOf<Label>(Root.Q("environment"));
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ClickSetupLinkAfterRebuild()
        {
            window.Show();
            window.CreateGUI();
            Root.Q<TextField>("python").SetValueWithoutNotify("");
            window.RefreshEnvironment();
            var link = Root.Q<Button>("setup-link");
            var settings = Root.Q<Foldout>("settings");
            int expansions = 0;
            settings.RegisterValueChangedCallback(e => { if (e.newValue) expansions++; });
            yield return null;
            Root.Q<ScrollView>().ScrollTo(link);
            yield return null;
            foreach (var type in new[] { EventType.MouseDown, EventType.MouseUp })
                window.SendEvent(new Event { type = type, button = 0,
                    mousePosition = link.worldBound.center, clickCount = 1 });
            yield return null;
            Assert.AreEqual(1, expansions);
            Assert.IsTrue(settings.value);
            window.Close();
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator SubmitLinkFocusesFirstMissingPath()
        {
            window.Show();
            yield return null;
            var python = Root.Q<TextField>("python");
            var model = Root.Q<TextField>("model");
            python.SetValueWithoutNotify("");
            model.SetValueWithoutNotify("");
            window.RefreshEnvironment();
            var link = Root.Q<Button>("setup-link");
            Assert.AreEqual("Click to open Settings.", link.tooltip);
            foreach (var input in new[] { python, model })
            {
                Root.Q<Foldout>().value = false;
                link.Focus();
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = link;
                    link.SendEvent(submit);
                }
                double deadline = UnityEditor.EditorApplication.timeSinceStartup + 2;
                while (UnityEditor.EditorApplication.timeSinceStartup < deadline &&
                    Root.focusController.focusedElement != input &&
                    !input.Contains(Root.focusController.focusedElement as VisualElement)) yield return null;
                Assert.IsTrue(Root.Q<Foldout>().value);
                Assert.IsTrue(Root.focusController.focusedElement == input ||
                    input.Contains(Root.focusController.focusedElement as VisualElement), input.name + " " + Root.focusController.focusedElement);
                python.SetValueWithoutNotify("python.exe");
            }
            window.Close();
        }

        [Test]
        public void SettingsExpand()
        {
            Assert.IsFalse(Root.Q<Foldout>().value);
            window.ShowSettings();
            Assert.IsTrue(Root.Q<Foldout>().value);
        }

        [TestCase(".png")]
        [TestCase(".JPG")]
        [TestCase(".jpeg")]
        public void DropPhoto(string extension)
        {
            string path = Photo(extension);
            window.Drop(new[] { path });
            Assert.AreEqual(16, Preview.width);
            Assert.AreEqual(24, Preview.height);
            Assert.AreEqual(ScaleMode.ScaleToFit, Root.Q<Image>("preview").scaleMode);
            Assert.AreEqual(Path.GetFileName(path), Root.Q<Label>("filename").text);
            Assert.IsFalse(Root.Q<Button>("estimate").enabledSelf);
        }

        [Test]
        public void ReplaceAndClear()
        {
            window.SelectImage(Photo());
            var first = Preview;
            window.SelectImage(Photo(".jpg"));
            Assert.IsTrue(first == null);
            var next = Preview;
            Assert.IsTrue(next != null);
            window.SelectImage(null);
            Assert.IsTrue(next == null);
            Assert.IsNull(window.ImagePath);
        }

        [Test]
        public void ReopenReleasesTexture()
        {
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                window.Show();
            else
                window.CreateGUI();
            window.SelectImage(Photo());
            var old = Preview;
            Assert.IsTrue(old != null);
            window.Close();
            Assert.IsTrue(old == null);
            window = ScriptableObject.CreateInstance<PoseEditorWindow>();
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                window.Show();
            else
                window.CreateGUI();
            Assert.IsNull(Preview);
            window.Close();
        }

        [TestCase("missing.jpg", -1)]
        [TestCase("empty.png", 0)]
        [TestCase("broken.png", 100)]
        [TestCase("unsupported.gif", 10)]
        [TestCase("large.png", 33554433)]
        public void InvalidFile(string name, int length)
        {
            string path = Path.Combine(folder, name);
            if (length >= 0)
                using (var stream = File.Create(path)) stream.SetLength(length);
            window.SelectImage(Photo());
            var old = Preview;
            window.SelectImage(path);
            Assert.IsTrue(old == null);
            Assert.IsNull(Preview);
            Assert.IsNotEmpty(Root.Q<Label>("image-error").text);
            StringAssert.DoesNotContain(folder, Root.Q<Label>("image-error").text);
        }

        [Test]
        public void LockedFileDoesNotLeakPath()
        {
            string path = Photo();
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                window.SelectImage(path);
            Assert.IsNull(Preview);
            StringAssert.Contains("permissions", Root.Q<Label>("image-error").text);
            StringAssert.DoesNotContain(folder, Root.Q<Label>("image-error").text);
        }

        [Test]
        public void DecoderFailureReleasesCandidate()
        {
            string path = Photo();
            using (var file = File.OpenWrite(path)) file.SetLength(24);
            int before = Resources.FindObjectsOfTypeAll<Texture2D>().Length;
            window.SelectImage(path);
            Assert.IsNull(Preview);
            Assert.AreEqual(before, Resources.FindObjectsOfTypeAll<Texture2D>().Length);
        }

        [Test]
        public void RejectOversizedHeader()
        {
            var path = Photo();
            var bytes = File.ReadAllBytes(path);
            bytes[17] = 1;
            File.WriteAllBytes(path, bytes);
            window.SelectImage(path);
            StringAssert.Contains("too large", Root.Q<Label>("image-error").text);
        }

        [Test]
        public void RejectMultiple()
        {
            window.Drop(new[] { Photo(), Photo(".jpg") });
            Assert.IsNull(Preview);
            Assert.IsNotEmpty(Root.Q<Label>("image-error").text);
        }

        [Test]
        public void MissingAndDeletedAnimator()
        {
            go = new GameObject();
            window.SelectAnimator(go.GetComponent<Animator>(), true);
            Assert.AreEqual("Animator not found", Status);
            var animator = go.AddComponent<Animator>();
            window.SelectAnimator(animator);
            Assert.AreEqual("Invalid Avatar", Status);
            Assert.IsTrue(Root.Q("avatar-state").ClassListContains("error"));
            Assert.AreEqual("×", Root.Q<Label>("status-icon").text);
            Object.DestroyImmediate(go);
            window.SelectAnimator(animator, true);
            Assert.AreEqual("Animator not found", Status);
            window.SelectAnimator(null);
            Assert.AreEqual("No avatar selected", Status);
            Assert.IsTrue(Root.Q("avatar-state").ClassListContains("muted"));
            Assert.IsEmpty(Root.Q<Label>("status-icon").text);
        }

        [Test]
        public void GenericAvatar()
        {
            go = new GameObject("Root");
            var animator = go.AddComponent<Animator>();
            var avatar = AvatarBuilder.BuildGenericAvatar(go, "");
            try
            {
                animator.avatar = avatar;
                window.SelectAnimator(animator);
                Assert.AreEqual("Humanoid required", Status);
                Assert.IsTrue(Root.Q("avatar-state").ClassListContains("warning"));
                Assert.AreEqual("!", Root.Q<Label>("status-icon").text);
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("\t")]
        public void BlankTestEstimatorScriptResolvesPackagePath(string scriptPath)
        {
            PrepareRuntimeFiles();
            window.TestEstimatorScript = scriptPath;
            Assert.IsTrue(TryValidateRuntimePaths(out var error), error);
            Assert.IsNull(error);
        }

        [Test]
        public void ExplicitMissingTestEstimatorScriptStillFails()
        {
            PrepareRuntimeFiles();
            window.TestEstimatorScript = Path.Combine(folder, "missing estimate.py");
            Assert.IsFalse(TryValidateRuntimePaths(out var error));
            StringAssert.Contains("estimator script is missing", error);
        }

        [Test]
        public void ExplicitExistingTestEstimatorScriptIsAccepted()
        {
            PrepareRuntimeFiles();
            string stub = Path.Combine(folder, "window stub.py");
            File.WriteAllText(stub, "print('ok')");
            window.TestEstimatorScript = stub;
            Assert.IsTrue(TryValidateRuntimePaths(out var error), error);
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator RedisplayResolvesBlankEstimatorScript()
        {
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                window.Show();
            else
                window.CreateGUI();
            PrepareRuntimeFiles();
            window.TestEstimatorScript = "";
            Assert.IsTrue(TryValidateRuntimePaths(out var before), before);
            window.Close();
            window = EditorWindow.GetWindow<PoseEditorWindow>();
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                window.Show();
            else
                window.CreateGUI();
            yield return null;
            PrepareRuntimeFiles();
            window.TestEstimatorScript = "  ";
            Assert.IsTrue(TryValidateRuntimePaths(out var after), after);
            window.TestEstimatorScript = null;
            Assert.IsTrue(TryValidateRuntimePaths(out after), after);
            window.Close();
        }

        private void PrepareRuntimeFiles()
        {
            string python = Path.Combine(folder, "python.exe");
            string model = Path.Combine(folder, "pose.task");
            if (!File.Exists(python)) File.WriteAllBytes(python, new byte[] { 1 });
            if (!File.Exists(model)) File.WriteAllBytes(model, new byte[] { 2 });
            Root.Q<TextField>("python").value = python;
            Root.Q<TextField>("model").value = model;
        }

        private bool TryValidateRuntimePaths(out string error)
        {
            var method = typeof(PoseEditorWindow).GetMethod("TryValidateRuntimePaths",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var args = new object[] { null };
            bool ok = (bool)method.Invoke(window, args);
            error = (string)args[0];
            return ok;
        }

        [Test]
        public void UnresolvedOverrideMessageIsDistinctFromConflictAndConfidence()
        {
            string unresolved = PoseEditorWindow.DescribeUnresolvedOverrides();
            Assert.AreEqual(
                "Unable to restore the original prefab overrides. " +
                "The saved reference could not be resolved. No changes were made.",
                unresolved);
            StringAssert.DoesNotContain("Low confidence", unresolved);
            StringAssert.DoesNotContain("edited after Apply", unresolved);
            StringAssert.Contains("confidence is too low", PoseEditorWindow.DescribeApplyError("LOW_CONFIDENCE"));
            StringAssert.Contains("edited after Apply", PoseEditorWindow.DescribeConflict("Head"));
            Assert.AreEqual(unresolved, PoseEditorWindow.DescribeApplyError("OVERRIDE_UNRESOLVED"));
        }

        [Test]
        public void LegacyAppliedUnknownMessageIsDistinctFromConflictAndUnresolved()
        {
            string legacy = PoseEditorWindow.DescribeLegacyAppliedUnknown();
            Assert.AreEqual(
                "This pose was applied using an older version. " +
                "The original applied rotation data is unavailable. " +
                "Apply and Reset have been blocked to protect " +
                "your existing edits. No changes were made.",
                legacy);
            StringAssert.DoesNotContain("edited after Apply", legacy);
            StringAssert.DoesNotContain("saved reference could not be resolved", legacy);
            Assert.AreEqual(legacy, PoseEditorWindow.DescribeApplyError("LEGACY_APPLIED_UNKNOWN"));
            StringAssert.Contains("edited after Apply", PoseEditorWindow.DescribeConflict("Head"));
        }

        [Test]
        public void DomainReloadEquivalentClearsTransientBusyState()
        {
            PrepareRuntimeFiles();
            window.SelectImage(Photo());
            SetWindowField("checking", true);
            SetWindowField("estimating", true);
            InvokeWindow("OnDisable");
            SetWindowField("checking", true);
            SetWindowField("estimating", true);
            InvokeWindow("OnEnable");
            window.CreateGUI();
            PrepareRuntimeFiles();
            window.SelectImage(Photo());
            Assert.IsFalse(window.IsChecking);
            Assert.IsFalse(window.IsEstimating);
            Assert.IsNull(GetWindowField("checkRun"));
            Assert.IsTrue(Root.Q<Button>("check").enabledSelf);
            Assert.IsTrue(Root.Q<Button>("estimate").enabledSelf);
            Assert.IsFalse(Root.Q<Button>("cancel").enabledSelf);
            Assert.IsFalse(Root.Q<Button>("apply").enabledSelf);
            Assert.IsFalse(Root.Q<Button>("reset").enabledSelf);
        }

        [Test]
        public void ReenableRestoresEstimateApplyResetAndCheck()
        {
            go = new GameObject("Root");
            var avatar = BuildHumanoid(go);
            try
            {
                var animator = go.AddComponent<Animator>();
                animator.avatar = avatar;
                PrepareRuntimeFiles();
                window.SelectAnimator(animator);
                window.SelectImage(Photo());
                InvokeWindow("OnDisable");
                SetWindowField("checking", true);
                InvokeWindow("OnEnable");
                window.CreateGUI();
                PrepareRuntimeFiles();
                window.SelectAnimator(animator);
                window.SelectImage(Photo());
                Assert.IsFalse(window.IsChecking);
                Assert.IsTrue(Root.Q<Button>("browse").enabledSelf);
                Assert.IsTrue(Root.Q<Button>("clear").enabledSelf);
                Assert.IsTrue(Root.Q<Button>("folder").enabledSelf);
                Assert.IsTrue(Root.Q<Button>("check").enabledSelf);
                Assert.IsTrue(Root.Q<Button>("estimate").enabledSelf);
                Assert.IsFalse(Root.Q<Button>("cancel").enabledSelf);
                Assert.IsFalse(Root.Q<Button>("apply").enabledSelf);
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        private void SetWindowField(string name, object value)
        {
            var field = typeof(PoseEditorWindow).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, name);
            field.SetValue(window, value);
        }

        private object GetWindowField(string name)
        {
            var field = typeof(PoseEditorWindow).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, name);
            return field.GetValue(window);
        }

        private void InvokeWindow(string name)
        {
            var method = typeof(PoseEditorWindow).GetMethod(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, name);
            method.Invoke(window, null);
        }
    }
}
