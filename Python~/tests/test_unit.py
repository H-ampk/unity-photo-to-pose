from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import estimate_pose as pose


class Unit(unittest.TestCase):
    def setUp(self):
        self.point = SimpleNamespace(x=-1.25, y=0, z=1, visibility=0, presence=1)
        self.points = [self.point] * 33

    def run_result(self, result):
        with patch.object(pose, "load_image"), patch.object(
            pose, "detect", return_value=SimpleNamespace(pose_world_landmarks=result)
        ):
            return pose.estimate("image", "model")

    def test_order(self):
        points = [SimpleNamespace(**vars(self.point)) for _ in range(33)]
        for i, point in enumerate(points):
            point.x = i
        self.assertEqual(self.run_result([points])["worldLandmarks"],
                         [vars(p) for p in points])

    def test_count(self):
        for result in ([self.points[:-1]], [self.points * 2], [self.points] * 2):
            self.assertEqual(self.run_result(result)["errorCode"], "MODEL_ERROR")

    def test_numbers(self):
        for field, value in [
            ("x", float("nan")), ("y", float("inf")), ("z", -1e39),
            ("x", 1e-50), ("visibility", -0.01), ("presence", 1.01),
            ("presence", None), ("x", True), ("z", "0"),
        ]:
            with self.subTest(field=field, value=value), patch.object(self.point, field, value):
                self.assertEqual(self.run_result([self.points])["errorCode"], "MODEL_ERROR")

    def test_missing(self):
        del self.point.presence
        self.assertEqual(self.run_result([self.points])["errorCode"], "MODEL_ERROR")

    def test_exception(self):
        with patch.object(pose, "load_image"), patch.object(
            pose, "detect", side_effect=RuntimeError("private")
        ):
            self.assertEqual(pose.estimate("a", "b"), pose.failure("MODEL_ERROR"))

    def test_rotation_and_rgb(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "gray.jpg"
            exif = Image.Exif()
            exif[274] = 6
            Image.new("L", (12, 24)).save(path, exif=exif)
            self.assertEqual(pose.load_image(path).shape, (12, 24, 3))
