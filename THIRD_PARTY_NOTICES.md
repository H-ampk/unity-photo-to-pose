# Third-party review

No external libraries, weights or runtimes are bundled. MIT covers this project's own files.

- [MediaPipe source](https://github.com/google-ai-edge/mediapipe/blob/master/LICENSE) and [OpenCV 4.5.0+](https://opencv.org/license/) use Apache-2.0. OpenCV is optional. Before redistribution include the [license](https://www.apache.org/licenses/LICENSE-2.0), retain applicable notices, identify modified files and reproduce relevant NOTICE contents where provided. Review the exact wheel, native binaries and transitive licenses separately.
- [Pose Landmarker models](https://developers.google.com/edge/mediapipe/solutions/vision/pose_landmarker) and future hand models require artifact-specific review. Redistribution permission for the exact .task bundles remains unverified. Keep weights outside Git and BOOTH packages. Record source URL, version, checksum, attribution and distribution terms before bundling.
- Use an external Python installation. Review the [Python license](https://docs.python.org/3/license.html) and bundled components if shipping an interpreter.
