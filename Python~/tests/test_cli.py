import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from PIL import Image

CLI = Path(__file__).resolve().parents[1] / "estimate_pose.py"


class CliArguments(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.image = str(Path(folder.name) / "private image.png")
        Image.new("RGB", (32, 32)).save(self.image)

    def check_error(self, code, *args, version=1):
        proc = subprocess.run(
            [sys.executable, CLI, *args], capture_output=True, timeout=30
        )
        self.assertNotEqual(proc.returncode, 0)
        self.assertFalse(proc.stderr, "Unexpected CLI diagnostics")
        self.assertEqual(json.loads(proc.stdout.decode("utf-8")),
                         {"schemaVersion": version, "errorCode": code})

    def test_invalid_schema(self):
        for values in ([], ["3"], ["2.0"], [""], ["2", "--schema-version", "1"]):
            self.check_error("INVALID_IMAGE", "--image", self.image, "--schema-version", *values)

    def test_v2_arguments(self):
        self.check_error("MODEL_ERROR", "--image", self.image, "--schema-version", "2", version=2)
        self.check_error("INVALID_IMAGE", "--schema-version", "2", "--other", version=2)

    def test_missing_image(self):
        self.check_error("INVALID_IMAGE", "--model", "private.task")

    def test_valueless_image(self):
        self.check_error("INVALID_IMAGE", "--image", "--model", "private.task")

    def test_empty_image(self):
        self.check_error("INVALID_IMAGE", "--image", "", "--model", "private.task")

    def test_missing_model(self):
        self.check_error("MODEL_ERROR", "--image", self.image)

    def test_valueless_model(self):
        self.check_error("MODEL_ERROR", "--image", self.image, "--model")

    def test_empty_model(self):
        self.check_error("MODEL_ERROR", "--image", self.image, "--model", "")

    def test_missing_both(self):
        self.check_error("INVALID_IMAGE")

    def test_unknown_argument(self):
        self.check_error("INVALID_IMAGE", "--image", self.image, "--model",
                         "private.task", "--private-option", "private-value")
