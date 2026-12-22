"""Local CPU pose estimation. See Documentation~/PoseSchema.md."""

import argparse
import json
import math
from pathlib import Path
import struct
import sys
import warnings

import numpy as np
from PIL import Image, ImageOps


FLOAT_MAX = (2**24 - 1) * 2**104


def load_image(path):
    with warnings.catch_warnings():
        warnings.simplefilter("error", Image.DecompressionBombWarning)
        warnings.simplefilter("ignore", UserWarning)
        with Image.open(path, formats=("PNG", "JPEG")) as source:
            return np.array(ImageOps.exif_transpose(source).convert("RGB"))


def create_detector(path):
    import mediapipe as mp

    options = mp.tasks.vision.PoseLandmarkerOptions(
        base_options=mp.tasks.BaseOptions(
            model_asset_buffer=Path(path).read_bytes(),
            delegate=mp.tasks.BaseOptions.Delegate.CPU,
        ),
        running_mode=mp.tasks.vision.RunningMode.IMAGE,
        num_poses=1,
    )
    return mp.tasks.vision.PoseLandmarker.create_from_options(options)


def detect(rgb, model):
    import mediapipe as mp

    image = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)
    with create_detector(model) as detector:
        return detector.detect(image).pose_world_landmarks


def validate_point(point):
    result = {}
    for name in ("x", "y", "z", "visibility", "presence"):
        value = getattr(point, name)
        if type(value) not in (float, int) or not math.isfinite(value):
            raise ValueError(name)
        if name in ("visibility", "presence") and not 0 <= value <= 1:
            raise ValueError(name)
        # Match Unity's range check and reject nonzero values rounded to zero.
        if abs(value) > FLOAT_MAX:
            raise ValueError(name)
        if value and struct.unpack("f", struct.pack("f", value))[0] == 0:
            raise ValueError(name)
        result[name] = int(value) if abs(value) == FLOAT_MAX else value
    return result


def failure(code):
    return {"schemaVersion": 1, "errorCode": code}


def estimate(image, model):
    # Never forward exceptions containing input paths to the caller.
    try:
        rgb = load_image(image)
    except Exception:
        return failure("INVALID_IMAGE")

    try:
        poses = detect(rgb, model)
        if poses == []:
            return failure("NO_PERSON")
        if len(poses) != 1 or len(poses[0]) != 33:
            return failure("MODEL_ERROR")
        points = [validate_point(point) for point in poses[0]]
        return {"schemaVersion": 1, "worldLandmarks": points}
    except Exception:
        return failure("MODEL_ERROR")


class Parser(argparse.ArgumentParser):
    def error(self, message):
        # argparse diagnostics may echo private arguments.
        raise ValueError


def parse_request():
    parser = Parser(allow_abbrev=False)
    # Let us classify missing values without inspecting argparse diagnostics.
    parser.add_argument("--image", nargs="?")
    parser.add_argument("--model", nargs="?")
    try:
        args = parser.parse_args()
    except ValueError:
        # Preserve the v1 fallback for unknown arguments.
        return failure("INVALID_IMAGE")
    if not args.image:
        return failure("INVALID_IMAGE")
    if not args.model:
        return failure("MODEL_ERROR")
    return estimate(args.image, args.model)


def main():
    response = parse_request()
    payload = json.dumps(response, allow_nan=False)
    sys.stdout.buffer.write((payload + "\n").encode("utf-8"))
    return int("errorCode" in response)


if __name__ == "__main__":
    sys.exit(main())
