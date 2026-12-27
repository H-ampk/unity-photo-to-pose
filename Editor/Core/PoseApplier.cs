using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;
using Object = UnityEngine.Object;

namespace PhotoToPose.Editor
{
    // Writes solved local rotations onto a scene Humanoid. Does not keep overwriting after Apply.
    // PoseRest is the retargeting reference. The reset baseline is a separate per-avatar snapshot
    // of local rotations and Prefab overrides taken immediately before each bone's first write.
    [InitializeOnLoad]
    internal static class PoseApplier
    {
        internal const string ApplyUndoName = "Apply Pose";
        internal const string ResetUndoName = "Reset Pose";
        internal const string ConflictCode = "POSE_CONFLICT";
        internal const string UnresolvedOverrideCode = "OVERRIDE_UNRESOLVED";
        internal const string LegacyAppliedUnknownCode = "LEGACY_APPLIED_UNKNOWN";
        private const string SessionKey = "PhotoToPose.PoseApplier.Baselines.v1";
        private const double ConflictAngle = .05;

        // Parent-to-child. Hands and fingers are never written.
        private static readonly Bone[] Order =
        {
            Bone.Hips, Bone.Spine, Bone.Chest, Bone.UpperChest, Bone.Neck, Bone.Head,
            Bone.LeftShoulder, Bone.LeftUpperArm, Bone.LeftLowerArm,
            Bone.RightShoulder, Bone.RightUpperArm, Bone.RightLowerArm,
            Bone.LeftUpperLeg, Bone.LeftLowerLeg, Bone.LeftFoot, Bone.LeftToes,
            Bone.RightUpperLeg, Bone.RightLowerLeg, Bone.RightFoot, Bone.RightToes
        };

        private static readonly HashSet<Bone> Allowed = new HashSet<Bone>(Order);
        private static PoseApplierStore store;

        static PoseApplier()
        {
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.delayCall += RestoreSession;
        }

        internal static string LastConflict { get; private set; }
        internal static string LastFailure { get; private set; }

        internal static bool HasBaseline(Animator animator)
        {
            Prune();
            return TryFind(animator, out _) || HasAmbiguousIdentity(animator);
        }

        internal static BaselineState GetState(Animator animator)
        {
            Prune();
            if (HasAmbiguousIdentity(animator)) return BaselineState.Unresolved;
            if (!TryFind(animator, out var baseline)) return BaselineState.Empty;
            if (IsUnresolved(baseline) || !CanRestoreOverrides(animator, baseline))
                return BaselineState.Unresolved;
            if (baseline.appliedUnknown) return BaselineState.Legacy;
            if (HasConflict(animator)) return BaselineState.Conflict;
            return BaselineState.Active;
        }

        // Capture the retargeting rest pose. After Apply, rebuild PoseRest in memory from
        // the Reset baseline and the live hierarchy. Do not write Transforms, Undo, dirty
        // the scene, or treat the Reset baseline as a PoseRest.
        internal static bool TryCaptureReferenceRest(Animator animator, out PoseRest rest)
        {
            rest = null;
            LastFailure = null;
            if (!IsMainThread()) return false;
            if (!BoneMapper.TryMap(animator, out var map, out _)) return false;
            Prune();
            if (HasAmbiguousIdentity(animator))
            {
                LastFailure = UnresolvedOverrideCode;
                return false;
            }
            if (!TryFind(animator, out var baseline))
                return PoseRetargeter.TryCaptureRest(map, out rest);
            if (IsUnresolved(baseline) || baseline.bones.Count == 0 ||
                !CanRestoreOverrides(animator, baseline))
            {
                LastFailure = UnresolvedOverrideCode;
                return false;
            }
            if (baseline.appliedUnknown)
            {
                LastFailure = LegacyAppliedUnknownCode;
                return false;
            }

            var restLocals = new Dictionary<Transform, Quaternion>(baseline.bones.Count);
            foreach (var pair in baseline.bones)
            {
                if (!pair.Key || !BoneMapper.BelongsTo(animator.transform, pair.Key)) return false;
                var rotation = pair.Value;
                if (!PoseRetargeter.Normalize(ref rotation)) return false;
                restLocals[pair.Key] = rotation;
            }
            return PoseRetargeter.TryCaptureRest(map, restLocals, out rest);
        }

        internal static bool TryApply(Animator animator, PoseSolution solution)
        {
            LastConflict = null;
            LastFailure = null;
            if (!IsMainThread() || solution == null) return false;
            if (!BoneMapper.TryMap(animator, out var map, out _)) return false;
            if (!solution.Matches(animator, map)) return false;
            if (!TryCollect(map, solution, out var writes) || writes.Count == 0) return false;
            if (HasAmbiguousIdentity(animator))
            {
                LastFailure = UnresolvedOverrideCode;
                return false;
            }
            if (HasUnresolvedReferences(animator)) return false;
            if (HasLegacyAppliedUnknown(animator)) return false;
            if (HasConflict(animator)) return false;
            return Commit(animator, writes, ApplyUndoName, true);
        }

        internal static bool TryReset(Animator animator)
        {
            LastConflict = null;
            LastFailure = null;
            if (!IsMainThread()) return false;
            Prune();
            if (HasAmbiguousIdentity(animator))
            {
                LastFailure = UnresolvedOverrideCode;
                return false;
            }
            if (!TryFind(animator, out var baseline) || !baseline.HasRecords) return false;
            if (HasUnresolvedReferences(animator)) return false;
            if (HasLegacyAppliedUnknown(animator)) return false;
            if (!BoneMapper.TryMap(animator, out _, out _)) return false;
            if (baseline.bones.Count == 0) return false;
            if (HasConflict(animator)) return false;

            var writes = new List<Write>(baseline.bones.Count);
            foreach (var pair in baseline.bones)
            {
                if (!pair.Key || !BoneMapper.BelongsTo(animator.transform, pair.Key)) return false;
                var rotation = pair.Value;
                if (!PoseRetargeter.Normalize(ref rotation)) return false;
                writes.Add(new Write(pair.Key, rotation));
            }
            writes.Sort((a, b) => Depth(a.bone).CompareTo(Depth(b.bone)));
            return Commit(animator, writes, ResetUndoName, false);
        }

        internal static void ClearBaselines()
        {
            EnsureStore();
            store.baselines.Clear();
            LastConflict = null;
            LastFailure = null;
            SyncPayload();
            Persist();
        }

        internal static void ReloadSessionForTests()
        {
            EnsureStore();
            store.baselines.Clear();
            LastConflict = null;
            LastFailure = null;
            var json = SessionState.GetString(SessionKey, "");
            if (string.IsNullOrEmpty(json)) return;
            LoadPayload(json);
            Prune();
            SyncPayload();
            Persist();
        }

        // Simulates a GlobalObjectId change on a living avatar without saving or moving scenes.
        internal static void StaleStoredGlobalIdsForTests(Animator animator)
        {
            EnsureStore();
            Prune();
            if (!animator) return;
            Baseline found = null;
            int id = animator.GetInstanceID();
            string globalId = GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString();
            foreach (var item in store.baselines)
            {
                if (item.animatorId != id && item.globalId != globalId) continue;
                found = item;
                break;
            }
            if (found == null) return;
            const string stale = "GlobalObjectId_V1-1-11111111111111111111111111111111-1-0";
            found.globalId = stale;
            if (!string.IsNullOrEmpty(found.prefabRootId)) found.prefabRootId = stale;
            var bones = new List<Transform>(found.boneIds.Keys);
            foreach (var bone in bones) found.boneIds[bone] = stale;
            foreach (var pending in found.unresolvedBones)
                if (pending != null) pending.globalId = stale;
            SyncPayload();
            Persist();
        }

        private static bool HasUnresolvedReferences(Animator animator)
        {
            if (!TryFind(animator, out var baseline) || !baseline.HasRecords) return false;
            RetryResolve(animator, baseline);
            if (!IsUnresolved(baseline) && CanRestoreOverrides(animator, baseline)) return false;
            LastFailure = UnresolvedOverrideCode;
            return true;
        }

        private static bool HasLegacyAppliedUnknown(Animator animator)
        {
            if (!TryFind(animator, out var baseline) || !baseline.HasRecords) return false;
            if (!baseline.appliedUnknown) return false;
            LastFailure = LegacyAppliedUnknownCode;
            return true;
        }

        private static bool IsUnresolved(Baseline baseline)
        {
            if (baseline == null || !baseline.HasRecords) return false;
            if (baseline.unresolvedBones.Count > 0) return true;
            return HasBrokenOverrideReferences(baseline);
        }

        private static bool HasBrokenOverrideReferences(Baseline baseline)
        {
            foreach (var bone in baseline.bones.Keys)
            {
                if (!TryCapturedOverrides(baseline, bone, out var captured)) return true;
                foreach (var item in captured)
                    if (item == null || !item.target) return true;
            }
            foreach (var pending in baseline.unresolvedBones)
            {
                if (pending?.overrides == null) return true;
                if (pending.overrides.Legacy) return true;
                if (pending.overrides.State != BoneOverrideState.Captured) return true;
            }
            return false;
        }

        private static bool HasConflict(Animator animator)
        {
            if (!TryFind(animator, out var baseline) || baseline.applied.Count == 0) return false;
            if (IsUnresolved(baseline) || baseline.appliedUnknown) return false;
            var names = new List<string>();
            foreach (var pair in baseline.applied)
            {
                if (!pair.Key) continue;
                if (TryRotationDelta(pair.Key.localRotation, pair.Value, out var delta) &&
                    delta <= ConflictAngle)
                    continue;
                names.Add(pair.Key.name);
            }
            if (names.Count == 0) return false;
            names.Sort(StringComparer.Ordinal);
            LastConflict = string.Join(", ", names);
            return true;
        }

        private static bool TryCollect(BoneMap map, PoseSolution solution, out List<Write> writes)
        {
            writes = new List<Write>();
            var solved = new HashSet<Bone>(solution.Solved);
            foreach (var id in solved)
            {
                if (!Allowed.Contains(id) || solution.WasSkipped(id)) return false;
                if (!solution.TryGetLocalRotation(id, out var rotation) ||
                    !PoseRetargeter.Normalize(ref rotation))
                    return false;
            }

            foreach (var id in Order)
            {
                if (solution.WasSkipped(id) || !solved.Contains(id)) continue;
                if (!solution.TryGetLocalRotation(id, out var rotation) ||
                    !PoseRetargeter.Normalize(ref rotation) ||
                    !map.TryGetBone(id, out var bone))
                    return false;
                writes.Add(new Write(bone, rotation));
            }
            return writes.Count > 0;
        }

        private static bool Commit(Animator animator, List<Write> writes, string undoName, bool applying)
        {
            EnsureStore();
            Prune();
            var snapshot = Snapshot(writes);
            var previous = CloneBaselines();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            try
            {
                if (!applying && !TryFind(animator, out _)) return Fail(group, snapshot, previous);
                if (TryFind(animator, out var live) && IsUnresolved(live))
                {
                    LastFailure = UnresolvedOverrideCode;
                    return Fail(group, snapshot, previous);
                }
                if (TryFind(animator, out var unknown) && unknown.appliedUnknown)
                {
                    LastFailure = LegacyAppliedUnknownCode;
                    return Fail(group, snapshot, previous);
                }
                if (TryFind(animator, out var restoreBaseline) &&
                    !CanRestoreOverrides(animator, restoreBaseline))
                {
                    LastFailure = UnresolvedOverrideCode;
                    return Fail(group, snapshot, previous);
                }

                SyncPayload();
                var recorded = new List<Object>(writes.Count + 2);
                for (int i = 0; i < writes.Count; i++) recorded.Add(writes[i].bone);
                recorded.Add(store);
                var prefabRoot = PrefabRoot(animator);
                if (prefabRoot) recorded.Add(prefabRoot);
                Undo.RecordObjects(recorded.ToArray(), undoName);
                if (applying && !CaptureMissing(animator, writes)) return Fail(group, snapshot, previous);

                foreach (var write in writes)
                {
                    if (!write.bone) throw new InvalidOperationException();
                    write.bone.localRotation = write.rotation;
                    if (PrefabUtility.IsPartOfPrefabInstance(write.bone))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(write.bone);
                }

                if (applying) RecordApplied(animator, writes);
                else
                {
                    if (!TryFind(animator, out var baseline) || !RestoreOverrides(animator, baseline))
                        throw new InvalidOperationException();
                    Remove(animator);
                }
                SyncPayload();
                Persist();
                Undo.CollapseUndoOperations(group);
                LastConflict = null;
                LastFailure = null;
                return true;
            }
            catch (Exception)
            {
                Restore(snapshot);
                ReplaceBaselines(previous);
                SyncPayload();
                Persist();
                Undo.RevertAllDownToGroup(group);
                return false;
            }
        }

        private static bool Fail(int group, List<Write> snapshot, List<Baseline> previous)
        {
            Restore(snapshot);
            ReplaceBaselines(previous);
            SyncPayload();
            Persist();
            Undo.RevertAllDownToGroup(group);
            return false;
        }

        private static bool CaptureMissing(Animator animator, List<Write> writes)
        {
            if (TryFind(animator, out var baseline))
            {
                if (IsUnresolved(baseline) || baseline.appliedUnknown) return false;
                if (!CanRestoreOverrides(animator, baseline)) return false;
            }
            else
            {
                if (HasAmbiguousIdentity(animator)) return false;
                baseline = new Baseline
                {
                    animator = animator,
                    animatorId = animator.GetInstanceID(),
                    globalId = GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString()
                };
                var root = PrefabRoot(animator);
                if (root)
                {
                    baseline.prefabRootId = GlobalObjectId.GetGlobalObjectIdSlow(root).ToString();
                    baseline.prefabRootInstanceId = root.GetInstanceID();
                }
                store.baselines.Add(baseline);
            }

            foreach (var write in writes)
            {
                if (!write.bone) return false;
                if (baseline.bones.ContainsKey(write.bone))
                {
                    if (PrefabRoot(animator) && !CanRestoreBoneSources(write.bone)) return false;
                    continue;
                }
                var current = write.bone.localRotation;
                if (!PoseRetargeter.Normalize(ref current)) current = write.bone.localRotation;
                baseline.bones[write.bone] = current;
                baseline.boneIds[write.bone] = GlobalObjectId.GetGlobalObjectIdSlow(write.bone).ToString();
                baseline.boneInstanceIds[write.bone] = write.bone.GetInstanceID();
                if (!CaptureBoneOverrides(animator, baseline, write.bone)) return false;
            }
            RefreshIdentity(animator, baseline);
            return true;
        }

        private static void RecordApplied(Animator animator, List<Write> writes)
        {
            if (!TryFind(animator, out var baseline)) return;
            foreach (var write in writes)
            {
                if (!write.bone) continue;
                var rotation = write.rotation;
                if (!PoseRetargeter.Normalize(ref rotation)) rotation = write.bone.localRotation;
                baseline.applied[write.bone] = rotation;
            }
        }

        private static bool CaptureBoneOverrides(Animator animator, Baseline baseline, Transform bone)
        {
            if (baseline.boneOverrides.TryGetValue(bone, out var existing))
                return existing != null && existing.State == BoneOverrideState.Captured;
            var root = PrefabRoot(animator);
            if (!root)
            {
                baseline.boneOverrides[bone] = CapturedRecord(Array.Empty<PropertyModification>());
                return string.IsNullOrEmpty(baseline.prefabRootId);
            }

            var sources = new HashSet<Object>();
            AddSources(bone, sources);
            if (sources.Count == 0)
            {
                if (!IsAddedPrefabBone(bone)) return false;
                baseline.boneOverrides[bone] = CapturedRecord(Array.Empty<PropertyModification>());
                return true;
            }
            var current = PrefabUtility.GetPropertyModifications(root) ?? Array.Empty<PropertyModification>();
            var captured = new List<PropertyModification>();
            foreach (var item in current)
            {
                if (!IsToolRotation(item, sources)) continue;
                if (item.target == null) return false;
                captured.Add(CloneModification(item));
            }
            baseline.boneOverrides[bone] = CapturedRecord(captured.ToArray());
            return true;
        }

        private static BoneOverrideRecord CapturedRecord(PropertyModification[] modifications)
        {
            var record = BoneOverrideRecord.Captured(modifications);
            record.Dump = SerializeModifications(record.Modifications);
            return record;
        }

        private static bool CanRestoreOverrides(Animator animator, Baseline baseline)
        {
            if (IsUnresolved(baseline)) return false;
            var root = PrefabRoot(animator);
            if (!root) return string.IsNullOrEmpty(baseline.prefabRootId);

            foreach (var bone in baseline.bones.Keys)
            {
                if (!bone) return false;
                if (!TryCapturedOverrides(baseline, bone, out var captured)) return false;
                foreach (var item in captured)
                    if (item == null || !item.target) return false;
                if (!CanRestoreBoneSources(bone)) return false;
            }
            return true;
        }

        private static bool RestoreOverrides(Animator animator, Baseline baseline)
        {
            if (!CanRestoreOverrides(animator, baseline)) return false;
            var root = PrefabRoot(animator);
            if (!root) return string.IsNullOrEmpty(baseline.prefabRootId);

            var sources = new HashSet<Object>();
            int capturedCount = 0;
            foreach (var bone in baseline.bones.Keys)
            {
                if (!TryCapturedOverrides(baseline, bone, out var captured)) return false;
                if (!CanRestoreBoneSources(bone)) return false;
                capturedCount += captured.Length;
                AddSources(bone, sources);
            }

            var current = PrefabUtility.GetPropertyModifications(root) ?? Array.Empty<PropertyModification>();
            var restored = new List<PropertyModification>(current.Length + capturedCount);
            foreach (var item in current)
            {
                if (IsToolRotation(item, sources)) continue;
                restored.Add(CloneModification(item));
            }
            foreach (var bone in baseline.bones.Keys)
            {
                if (!TryCapturedOverrides(baseline, bone, out var captured)) return false;
                foreach (var item in captured)
                    restored.Add(CloneModification(item));
            }
            PrefabUtility.SetPropertyModifications(root, restored.ToArray());
            return true;
        }

        private static bool TryCapturedOverrides(
            Baseline baseline, Transform bone, out PropertyModification[] captured)
        {
            captured = null;
            if (!baseline.boneOverrides.TryGetValue(bone, out var record) || record == null)
                return false;
            if (record.State != BoneOverrideState.Captured || record.Modifications == null)
                return false;
            captured = record.Modifications;
            return true;
        }

        // Conflict uses a double-precision relative quaternion and atan2 so sub-0.16 degree
        // edits are visible. Quaternion.Angle collapses those differences to zero in Unity 2022.3.
        private static bool TryRotationDelta(Quaternion current, Quaternion applied, out double degrees)
        {
            degrees = 0;
            if (!TryNormalize(current, out var ax, out var ay, out var az, out var aw) ||
                !TryNormalize(applied, out var bx, out var by, out var bz, out var bw))
                return false;

            double rw = aw * bw + ax * bx + ay * by + az * bz;
            double rx = aw * bx - ax * bw - ay * bz + az * by;
            double ry = aw * by + ax * bz - ay * bw - az * bx;
            double rz = aw * bz - ax * by + ay * bx - az * bw;
            if (rw < 0)
            {
                rw = -rw;
                rx = -rx;
                ry = -ry;
                rz = -rz;
            }

            degrees = 2.0 * Math.Atan2(Math.Sqrt(rx * rx + ry * ry + rz * rz), rw) * (180.0 / Math.PI);
            return !double.IsNaN(degrees) && !double.IsInfinity(degrees);
        }

        private static bool TryNormalize(Quaternion value, out double x, out double y, out double z, out double w)
        {
            x = y = z = w = 0;
            if (!PoseRetargeter.IsFinite(value)) return false;
            double mag = Math.Sqrt((double)value.x * value.x + (double)value.y * value.y +
                (double)value.z * value.z + (double)value.w * value.w);
            if (double.IsNaN(mag) || double.IsInfinity(mag) || mag < 1e-12) return false;
            x = value.x / mag;
            y = value.y / mag;
            z = value.z / mag;
            w = value.w / mag;
            return true;
        }

        private static GameObject PrefabRoot(Animator animator)
        {
            if (!animator || !PrefabUtility.IsPartOfPrefabInstance(animator.gameObject)) return null;
            return PrefabUtility.GetNearestPrefabInstanceRoot(animator.gameObject);
        }

        private static void AddSources(Transform bone, HashSet<Object> sources)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(bone);
            if (source) sources.Add(source);
            var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(bone);
            if (original) sources.Add(original);
        }

        private static bool CanRestoreBoneSources(Transform bone)
        {
            if (!bone) return false;
            if (HasCorrespondingPrefabSource(bone)) return true;
            return IsAddedPrefabBone(bone);
        }

        private static bool HasCorrespondingPrefabSource(Transform bone)
        {
            return bone &&
                   (PrefabUtility.GetCorrespondingObjectFromSource(bone) ||
                    PrefabUtility.GetCorrespondingObjectFromOriginalSource(bone));
        }

        // Added instance objects have no Prefab source. Children of those objects are
        // also unsourced, but IsAddedGameObjectOverride is true only on the added root.
        // Missing Prefab assets keep IsPartOfPrefabInstance and must stay unresolved.
        private static bool IsAddedPrefabBone(Transform bone)
        {
            if (!bone || HasCorrespondingPrefabSource(bone)) return false;
            var root = FindPrefabInstanceRoot(bone);
            if (!root) return false;
            if (PrefabUtility.GetPrefabInstanceStatus(root) != PrefabInstanceStatus.Connected)
                return false;
            for (var current = bone; current; current = current.parent)
            {
                if (PrefabUtility.IsAddedGameObjectOverride(current.gameObject))
                    return true;
                if (current.gameObject == root) break;
            }
            return false;
        }

        private static GameObject FindPrefabInstanceRoot(Transform bone)
        {
            for (var current = bone; current; current = current.parent)
            {
                if (!PrefabUtility.IsPartOfPrefabInstance(current.gameObject)) continue;
                var root = PrefabUtility.GetNearestPrefabInstanceRoot(current.gameObject);
                if (root) return root;
            }
            return null;
        }

        private static bool IsToolRotation(PropertyModification modification, HashSet<Object> sources)
        {
            if (modification == null || !modification.target || !sources.Contains(modification.target))
                return false;
            string path = modification.propertyPath ?? "";
            return path.StartsWith("m_LocalRotation.", StringComparison.Ordinal) ||
                   path.StartsWith("m_LocalEulerAnglesHint.", StringComparison.Ordinal);
        }

        private static PropertyModification[] CloneModifications(PropertyModification[] source)
        {
            if (source == null) return null;
            var clone = new PropertyModification[source.Length];
            for (int i = 0; i < source.Length; i++) clone[i] = CloneModification(source[i]);
            return clone;
        }

        private static SessionModification[] CloneDump(SessionModification[] source)
        {
            if (source == null) return null;
            var clone = new SessionModification[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                var item = source[i];
                clone[i] = item == null
                    ? null
                    : new SessionModification
                    {
                        targetId = item.targetId,
                        propertyPath = item.propertyPath,
                        value = item.value,
                        objectReferenceId = item.objectReferenceId
                    };
            }
            return clone;
        }

        private static PropertyModification CloneModification(PropertyModification source)
        {
            if (source == null) return new PropertyModification();
            return new PropertyModification
            {
                target = source.target,
                propertyPath = source.propertyPath,
                value = source.value,
                objectReference = source.objectReference
            };
        }

        private static List<Write> Snapshot(List<Write> writes)
        {
            var snapshot = new List<Write>(writes.Count);
            foreach (var write in writes)
                snapshot.Add(new Write(write.bone, write.bone ? write.bone.localRotation : Quaternion.identity));
            return snapshot;
        }

        private static void Restore(List<Write> snapshot)
        {
            foreach (var item in snapshot)
                if (item.bone) item.bone.localRotation = item.rotation;
        }

        private static bool TryFind(Animator animator, out Baseline baseline)
        {
            baseline = null;
            if (!animator || store == null) return false;
            int id = animator.GetInstanceID();
            string globalId = GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString();
            foreach (var item in store.baselines)
            {
                if (!MatchesAnimator(item, animator, id, globalId)) continue;
                RefreshIdentity(animator, item);
                RetryResolve(animator, item);
                baseline = item;
                return item.HasRecords;
            }
            return false;
        }

        private static bool MatchesAnimator(Baseline item, Animator animator, int instanceId, string globalId)
        {
            if (item == null || !animator) return false;
            if (item.animator) return item.animator == animator;
            var byGlobal = ResolveGlobalAnimator(item.globalId);
            if (byGlobal)
            {
                if (byGlobal != animator) return false;
                if (item.animatorId != 0 && item.animatorId != instanceId &&
                    !HasBoneEvidence(item, animator))
                    return false;
                return item.animatorId == 0 || item.animatorId == instanceId || HasBoneEvidence(item, animator);
            }
            if (item.animatorId == 0 || item.animatorId != instanceId) return false;
            if (EditorUtility.InstanceIDToObject(item.animatorId) as Animator != animator) return false;
            return HasBoneEvidence(item, animator);
        }

        private static bool HasAmbiguousIdentity(Animator animator)
        {
            if (!animator || store == null) return false;
            int id = animator.GetInstanceID();
            string globalId = GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString();
            foreach (var item in store.baselines)
            {
                if (!item.HasRecords) continue;
                if (MatchesAnimator(item, animator, id, globalId)) continue;
                if (item.animatorId == id) return true;
                if (!string.IsNullOrEmpty(item.globalId) && item.globalId == globalId) return true;
            }
            return false;
        }

        private static bool HasBoneEvidence(Baseline item, Animator animator)
        {
            if (item == null || !animator) return false;
            int hits = 0;
            foreach (var pair in item.bones)
            {
                if (!pair.Key) continue;
                if (!BoneMapper.BelongsTo(animator.transform, pair.Key)) return false;
                hits++;
            }
            foreach (var pending in item.unresolvedBones)
            {
                if (pending == null) continue;
                var byInstance = pending.instanceId != 0
                    ? EditorUtility.InstanceIDToObject(pending.instanceId) as Transform
                    : null;
                if (byInstance)
                {
                    if (!BoneMapper.BelongsTo(animator.transform, byInstance)) return false;
                    hits++;
                    continue;
                }
                var byGlobal = ResolveGlobalTransform(pending.globalId);
                if (!byGlobal) continue;
                if (!BoneMapper.BelongsTo(animator.transform, byGlobal)) return false;
                hits++;
            }
            if (item.prefabRootInstanceId != 0)
            {
                var root = PrefabRoot(animator);
                if (root && root.GetInstanceID() != item.prefabRootInstanceId && hits == 0)
                    return false;
            }
            return hits > 0;
        }

        private static void RefreshIdentity(Animator animator, Baseline baseline)
        {
            if (!animator || baseline == null) return;
            baseline.animator = animator;
            baseline.animatorId = animator.GetInstanceID();
            baseline.globalId = GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString();
            var root = PrefabRoot(animator);
            if (root)
            {
                baseline.prefabRootId = GlobalObjectId.GetGlobalObjectIdSlow(root).ToString();
                baseline.prefabRootInstanceId = root.GetInstanceID();
            }
            var bones = new List<Transform>(baseline.bones.Keys);
            foreach (var bone in bones)
            {
                if (!bone) continue;
                baseline.boneIds[bone] = GlobalObjectId.GetGlobalObjectIdSlow(bone).ToString();
                baseline.boneInstanceIds[bone] = bone.GetInstanceID();
            }
        }

        private static void Remove(Animator animator)
        {
            if (!animator || store == null) return;
            int id = animator.GetInstanceID();
            string globalId = GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString();
            store.baselines.RemoveAll(item => MatchesAnimator(item, animator, id, globalId));
        }

        private static void Prune()
        {
            EnsureStore();
            for (int i = store.baselines.Count - 1; i >= 0; i--)
            {
                var item = store.baselines[i];
                var animator = ResolveStoredAnimator(item);
                if (!animator)
                {
                    item.animator = null;
                    ParkResolvedBones(item);
                    if (!item.HasRecords) store.baselines.RemoveAt(i);
                    continue;
                }
                RefreshIdentity(animator, item);
                var stale = new List<Transform>();
                foreach (var bone in item.bones.Keys)
                    if (!bone || !BoneMapper.BelongsTo(animator.transform, bone)) stale.Add(bone);
                foreach (var bone in stale) ParkBone(item, bone);
                RetryResolve(animator, item);
                if (!item.HasRecords) store.baselines.RemoveAt(i);
            }
        }

        private static Animator ResolveStoredAnimator(Baseline item)
        {
            if (item == null) return null;
            if (item.animator) return item.animator;
            var byGlobal = ResolveGlobalAnimator(item.globalId);
            if (byGlobal)
            {
                if (item.animatorId != 0 && byGlobal.GetInstanceID() != item.animatorId &&
                    !HasBoneEvidence(item, byGlobal))
                    return null;
                return byGlobal;
            }
            var byId = EditorUtility.InstanceIDToObject(item.animatorId) as Animator;
            if (!byId) return null;
            return HasBoneEvidence(item, byId) ? byId : null;
        }

        private static void ParkResolvedBones(Baseline item)
        {
            var bones = new List<Transform>(item.bones.Keys);
            foreach (var bone in bones) ParkBone(item, bone);
        }

        private static void ParkBone(Baseline item, Transform bone)
        {
            item.boneIds.TryGetValue(bone, out var globalId);
            item.boneInstanceIds.TryGetValue(bone, out var instanceId);
            item.bones.TryGetValue(bone, out var rotation);
            item.applied.TryGetValue(bone, out var applied);
            item.boneOverrides.TryGetValue(bone, out var overrides);
            if (instanceId == 0 && !ReferenceEquals(bone, null))
                instanceId = bone.GetInstanceID();
            item.unresolvedBones.Add(new UnresolvedBone
            {
                globalId = globalId ?? "",
                instanceId = instanceId,
                rotation = rotation,
                applied = applied,
                overrides = overrides == null ? BoneOverrideRecord.Missing() : overrides.Clone()
            });
            item.bones.Remove(bone);
            item.boneIds.Remove(bone);
            item.boneInstanceIds.Remove(bone);
            item.applied.Remove(bone);
            item.boneOverrides.Remove(bone);
        }

        private static void RetryResolve(Animator animator, Baseline baseline)
        {
            if (!animator || baseline == null) return;
            for (int i = baseline.unresolvedBones.Count - 1; i >= 0; i--)
            {
                var pending = baseline.unresolvedBones[i];
                var bone = ResolveStoredBone(animator, pending.instanceId, pending.globalId);
                if (!bone) continue;
                var rotation = pending.rotation;
                var applied = pending.applied;
                if (!PoseRetargeter.Normalize(ref rotation)) continue;
                if (!baseline.appliedUnknown && !PoseRetargeter.Normalize(ref applied))
                    continue;
                baseline.bones[bone] = rotation;
                baseline.boneIds[bone] = GlobalObjectId.GetGlobalObjectIdSlow(bone).ToString();
                baseline.boneInstanceIds[bone] = bone.GetInstanceID();
                if (!baseline.appliedUnknown) baseline.applied[bone] = applied;
                baseline.boneOverrides[bone] = RetryOverride(pending.overrides, bone);
                baseline.unresolvedBones.RemoveAt(i);
            }

            var live = new List<Transform>(baseline.bones.Keys);
            foreach (var bone in live)
            {
                if (!bone) continue;
                if (!baseline.boneOverrides.TryGetValue(bone, out var record) || record == null)
                {
                    baseline.boneOverrides[bone] = BoneOverrideRecord.Missing();
                    continue;
                }
                baseline.boneOverrides[bone] = RetryOverride(record, bone);
            }
        }

        private static BoneOverrideRecord RetryOverride(BoneOverrideRecord record, Transform bone)
        {
            if (record == null) return BoneOverrideRecord.Missing();
            if (record.State == BoneOverrideState.Missing) return record;
            if (record.Legacy) return RetryLegacy(record, bone);
            if (record.State == BoneOverrideState.Captured &&
                record.Modifications != null &&
                !HasDeadTargets(record.Modifications))
                return record;
            if (record.Dump == null) return record.State == BoneOverrideState.Unresolved
                ? record
                : BoneOverrideRecord.Unresolved(SerializeModifications(record.Modifications));
            return RetryUnresolved(record.Dump);
        }

        private static BoneOverrideRecord RetryLegacy(BoneOverrideRecord record, Transform bone)
        {
            if (record == null) return BoneOverrideRecord.Missing();
            if (!bone || record.Dump == null) return KeepLegacy(record);
            return FilterLegacyDump(bone, record.Dump);
        }

        private static BoneOverrideRecord KeepLegacy(BoneOverrideRecord record)
        {
            var unresolved = BoneOverrideRecord.Unresolved(record.Dump);
            unresolved.Legacy = true;
            return unresolved;
        }

        private static BoneOverrideRecord FilterLegacyDump(Transform bone, SessionModification[] dump)
        {
            if (!bone || dump == null)
            {
                var missingBone = BoneOverrideRecord.Unresolved(dump);
                missingBone.Legacy = true;
                return missingBone;
            }
            var sources = new HashSet<Object>();
            AddSources(bone, sources);
            if (sources.Count == 0)
            {
                if (IsAddedPrefabBone(bone))
                    return CapturedRecord(Array.Empty<PropertyModification>());
                var unresolved = BoneOverrideRecord.Unresolved(dump);
                unresolved.Legacy = true;
                return unresolved;
            }
            var captured = new List<PropertyModification>();
            foreach (var item in dump)
            {
                if (item == null)
                {
                    var unresolved = BoneOverrideRecord.Unresolved(dump);
                    unresolved.Legacy = true;
                    return unresolved;
                }
                string path = item.propertyPath ?? "";
                bool toolPath = path.StartsWith("m_LocalRotation.", StringComparison.Ordinal) ||
                                path.StartsWith("m_LocalEulerAnglesHint.", StringComparison.Ordinal);
                if (!toolPath) continue;
                if (string.IsNullOrEmpty(item.targetId) || !GlobalObjectId.TryParse(item.targetId, out _))
                {
                    var unresolved = BoneOverrideRecord.Unresolved(dump);
                    unresolved.Legacy = true;
                    return unresolved;
                }
                var target = ResolveObject(item.targetId);
                if (!target)
                {
                    var unresolved = BoneOverrideRecord.Unresolved(dump);
                    unresolved.Legacy = true;
                    return unresolved;
                }
                if (!sources.Contains(target)) continue;
                Object objectReference = null;
                if (!string.IsNullOrEmpty(item.objectReferenceId))
                {
                    if (!GlobalObjectId.TryParse(item.objectReferenceId, out _))
                    {
                        var unresolved = BoneOverrideRecord.Unresolved(dump);
                        unresolved.Legacy = true;
                        return unresolved;
                    }
                    objectReference = ResolveObject(item.objectReferenceId);
                    if (!objectReference)
                    {
                        var unresolved = BoneOverrideRecord.Unresolved(dump);
                        unresolved.Legacy = true;
                        return unresolved;
                    }
                }
                captured.Add(new PropertyModification
                {
                    target = target,
                    propertyPath = path,
                    value = item.value ?? "",
                    objectReference = objectReference
                });
            }
            return CapturedRecord(captured.ToArray());
        }

        private static bool HasDeadTargets(PropertyModification[] modifications)
        {
            foreach (var item in modifications)
                if (item == null || !item.target) return true;
            return false;
        }

        private static Transform ResolveStoredBone(Animator animator, int instanceId, string globalId)
        {
            if (!animator) return null;
            if (!string.IsNullOrEmpty(globalId) && GlobalObjectId.TryParse(globalId, out var parsed))
            {
                var byGlobal = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) as Transform;
                if (byGlobal)
                    return BoneMapper.BelongsTo(animator.transform, byGlobal) ? byGlobal : null;
            }
            var byId = EditorUtility.InstanceIDToObject(instanceId) as Transform;
            if (!byId || !BoneMapper.BelongsTo(animator.transform, byId)) return null;
            return byId;
        }

        private static Animator ResolveGlobalAnimator(string globalId)
        {
            if (string.IsNullOrEmpty(globalId) || !GlobalObjectId.TryParse(globalId, out var parsed))
                return null;
            return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) as Animator;
        }

        private static Transform ResolveGlobalTransform(string globalId)
        {
            if (string.IsNullOrEmpty(globalId) || !GlobalObjectId.TryParse(globalId, out var parsed))
                return null;
            return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) as Transform;
        }

        private static void OnUndoRedo()
        {
            EnsureStore();
            LoadPayload(store.payload);
            Prune();
            Persist();
        }

        private static void RestoreSession()
        {
            EnsureStore();
            if (store.baselines.Count > 0) return;
            var json = SessionState.GetString(SessionKey, "");
            if (string.IsNullOrEmpty(json)) return;
            LoadPayload(json);
            Prune();
            SyncPayload();
        }

        private static void Persist()
        {
            SessionState.SetString(SessionKey, Serialize());
        }

        private static void SyncPayload()
        {
            EnsureStore();
            store.payload = Serialize();
        }

        private static string Serialize()
        {
            EnsureStore();
            var dump = new SessionDump { avatars = new SessionAvatar[store.baselines.Count] };
            for (int i = 0; i < store.baselines.Count; i++)
            {
                var item = store.baselines[i];
                if (item.animator) RefreshIdentity(item.animator, item);
                var bones = new List<string>();
                var instanceIds = new List<int>();
                var rotations = new List<Quaternion>();
                var applied = new List<Quaternion>();
                var overrides = new List<SessionBoneOverride>();
                foreach (var pair in item.bones)
                {
                    bones.Add(item.boneIds.TryGetValue(pair.Key, out var id)
                        ? id
                        : pair.Key ? GlobalObjectId.GetGlobalObjectIdSlow(pair.Key).ToString() : "");
                    instanceIds.Add(pair.Key ? pair.Key.GetInstanceID() : 0);
                    rotations.Add(pair.Value);
                    if (!item.appliedUnknown)
                        applied.Add(item.applied.TryGetValue(pair.Key, out var last) ? last : pair.Value);
                    overrides.Add(SerializeBoneOverride(
                        item.boneOverrides.TryGetValue(pair.Key, out var record) ? record : null));
                }
                foreach (var pending in item.unresolvedBones)
                {
                    if (pending == null) continue;
                    bones.Add(pending.globalId ?? "");
                    instanceIds.Add(pending.instanceId);
                    rotations.Add(pending.rotation);
                    if (!item.appliedUnknown) applied.Add(pending.applied);
                    overrides.Add(SerializeBoneOverride(pending.overrides));
                }
                dump.avatars[i] = new SessionAvatar
                {
                    animatorId = item.globalId ?? "",
                    instanceId = item.animatorId,
                    prefabRootId = item.prefabRootId ?? "",
                    prefabRootInstanceId = item.prefabRootInstanceId,
                    boneIds = bones.ToArray(),
                    boneInstanceIds = instanceIds.ToArray(),
                    rotations = rotations.ToArray(),
                    applied = item.appliedUnknown ? Array.Empty<Quaternion>() : applied.ToArray(),
                    appliedUnknown = item.appliedUnknown,
                    boneOverrides = overrides.ToArray(),
                    modifications = SerializeModifications(item.modifications)
                };
            }
            return JsonUtility.ToJson(dump);
        }

        private static SessionBoneOverride SerializeBoneOverride(BoneOverrideRecord record)
        {
            if (record == null || record.State == BoneOverrideState.Missing)
            {
                return new SessionBoneOverride
                {
                    captured = false,
                    unresolved = false,
                    legacy = false,
                    modifications = Array.Empty<SessionModification>()
                };
            }
            if (record.Legacy ||
                record.State == BoneOverrideState.Unresolved ||
                (record.State == BoneOverrideState.Captured &&
                 (record.Modifications == null || HasDeadTargets(record.Modifications))))
            {
                return new SessionBoneOverride
                {
                    captured = true,
                    unresolved = true,
                    legacy = record.Legacy,
                    modifications = CloneDump(record.Dump) ??
                        SerializeModifications(record.Modifications) ??
                        Array.Empty<SessionModification>()
                };
            }
            return new SessionBoneOverride
            {
                captured = true,
                unresolved = false,
                legacy = false,
                modifications = record.Dump != null
                    ? CloneDump(record.Dump)
                    : SerializeModifications(record.Modifications ?? Array.Empty<PropertyModification>())
            };
        }

        private static SessionModification[] SerializeModifications(PropertyModification[] modifications)
        {
            if (modifications == null) return Array.Empty<SessionModification>();
            var dump = new SessionModification[modifications.Length];
            for (int i = 0; i < modifications.Length; i++)
            {
                var item = modifications[i] ?? new PropertyModification();
                dump[i] = new SessionModification
                {
                    targetId = item.target ? GlobalObjectId.GetGlobalObjectIdSlow(item.target).ToString() : "",
                    propertyPath = item.propertyPath ?? "",
                    value = item.value ?? "",
                    objectReferenceId = item.objectReference
                        ? GlobalObjectId.GetGlobalObjectIdSlow(item.objectReference).ToString()
                        : ""
                };
            }
            return dump;
        }

        private static void LoadPayload(string json)
        {
            EnsureStore();
            store.baselines.Clear();
            if (string.IsNullOrEmpty(json)) return;
            var dump = JsonUtility.FromJson<SessionDump>(json);
            if (dump?.avatars == null) return;
            foreach (var avatar in dump.avatars)
            {
                if (avatar == null) continue;
                var animator = ResolveAnimator(avatar);
                var baseline = new Baseline
                {
                    animator = animator,
                    animatorId = animator ? animator.GetInstanceID() : avatar.instanceId,
                    globalId = string.IsNullOrEmpty(avatar.animatorId)
                        ? animator ? GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString() : ""
                        : avatar.animatorId,
                    prefabRootId = avatar.prefabRootId ?? "",
                    prefabRootInstanceId = avatar.prefabRootInstanceId,
                    modifications = DeserializeModifications(avatar.modifications)
                };
                if (avatar.rotations == null)
                {
                    if (baseline.HasRecords || !string.IsNullOrEmpty(baseline.globalId))
                        store.baselines.Add(baseline);
                    continue;
                }
                int count = avatar.rotations.Length;
                baseline.appliedUnknown = IsAppliedUnknown(avatar, count);
                for (int i = 0; i < count; i++)
                {
                    var rotation = avatar.rotations[i];
                    bool hasApplied = !baseline.appliedUnknown &&
                                      avatar.applied != null && i < avatar.applied.Length;
                    var applied = hasApplied ? avatar.applied[i] : default;
                    string boneId = avatar.boneIds != null && i < avatar.boneIds.Length
                        ? avatar.boneIds[i]
                        : "";
                    int boneInstance = avatar.boneInstanceIds != null && i < avatar.boneInstanceIds.Length
                        ? avatar.boneInstanceIds[i]
                        : 0;
                    var bone = animator ? ResolveStoredBone(animator, boneInstance, boneId) : null;
                    bool rotationOk = PoseRetargeter.Normalize(ref rotation) &&
                                      (!hasApplied || PoseRetargeter.Normalize(ref applied));
                    var overrides = RestoreBoneOverrides(avatar, baseline, bone, i);
                    if (!bone || !rotationOk)
                    {
                        baseline.unresolvedBones.Add(new UnresolvedBone
                        {
                            globalId = boneId ?? "",
                            instanceId = boneInstance,
                            rotation = avatar.rotations[i],
                            applied = hasApplied ? avatar.applied[i] : default,
                            overrides = overrides
                        });
                        continue;
                    }
                    if (string.IsNullOrEmpty(boneId))
                        boneId = GlobalObjectId.GetGlobalObjectIdSlow(bone).ToString();
                    baseline.bones[bone] = rotation;
                    baseline.boneIds[bone] = boneId;
                    baseline.boneInstanceIds[bone] = bone.GetInstanceID();
                    if (hasApplied) baseline.applied[bone] = applied;
                    baseline.boneOverrides[bone] = RetryOverride(overrides, bone);
                }
                if (animator)
                {
                    RefreshIdentity(animator, baseline);
                    RetryResolve(animator, baseline);
                }
                if (baseline.HasRecords) store.baselines.Add(baseline);
            }
        }

        private static bool IsAppliedUnknown(SessionAvatar avatar, int count)
        {
            if (avatar == null || count <= 0) return false;
            if (avatar.appliedUnknown) return true;
            return avatar.applied == null || avatar.applied.Length == 0 || avatar.applied.Length < count;
        }

        private static BoneOverrideRecord RestoreBoneOverrides(
            SessionAvatar avatar, Baseline baseline, Transform bone, int index)
        {
            if (avatar.boneOverrides != null && index < avatar.boneOverrides.Length)
            {
                var recorded = avatar.boneOverrides[index];
                if (recorded == null || !recorded.captured) return BoneOverrideRecord.Missing();
                if (recorded.legacy)
                {
                    var legacy = BoneOverrideRecord.Unresolved(recorded.modifications);
                    legacy.Legacy = true;
                    return bone ? RetryLegacy(legacy, bone) : legacy;
                }
                if (recorded.unresolved)
                    return RetryUnresolved(recorded.modifications);
                var restored = DeserializeModifications(recorded.modifications);
                if (restored == null) return BoneOverrideRecord.Unresolved(recorded.modifications);
                var captured = BoneOverrideRecord.Captured(restored);
                captured.Dump = CloneDump(recorded.modifications);
                return captured;
            }

            if (avatar.modifications == null) return CapturedRecord(Array.Empty<PropertyModification>());
            var unresolvedLegacy = BoneOverrideRecord.Unresolved(avatar.modifications);
            unresolvedLegacy.Legacy = true;
            if (bone == null) return unresolvedLegacy;
            return FilterLegacyDump(bone, avatar.modifications);
        }

        private static BoneOverrideRecord RetryUnresolved(SessionModification[] dump)
        {
            var restored = DeserializeModifications(dump);
            if (restored == null) return BoneOverrideRecord.Unresolved(dump);
            var captured = BoneOverrideRecord.Captured(restored);
            captured.Dump = CloneDump(dump);
            return captured;
        }

        private static PropertyModification[] DeserializeModifications(SessionModification[] modifications)
        {
            if (modifications == null) return Array.Empty<PropertyModification>();
            var restored = new List<PropertyModification>(modifications.Length);
            foreach (var item in modifications)
            {
                if (item == null) return null;
                if (string.IsNullOrEmpty(item.targetId) || !GlobalObjectId.TryParse(item.targetId, out _))
                    return null;
                var target = ResolveObject(item.targetId);
                if (!target) return null;
                Object objectReference = null;
                if (!string.IsNullOrEmpty(item.objectReferenceId))
                {
                    if (!GlobalObjectId.TryParse(item.objectReferenceId, out _)) return null;
                    objectReference = ResolveObject(item.objectReferenceId);
                    if (!objectReference) return null;
                }
                restored.Add(new PropertyModification
                {
                    target = target,
                    propertyPath = item.propertyPath ?? "",
                    value = item.value ?? "",
                    objectReference = objectReference
                });
            }
            return restored.ToArray();
        }

        private static Object ResolveObject(string id)
        {
            if (string.IsNullOrEmpty(id) || !GlobalObjectId.TryParse(id, out var parsed)) return null;
            return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed);
        }

        private static Animator ResolveAnimator(SessionAvatar avatar)
        {
            var byGlobal = ResolveGlobalAnimator(avatar.animatorId);
            if (byGlobal)
            {
                if (avatar.instanceId != 0 && byGlobal.GetInstanceID() != avatar.instanceId &&
                    !HasSessionBoneEvidence(avatar, byGlobal))
                    return null;
                return byGlobal;
            }
            var byId = EditorUtility.InstanceIDToObject(avatar.instanceId) as Animator;
            if (!byId) return null;
            return HasSessionBoneEvidence(avatar, byId) ? byId : null;
        }

        private static bool HasSessionBoneEvidence(SessionAvatar avatar, Animator animator)
        {
            if (avatar == null || !animator) return false;
            int hits = 0;
            if (avatar.boneInstanceIds != null)
            {
                foreach (var instanceId in avatar.boneInstanceIds)
                {
                    if (instanceId == 0) continue;
                    var bone = EditorUtility.InstanceIDToObject(instanceId) as Transform;
                    if (!bone) continue;
                    if (!BoneMapper.BelongsTo(animator.transform, bone)) return false;
                    hits++;
                }
            }
            if (hits > 0) return true;
            if (avatar.boneIds == null) return false;
            foreach (var boneId in avatar.boneIds)
            {
                var bone = ResolveGlobalTransform(boneId);
                if (!bone) continue;
                if (!BoneMapper.BelongsTo(animator.transform, bone)) return false;
                hits++;
            }
            return hits > 0;
        }

        private static List<Baseline> CloneBaselines()
        {
            EnsureStore();
            var clone = new List<Baseline>(store.baselines.Count);
            foreach (var item in store.baselines)
            {
                var copy = new Baseline
                {
                    animator = item.animator,
                    animatorId = item.animatorId,
                    globalId = item.globalId,
                    prefabRootId = item.prefabRootId,
                    prefabRootInstanceId = item.prefabRootInstanceId,
                    modifications = CloneModifications(item.modifications),
                    appliedUnknown = item.appliedUnknown
                };
                foreach (var pair in item.bones) copy.bones[pair.Key] = pair.Value;
                foreach (var pair in item.boneIds) copy.boneIds[pair.Key] = pair.Value;
                foreach (var pair in item.boneInstanceIds) copy.boneInstanceIds[pair.Key] = pair.Value;
                foreach (var pair in item.applied) copy.applied[pair.Key] = pair.Value;
                foreach (var pair in item.boneOverrides)
                    copy.boneOverrides[pair.Key] = pair.Value == null ? null : pair.Value.Clone();
                foreach (var pending in item.unresolvedBones)
                    copy.unresolvedBones.Add(pending == null ? null : pending.Clone());
                clone.Add(copy);
            }
            return clone;
        }

        private static void ReplaceBaselines(List<Baseline> previous)
        {
            EnsureStore();
            store.baselines.Clear();
            store.baselines.AddRange(previous);
        }

        private static void EnsureStore()
        {
            if (store) return;
            store = ScriptableObject.CreateInstance<PoseApplierStore>();
            store.hideFlags = HideFlags.HideAndDontSave;
        }

        private static bool IsMainThread() => UnityEditorInternal.InternalEditorUtility.CurrentThreadIsMainThread();

        private static int Depth(Transform bone)
        {
            int depth = 0;
            for (var t = bone; t; t = t.parent) depth++;
            return depth;
        }

        private readonly struct Write
        {
            internal readonly Transform bone;
            internal readonly Quaternion rotation;
            internal Write(Transform bone, Quaternion rotation)
            {
                this.bone = bone;
                this.rotation = rotation;
            }
        }

        internal enum BaselineState
        {
            Empty,
            Active,
            Unresolved,
            Conflict,
            Legacy
        }

        internal sealed class Baseline
        {
            internal Animator animator;
            internal int animatorId;
            internal string globalId;
            internal string prefabRootId;
            internal int prefabRootInstanceId;
            internal PropertyModification[] modifications;
            internal readonly Dictionary<Transform, Quaternion> bones = new Dictionary<Transform, Quaternion>();
            internal readonly Dictionary<Transform, string> boneIds = new Dictionary<Transform, string>();
            internal readonly Dictionary<Transform, int> boneInstanceIds = new Dictionary<Transform, int>();
            internal readonly Dictionary<Transform, Quaternion> applied = new Dictionary<Transform, Quaternion>();
            internal readonly Dictionary<Transform, BoneOverrideRecord> boneOverrides =
                new Dictionary<Transform, BoneOverrideRecord>();
            internal readonly List<UnresolvedBone> unresolvedBones = new List<UnresolvedBone>();
            internal bool appliedUnknown;
            internal bool HasRecords => bones.Count > 0 || unresolvedBones.Count > 0;
        }

        internal sealed class UnresolvedBone
        {
            internal string globalId;
            internal int instanceId;
            internal Quaternion rotation;
            internal Quaternion applied;
            internal BoneOverrideRecord overrides;

            internal UnresolvedBone Clone() =>
                new UnresolvedBone
                {
                    globalId = globalId,
                    instanceId = instanceId,
                    rotation = rotation,
                    applied = applied,
                    overrides = overrides == null ? null : overrides.Clone()
                };
        }

        internal enum BoneOverrideState
        {
            Missing,
            Captured,
            Unresolved
        }

        internal sealed class BoneOverrideRecord
        {
            internal BoneOverrideState State;
            internal PropertyModification[] Modifications;
            internal SessionModification[] Dump;
            internal bool Legacy;

            internal static BoneOverrideRecord Missing() =>
                new BoneOverrideRecord { State = BoneOverrideState.Missing };

            internal static BoneOverrideRecord Captured(PropertyModification[] modifications) =>
                new BoneOverrideRecord
                {
                    State = BoneOverrideState.Captured,
                    Modifications = modifications ?? Array.Empty<PropertyModification>()
                };

            internal static BoneOverrideRecord Unresolved(SessionModification[] dump) =>
                new BoneOverrideRecord
                {
                    State = BoneOverrideState.Unresolved,
                    Dump = CloneDump(dump)
                };

            internal BoneOverrideRecord Clone()
            {
                return new BoneOverrideRecord
                {
                    State = State,
                    Modifications = CloneModifications(Modifications),
                    Dump = CloneDump(Dump),
                    Legacy = Legacy
                };
            }
        }

        [Serializable]
        private sealed class SessionDump
        {
            public SessionAvatar[] avatars;
        }

        [Serializable]
        private sealed class SessionAvatar
        {
            public string animatorId;
            public int instanceId;
            public string prefabRootId;
            public int prefabRootInstanceId;
            public string[] boneIds;
            public int[] boneInstanceIds;
            public Quaternion[] rotations;
            public Quaternion[] applied;
            public bool appliedUnknown;
            public SessionBoneOverride[] boneOverrides;
            public SessionModification[] modifications;
        }

        [Serializable]
        private sealed class SessionBoneOverride
        {
            public bool captured;
            public bool unresolved;
            public bool legacy;
            public SessionModification[] modifications;
        }

        [Serializable]
        internal sealed class SessionModification
        {
            public string targetId;
            public string propertyPath;
            public string value;
            public string objectReferenceId;
        }
    }

    internal sealed class PoseApplierStore : ScriptableObject
    {
        [SerializeField] internal string payload;
        [NonSerialized] internal readonly List<PoseApplier.Baseline> baselines = new List<PoseApplier.Baseline>();
    }
}
