using System.Collections.Generic;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace PhotoToPose.Editor
{
    // Local rotations computed from a rest snapshot. Does not write to the avatar.
    internal sealed class PoseSolution
    {
        private readonly Dictionary<Bone, Quaternion> locals;
        private readonly HashSet<Bone> skipped;

        internal PoseSolution(Dictionary<Bone, Quaternion> rotations, HashSet<Bone> skippedBones)
        {
            locals = rotations;
            skipped = skippedBones;
        }

        internal IReadOnlyCollection<Bone> Solved => locals.Keys;
        internal IReadOnlyCollection<Bone> Skipped => skipped;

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
