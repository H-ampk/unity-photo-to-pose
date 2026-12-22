using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace PhotoToPose.Editor
{
    internal static class BoneMapper
    {
        internal static bool TryMap(Animator animator, out BoneMap map,
            out IReadOnlyList<BoneDiagnostic> diagnostics)
        {
            map = null;
            var issues = new List<BoneDiagnostic>();
            diagnostics = issues.AsReadOnly();
            var invalid = CheckTarget(animator);
            if (invalid.HasValue)
            {
                issues.Add(new BoneDiagnostic(invalid.Value));
                return false;
            }

            var bones = new Dictionary<Bone, Transform>();
            bool Read(IReadOnlyList<Bone> ids)
            {
                foreach (var id in ids)
                {
                    try
                    {
                        bones.Add(id, animator.GetBoneTransform(id));
                    }
                    catch (Exception ex) when (ex is InvalidOperationException || ex is UnityException ||
                                               ex is IndexOutOfRangeException)
                    {
                        issues.Add(new BoneDiagnostic(BoneIssue.LookupFailed, id));
                        return false;
                    }
                }
                return true;
            }

            if (!Read(BoneMap.Required) || !Read(BoneMap.Optional)) return false;
            if (!Validate(animator.transform, bones, issues)) return false;
            map = new BoneMap(animator, bones);
            return true;
        }

        private static BoneIssue? CheckTarget(Animator animator)
        {
            if (!animator) return BoneIssue.MissingAnimator;
            var go = animator.gameObject;
            var scene = go.scene;
            if (EditorUtility.IsPersistent(animator) || !scene.IsValid() || !scene.isLoaded ||
                EditorSceneManager.IsPreviewScene(scene) || PrefabStageUtility.GetPrefabStage(go) != null)
                return BoneIssue.InvalidSceneObject;
            var avatar = animator.avatar;
            if (!avatar) return BoneIssue.MissingAvatar;
            if (!avatar.isValid) return BoneIssue.InvalidAvatar;
            if (!avatar.isHuman) return BoneIssue.NotHumanoid;
            return null;
        }

        // Ordered from the torso outwards. Missing optional entries are skipped.
        private static readonly Bone[][] Chains =
        {
            new[] { Bone.Hips, Bone.Spine, Bone.Chest, Bone.UpperChest, Bone.Neck, Bone.Head },
            new[] { Bone.Spine, Bone.LeftShoulder, Bone.LeftUpperArm, Bone.LeftLowerArm, Bone.LeftHand },
            new[] { Bone.Spine, Bone.RightShoulder, Bone.RightUpperArm, Bone.RightLowerArm, Bone.RightHand },
            new[] { Bone.Hips, Bone.LeftUpperLeg, Bone.LeftLowerLeg, Bone.LeftFoot, Bone.LeftToes },
            new[] { Bone.Hips, Bone.RightUpperLeg, Bone.RightLowerLeg, Bone.RightFoot, Bone.RightToes }
        };

        internal static bool Validate(Transform root, IReadOnlyDictionary<Bone, Transform> bones,
            List<BoneDiagnostic> issues)
        {
            var assigned = new Dictionary<Transform, Bone>();
            void Check(Bone id, bool required)
            {
                bones.TryGetValue(id, out var bone);
                if (!bone)
                {
                    var issue = required ? BoneIssue.MissingRequiredBone : BoneIssue.MissingOptionalBone;
                    if (!ReferenceEquals(bone, null)) issue = BoneIssue.DestroyedBone;
                    issues.Add(new BoneDiagnostic(issue, id));
                }
                else if (!BelongsTo(root, bone))
                    issues.Add(new BoneDiagnostic(BoneIssue.InvalidHierarchy, id));
                else if (!assigned.TryAdd(bone, id))
                    issues.Add(new BoneDiagnostic(BoneIssue.DuplicateBone, id));
            }

            foreach (var id in BoneMap.Required) Check(id, true);
            foreach (var id in BoneMap.Optional) Check(id, false);
            if (issues.Exists(issue => !issue.IsWarning)) return false;

            foreach (var chain in Chains)
            {
                Bone previous = chain[0];
                for (int i = 1; i < chain.Length; i++)
                {
                    var id = chain[i];
                    if (!bones.TryGetValue(id, out var bone) || !bone) continue;
                    // Skip Twist and other unmapped transforms, but never cross another limb.
                    var parent = bone.parent;
                    while (parent && !assigned.ContainsKey(parent)) parent = parent.parent;
                    bool armRoot = chain[0] == Bone.Spine && previous == Bone.Spine;
                    if (!parent || (parent != bones[previous] &&
                        !(armRoot && (assigned[parent] == Bone.Chest || assigned[parent] == Bone.UpperChest))))
                        issues.Add(new BoneDiagnostic(BoneIssue.InvalidHierarchy, id));
                    previous = id;
                }
            }
            return !issues.Exists(issue => !issue.IsWarning);
        }

        internal static bool BelongsTo(Transform root, Transform bone)
        {
            if (!bone.IsChildOf(root)) return false;
            for (var t = bone; t != root; t = t.parent)
                if (t.TryGetComponent<Animator>(out var nested) && nested.avatar) return false;
            return true;
        }
    }
}
