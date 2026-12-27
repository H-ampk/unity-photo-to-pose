using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Bone = UnityEngine.HumanBodyBones;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace PhotoToPose.Editor
{
    internal sealed class PoseEditorWindow : EditorWindow
    {
        private const string Asset = "Packages/com.h-ampk.photo-to-pose/Editor/Windows/PoseEditorWindow.";
        private const string Pref = "com.h-ampk.photo-to-pose.editor.v1.";
        private static readonly int[] TorsoLandmarks = { 11, 12, 23, 24 };

        [NonSerialized] private Texture2D texture;
        [NonSerialized] private Animator target;
        [NonSerialized] private PoseData pose;
        [NonSerialized] private readonly Dictionary<int, PoseRest> rests = new Dictionary<int, PoseRest>();
        private Image preview;
        private SkeletonOverlay skeleton;
        private Toggle showSkeleton;
        private ObjectField field;
        private VisualElement Root => rootVisualElement;
        [NonSerialized] private int estimateGeneration;
        [NonSerialized] private int checkGeneration;
        [NonSerialized] private bool estimating;
        [NonSerialized] private bool checking;
        [NonSerialized] private bool applied;
        [NonSerialized] private CancellationTokenSource checkRun;
        internal string ImagePath { get; private set; }
        internal string TestEstimatorScript { get; set; }
        internal IReadOnlyList<string> TestCheckArguments { get; set; }
        internal double TestTimeoutSeconds { get; set; } = PoseEstimator.DefaultTimeoutSeconds;
        internal double TestCheckTimeoutSeconds { get; set; } = 20;
        internal PoseData CurrentPose => pose;
        internal bool IsEstimating => estimating;
        internal bool IsChecking => checking;

        [MenuItem("Tools/Photo to Pose")]
        private static void Open()
        {
            var window = GetWindow<PoseEditorWindow>();
            window.Show();
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("Photo to Pose");
            minSize = new Vector2(300, 250);
            ResetTransientState();
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        public void CreateGUI()
        {
            InvalidateWork();
            ResetTransientState();
            ReleaseImage();
            pose = null;
            applied = false;
            Root.Clear();
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(Asset + "uxml");
            var styles = AssetDatabase.LoadAssetAtPath<StyleSheet>(Asset + "uss");
            if (!tree || !styles)
            {
                Root.Add(new Label("Photo to Pose UI assets unavailable."));
                return;
            }
            tree.CloneTree(Root);
            var scroll = Root.Q<ScrollView>();
            scroll.styleSheets.Add(styles);
            scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            var package = PackageInfo.FindForAssembly(typeof(PoseEditorWindow).Assembly);
            Root.Q<Label>("version").text = package == null ? "" : "v" + package.version;
            Root.Q("figure").generateVisualContent += DrawFigure;
            Icon("gear", "SettingsIcon").clicked += ShowSettings;
            var folder = Root.Q<Button>("folder");
            folder.generateVisualContent += DrawFolder;
            folder.clicked += Browse;
            Root.Q<Label>("filename").enableRichText = false;
            Root.Q("picture").style.backgroundImage = EditorGUIUtility.IconContent("Texture Icon").image as Texture2D;
            Root.Q<Button>("browse").clicked += Browse;
            Root.Q<Button>("clear").clicked += () => SelectImage(null);

            var drop = Root.Q("drop");
            preview = new Image { name = "preview", scaleMode = ScaleMode.ScaleToFit,
                pickingMode = PickingMode.Ignore };
            drop.Insert(0, preview);
            skeleton = new SkeletonOverlay(preview);
            drop.Insert(1, skeleton);
            showSkeleton = Root.Q<Toggle>("show-skeleton");
            showSkeleton.RegisterValueChangedCallback(e =>
                Visible("skeleton", e.newValue && skeleton.HasData));
            drop.RegisterCallback<GeometryChangedEvent>(ResizePreview);
            drop.RegisterCallback<DragUpdatedEvent>(e =>
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                drop.AddToClassList("drag");
                e.StopPropagation();
            });
            drop.RegisterCallback<DragLeaveEvent>(_ => drop.RemoveFromClassList("drag"));
            drop.RegisterCallback<DragPerformEvent>(e =>
            {
                drop.RemoveFromClassList("drag");
                var paths = DragAndDrop.paths;
                DragAndDrop.AcceptDrag();
                Drop(paths);
                e.StopPropagation();
            });
            SelectImage(null);

            field = Root.Q<ObjectField>("animator");
            field.objectType = typeof(Animator);
            field.SetValueWithoutNotify(target);
            field.RegisterValueChangedCallback(e => SelectAnimator(e.newValue as Animator));
            field.RegisterCallback<DragPerformEvent>(e =>
            {
                var objects = DragAndDrop.objectReferences;
                if (objects.Length != 1 || !(objects[0] is GameObject go)) return;
                DragAndDrop.AcceptDrag();
                SelectAnimator(go.GetComponent<Animator>(), true);
                e.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            SelectAnimator(target);

            Root.Q<Button>("estimate").clicked += () => { _ = EstimateAsync(); };
            Root.Q<Button>("cancel").clicked += Cancel;
            Root.Q<Button>("apply").clicked += Apply;
            Root.Q<Button>("reset").clicked += ResetPose;
            Root.Q<Button>("check").clicked += () => { _ = CheckEnvironmentAsync(); };
            Visible("progress", false);
            Visible("estimate-error", false);
            Visible("apply-status", false);
            BindPath("python", "Python Executable", "exe");
            BindPath("model", "Model File", "task");
            Root.Q<Button>("setup-link").clicked += ShowSettings;
            RefreshEnvironment();
            RefreshControls();
        }

        private Button Icon(string id, string icon)
        {
            var button = Root.Q<Button>(id);
            button.Add(new Image { image = EditorGUIUtility.IconContent(icon).image,
                pickingMode = PickingMode.Ignore });
            return button;
        }

        private static void DrawFolder(MeshGenerationContext context)
        {
            var pen = context.painter2D;
            pen.strokeColor = new Color32(128, 207, 255, 255);
            pen.lineWidth = 1.8f;
            pen.BeginPath();
            pen.MoveTo(new Vector2(4, 6));
            pen.LineTo(new Vector2(11, 6));
            pen.LineTo(new Vector2(14, 9));
            pen.LineTo(new Vector2(24, 9));
            pen.LineTo(new Vector2(24, 21));
            pen.LineTo(new Vector2(4, 21));
            pen.ClosePath();
            pen.Stroke();
        }

        private static void DrawFigure(MeshGenerationContext context)
        {
            var pen = context.painter2D;
            pen.strokeColor = pen.fillColor = new Color32(128, 207, 255, 255);
            pen.lineWidth = 2.6f;
            pen.lineCap = LineCap.Round;
            pen.BeginPath();
            pen.Arc(new Vector2(15, 5), 4, 0, 360);
            pen.Fill();
            pen.BeginPath();
            pen.MoveTo(new Vector2(4, 19));
            pen.LineTo(new Vector2(15, 12));
            pen.LineTo(new Vector2(26, 19));
            pen.MoveTo(new Vector2(15, 12));
            pen.LineTo(new Vector2(15, 23));
            pen.LineTo(new Vector2(6, 35));
            pen.MoveTo(new Vector2(15, 23));
            pen.LineTo(new Vector2(24, 35));
            pen.Stroke();
        }

        private void Visible(string id, bool show) =>
            Root.Q(id).style.display = show ? DisplayStyle.Flex : DisplayStyle.None;

        private void ResizePreview(GeometryChangedEvent e)
        {
            if (e.oldRect.width != e.newRect.width)
                Root.Q("drop").style.height = Mathf.Clamp(e.newRect.width * .68f, 240, 320);
        }

        private void Browse()
        {
            string path = EditorUtility.OpenFilePanelWithFilters("Reference Image", "",
                new[] { "PNG / JPEG", "png,jpg,jpeg" });
            if (!string.IsNullOrEmpty(path)) SelectImage(path);
        }

        internal void Drop(string[] paths)
        {
            if (paths.Length == 1) SelectImage(paths[0]);
            else SelectImage(null, "Drop one image at a time.");
        }

        internal void SelectImage(string path, string error = null)
        {
            InvalidateWork();
            ClearPose();
            ReleaseImage();
            if (!string.IsNullOrEmpty(path)) texture = PreviewLoader.Load(path, out error);
            if (texture)
            {
                ImagePath = path;
                preview.image = texture;
            }
            Visible("empty", !texture);
            Visible("file", texture);
            Root.Q<Label>("filename").text = texture ? Path.GetFileName(path) : "";
            Root.Q<Label>("image-error").text = error ?? "";
            Visible("image-error", error != null);
            Visible("estimate-error", false);
            Visible("apply-status", false);
            Visible("progress", false);
            RefreshEnvironment();
            RefreshControls();
        }

        // The caller must supply a response for the current image, or null on failure.
        internal bool TrySetPoseResponse(string json, out PoseData parsed, out string errorCode)
        {
            bool success = PoseEstimator.TryParse(json, out parsed, out errorCode);
            if (!success || !parsed.HasImageLandmarks)
            {
                SetImageLandmarks(null, null);
                return success;
            }

            var points = new Vector2[PoseData.LandmarkCount];
            var confidence = new float[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                var point = parsed.ImageLandmarks[i];
                points[i] = new Vector2(point.X, point.Y);
                confidence[i] = Mathf.Min(point.Visibility, point.Presence);
            }
            SetImageLandmarks(points, confidence);
            return true;
        }

        internal void SetImageLandmarks(Vector2[] points, float[] confidence)
        {
            bool available = skeleton.SetPoints(points, confidence);
            showSkeleton.SetEnabled(available);
            showSkeleton.SetValueWithoutNotify(available);
            Visible("skeleton", available);
        }

        private void ReleaseImage()
        {
            if (skeleton != null) SetImageLandmarks(null, null);
            if (preview != null) preview.image = null;
            if (texture) DestroyImmediate(texture);
            texture = null;
            ImagePath = null;
        }

        private void OnDisable()
        {
            InvalidateWork();
            ResetTransientState();
            Undo.undoRedoPerformed -= OnUndoRedo;
            ReleaseImage();
            target = null;
            field = null;
            pose = null;
            rests.Clear();
        }

        private void OnInspectorUpdate()
        {
            if (field != null && !ReferenceEquals(target, null)) SelectAnimator(target, true);
        }

        private void OnUndoRedo()
        {
            PruneRestCache();
            applied = target && PoseApplier.HasBaseline(target);
            Visible("apply-status", false);
            RefreshControls();
        }

        internal void SelectAnimator(Animator animator, bool expected = false)
        {
            var previous = target;
            target = animator ? animator : null;
            string message = expected ? "Animator not found" : "No avatar selected";
            if (target)
            {
                var scene = target.gameObject.scene;
                if (EditorUtility.IsPersistent(target) || !scene.IsValid() || !scene.isLoaded ||
                    UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(scene))
                {
                    target = null;
                    message = "Invalid Avatar";
                }
                else if (!target.avatar || !target.avatar.isValid) message = "Invalid Avatar";
                else if (!target.avatar.isHuman) message = "Humanoid required";
                else message = "Humanoid";
            }
            if (previous != target)
            {
                bool dropped = estimating || checking;
                InvalidateWork();
                applied = target && PoseApplier.HasBaseline(target);
                Visible("apply-status", false);
                if (dropped)
                {
                    ShowEstimateError(
                        "The target avatar changed, so the in-flight estimate was discarded. Choose Estimate Pose to try again.");
                    RefreshEnvironment();
                }
            }
            if (!ReferenceEquals(field.value, target)) field.SetValueWithoutNotify(target);
            var status = Root.Q<Label>("status");
            if (status.text != message)
            {
                status.text = message;
                bool valid = message == "Humanoid";
                bool empty = message == "No avatar selected";
                bool warning = message == "Humanoid required";
                var state = Root.Q("avatar-state");
                state.EnableInClassList("valid", valid);
                state.EnableInClassList("muted", empty);
                state.EnableInClassList("warning", warning);
                state.EnableInClassList("error", !valid && !empty && !warning);
                Visible("status-icon", !empty);
                Root.Q<Label>("status-icon").text = empty ? "" : valid ? "✓" : warning ? "!" : "×";
            }
            RefreshControls();
        }

        internal void ShowSettings()
        {
            var settings = Root.Q<Foldout>("settings");
            settings.value = true;
            var scroll = Root.Q<ScrollView>();
            scroll.schedule.Execute(() =>
            {
                scroll.ScrollTo(settings);
                MissingPath()?.Focus();
            }).ExecuteLater(50);
        }

        private void BindPath(string id, string title, string extension)
        {
            var input = Root.Q<TextField>(id);
            input.SetValueWithoutNotify(EditorPrefs.GetString(Pref + id, ""));
            input.RegisterValueChangedCallback(e =>
            {
                EditorPrefs.SetString(Pref + id, e.newValue);
                InvalidateWork();
                ClearPose();
                Visible("estimate-error", false);
                RefreshEnvironment();
                RefreshControls();
            });
            Root.Q<Button>(id + "-browse").clicked += () =>
            {
                string path = EditorUtility.OpenFilePanel(title, "", extension);
                if (!string.IsNullOrEmpty(path)) input.value = path;
            };
        }

        private TextField MissingPath()
        {
            var python = Root.Q<TextField>("python");
            if (string.IsNullOrWhiteSpace(python.value)) return python;
            var model = Root.Q<TextField>("model");
            return string.IsNullOrWhiteSpace(model.value) ? model : null;
        }

        internal void RefreshEnvironment()
        {
            bool missing = MissingPath() != null;
            Visible("setup-link", missing);
            Visible("environment", !missing);
            bool showingProgress = Root.Q("progress") != null &&
                Root.Q("progress").style.display == DisplayStyle.Flex;
            if (!missing && !estimating && !(checking && showingProgress))
            {
                var environment = Root.Q<Label>("environment");
                environment.text = RuntimePathsReady()
                    ? (pose != null
                        ? DescribeEstimatedEnvironment(pose)
                        : texture ? "Ready to estimate." : "Choose a PNG or JPEG, then estimate.")
                    : "Set an existing Python executable and model file.";
            }
        }

        internal async Task EstimateAsync()
        {
            if (estimating || checking) return;
            PruneRestCache();
            if (!TryValidateEstimateInputs(out var error))
            {
                FailEstimate(error);
                return;
            }

            estimating = true;
            applied = false;
            int generation = ++estimateGeneration;
            string image = ImagePath;
            string python = PythonPath();
            string model = ModelPath();
            ShowProgress("Estimating pose…");
            Visible("estimate-error", false);
            if (MissingPath() == null)
            {
                Root.Q<Label>("environment").text = "Estimating pose…";
                Visible("environment", true);
            }
            RefreshControls();

            PoseEstimateResult result;
            try
            {
                result = await PoseEstimator.EstimateAsync(
                    python, image, model,
                    timeoutSeconds: TestTimeoutSeconds > 0 ? TestTimeoutSeconds : PoseEstimator.DefaultTimeoutSeconds,
                    scriptPath: TestEstimatorScript);
            }
            catch (Exception)
            {
                result = PoseEstimateResult.Fail("PROCESS_ERROR", 0);
            }

            if (!this || generation != estimateGeneration) return;
            estimating = false;
            ShowProgress(null);

            if (result == null || result.Discarded || result.ErrorCode == "STALE")
            {
                RefreshControls();
                return;
            }
            if (result.ErrorCode == "CANCELLED")
            {
                RefreshControls();
                return;
            }
            if (!result.Success || result.Pose == null || !result.Pose.HasImageLandmarks)
            {
                FailEstimate(DescribeEstimateError(result.ErrorCode));
                return;
            }
            if (IsLowConfidence(result.Pose))
            {
                FailEstimate(DescribeEstimateError("LOW_CONFIDENCE"));
                return;
            }

            pose = result.Pose;
            ApplyOverlay(pose);
            Visible("estimate-error", false);
            ShowPartialConfidence(pose);
            RefreshEnvironment();
            RefreshControls();
        }

        internal void Cancel()
        {
            if (checking)
            {
                checkGeneration++;
                CancelCheckRun();
                ShowProgress(null);
                RefreshEnvironment();
                if (MissingPath() == null)
                    Root.Q<Label>("environment").text =
                        "Environment check cancelled. Choose Check Environment to try again.";
                RefreshControls();
                return;
            }
            if (!estimating) return;
            estimateGeneration++;
            estimating = false;
            PoseEstimator.CancelEstimate();
            ShowProgress(null);
            RefreshEnvironment();
            if (MissingPath() == null)
                Root.Q<Label>("environment").text = pose != null
                    ? "Estimation cancelled. The previous pose is unchanged."
                    : "Estimation cancelled. Choose Estimate Pose to try again.";
            RefreshControls();
        }

        internal void Apply()
        {
            if (estimating || checking || pose == null) return;
            PruneRestCache();
            if (!IsValidHumanoid(target))
            {
                ShowApplyStatus(DescribeApplyError("INVALID_HUMANOID"), true);
                RefreshControls();
                return;
            }
            if (IsLowConfidence(pose))
            {
                ShowApplyStatus(DescribeApplyError("LOW_CONFIDENCE"), true);
                RefreshControls();
                return;
            }
            ShowPartialConfidence(pose);
            if (!BoneMapper.TryMap(target, out var map, out var diagnostics))
            {
                ShowApplyStatus(DescribeMapError(diagnostics), true);
                RefreshControls();
                return;
            }
            if (!TryGetRest(target, map, out var rest))
            {
                ShowApplyStatus(DescribeRestFailure(), true);
                RefreshControls();
                return;
            }
            if (!PoseRetargeter.TrySolve(pose, map, rest, out var solution))
            {
                ShowApplyStatus(DescribeApplyError("SOLVE_FAILED"), true);
                RefreshControls();
                return;
            }
            if (!PoseApplier.TryApply(target, solution))
            {
                ShowApplyStatus(DescribeApplyFailure(), true);
                RefreshControls();
                return;
            }

            rests[target.GetInstanceID()] = rest;
            applied = true;
            ShowApplyStatus(DescribeSkipped(solution), false);
            RefreshControls();
        }

        internal void ResetPose()
        {
            if (!target || !PoseApplier.HasBaseline(target)) return;
            if (!PoseApplier.TryReset(target))
            {
                ShowApplyStatus(DescribeResetFailure(), true);
                RefreshControls();
                return;
            }
            rests.Remove(target.GetInstanceID());
            applied = false;
            ShowApplyStatus("Restored the pose from before the first Apply.", false);
            RefreshControls();
        }

        internal async Task CheckEnvironmentAsync()
        {
            if (estimating || checking) return;
            if (!TryValidateRuntimePaths(out var error))
            {
                ShowEstimateError(error);
                RefreshEnvironment();
                RefreshControls();
                return;
            }

            checking = true;
            int generation = ++checkGeneration;
            DisposeCheckRun();
            var cts = new CancellationTokenSource();
            checkRun = cts;
            string python = PythonPath();
            var arguments = TestCheckArguments ??
                new[] { "-c", "import mediapipe, PIL, sys; sys.stdout.write('ok')" };
            double timeout = TestCheckTimeoutSeconds > 0 ? TestCheckTimeoutSeconds : 20;
            ShowProgress("Checking Python environment…");
            RefreshControls();
            PythonRunResult run;
            try
            {
                try
                {
                    run = await PythonRunner.RunAsync(
                        python,
                        arguments,
                        TimeSpan.FromSeconds(timeout),
                        cts.Token);
                }
                catch (Exception)
                {
                    run = new PythonRunResult(PythonRunStatus.StartFailed, -1, "", 0);
                }

                if (!PythonRunner.IsMainThread)
                {
                    var resume = new TaskCompletionSource<bool>();
                    PythonRunner.Post(() => resume.TrySetResult(true));
                    await resume.Task;
                }
            }
            finally
            {
                if (checkRun == cts)
                {
                    checkRun = null;
                    checking = false;
                }
                try { cts.Dispose(); }
                catch (Exception) { }
            }

            if (!this) return;
            if (generation != checkGeneration)
            {
                RefreshControls();
                return;
            }
            checking = false;

            ShowProgress(null);
            if (run.Status == PythonRunStatus.Cancelled)
            {
                RefreshEnvironment();
                RefreshControls();
                return;
            }
            if (run.Status == PythonRunStatus.TimedOut)
            {
                ShowEstimateError("Environment check timed out. Try again, or check that Python can import MediaPipe.");
            }
            else if (run.Status != PythonRunStatus.Completed || run.ExitCode != 0 ||
                     (run.Stdout ?? "").Trim() != "ok")
            {
                ShowEstimateError("Python started, but MediaPipe or Pillow is missing. Use the Python 3.11 environment from Setup and try Check Environment again.");
            }
            else
            {
                Visible("estimate-error", false);
                Root.Q<Label>("environment").text = "Python, MediaPipe and the model path look ready.";
                Visible("environment", true);
            }
            RefreshControls();
        }

        private void FailEstimate(string message)
        {
            ClearPose();
            ShowEstimateError(message);
            RefreshEnvironment();
            RefreshControls();
        }

        private void ClearPose()
        {
            pose = null;
            applied = target && PoseApplier.HasBaseline(target);
            if (skeleton != null) SetImageLandmarks(null, null);
        }

        private void ApplyOverlay(PoseData data)
        {
            var points = new Vector2[PoseData.LandmarkCount];
            var confidence = new float[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                var point = data.ImageLandmarks[i];
                points[i] = new Vector2(point.X, point.Y);
                confidence[i] = Mathf.Min(point.Visibility, point.Presence);
            }
            SetImageLandmarks(points, confidence);
        }

        private bool TryGetRest(Animator animator, BoneMap map, out PoseRest rest)
        {
            rest = null;
            int id = animator.GetInstanceID();
            if (PoseApplier.HasBaseline(animator) &&
                rests.TryGetValue(id, out rest) && rest != null &&
                rest.BelongsTo(animator) && rest.Matches(map))
                return true;
            if (!PoseApplier.TryCaptureReferenceRest(animator, out rest) || rest == null)
                return false;
            rests[id] = rest;
            return rest.Matches(map);
        }

        private void InvalidateWork()
        {
            estimateGeneration++;
            checkGeneration++;
            estimating = false;
            CancelCheckRun();
            PoseEstimator.InvalidateEstimate();
            if (Root != null && Root.Q("progress") != null) ShowProgress(null);
        }

        private void ResetTransientState()
        {
            estimating = false;
            checking = false;
            DisposeCheckRun();
        }

        private void CancelCheckRun()
        {
            var run = checkRun;
            if (run == null) return;
            try { run.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private void DisposeCheckRun()
        {
            var run = checkRun;
            checkRun = null;
            if (run == null) return;
            try { run.Cancel(); }
            catch (ObjectDisposedException) { }
            try { run.Dispose(); }
            catch (Exception) { }
        }

        private void PruneRestCache()
        {
            if (rests.Count == 0) return;
            var stale = new List<int>();
            foreach (var pair in rests)
            {
                var animator = EditorUtility.InstanceIDToObject(pair.Key) as Animator;
                if (!animator || pair.Value == null || !pair.Value.BelongsTo(animator) ||
                    !PoseApplier.HasBaseline(animator))
                    stale.Add(pair.Key);
            }
            foreach (int id in stale) rests.Remove(id);
        }

        private void ShowProgress(string text)
        {
            bool show = !string.IsNullOrEmpty(text);
            Visible("progress", show);
            if (!show) return;
            Root.Q<Label>("progress-text").text = text;
            var bar = Root.Q<ProgressBar>("bar");
            bar.title = text;
            bar.value = 0;
        }

        private void ShowEstimateError(string message)
        {
            Root.Q<Label>("estimate-error").text = message ?? "";
            Visible("estimate-error", !string.IsNullOrEmpty(message));
        }

        private void ShowApplyStatus(string message, bool error)
        {
            var label = Root.Q<Label>("apply-status");
            label.text = message ?? "";
            label.EnableInClassList("error", error);
            label.EnableInClassList("muted", !error);
            Visible("apply-status", !string.IsNullOrEmpty(message));
        }

        private void RefreshControls()
        {
            if (Root.Q<Button>("estimate") == null) return;
            bool busy = estimating || checking;
            bool ready = InputsReady();
            bool humanoid = IsValidHumanoid(target);
            bool canReset = target && PoseApplier.HasBaseline(target);
            Root.Q<Button>("estimate").SetEnabled(!busy && ready);
            Root.Q<Button>("cancel").SetEnabled(estimating || checking);
            Root.Q<Button>("apply").SetEnabled(!busy && pose != null && humanoid);
            Root.Q<Button>("reset").SetEnabled(!busy && canReset);
            Root.Q<Button>("check").SetEnabled(!busy && MissingPath() == null);
            Root.Q<Button>("browse").SetEnabled(!estimating);
            Root.Q<Button>("clear").SetEnabled(!estimating && texture);
            Root.Q<Button>("folder").SetEnabled(!estimating);
        }

        private bool RuntimePathsReady() =>
            File.Exists(PythonPath()) && File.Exists(ModelPath()) &&
            File.Exists(EstimatorScriptPath());

        private bool InputsReady() =>
            texture && !string.IsNullOrEmpty(ImagePath) && File.Exists(ImagePath) &&
            RuntimePathsReady();

        private bool TryValidateEstimateInputs(out string error)
        {
            error = null;
            if (!texture || string.IsNullOrEmpty(ImagePath) || !File.Exists(ImagePath))
            {
                error = "Choose a PNG or JPEG image before estimating.";
                return false;
            }
            return TryValidateRuntimePaths(out error);
        }

        private bool TryValidateRuntimePaths(out string error)
        {
            error = null;
            string python = PythonPath();
            if (string.IsNullOrWhiteSpace(python))
            {
                error = DescribeEstimateError("PYTHON_MISSING");
                return false;
            }
            if (!File.Exists(python))
            {
                error = DescribeEstimateError("PYTHON_NOT_FOUND");
                return false;
            }
            string model = ModelPath();
            if (string.IsNullOrWhiteSpace(model))
            {
                error = DescribeEstimateError("MODEL_MISSING");
                return false;
            }
            if (!File.Exists(model))
            {
                error = DescribeEstimateError("MODEL_ERROR");
                return false;
            }
            string script = EstimatorScriptPath();
            if (string.IsNullOrEmpty(script) || !File.Exists(script))
            {
                error = "The estimator script is missing from the package. Reinstall Photo to Pose and try again.";
                return false;
            }
            return true;
        }

        private string EstimatorScriptPath() => PoseEstimator.ResolveEstimatorScript(TestEstimatorScript);
        private string PythonPath() => Root.Q<TextField>("python")?.value?.Trim() ?? "";
        private string ModelPath() => Root.Q<TextField>("model")?.value?.Trim() ?? "";

        private static bool IsValidHumanoid(Animator animator)
        {
            if (!animator) return false;
            var avatar = animator.avatar;
            if (!avatar || !avatar.isValid || !avatar.isHuman) return false;
            var scene = animator.gameObject.scene;
            return !EditorUtility.IsPersistent(animator) && scene.IsValid() && scene.isLoaded &&
                   !UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(scene);
        }

        private static bool IsLowConfidence(PoseData data)
        {
            foreach (int index in TorsoLandmarks)
            {
                var point = data.WorldLandmarks[index];
                if (Mathf.Min(point.Visibility, point.Presence) < PoseRetargeter.MinConfidence)
                    return true;
            }
            return false;
        }

        internal static string DescribeEstimateError(string code)
        {
            switch (code)
            {
                case "PYTHON_MISSING":
                    return "Python executable is not set. Open Settings and choose python.exe.";
                case "PYTHON_NOT_FOUND":
                case "PROCESS_ERROR":
                    return "Python could not be started. Check the executable path in Settings and try again.";
                case "MODEL_MISSING":
                    return "Model file is not set. Open Settings and choose the .task model.";
                case "MODEL_ERROR":
                    return "The model could not be loaded. Choose a valid .task file in Settings and try again.";
                case "INVALID_IMAGE":
                    return "The image could not be read for estimation. Choose a PNG or JPEG and try again.";
                case "NO_PERSON":
                    return "No person was detected. Use a photo with one clearly visible person and try again.";
                case "LOW_CONFIDENCE":
                    return "Torso confidence is too low. Use a photo where both shoulders and hips are clearly visible, then estimate again.";
                case "INVALID_HUMANOID":
                    return "Select a Humanoid avatar in the scene before applying the pose.";
                case "TIMEOUT":
                    return "Estimation timed out. Try again, or check that Python and the model can run.";
                case "INVALID_RESPONSE":
                    return "The estimator returned an invalid result. Check Python, the model, and try again.";
                case "CANCELLED":
                    return "Estimation was cancelled. Choose Estimate Pose to try again.";
                default:
                    return "Estimation failed. Check the image, Python path and model, then try again.";
            }
        }

        private static string DescribeMapError(IReadOnlyList<BoneDiagnostic> diagnostics)
        {
            if (diagnostics != null)
            {
                foreach (var item in diagnostics)
                {
                    if (item.IsWarning) continue;
                    if (item.Issue == BoneIssue.NotHumanoid || item.Issue == BoneIssue.MissingAvatar ||
                        item.Issue == BoneIssue.InvalidAvatar)
                        return DescribeApplyError("INVALID_HUMANOID");
                    if (item.Issue == BoneIssue.MissingRequiredBone && item.BoneId.HasValue)
                        return "The avatar is missing the required " + item.BoneId.Value +
                               " bone. Use a Humanoid with a complete body rig.";
                }
            }
            return "The selected avatar is not a valid scene Humanoid. Choose another Animator and try again.";
        }

        internal static string DescribeApplyError(string code)
        {
            switch (code)
            {
                case "LOW_CONFIDENCE":
                    return "Torso confidence is too low to apply. Estimate again with a clearer full-body photo.";
                case "INVALID_HUMANOID":
                    return "Select a Humanoid avatar in the scene before applying the pose.";
                case "REST_FAILED":
                    return "Could not rebuild the avatar rest pose. Reset the avatar or reselect a complete scene Humanoid, then try Apply again.";
                case "SOLVE_FAILED":
                    return "Could not compute rotations from the estimated pose. Estimate again, then Apply.";
                case "APPLY_FAILED":
                    return "Could not apply the pose. Confirm the avatar is a scene Humanoid and try again.";
                case "POSE_CONFLICT":
                    return "A bone was edited after Apply. Undo that edit or restore the applied rotation, then try again.";
                case "OVERRIDE_UNRESOLVED":
                    return DescribeUnresolvedOverrides();
                case "LEGACY_APPLIED_UNKNOWN":
                    return DescribeLegacyAppliedUnknown();
                default:
                    return "Could not apply the pose. Check the avatar and estimated pose, then try again.";
            }
        }

        private static string DescribeApplyFailure()
        {
            if (!string.IsNullOrEmpty(PoseApplier.LastConflict))
                return DescribeConflict(PoseApplier.LastConflict);
            if (PoseApplier.LastFailure == PoseApplier.UnresolvedOverrideCode)
                return DescribeUnresolvedOverrides();
            if (PoseApplier.LastFailure == PoseApplier.LegacyAppliedUnknownCode)
                return DescribeLegacyAppliedUnknown();
            return DescribeApplyError("APPLY_FAILED");
        }

        internal static string DescribeResetFailure()
        {
            if (!string.IsNullOrEmpty(PoseApplier.LastConflict))
                return DescribeConflict(PoseApplier.LastConflict);
            if (PoseApplier.LastFailure == PoseApplier.UnresolvedOverrideCode)
                return DescribeUnresolvedOverrides();
            if (PoseApplier.LastFailure == PoseApplier.LegacyAppliedUnknownCode)
                return DescribeLegacyAppliedUnknown();
            return "Could not reset the pose. Select the same scene Humanoid and try again.";
        }

        internal static string DescribeRestFailure()
        {
            if (PoseApplier.LastFailure == PoseApplier.UnresolvedOverrideCode)
                return DescribeUnresolvedOverrides();
            if (PoseApplier.LastFailure == PoseApplier.LegacyAppliedUnknownCode)
                return DescribeLegacyAppliedUnknown();
            return DescribeApplyError("REST_FAILED");
        }

        internal static string DescribeUnresolvedOverrides()
        {
            return "Unable to restore the original prefab overrides. " +
                   "The saved reference could not be resolved. No changes were made.";
        }

        internal static string DescribeLegacyAppliedUnknown()
        {
            return "This pose was applied using an older version. " +
                   "The original applied rotation data is unavailable. " +
                   "Apply and Reset have been blocked to protect " +
                   "your existing edits. No changes were made.";
        }

        internal static string DescribeConflict(string bones)
        {
            return "A bone was edited after Apply (" + bones +
                   "). Undo that edit or restore the applied rotation, then try again. The current values were kept.";
        }

        private void ShowPartialConfidence(PoseData data)
        {
            var parts = LowConfidenceParts(data);
            if (parts.Count == 0)
            {
                if (!applied) Visible("apply-status", false);
                return;
            }
            ShowApplyStatus(
                "Low confidence landmarks: " + string.Join(", ", parts) +
                ". Apply will skip those parts. Use a clearer photo if you need them.",
                false);
        }

        private static List<string> LowConfidenceParts(PoseData data)
        {
            var parts = new List<string>();
            if (data?.WorldLandmarks == null) return parts;
            void Add(string name, params int[] indexes)
            {
                foreach (int index in indexes)
                {
                    var point = data.WorldLandmarks[index];
                    if (Mathf.Min(point.Visibility, point.Presence) < PoseRetargeter.MinConfidence)
                    {
                        parts.Add(name);
                        return;
                    }
                }
            }

            bool ears = Ready(data, 7) && Ready(data, 8);
            bool eyes = Ready(data, 2) && Ready(data, 5);
            if (!Ready(data, 0) || (!ears && !eyes)) parts.Add("head");
            Add("left arm", 13, 15);
            Add("right arm", 14, 16);
            Add("left leg", 25, 27);
            Add("right leg", 26, 28);
            Add("left foot", 31);
            Add("right foot", 32);
            return parts;
        }

        private static bool Ready(PoseData data, int index)
        {
            var point = data.WorldLandmarks[index];
            return Mathf.Min(point.Visibility, point.Presence) >= PoseRetargeter.MinConfidence;
        }

        private static string DescribeEstimatedEnvironment(PoseData data)
        {
            var parts = LowConfidenceParts(data);
            if (parts.Count == 0) return "Pose estimated. Apply writes to the avatar.";
            return "Pose estimated. Some landmarks have low confidence: " +
                   string.Join(", ", parts) + ". Apply writes the reliable parts.";
        }

        private static string DescribeSkipped(PoseSolution solution)
        {
            var builder = new StringBuilder("Pose applied.");
            bool any = false;
            foreach (var id in solution.Skipped)
            {
                if (id == Bone.LeftHand || id == Bone.RightHand) continue;
                if (!any)
                {
                    builder.Append(" Skipped:");
                    any = true;
                }
                else builder.Append(',');
                builder.Append(' ').Append(id).Append(" (");
                builder.Append(solution.TryGetSkipReason(id, out var reason)
                    ? DescribeSkip(reason)
                    : "not applied");
                builder.Append(')');
            }
            if (!any) builder.Append(" Hands, fingers and facial blend shapes were left unchanged.");
            return builder.ToString();
        }

        private static string DescribeSkip(PoseSkipReason reason)
        {
            switch (reason)
            {
                case PoseSkipReason.MissingBone: return "optional bone missing";
                case PoseSkipReason.LowConfidence: return "low confidence";
                case PoseSkipReason.InvalidDirection: return "unusable landmark direction";
                case PoseSkipReason.SolveFailed: return "rotation could not be solved";
                case PoseSkipReason.Unsupported: return "not supported in this version";
                default: return "not applied";
            }
        }
    }
}
