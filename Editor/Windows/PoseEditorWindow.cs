using System;
using System.IO;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace PhotoToPose.Editor
{
    internal sealed class PoseEditorWindow : EditorWindow
    {
        private const string Asset = "Packages/com.h-ampk.photo-to-pose/Editor/Windows/PoseEditorWindow.";
        private const string Pref = "com.h-ampk.photo-to-pose.editor.v1.";
        [NonSerialized] private Texture2D texture;
        [NonSerialized] private Animator target;
        private Image preview;
        private SkeletonOverlay skeleton;
        private Toggle showSkeleton;
        private ObjectField field;
        private VisualElement Root => rootVisualElement;
        internal string ImagePath { get; private set; }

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
        }

        public void CreateGUI()
        {
            ReleaseImage();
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

            foreach (string id in new[] { "estimate", "apply", "reset", "cancel", "check" })
                Root.Q<Button>(id).SetEnabled(false);
            Visible("progress", false);
            Visible("estimate-error", false);
            BindPath("python", "Python Executable", "exe");
            BindPath("model", "Model File", "task");
            Root.Q<Button>("setup-link").clicked += ShowSettings;
            RefreshEnvironment();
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
        }

        // The caller must supply a response for the current image, or null on failure.
        internal bool TrySetPoseResponse(string json, out PoseData pose, out string errorCode)
        {
            bool success = PoseEstimator.TryParse(json, out pose, out errorCode);
            if (!success || !pose.HasImageLandmarks)
            {
                SetImageLandmarks(null, null);
                return success;
            }

            var points = new Vector2[PoseData.LandmarkCount];
            var confidence = new float[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                var point = pose.ImageLandmarks[i];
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
            ReleaseImage();
            target = null;
            field = null;
        }

        private void OnInspectorUpdate()
        {
            if (field != null && !ReferenceEquals(target, null)) SelectAnimator(target, true);
        }

        internal void SelectAnimator(Animator animator, bool expected = false)
        {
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
            if (!ReferenceEquals(field.value, target)) field.SetValueWithoutNotify(target);
            var status = Root.Q<Label>("status");
            if (status.text == message) return;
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
                RefreshEnvironment();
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
        }
    }
}
