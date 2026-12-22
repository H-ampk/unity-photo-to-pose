using System;
using System.Collections.Generic;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace PhotoToPose.Editor
{
    internal enum BoneIssue
    {
        MissingAnimator, InvalidSceneObject, MissingAvatar, InvalidAvatar, NotHumanoid,
        MissingRequiredBone, MissingOptionalBone, DestroyedBone, DuplicateBone,
        InvalidHierarchy, LookupFailed
    }

    internal readonly struct BoneDiagnostic
    {
        internal BoneIssue Issue { get; }
        internal Bone? BoneId { get; }
        internal bool IsWarning => Issue == BoneIssue.MissingOptionalBone;

        internal BoneDiagnostic(BoneIssue issue, Bone? bone = null)
        {
            Issue = issue;
            BoneId = bone;
        }
    }

    // A short-lived snapshot. Map again for each operation, never across target changes.
    internal sealed class BoneMap
    {
        internal static IReadOnlyList<Bone> Required { get; } = Array.AsReadOnly(new[]
        {
            Bone.Hips, Bone.Spine, Bone.Head,
            Bone.LeftUpperArm, Bone.LeftLowerArm, Bone.LeftHand,
            Bone.RightUpperArm, Bone.RightLowerArm, Bone.RightHand,
            Bone.LeftUpperLeg, Bone.LeftLowerLeg, Bone.LeftFoot,
            Bone.RightUpperLeg, Bone.RightLowerLeg, Bone.RightFoot
        });

        internal static IReadOnlyList<Bone> Optional { get; } = Array.AsReadOnly(new[]
        {
            Bone.Chest, Bone.UpperChest, Bone.Neck, Bone.LeftShoulder,
            Bone.RightShoulder, Bone.LeftToes, Bone.RightToes
        });

        private readonly Dictionary<Bone, Transform> bones;
        private readonly Animator owner;
        private readonly Avatar avatar;

        internal BoneMap(Animator animator, Dictionary<Bone, Transform> mapped)
        {
            owner = animator;
            avatar = animator.avatar;
            bones = new Dictionary<Bone, Transform>(mapped);
        }

        internal bool TryGetBone(Bone id, out Transform bone)
        {
            bone = null;
            if (!owner || !avatar || owner.avatar != avatar ||
                !bones.TryGetValue(id, out var value) || !value ||
                !BoneMapper.BelongsTo(owner.transform, value)) return false;
            bone = value;
            return true;
        }
    }
}
