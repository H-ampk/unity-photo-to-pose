import json
import math
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from PIL import Image

CLI = Path(__file__).resolve().parents[1] / "estimate_pose.py"


@unittest.skipUnless(os.getenv("POSE_IMAGE") and os.getenv("POSE_MODEL"),
                     "Set POSE_IMAGE and POSE_MODEL for real inference")
class Integration(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="姿勢 test ")
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.model = Path(os.environ["POSE_MODEL"]).resolve()
        self.photo = Path(os.environ["POSE_IMAGE"]).resolve()

    def check_cli(self, image, error=None, model=None, version=None):
        options = [] if version is None else ["--schema-version", str(version)]
        expected = 1 if version is None else version
        proc = subprocess.run(
            [sys.executable, CLI, "--image", image, "--model", model or self.model, *options],
            cwd=self.root, capture_output=True, timeout=60,
        )
        self.assertFalse(Path(image).name.encode() in proc.stderr)
        data = json.loads(proc.stdout.decode("utf-8"))
        self.assertEqual(proc.returncode == 0, error is None)
        if error:
            self.assertEqual(data, {"schemaVersion": expected, "errorCode": error})
            return
        keys = {"schemaVersion", "worldLandmarks"}
        if expected == 2:
            keys.add("imageLandmarks")
            self.assertEqual(len(data["imageLandmarks"]), 33)
            for point in data["imageLandmarks"]:
                self.assertEqual(set(point), {"x", "y", "visibility", "presence"})
                self.assertTrue(all(math.isfinite(v) for v in point.values()))
                for key in ("visibility", "presence"):
                    self.assertTrue(0 <= point[key] <= 1)
        self.assertEqual(set(data), keys)
        self.assertEqual(data["schemaVersion"], expected)
        self.assertEqual(len(data["worldLandmarks"]), 33)
        for point in data["worldLandmarks"]:
            self.assertEqual(set(point), {"x", "y", "z", "visibility", "presence"})
            for value in point.values():
                self.assertTrue(math.isfinite(value) and abs(value) <= 3.40282347e38)
            for key in ("visibility", "presence"):
                self.assertTrue(0 <= point[key] <= 1)

    def test_jpeg(self):
        self.check_cli(self.photo)

    def test_explicit_versions(self):
        for version in (1, 2):
            self.check_cli(self.photo, version=version)

    def test_v2_png_and_exif(self):
        with Image.open(self.photo) as image:
            image.save(self.root / "画像 2.png")
            exif = Image.Exif()
            exif[274] = 6
            image.transpose(Image.Transpose.ROTATE_90).save(self.root / "回転 2.jpg", exif=exif)
        self.check_cli("画像 2.png", version=2)
        self.check_cli("回転 2.jpg", version=2)

    def test_v2_errors(self):
        Image.new("RGB", (256, 256)).save(self.root / "blank.png")
        self.check_cli("blank.png", "NO_PERSON", version=2)
        self.check_cli(self.photo, "MODEL_ERROR", "missing.task", version=2)
        self.check_cli("missing.png", "INVALID_IMAGE", version=2)

    def test_png(self):
        with Image.open(self.photo) as image:
            image.save(self.root / "画像 1.png")
        self.check_cli("画像 1.png")

    def test_exif(self):
        with Image.open(self.photo) as image:
            exif = Image.Exif()
            exif[274] = 6
            image.transpose(Image.Transpose.ROTATE_90).save(
                self.root / "回転.jpg", exif=exif
            )
        self.check_cli("回転.jpg")

    def test_blank(self):
        Image.new("RGB", (256, 256)).save(self.root / "blank.png")
        self.check_cli("blank.png", "NO_PERSON")

    def test_bad_images(self):
        (self.root / "bad.jpg").write_bytes(b"bad")
        Image.new("RGB", (32, 32)).save(self.root / "bad.bmp")
        for name in ("missing.jpg", "bad.jpg", "bad.bmp"):
            with self.subTest(name=name):
                self.check_cli(name, "INVALID_IMAGE")

    def test_bad_models(self):
        (self.root / "bad.task").write_bytes(b"bad")
        for name in ("missing.task", "bad.task"):
            with self.subTest(name=name):
                self.check_cli(self.photo, "MODEL_ERROR", name)
