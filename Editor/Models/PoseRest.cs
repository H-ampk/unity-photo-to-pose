using System.Collections.Generic;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace PhotoToPose.Editor
{
    // Snapshot of the pose used as the retargeting reference. Capture before applying.
    internal sealed class PoseRest
    {
        private readonly Animator owner;
        private readonly Avatar avatar;
        private readonly Transform root;
        private readonly Dictionary<Bone, Transform> bones;
        private readonly Dictionary<Transform, Vector3> localPositions;
        private readonly Dictionary<Transform, Quaternion> localRotations;
        private readonly Dictionary<Transform, Vector3> localScales;
        private readonly Dictionary<Transform, Vector3> worldPositions;
        private readonly Dictionary<Transform, Quaternion> worldRotations;
        private readonly Dictionary<Transform, Vector3> worldScales;

        internal PoseRest(Animator animator, Dictionary<Bone, Transform> mapped,
            Dictionary<Transform, Vector3> positions, Dictionary<Transform, Quaternion> rotations,
            Dictionary<Transform, Vector3> scales, Dictionary<Transform, Vector3> worlds,
            Dictionary<Transform, Quaternion> worldRots, Dictionary<Transform, Vector3> worldScale)
        {
            owner = animator;
            avatar = animator.avatar;
            root = animator.transform;
            bones = mapped;
            localPositions = positions;
            localRotations = rotations;
            localScales = scales;
            worldPositions = worlds;
            worldRotations = worldRots;
            worldScales = worldScale;
        }

        internal Transform Root => root;
        internal Animator Owner => owner;

        internal bool BelongsTo(Animator animator) =>
            animator && owner == animator && avatar && animator.avatar == avatar && root;

        internal bool Matches(BoneMap map)
        {
            if (map == null || !owner || !avatar || owner.avatar != avatar || !root) return false;
            foreach (var pair in bones)
            {
                if (!pair.Value || !map.TryGetBone(pair.Key, out var current) || current != pair.Value)
                    return false;
            }
            return true;
        }

        internal bool TryGetBone(Bone id, out Transform bone) => bones.TryGetValue(id, out bone) && bone;

        internal bool TryGetLocal(Transform bone, out Vector3 position, out Quaternion rotation, out Vector3 scale)
        {
            position = default;
            rotation = Quaternion.identity;
            scale = Vector3.one;
            return bone && localPositions.TryGetValue(bone, out position) &&
                   localRotations.TryGetValue(bone, out rotation) &&
                   localScales.TryGetValue(bone, out scale);
        }

        internal bool TryGetWorld(Transform bone, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;
            return bone && worldPositions.TryGetValue(bone, out position) &&
                   worldRotations.TryGetValue(bone, out rotation);
        }

        internal bool TryGetWorldScale(Transform bone, out Vector3 scale)
        {
            scale = Vector3.one;
            return bone && worldScales.TryGetValue(bone, out scale);
        }

        internal IEnumerable<Transform> Hierarchy => localPositions.Keys;
    }
}
