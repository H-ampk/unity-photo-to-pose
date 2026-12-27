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
            return TryFind(animator, out _);
        }

        // Capture the retargeting rest pose. After Apply, rebuild PoseRest in memory from
        // the Reset baseline and the live hierarchy. Do not write Transforms, Undo, dirty
        // the scene, or treat the Reset baseline as a PoseRest.
        internal static bool TryCaptureReferenceRest(Animator animator, out PoseRest rest)
        {
            rest = null;
            if (!IsMainThread()) return false;
            if (!BoneMapper.TryMap(animator, out var map, out _)) return false;
            Prune();
            if (!TryFind(animator, out var baseline) || baseline.bones.Count == 0)
                return PoseRetargeter.TryCaptureRest(map, out rest);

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
            if (HasUnresolvedOverrides(animator)) return false;
            if (HasConflict(animator)) return false;
            return Commit(animator, writes, ApplyUndoName, true);
        }

        internal static bool TryReset(Animator animator)
        {
            LastConflict = null;
            LastFailure = null;
            if (!IsMainThread()) return false;
            Prune();
            if (!BoneMapper.TryMap(animator, out var map, out _)) return false;
            if (!TryFind(animator, out var baseline) || baseline.bones.Count == 0) return false;
            if (HasUnresolvedOverrides(animator)) return false;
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

        private static bool HasUnresolvedOverrides(Animator animator)
        {
            if (!TryFind(animator, out var baseline) || baseline.bones.Count == 0) return false;
            if (!HasBrokenOverrideReferences(baseline)) return false;
            LastFailure = UnresolvedOverrideCode;
            return true;
        }

        private static bool HasBrokenOverrideReferences(Baseline baseline)
        {
            foreach (var bone in baseline.bones.Keys)
            {
                if (!TryCapturedOverrides(baseline, bone, out var captured)) return true;
                foreach (var item in captured)
                    if (item == null || !item.target) return true;
            }
            return false;
        }

        private static bool HasConflict(Animator animator)
        {
            if (!TryFind(animator, out var baseline) || baseline.applied.Count == 0) return false;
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
                if (!applying && TryFind(animator, out var restoreBaseline) &&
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
            if (!TryFind(animator, out var baseline))
            {
                baseline = new Baseline
                {
                    animatorId = animator.GetInstanceID(),
                    globalId = GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString()
                };
                var root = PrefabRoot(animator);
                if (root) baseline.prefabRootId = GlobalObjectId.GetGlobalObjectIdSlow(root).ToString();
                store.baselines.Add(baseline);
            }

            foreach (var write in writes)
            {
                if (!write.bone) return false;
                if (baseline.bones.ContainsKey(write.bone)) continue;
                var current = write.bone.localRotation;
                if (!PoseRetargeter.Normalize(ref current)) current = write.bone.localRotation;
                baseline.bones[write.bone] = current;
                baseline.boneIds[write.bone] = GlobalObjectId.GetGlobalObjectIdSlow(write.bone).ToString();
                if (!CaptureBoneOverrides(animator, baseline, write.bone)) return false;
            }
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
                baseline.boneOverrides[bone] = BoneOverrideRecord.Captured(Array.Empty<PropertyModification>());
                return string.IsNullOrEmpty(baseline.prefabRootId);
            }

            var sources = new HashSet<Object>();
            AddSources(bone, sources);
            if (sources.Count == 0) return false;
            var current = PrefabUtility.GetPropertyModifications(root) ?? Array.Empty<PropertyModification>();
            var captured = new List<PropertyModification>();
            foreach (var item in current)
            {
                if (!IsToolRotation(item, sources)) continue;
                if (item.target == null) return false;
                captured.Add(CloneModification(item));
            }
            baseline.boneOverrides[bone] = BoneOverrideRecord.Captured(captured.ToArray());
            return true;
        }

        private static bool CanRestoreOverrides(Animator animator, Baseline baseline)
        {
            var root = PrefabRoot(animator);
            if (!root) return string.IsNullOrEmpty(baseline.prefabRootId);

            var sources = new HashSet<Object>();
            foreach (var bone in baseline.bones.Keys)
            {
                if (!bone) return false;
                if (!TryCapturedOverrides(baseline, bone, out var captured)) return false;
                foreach (var item in captured)
                    if (item == null || !item.target) return false;
                AddSources(bone, sources);
            }
            return baseline.bones.Count == 0 || sources.Count > 0;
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
                if (item.animatorId == id || item.globalId == globalId)
                {
                    baseline = item;
                    return item.bones.Count > 0;
                }
            }
            return false;
        }

        private static void Remove(Animator animator)
        {
            if (!animator || store == null) return;
            int id = animator.GetInstanceID();
            string globalId = GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString();
            store.baselines.RemoveAll(item => item.animatorId == id || item.globalId == globalId);
        }

        private static void Prune()
        {
            EnsureStore();
            for (int i = store.baselines.Count - 1; i >= 0; i--)
            {
                var item = store.baselines[i];
                var animator = EditorUtility.InstanceIDToObject(item.animatorId) as Animator;
                if (!animator && !string.IsNullOrEmpty(item.globalId) &&
                    GlobalObjectId.TryParse(item.globalId, out var parsed))
                    animator = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) as Animator;
                if (!animator)
                {
                    store.baselines.RemoveAt(i);
                    continue;
                }
                item.animatorId = animator.GetInstanceID();
                var stale = new List<Transform>();
                foreach (var bone in item.bones.Keys)
                    if (!bone) stale.Add(bone);
                foreach (var bone in stale)
                {
                    item.bones.Remove(bone);
                    item.boneIds.Remove(bone);
                    item.applied.Remove(bone);
                    item.boneOverrides.Remove(bone);
                }
                if (item.bones.Count == 0) store.baselines.RemoveAt(i);
            }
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
                var bones = new List<string>();
                var instanceIds = new List<int>();
                var rotations = new List<Quaternion>();
                var applied = new List<Quaternion>();
                var overrides = new List<SessionBoneOverride>();
                foreach (var pair in item.bones)
                {
                    if (!pair.Key) continue;
                    bones.Add(item.boneIds.TryGetValue(pair.Key, out var id)
                        ? id
                        : GlobalObjectId.GetGlobalObjectIdSlow(pair.Key).ToString());
                    instanceIds.Add(pair.Key.GetInstanceID());
                    rotations.Add(pair.Value);
                    applied.Add(item.applied.TryGetValue(pair.Key, out var last) ? last : pair.Value);
                    overrides.Add(SerializeBoneOverride(
                        item.boneOverrides.TryGetValue(pair.Key, out var record) ? record : null));
                }
                dump.avatars[i] = new SessionAvatar
                {
                    animatorId = item.globalId ?? "",
                    instanceId = item.animatorId,
                    prefabRootId = item.prefabRootId ?? "",
                    boneIds = bones.ToArray(),
                    boneInstanceIds = instanceIds.ToArray(),
                    rotations = rotations.ToArray(),
                    applied = applied.ToArray(),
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
                    modifications = Array.Empty<SessionModification>()
                };
            }
            if (record.State == BoneOverrideState.Unresolved)
            {
                return new SessionBoneOverride
                {
                    captured = true,
                    unresolved = true,
                    modifications = CloneDump(record.Dump) ?? Array.Empty<SessionModification>()
                };
            }
            return new SessionBoneOverride
            {
                captured = true,
                unresolved = false,
                modifications = SerializeModifications(record.Modifications ?? Array.Empty<PropertyModification>())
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
                if (!animator || avatar.rotations == null) continue;
                var baseline = new Baseline
                {
                    animatorId = animator.GetInstanceID(),
                    globalId = string.IsNullOrEmpty(avatar.animatorId)
                        ? GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString()
                        : avatar.animatorId,
                    prefabRootId = avatar.prefabRootId ?? "",
                    modifications = DeserializeModifications(avatar.modifications)
                };
                int count = avatar.rotations.Length;
                bool resolved = true;
                for (int i = 0; i < count; i++)
                {
                    var bone = ResolveBone(avatar, i);
                    var rotation = avatar.rotations[i];
                    if (!bone || !PoseRetargeter.Normalize(ref rotation))
                    {
                        resolved = false;
                        break;
                    }
                    baseline.bones[bone] = rotation;
                    baseline.boneIds[bone] = avatar.boneIds != null && i < avatar.boneIds.Length
                        ? avatar.boneIds[i]
                        : GlobalObjectId.GetGlobalObjectIdSlow(bone).ToString();
                    var applied = avatar.applied != null && i < avatar.applied.Length
                        ? avatar.applied[i]
                        : rotation;
                    if (!PoseRetargeter.Normalize(ref applied))
                    {
                        resolved = false;
                        break;
                    }
                    baseline.applied[bone] = applied;
                    baseline.boneOverrides[bone] = RestoreBoneOverrides(avatar, baseline, bone, i);
                }
                if (resolved && baseline.bones.Count > 0) store.baselines.Add(baseline);
            }
        }

        private static BoneOverrideRecord RestoreBoneOverrides(
            SessionAvatar avatar, Baseline baseline, Transform bone, int index)
        {
            if (avatar.boneOverrides != null && index < avatar.boneOverrides.Length)
            {
                var recorded = avatar.boneOverrides[index];
                if (recorded == null || !recorded.captured) return BoneOverrideRecord.Missing();
                if (recorded.unresolved)
                    return RetryUnresolved(recorded.modifications);
                var restored = DeserializeModifications(recorded.modifications);
                return restored == null
                    ? BoneOverrideRecord.Unresolved(recorded.modifications)
                    : BoneOverrideRecord.Captured(restored);
            }

            if (avatar.modifications != null && baseline.modifications == null)
                return BoneOverrideRecord.Unresolved(avatar.modifications);
            if (baseline.modifications == null) return BoneOverrideRecord.Captured(Array.Empty<PropertyModification>());
            var sources = new HashSet<Object>();
            AddSources(bone, sources);
            var captured = new List<PropertyModification>();
            foreach (var item in baseline.modifications)
            {
                if (item == null || !item.target) return BoneOverrideRecord.Unresolved(avatar.modifications);
                if (!IsToolRotation(item, sources)) continue;
                captured.Add(CloneModification(item));
            }
            return BoneOverrideRecord.Captured(captured.ToArray());
        }

        private static BoneOverrideRecord RetryUnresolved(SessionModification[] dump)
        {
            var restored = DeserializeModifications(dump);
            return restored == null
                ? BoneOverrideRecord.Unresolved(dump)
                : BoneOverrideRecord.Captured(restored);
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
            var byId = EditorUtility.InstanceIDToObject(avatar.instanceId) as Animator;
            if (byId) return byId;
            if (!string.IsNullOrEmpty(avatar.animatorId) &&
                GlobalObjectId.TryParse(avatar.animatorId, out var parsed))
                return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) as Animator;
            return null;
        }

        private static Transform ResolveBone(SessionAvatar avatar, int index)
        {
            if (avatar.boneInstanceIds != null && index < avatar.boneInstanceIds.Length)
            {
                var byId = EditorUtility.InstanceIDToObject(avatar.boneInstanceIds[index]) as Transform;
                if (byId) return byId;
            }
            if (avatar.boneIds != null && index < avatar.boneIds.Length &&
                GlobalObjectId.TryParse(avatar.boneIds[index], out var parsed))
                return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) as Transform;
            return null;
        }

        private static List<Baseline> CloneBaselines()
        {
            EnsureStore();
            var clone = new List<Baseline>(store.baselines.Count);
            foreach (var item in store.baselines)
            {
                var copy = new Baseline
                {
                    animatorId = item.animatorId,
                    globalId = item.globalId,
                    prefabRootId = item.prefabRootId,
                    modifications = CloneModifications(item.modifications)
                };
                foreach (var pair in item.bones) copy.bones[pair.Key] = pair.Value;
                foreach (var pair in item.boneIds) copy.boneIds[pair.Key] = pair.Value;
                foreach (var pair in item.applied) copy.applied[pair.Key] = pair.Value;
                foreach (var pair in item.boneOverrides)
                    copy.boneOverrides[pair.Key] = pair.Value == null ? null : pair.Value.Clone();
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

        internal sealed class Baseline
        {
            internal int animatorId;
            internal string globalId;
            internal string prefabRootId;
            internal PropertyModification[] modifications;
            internal readonly Dictionary<Transform, Quaternion> bones = new Dictionary<Transform, Quaternion>();
            internal readonly Dictionary<Transform, string> boneIds = new Dictionary<Transform, string>();
            internal readonly Dictionary<Transform, Quaternion> applied = new Dictionary<Transform, Quaternion>();
            internal readonly Dictionary<Transform, BoneOverrideRecord> boneOverrides =
                new Dictionary<Transform, BoneOverrideRecord>();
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
                    Dump = CloneDump(Dump)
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
            public string[] boneIds;
            public int[] boneInstanceIds;
            public Quaternion[] rotations;
            public Quaternion[] applied;
            public SessionBoneOverride[] boneOverrides;
            public SessionModification[] modifications;
        }

        [Serializable]
        private sealed class SessionBoneOverride
        {
            public bool captured;
            public bool unresolved;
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
