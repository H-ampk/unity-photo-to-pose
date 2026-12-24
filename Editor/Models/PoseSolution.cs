using System.Collections.Generic;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace PhotoToPose.Editor
{
    internal enum PoseSkipReason
    {
        MissingBone,
        LowConfidence,
        InvalidDirection,
        SolveFailed,
        Unsupported
    }

    // Local rotations computed from a rest snapshot. Does not write to the avatar.
    internal sealed class PoseSolution
    {
        private readonly Dictionary<Bone, Quaternion> locals;
        private readonly HashSet<Bone> skipped;
        private readonly Dictionary<Bone, PoseSkipReason> reasons;
        private readonly PoseRest rest;

        internal PoseSolution(Dictionary<Bone, Quaternion> rotations, HashSet<Bone> skippedBones, PoseRest source)
            : this(rotations, skippedBones, null, source)
        {
        }

        internal PoseSolution(
            Dictionary<Bone, Quaternion> rotations,
            HashSet<Bone> skippedBones,
            Dictionary<Bone, PoseSkipReason> skipReasons,
            PoseRest source)
        {
            locals = rotations;
            skipped = skippedBones;
            reasons = skipReasons ?? new Dictionary<Bone, PoseSkipReason>();
            rest = source;
        }

        internal IReadOnlyCollection<Bone> Solved => locals.Keys;
        internal IReadOnlyCollection<Bone> Skipped => skipped;
        internal PoseRest Rest => rest;

        internal bool TryGetSkipReason(Bone id, out PoseSkipReason reason) =>
            reasons.TryGetValue(id, out reason);

        internal bool Matches(Animator animator, BoneMap map) =>
            rest != null && rest.BelongsTo(animator) && rest.Matches(map);

        internal bool TryGetLocalRotation(Bone id, out Quaternion rotation)
        {
            if (locals.TryGetValue(id, out rotation) && PoseRetargeter.IsFinite(rotation))
                return true;
            rotation = Quaternion.identity;
            return false;
        }

        internal bool WasSkipped(Bone id) => skipped.Contains(id);
    }
}
