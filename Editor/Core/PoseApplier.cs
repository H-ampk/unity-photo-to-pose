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
    // of local rotations taken immediately before the first successful write of each bone.
    [InitializeOnLoad]
    internal static class PoseApplier
    {
        internal const string ApplyUndoName = "Apply Pose";
        internal const string ResetUndoName = "Reset Pose";
        private const string SessionKey = "PhotoToPose.PoseApplier.Baselines.v1";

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

        internal static bool HasBaseline(Animator animator)
        {
            Prune();
            return TryFind(animator, out _);
        }

        // Capture the retargeting rest pose. After Apply, reconstruct from the stored
        // baseline so a later solve does not treat the posed avatar as the new rest.
        internal static bool TryCaptureReferenceRest(Animator animator, out PoseRest rest)
        {
            rest = null;
            if (!IsMainThread()) return false;
            if (!BoneMapper.TryMap(animator, out var map, out _)) return false;
            Prune();
            if (!TryFind(animator, out var baseline) || baseline.bones.Count == 0)
                return PoseRetargeter.TryCaptureRest(map, out rest);

            var snapshot = new List<Write>();
            foreach (var bone in animator.GetComponentsInChildren<Transform>(true))
            {
                if (!bone) continue;
                snapshot.Add(new Write(bone, bone.localRotation));
            }

            try
            {
                var writes = new List<Write>(baseline.bones.Count);
                foreach (var pair in baseline.bones)
                {
                    if (!pair.Key || !BoneMapper.BelongsTo(animator.transform, pair.Key)) return false;
                    var rotation = pair.Value;
                    if (!PoseRetargeter.Normalize(ref rotation)) return false;
                    writes.Add(new Write(pair.Key, rotation));
                }
                writes.Sort((a, b) => Depth(a.bone).CompareTo(Depth(b.bone)));
                foreach (var write in writes)
                    write.bone.localRotation = write.rotation;
                return PoseRetargeter.TryCaptureRest(map, out rest);
            }
            finally
            {
                Restore(snapshot);
            }
        }

        internal static bool TryApply(Animator animator, PoseSolution solution)
        {
            if (!IsMainThread() || solution == null) return false;
            if (!BoneMapper.TryMap(animator, out var map, out _)) return false;
            if (!solution.Matches(animator, map)) return false;
            if (!TryCollect(map, solution, out var writes) || writes.Count == 0) return false;
            return Commit(animator, writes, ApplyUndoName, true);
        }

        internal static bool TryReset(Animator animator)
        {
            if (!IsMainThread()) return false;
            Prune();
            if (!BoneMapper.TryMap(animator, out var map, out _)) return false;
            if (!TryFind(animator, out var baseline) || baseline.bones.Count == 0) return false;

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
            SyncPayload();
            Persist();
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

                SyncPayload();
                var recorded = new Object[writes.Count + 1];
                for (int i = 0; i < writes.Count; i++) recorded[i] = writes[i].bone;
                recorded[writes.Count] = store;
                Undo.RecordObjects(recorded, undoName);
                if (applying) CaptureMissing(animator, writes);

                foreach (var write in writes)
                {
                    if (!write.bone) throw new InvalidOperationException();
                    write.bone.localRotation = write.rotation;
                    if (PrefabUtility.IsPartOfPrefabInstance(write.bone))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(write.bone);
                }

                if (!applying) Remove(animator);
                SyncPayload();
                Persist();
                Undo.CollapseUndoOperations(group);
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

        private static void CaptureMissing(Animator animator, List<Write> writes)
        {
            if (!TryFind(animator, out var baseline))
            {
                baseline = new Baseline
                {
                    animatorId = animator.GetInstanceID(),
                    globalId = GlobalObjectId.GetGlobalObjectIdSlow(animator).ToString()
                };
                store.baselines.Add(baseline);
            }

            foreach (var write in writes)
            {
                if (baseline.bones.ContainsKey(write.bone)) continue;
                var current = write.bone.localRotation;
                if (!PoseRetargeter.Normalize(ref current)) current = write.bone.localRotation;
                baseline.bones[write.bone] = current;
                baseline.boneIds[write.bone] = GlobalObjectId.GetGlobalObjectIdSlow(write.bone).ToString();
            }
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
                foreach (var pair in item.bones)
                {
                    if (!pair.Key) continue;
                    bones.Add(item.boneIds.TryGetValue(pair.Key, out var id)
                        ? id
                        : GlobalObjectId.GetGlobalObjectIdSlow(pair.Key).ToString());
                    instanceIds.Add(pair.Key.GetInstanceID());
                    rotations.Add(pair.Value);
                }
                dump.avatars[i] = new SessionAvatar
                {
                    animatorId = item.globalId ?? "",
                    instanceId = item.animatorId,
                    boneIds = bones.ToArray(),
                    boneInstanceIds = instanceIds.ToArray(),
                    rotations = rotations.ToArray()
                };
            }
            return JsonUtility.ToJson(dump);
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
                        : avatar.animatorId
                };
                int count = avatar.rotations.Length;
                for (int i = 0; i < count; i++)
                {
                    var bone = ResolveBone(avatar, i);
                    var rotation = avatar.rotations[i];
                    if (!bone || !PoseRetargeter.Normalize(ref rotation)) continue;
                    baseline.bones[bone] = rotation;
                    baseline.boneIds[bone] = avatar.boneIds != null && i < avatar.boneIds.Length
                        ? avatar.boneIds[i]
                        : GlobalObjectId.GetGlobalObjectIdSlow(bone).ToString();
                }
                if (baseline.bones.Count > 0) store.baselines.Add(baseline);
            }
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
                var copy = new Baseline { animatorId = item.animatorId, globalId = item.globalId };
                foreach (var pair in item.bones) copy.bones[pair.Key] = pair.Value;
                foreach (var pair in item.boneIds) copy.boneIds[pair.Key] = pair.Value;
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
            internal readonly Dictionary<Transform, Quaternion> bones = new Dictionary<Transform, Quaternion>();
            internal readonly Dictionary<Transform, string> boneIds = new Dictionary<Transform, string>();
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
            public string[] boneIds;
            public int[] boneInstanceIds;
            public Quaternion[] rotations;
        }
    }

    internal sealed class PoseApplierStore : ScriptableObject
    {
        [SerializeField] internal string payload;
        [NonSerialized] internal readonly List<PoseApplier.Baseline> baselines = new List<PoseApplier.Baseline>();
    }
}
