using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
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
        private int estimateGeneration;
        private int checkGeneration;
        private bool estimating;
        private bool checking;
        private bool applied;
        internal string ImagePath { get; private set; }
        internal string TestEstimatorScript { get; set; }
        internal double TestTimeoutSeconds { get; set; } = PoseEstimator.DefaultTimeoutSeconds;
        internal PoseData CurrentPose => pose;
        internal bool IsEstimating => estimating;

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
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        public void CreateGUI()
        {
            InvalidateWork();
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
            Visible("progress", false);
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
            applied = target && PoseApplier.HasBaseline(target);
            if (target && !PoseApplier.HasBaseline(target))
                rests.Remove(target.GetInstanceID());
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
                InvalidateWork();
                applied = target && PoseApplier.HasBaseline(target);
                Visible("apply-status", false);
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
            if (!missing && !estimating)
            {
                var environment = Root.Q<Label>("environment");
                environment.text = RuntimePathsReady()
                    ? (pose != null
                        ? "Pose estimated. Apply writes to the avatar."
                        : texture ? "Ready to estimate." : "Choose a PNG or JPEG, then estimate.")
                    : "Set an existing Python executable and model file.";
            }
        }

        internal async Task EstimateAsync()
        {
            if (estimating || checking) return;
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
            RefreshEnvironment();
            RefreshControls();
        }

        internal void Cancel()
        {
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
            if (estimating || pose == null) return;
            if (!IsValidHumanoid(target))
            {
                ShowApplyStatus(DescribeEstimateError("INVALID_HUMANOID"), true);
                RefreshControls();
                return;
            }
            if (!BoneMapper.TryMap(target, out var map, out var diagnostics))
            {
                ShowApplyStatus(DescribeMapError(diagnostics), true);
                RefreshControls();
                return;
            }
            if (!TryGetRest(target, map, out var rest) ||
                !PoseRetargeter.TrySolve(pose, map, rest, out var solution))
            {
                ShowApplyStatus(DescribeEstimateError("LOW_CONFIDENCE"), true);
                RefreshControls();
                return;
            }
            if (!PoseApplier.TryApply(target, solution))
            {
                ShowApplyStatus("Could not apply the pose. Confirm the avatar is a scene Humanoid and try again.", true);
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
                ShowApplyStatus("Could not reset the pose. Select the same scene Humanoid and try again.", true);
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
            ShowProgress("Checking Python environment…");
            RefreshControls();
            PythonRunResult run;
            try
            {
                run = await PythonRunner.RunAsync(
                    PythonPath(),
                    new[] { "-c", "import mediapipe, PIL, sys; sys.stdout.write('ok')" },
                    TimeSpan.FromSeconds(20),
                    default);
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
            if (!this || generation != checkGeneration) return;
            checking = false;
            ShowProgress(null);
            if (run.Status == PythonRunStatus.Cancelled)
            {
                RefreshControls();
                return;
            }
            if (run.Status == PythonRunStatus.TimedOut)
            {
                ShowEstimateError(DescribeEstimateError("TIMEOUT"));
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
            checking = false;
            PoseEstimator.InvalidateEstimate();
            if (Root != null && Root.Q("progress") != null) ShowProgress(null);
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
            Root.Q<Button>("cancel").SetEnabled(estimating);
            Root.Q<Button>("apply").SetEnabled(!busy && pose != null && humanoid);
            Root.Q<Button>("reset").SetEnabled(!busy && canReset);
            Root.Q<Button>("check").SetEnabled(!busy && MissingPath() == null);
            Root.Q<Button>("browse").SetEnabled(!estimating);
            Root.Q<Button>("clear").SetEnabled(!estimating && texture);
            Root.Q<Button>("folder").SetEnabled(!estimating);
        }

        private bool RuntimePathsReady() =>
            File.Exists(PythonPath()) && File.Exists(ModelPath()) &&
            File.Exists(TestEstimatorScript ?? PoseEstimator.ResolveEstimatorScript());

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
            string script = TestEstimatorScript ?? PoseEstimator.ResolveEstimatorScript();
            if (string.IsNullOrEmpty(script) || !File.Exists(script))
            {
                error = "The estimator script is missing from the package. Reinstall Photo to Pose and try again.";
                return false;
            }
            return true;
        }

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
                    return "Pose confidence is too low. Use a clearer full-body photo and estimate again.";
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
                        return DescribeEstimateError("INVALID_HUMANOID");
                    if (item.Issue == BoneIssue.MissingRequiredBone && item.BoneId.HasValue)
                        return "The avatar is missing the required " + item.BoneId.Value +
                               " bone. Use a Humanoid with a complete body rig.";
                }
            }
            return "The selected avatar is not a valid scene Humanoid. Choose another Animator and try again.";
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
