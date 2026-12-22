using UnityEngine;
using UnityEngine.UIElements;

namespace PhotoToPose.Editor
{
    // Coordinates are relative to the upright image, with (0,0) at its top left.
    internal sealed class SkeletonOverlay : VisualElement
    {
        // MediaPipe 0.10.21 python/solutions/pose_connections.py POSE_CONNECTIONS.
        private static readonly (int a, int b)[] Connections =
        {
            (0,1), (1,2), (2,3), (3,7), (0,4), (4,5), (5,6), (6,8), (9,10),
            (11,12), (11,13), (13,15), (15,17), (15,19), (15,21), (17,19),
            (12,14), (14,16), (16,18), (16,20), (16,22), (18,20),
            (11,23), (12,24), (23,24), (23,25), (24,26), (25,27), (26,28),
            (27,29), (28,30), (29,31), (30,32), (27,31), (28,32)
        };

        private readonly Vector2[] normalized = new Vector2[33];
        private readonly Vector2[] positions = new Vector2[33];
        private readonly bool[] visiblePoints = new bool[33];
        private readonly VisualElement canvas;
        private readonly Image preview;
        internal bool HasData { get; private set; }
        internal bool IsPointVisible(int index) => HasData && visiblePoints[index];

        internal SkeletonOverlay(Image image)
        {
            preview = image;
            name = "skeleton";
            pickingMode = PickingMode.Ignore;
            style.position = Position.Absolute;
            style.overflow = Overflow.Hidden;
            canvas = new VisualElement { pickingMode = PickingMode.Ignore };
            canvas.style.flexGrow = 1;
            canvas.generateVisualContent += Draw;
            Add(canvas);
            preview.RegisterCallback<GeometryChangedEvent>(_ => Resize());
        }

        internal static Rect Fit(Rect area, float width, float height)
        {
            if (width <= 0 || height <= 0) return Rect.zero;
            float scale = Mathf.Min(area.width / width, area.height / height);
            var size = new Vector2(width, height) * scale;
            return new Rect(area.center - size * .5f, size);
        }

        private void Resize()
        {
            if (!HasData) return;
            var texture = preview.image;
            var bounds = Fit(preview.layout, texture.width, texture.height);
            style.left = bounds.x;
            style.top = bounds.y;
            style.width = bounds.width;
            style.height = bounds.height;
        }

        internal bool SetPoints(Vector2[] points, float[] confidence)
        {
            HasData = false;
            if (!preview.image || points == null || points.Length != 33 ||
                confidence == null || confidence.Length != 33) return false;

            for (int i = 0; i < normalized.Length; i++)
            {
                var p = points[i];
                float score = confidence[i];
                if (!float.IsFinite(p.x) || !float.IsFinite(p.y) ||
                    !float.IsFinite(score) || score < 0 || score > 1) return false;
                normalized[i] = p;
                visiblePoints[i] = score >= .5f && p.x >= 0 && p.x <= 1 && p.y >= 0 && p.y <= 1;
            }
            HasData = true;
            Resize();
            canvas.MarkDirtyRepaint();
            return true;
        }

        private void Draw(MeshGenerationContext context)
        {
            if (!HasData) return;
            var area = canvas.contentRect;
            for (int i = 0; i < positions.Length; i++)
                positions[i] = Rect.NormalizedToPoint(area, normalized[i]);

            var pen = context.painter2D;
            pen.strokeColor = new Color32(255, 255, 255, 224);
            pen.lineWidth = 1.8f;
            pen.BeginPath();
            foreach (var (a, b) in Connections)
            {
                if (!IsPointVisible(a) || !IsPointVisible(b)) continue;
                pen.MoveTo(positions[a]);
                pen.LineTo(positions[b]);
            }
            pen.Stroke();

            pen.strokeColor = new Color32(20, 30, 40, 235);
            pen.lineWidth = 1.2f;
            pen.fillColor = new Color32(128, 207, 255, 255);
            for (int i = 0; i < positions.Length; i++)
            {
                if (!IsPointVisible(i)) continue;
                pen.BeginPath();
                pen.Arc(positions[i], 3.5f, 0, 360);
                pen.Fill();
                pen.Stroke();
            }
        }
    }
}
