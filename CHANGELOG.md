# Changelog

## Unreleased

- Added UPM scaffolding, bilingual documentation and the MVP plan.
- Added Humanoid bone mapping validation.
- Added PoseRetargeter to convert world landmarks into local Humanoid rotations.
- Added PoseApplier to write solved Humanoid rotations with Undo and Reset.
- Separated Neck and Head retargeting, and solved Foot when Toes are unmapped.
- Used live skipped-parent and unmapped-intermediate rotations when converting child locals, and replaced six-axis Foot fallback with a continuous rest-forward direction.
- Added PythonRunner and PoseEstimator process execution for schema v2 inference without blocking the Editor.
- Bounded PythonRunner output, closed process start and shutdown races, and discarded cancelled results before main-thread delivery.
- Connected Estimate, Apply, Reset and Cancel in the Photo to Pose window, including overlay preview, Undo and per-avatar baselines.
- Cancelled environment checks with the window, rebuilt applied rest poses without writing Transforms, and separated apply errors, image-state labels, undo status and partial landmark confidence.
- Resolved a blank estimator script path to the packaged estimate_pose.py for validation and inference.
- Cleared environment-check busy state after Domain Reload and kept later checks from being overwritten by stale completions.
- Rebuilt rest-pose world positions from parent matrices so non-uniform scale and rotation stay consistent on re-Apply.
- Restored Prefab overrides added by Apply when Reset returns the pose, kept existing overrides, and refused to overwrite bones edited after Apply.
- Captured each bone's Prefab overrides immediately before that bone's first write, so a later Apply cannot drop a manual override on a previously skipped bone.
- Detected manual rotation conflicts at the 0.05 degree threshold without relying on Quaternion.Angle.
- Preserved unresolved Prefab override records across SessionState reload, SyncPayload, and Undo / Redo so Reset cannot treat a broken reference as an empty override list.
- Kept per-avatar baselines when a bone or override reference cannot be resolved, and retried those saved references before Apply or Reset.
- Tracked living avatars across GlobalObjectId changes so a scene save or move cannot replace an existing baseline with the applied pose.
- Distinguished legacy avatar-wide SessionState overrides from per-bone records, and restored only each bone's rotation and Euler hint overrides after references recovered.
- Allowed Apply and Reset on Humanoid bones that were added to a Prefab instance, while still blocking unresolved Prefab source bones.
- Blocked Apply and Reset for legacy SessionState records that do not contain the last applied rotations, without treating the original baseline as a manual edit conflict.
- Blocked re-Apply when a recorded Prefab bone loses its source after the first Apply, including empty override records.
