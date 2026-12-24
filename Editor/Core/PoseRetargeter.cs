using System.Collections.Generic;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;
using Landmark = PhotoToPose.Editor.PoseData.Landmark;

namespace PhotoToPose.Editor
{
    // Computes local rotations from world landmarks. Does not write Transform values.
    internal static class PoseRetargeter
    {
        internal const float MinConfidence = .5f;
        internal const float MinLength = 1e-5f;

        // MediaPipe world: +X subject's left, +Y down, -Z toward the camera / subject's front.
        // Unity: +X avatar right, +Y up, +Z avatar forward.
        // ToUnity is a coordinate-frame map, not a rotation: diag(-1,-1,-1) has determinant -1.
        // Bone swing is computed later with Quaternion.FromToRotation on the converted directions.
        internal static Vector3 ToUnity(Landmark point) => new Vector3(-point.X, -point.Y, -point.Z);

        private static readonly Bone[] Order =
        {
            Bone.Hips, Bone.Spine, Bone.Chest, Bone.UpperChest, Bone.Neck, Bone.Head,
            Bone.LeftShoulder, Bone.LeftUpperArm, Bone.LeftLowerArm,
            Bone.RightShoulder, Bone.RightUpperArm, Bone.RightLowerArm,
            Bone.LeftUpperLeg, Bone.LeftLowerLeg, Bone.LeftFoot, Bone.LeftToes,
            Bone.RightUpperLeg, Bone.RightLowerLeg, Bone.RightFoot, Bone.RightToes
        };

        private static readonly Dictionary<Bone, Bone> Child = new Dictionary<Bone, Bone>
        {
            { Bone.Spine, Bone.Head },
            { Bone.Chest, Bone.Head },
            { Bone.UpperChest, Bone.Head },
            { Bone.Neck, Bone.Head },
            { Bone.LeftShoulder, Bone.LeftUpperArm },
            { Bone.LeftUpperArm, Bone.LeftLowerArm },
            { Bone.LeftLowerArm, Bone.LeftHand },
            { Bone.RightShoulder, Bone.RightUpperArm },
            { Bone.RightUpperArm, Bone.RightLowerArm },
            { Bone.RightLowerArm, Bone.RightHand },
            { Bone.LeftUpperLeg, Bone.LeftLowerLeg },
            { Bone.LeftLowerLeg, Bone.LeftFoot },
            { Bone.LeftFoot, Bone.LeftToes },
            { Bone.RightUpperLeg, Bone.RightLowerLeg },
            { Bone.RightLowerLeg, Bone.RightFoot },
            { Bone.RightFoot, Bone.RightToes }
        };

        internal static bool TryCaptureRest(BoneMap map, out PoseRest rest) =>
            TryCaptureRest(map, null, out rest);

        // restLocals, when set, replaces live local rotations for those transforms.
        // Worlds are then rebuilt in memory so Apply can recapture rest without writing bones.
        internal static bool TryCaptureRest(
            BoneMap map,
            IReadOnlyDictionary<Transform, Quaternion> restLocals,
            out PoseRest rest)
        {
            rest = null;
            if (map == null) return false;
            var mapped = new Dictionary<Bone, Transform>();
            foreach (var id in BoneMap.Required)
            {
                if (!map.TryGetBone(id, out var bone)) return false;
                mapped.Add(id, bone);
            }
            foreach (var id in BoneMap.Optional)
                if (map.TryGetBone(id, out var bone)) mapped.Add(id, bone);

            if (!map.TryGetBone(Bone.Hips, out var hips) || !hips) return false;
            var animator = hips.GetComponentInParent<Animator>();
            if (!animator) return false;

            var positions = new Dictionary<Transform, Vector3>();
            var rotations = new Dictionary<Transform, Quaternion>();
            var scales = new Dictionary<Transform, Vector3>();
            var worlds = new Dictionary<Transform, Vector3>();
            var worldRots = new Dictionary<Transform, Quaternion>();
            var worldScales = new Dictionary<Transform, Vector3>();
            var hierarchy = animator.GetComponentsInChildren<Transform>(true);
            var live = new HashSet<Transform>();
            foreach (var t in hierarchy)
            {
                if (!t) return false;
                live.Add(t);
                positions[t] = t.localPosition;
                scales[t] = t.localScale;
                var rotation = t.localRotation;
                if (restLocals != null && restLocals.TryGetValue(t, out var stored))
                    rotation = stored;
                if (restLocals != null && !Normalize(ref rotation)) return false;
                rotations[t] = rotation;
            }

            if (restLocals != null)
            {
                foreach (var pair in restLocals)
                    if (!pair.Key || !live.Contains(pair.Key)) return false;
                if (!TryRebuildWorlds(animator.transform, positions, rotations, scales,
                    worlds, worldRots, worldScales))
                    return false;
            }
            else
            {
                foreach (var t in hierarchy)
                {
                    worlds[t] = t.position;
                    worldRots[t] = t.rotation;
                    worldScales[t] = t.lossyScale;
                }
            }

            rest = new PoseRest(animator, mapped, positions, rotations, scales, worlds, worldRots, worldScales);
            return true;
        }

        private static bool TryRebuildWorlds(
            Transform root,
            Dictionary<Transform, Vector3> positions,
            Dictionary<Transform, Quaternion> rotations,
            Dictionary<Transform, Vector3> scales,
            Dictionary<Transform, Vector3> worlds,
            Dictionary<Transform, Quaternion> worldRots,
            Dictionary<Transform, Vector3> worldScales)
        {
            if (!root) return false;
            var ordered = new List<Transform>(positions.Keys);
            ordered.Sort((a, b) => Depth(a).CompareTo(Depth(b)));
            var matrices = new Dictionary<Transform, Matrix4x4>();
            foreach (var t in ordered)
            {
                Matrix4x4 parentMatrix;
                if (t.parent && positions.ContainsKey(t.parent))
                {
                    if (!matrices.TryGetValue(t.parent, out parentMatrix))
                        return false;
                }
                else if (t.parent)
                    parentMatrix = t.parent.localToWorldMatrix;
                else
                    parentMatrix = Matrix4x4.identity;

                Quaternion parentRot;
                if (t.parent && positions.ContainsKey(t.parent))
                {
                    if (!worldRots.TryGetValue(t.parent, out parentRot))
                        return false;
                }
                else if (t.parent)
                    parentRot = t.parent.rotation;
                else
                    parentRot = Quaternion.identity;

                if (!TryComposeWorld(parentMatrix, parentRot, positions[t], rotations[t], scales[t],
                    out var world, out var worldPos, out var worldRot, out var worldScale))
                    return false;
                matrices[t] = world;
                worlds[t] = worldPos;
                worldRots[t] = worldRot;
                worldScales[t] = worldScale;
            }
            return worlds.ContainsKey(root);
        }

        private static bool TryComposeWorld(
            Matrix4x4 parent,
            Quaternion parentRotation,
            Vector3 localPosition,
            Quaternion localRotation,
            Vector3 localScale,
            out Matrix4x4 world,
            out Vector3 position,
            out Quaternion rotation,
            out Vector3 scale)
        {
            if (!Normalize(ref parentRotation) || !Normalize(ref localRotation))
            {
                world = Matrix4x4.identity;
                position = default;
                rotation = Quaternion.identity;
                scale = Vector3.one;
                return false;
            }
            world = parent * Matrix4x4.TRS(localPosition, localRotation, localScale);
            position = world.GetColumn(3);
            rotation = parentRotation * localRotation;
            scale = world.lossyScale;
            return IsFinite(position) && Normalize(ref rotation) && IsFinite(scale);
        }

        private static int Depth(Transform bone)
        {
            int depth = 0;
            for (var t = bone; t; t = t.parent) depth++;
            return depth;
        }

        internal static bool TrySolve(PoseData pose, BoneMap map, PoseRest rest, out PoseSolution solution)
        {
            solution = null;
            if (pose == null || map == null || rest == null || !rest.Matches(map) ||
                pose.WorldLandmarks == null || pose.WorldLandmarks.Count != PoseData.LandmarkCount)
                return false;

            var points = new Vector3[PoseData.LandmarkCount];
            var usable = new bool[PoseData.LandmarkCount];
            for (int i = 0; i < points.Length; i++)
            {
                var lm = pose.WorldLandmarks[i];
                points[i] = ToUnity(lm);
                usable[i] = IsFinite(points[i]) && IsFinite(lm.Visibility) && IsFinite(lm.Presence) &&
                            Mathf.Min(lm.Visibility, lm.Presence) >= MinConfidence;
            }

            var solved = new Dictionary<Bone, Quaternion>();
            var skipped = new HashSet<Bone>();
            var reasons = new Dictionary<Bone, PoseSkipReason>();
            var mapped = new HashSet<Transform>();
            foreach (var id in BoneMap.Required)
                if (rest.TryGetBone(id, out var required)) mapped.Add(required);
            foreach (var id in BoneMap.Optional)
                if (rest.TryGetBone(id, out var optional)) mapped.Add(optional);

            // Mapped bones start from PoseRest so repeated solves stay rest-relative.
            // Unmapped intermediates keep their live rotation; Apply never writes them.
            var locals = new Dictionary<Transform, Quaternion>();
            foreach (var t in rest.Hierarchy)
            {
                if (!t || !rest.TryGetLocal(t, out _, out var rotation, out _)) return false;
                locals[t] = mapped.Contains(t) ? rotation : t.localRotation;
            }

            foreach (var id in Order)
            {
                if (!rest.TryGetBone(id, out var bone))
                {
                    Skip(id, PoseSkipReason.MissingBone, skipped, reasons);
                    continue;
                }
                if (!TryTargetRotation(id, bone, points, usable, rest, locals, out var world))
                {
                    Skip(id, ClassifySkip(id, usable), skipped, reasons);
                    KeepCurrent(bone, locals);
                    continue;
                }
                if (!TryParentWorld(bone, rest, locals, out _, out var parentWorld) ||
                    !TryLocal(parentWorld, world, out var local))
                {
                    Skip(id, PoseSkipReason.SolveFailed, skipped, reasons);
                    KeepCurrent(bone, locals);
                    continue;
                }
                locals[bone] = local;
                solved[id] = local;
            }

            Skip(Bone.LeftHand, PoseSkipReason.Unsupported, skipped, reasons);
            Skip(Bone.RightHand, PoseSkipReason.Unsupported, skipped, reasons);
            solution = new PoseSolution(solved, skipped, reasons, rest);
            return solved.Count > 0;
        }

        private static void Skip(
            Bone id,
            PoseSkipReason reason,
            HashSet<Bone> skipped,
            Dictionary<Bone, PoseSkipReason> reasons)
        {
            skipped.Add(id);
            reasons[id] = reason;
        }

        private static PoseSkipReason ClassifySkip(Bone id, bool[] usable) =>
            LandmarksReady(id, usable) ? PoseSkipReason.InvalidDirection : PoseSkipReason.LowConfidence;

        private static bool LandmarksReady(Bone id, bool[] usable)
        {
            switch (id)
            {
                case Bone.Hips:
                    return usable[11] && usable[12] && usable[23] && usable[24];
                case Bone.Spine:
                case Bone.Chest:
                case Bone.UpperChest:
                    return usable[11] && usable[12] && usable[23] && usable[24];
                case Bone.Neck:
                    return usable[11] && usable[12] && HeadLandmarksReady(usable);
                case Bone.Head:
                    return usable[0] && HeadLandmarksReady(usable);
                case Bone.LeftShoulder:
                    return usable[11] && usable[12];
                case Bone.RightShoulder:
                    return usable[11] && usable[12];
                case Bone.LeftUpperArm:
                    return usable[11] && usable[13];
                case Bone.RightUpperArm:
                    return usable[12] && usable[14];
                case Bone.LeftLowerArm:
                    return usable[13] && usable[15];
                case Bone.RightLowerArm:
                    return usable[14] && usable[16];
                case Bone.LeftUpperLeg:
                    return usable[23] && usable[25];
                case Bone.RightUpperLeg:
                    return usable[24] && usable[26];
                case Bone.LeftLowerLeg:
                    return usable[25] && usable[27];
                case Bone.RightLowerLeg:
                    return usable[26] && usable[28];
                case Bone.LeftFoot:
                    return usable[27] && usable[31];
                case Bone.RightFoot:
                    return usable[28] && usable[32];
                case Bone.LeftToes:
                    return usable[29] && usable[31];
                case Bone.RightToes:
                    return usable[30] && usable[32];
                default:
                    return false;
            }
        }

        private static bool HeadLandmarksReady(bool[] usable) =>
            (usable[7] && usable[8]) || (usable[2] && usable[5]);

        private static bool TryTargetRotation(Bone id, Transform bone, Vector3[] points, bool[] usable,
            PoseRest rest, Dictionary<Transform, Quaternion> locals, out Quaternion world)
        {
            world = Quaternion.identity;
            if (id == Bone.Hips) return TryHips(points, usable, rest, locals, bone, out world);
            if (id == Bone.Head) return TryHead(points, usable, rest, bone, out world);
            if (!TryCurrentDirection(id, bone, rest, locals, out var from) ||
                !TryLandmarkDirection(id, points, usable, out var to) ||
                !TrySwing(from, to, rest, locals, bone, out world))
                return false;
            return true;
        }

        private static bool TryHips(Vector3[] points, bool[] usable, PoseRest rest,
            Dictionary<Transform, Quaternion> locals, Transform hips, out Quaternion world)
        {
            world = Quaternion.identity;
            if (!TryMid(points, usable, 23, 24, out var hipMid) ||
                !TryMid(points, usable, 11, 12, out var shoulderMid) ||
                !TryAxis(points, usable, 23, 24, out var targetRight) ||
                !TryFrame(targetRight, shoulderMid - hipMid, out var targetFrame))
                return false;
            if (!TryRestCharacterFrame(rest, out var restFrame) ||
                !TryCurrentWorld(hips, rest, locals, out _, out var currentWorld))
                return false;
            world = targetFrame * Quaternion.Inverse(restFrame) * currentWorld;
            return Normalize(ref world);
        }

        // Head orientation is a full frame from ears or eyes plus the nose.
        // The desired world rotation is taken from the rest pose, then converted with the
        // already-solved parent so Neck rotation is not applied twice.
        private static bool TryHead(Vector3[] points, bool[] usable, PoseRest rest, Transform head,
            out Quaternion world)
        {
            world = Quaternion.identity;
            if (!TryHeadFrame(points, usable, out var targetFrame) ||
                !TryRestCharacterFrame(rest, out var restFrame) ||
                !rest.TryGetWorld(head, out _, out var restWorld))
                return false;
            world = targetFrame * Quaternion.Inverse(restFrame) * restWorld;
            return Normalize(ref world);
        }

        private static bool TryHeadFrame(Vector3[] points, bool[] usable, out Quaternion frame)
        {
            frame = Quaternion.identity;
            if (!TryHeadRight(points, usable, out var right) ||
                !TryHeadCenter(points, usable, out var center) ||
                !usable[0] ||
                !TryDirection(center, points[0], out var forward))
                return false;
            var up = Vector3.Cross(forward, right);
            return TryFrame(right, up, out frame);
        }

        private static bool TryHeadRight(Vector3[] points, bool[] usable, out Vector3 right)
        {
            if (TryAxis(points, usable, 7, 8, out right)) return true;
            return TryAxis(points, usable, 2, 5, out right);
        }

        private static bool TryHeadCenter(Vector3[] points, bool[] usable, out Vector3 center)
        {
            if (TryMid(points, usable, 7, 8, out center)) return true;
            return TryMid(points, usable, 2, 5, out center);
        }

        private static bool TryNeckTarget(Vector3[] points, bool[] usable, out Vector3 direction)
        {
            direction = default;
            return TryMid(points, usable, 11, 12, out var shoulders) &&
                   TryHeadCenter(points, usable, out var head) &&
                   TryDirection(shoulders, head, out direction);
        }

        private static bool TryRestCharacterFrame(PoseRest rest, out Quaternion frame)
        {
            frame = Quaternion.identity;
            if (!rest.TryGetBone(Bone.LeftUpperLeg, out var leftLeg) ||
                !rest.TryGetBone(Bone.RightUpperLeg, out var rightLeg) ||
                !rest.TryGetWorld(leftLeg, out var leftPos, out _) ||
                !rest.TryGetWorld(rightLeg, out var rightPos, out _) ||
                !TryRestTorsoUp(rest, out var restUp))
                return false;
            return TryFrame(rightPos - leftPos, restUp, out frame);
        }

        private static bool TryRestTorsoUp(PoseRest rest, out Vector3 up)
        {
            up = default;
            if (!rest.TryGetBone(Bone.Hips, out var hips) || !rest.TryGetBone(Bone.Head, out var head) ||
                !rest.TryGetWorld(hips, out var hipPos, out _) ||
                !rest.TryGetWorld(head, out var headPos, out _))
                return false;
            up = headPos - hipPos;
            return TryNormalize(ref up);
        }

        private static bool TryCurrentDirection(Bone id, Transform bone, PoseRest rest,
            Dictionary<Transform, Quaternion> locals, out Vector3 direction)
        {
            direction = default;
            if (id == Bone.LeftFoot || id == Bone.RightFoot)
                return TryFootDirection(id, bone, rest, locals, out direction);
            if (!TryMappedChild(id, rest, out var child) ||
                !TryCurrentWorld(bone, rest, locals, out var from, out _) ||
                !TryCurrentWorld(child, rest, locals, out var to, out _))
                return false;
            direction = to - from;
            return TryNormalize(ref direction);
        }

        // Toes are optional. When they are unmapped, use a rest child of the foot
        // (for example an unmapped toe bone) or the continuous rest-forward local direction.
        private static bool TryFootDirection(Bone id, Transform bone, PoseRest rest,
            Dictionary<Transform, Quaternion> locals, out Vector3 direction)
        {
            direction = default;
            if (TryMappedChild(id, rest, out var mapped) &&
                TryCurrentWorld(bone, rest, locals, out var from, out _) &&
                TryCurrentWorld(mapped, rest, locals, out var mappedTo, out _))
            {
                direction = mappedTo - from;
                return TryNormalize(ref direction);
            }
            if (TryFootTip(bone, rest, locals, out var tip) &&
                TryCurrentWorld(bone, rest, locals, out from, out _) &&
                TryCurrentWorld(tip, rest, locals, out var tipTo, out _))
            {
                direction = tipTo - from;
                return TryNormalize(ref direction);
            }
            if (!TryFootRestForward(bone, rest, out var localForward) ||
                !TryCurrentWorld(bone, rest, locals, out _, out var currentRot))
                return false;
            direction = currentRot * localForward;
            return TryNormalize(ref direction);
        }

        private static bool TryFootTip(Transform foot, PoseRest rest,
            Dictionary<Transform, Quaternion> locals, out Transform tip)
        {
            tip = null;
            if (!TryRestCharacterFrame(rest, out var restFrame) ||
                !rest.TryGetWorld(foot, out var restFoot, out _))
                return false;
            var restForward = restFrame * Vector3.forward;
            float best = -2f;
            foreach (var candidate in rest.Hierarchy)
            {
                if (!candidate || candidate.parent != foot) continue;
                if (!rest.TryGetWorld(candidate, out var restTip, out _)) continue;
                var restDir = restTip - restFoot;
                float length = restDir.magnitude;
                if (!TryNormalize(ref restDir) || length < MinLength) continue;
                float score = Vector3.Dot(restDir, restForward);
                if (score <= best) continue;
                best = score;
                tip = candidate;
            }
            return tip && TryCurrentWorld(tip, rest, locals, out _, out _);
        }

        private static bool TryFootRestForward(Transform foot, PoseRest rest, out Vector3 localForward)
        {
            localForward = Vector3.forward;
            if (!TryRestCharacterFrame(rest, out var restFrame) ||
                !rest.TryGetWorld(foot, out _, out var restRot))
                return false;
            var restForward = restFrame * Vector3.forward;
            localForward = Quaternion.Inverse(restRot) * restForward;
            return TryNormalize(ref localForward);
        }

        // Skipped bones keep the live local rotation so children convert against the actual parent.
        private static void KeepCurrent(Transform bone, Dictionary<Transform, Quaternion> locals)
        {
            if (!bone) return;
            var live = bone.localRotation;
            if (!Normalize(ref live)) live = bone.localRotation;
            locals[bone] = live;
        }

        private static bool TryLandmarkDirection(Bone id, Vector3[] points, bool[] usable, out Vector3 direction)
        {
            direction = default;
            switch (id)
            {
                case Bone.Spine:
                case Bone.Chest:
                case Bone.UpperChest:
                    return TryMid(points, usable, 23, 24, out var hips) &&
                           TryMid(points, usable, 11, 12, out var shoulders) &&
                           TryDirection(hips, shoulders, out direction);
                case Bone.Neck:
                    return TryNeckTarget(points, usable, out direction);
                case Bone.Head:
                    return false;
                case Bone.LeftShoulder: return TryShoulder(points, usable, 11, out direction);
                case Bone.RightShoulder: return TryShoulder(points, usable, 12, out direction);
                case Bone.LeftUpperArm: return TryDirection(points, usable, 11, 13, out direction);
                case Bone.RightUpperArm: return TryDirection(points, usable, 12, 14, out direction);
                case Bone.LeftLowerArm: return TryDirection(points, usable, 13, 15, out direction);
                case Bone.RightLowerArm: return TryDirection(points, usable, 14, 16, out direction);
                case Bone.LeftUpperLeg: return TryDirection(points, usable, 23, 25, out direction);
                case Bone.RightUpperLeg: return TryDirection(points, usable, 24, 26, out direction);
                case Bone.LeftLowerLeg: return TryDirection(points, usable, 25, 27, out direction);
                case Bone.RightLowerLeg: return TryDirection(points, usable, 26, 28, out direction);
                case Bone.LeftFoot: return TryDirection(points, usable, 27, 31, out direction);
                case Bone.RightFoot: return TryDirection(points, usable, 28, 32, out direction);
                case Bone.LeftToes: return TryDirection(points, usable, 29, 31, out direction);
                case Bone.RightToes: return TryDirection(points, usable, 30, 32, out direction);
                default: return false;
            }
        }

        private static bool TryShoulder(Vector3[] points, bool[] usable, int shoulder, out Vector3 direction)
        {
            direction = default;
            return TryMid(points, usable, 11, 12, out var mid) && usable[shoulder] &&
                   TryDirection(mid, points[shoulder], out direction);
        }

        private static bool TrySwing(Vector3 from, Vector3 to, PoseRest rest,
            Dictionary<Transform, Quaternion> locals, Transform bone, out Quaternion world)
        {
            world = Quaternion.identity;
            if (!TryCurrentWorld(bone, rest, locals, out _, out var current) ||
                !TryNormalize(ref from) || !TryNormalize(ref to))
                return false;
            var swing = Quaternion.FromToRotation(from, to);
            if (!Normalize(ref swing)) return false;
            world = swing * current;
            return Normalize(ref world);
        }

        private static bool TryMappedChild(Bone id, PoseRest rest, out Transform child)
        {
            child = null;
            if (id == Bone.Head) return false;
            if (id == Bone.Spine)
            {
                if (rest.TryGetBone(Bone.Chest, out child)) return true;
                if (rest.TryGetBone(Bone.UpperChest, out child)) return true;
                if (rest.TryGetBone(Bone.Neck, out child)) return true;
                return rest.TryGetBone(Bone.Head, out child);
            }
            if (id == Bone.Chest)
            {
                if (rest.TryGetBone(Bone.UpperChest, out child)) return true;
                if (rest.TryGetBone(Bone.Neck, out child)) return true;
                return rest.TryGetBone(Bone.Head, out child);
            }
            if (id == Bone.UpperChest)
            {
                if (rest.TryGetBone(Bone.Neck, out child)) return true;
                return rest.TryGetBone(Bone.Head, out child);
            }
            return Child.TryGetValue(id, out var childId) && rest.TryGetBone(childId, out child);
        }

        private static bool TryCurrentWorld(Transform bone, PoseRest rest,
            Dictionary<Transform, Quaternion> locals, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;
            if (!bone || !rest.Root) return false;
            var chain = new List<Transform>();
            for (var t = bone; t; t = t.parent)
            {
                chain.Add(t);
                if (t == rest.Root) break;
            }
            if (chain.Count == 0 || chain[chain.Count - 1] != rest.Root) return false;
            chain.Reverse();

            var root = rest.Root;
            var world = root.parent ? root.parent.localToWorldMatrix : Matrix4x4.identity;
            rotation = root.parent ? root.parent.rotation : Quaternion.identity;

            foreach (var t in chain)
            {
                Vector3 localPos;
                Vector3 localScale;
                Quaternion localRot;
                if (rest.TryGetLocal(t, out localPos, out _, out localScale))
                {
                    if (!locals.TryGetValue(t, out localRot)) return false;
                }
                else
                {
                    localPos = t.localPosition;
                    localRot = t.localRotation;
                    localScale = t.localScale;
                }
                if (!TryComposeWorld(world, rotation, localPos, localRot, localScale,
                    out world, out position, out rotation, out _))
                    return false;
            }
            return true;
        }

        private static bool TryParentWorld(Transform bone, PoseRest rest,
            Dictionary<Transform, Quaternion> locals, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;
            if (!bone.parent) return true;
            if (rest.TryGetLocal(bone.parent, out _, out _, out _))
                return TryCurrentWorld(bone.parent, rest, locals, out position, out rotation);
            return rest.TryGetWorld(bone.parent, out position, out rotation);
        }

        private static bool TryLocal(Quaternion parentWorld, Quaternion world, out Quaternion local)
        {
            local = Quaternion.Inverse(parentWorld) * world;
            return Normalize(ref local);
        }

        private static bool TryMid(Vector3[] points, bool[] usable, int a, int b, out Vector3 mid)
        {
            mid = default;
            if (!usable[a] || !usable[b]) return false;
            mid = (points[a] + points[b]) * .5f;
            return IsFinite(mid);
        }

        private static bool TryAxis(Vector3[] points, bool[] usable, int left, int right, out Vector3 axis)
        {
            axis = default;
            // Right axis of the subject: from left landmark to right landmark.
            return usable[left] && usable[right] && TryDirection(points[left], points[right], out axis);
        }

        private static bool TryDirection(Vector3[] points, bool[] usable, int from, int to, out Vector3 direction)
        {
            direction = default;
            return usable[from] && usable[to] && TryDirection(points[from], points[to], out direction);
        }

        private static bool TryDirection(Vector3 from, Vector3 to, out Vector3 direction)
        {
            direction = to - from;
            return TryNormalize(ref direction);
        }

        private static bool TryFrame(Vector3 right, Vector3 up, out Quaternion frame)
        {
            frame = Quaternion.identity;
            if (!TryNormalize(ref right) || !TryNormalize(ref up)) return false;
            var forward = Vector3.Cross(right, up);
            if (!TryNormalize(ref forward)) return false;
            up = Vector3.Cross(forward, right);
            if (!TryNormalize(ref up)) return false;
            frame = Quaternion.LookRotation(forward, up);
            return Normalize(ref frame);
        }

        internal static bool TryNormalize(ref Vector3 value)
        {
            if (!IsFinite(value)) return false;
            float length = value.magnitude;
            if (!IsFinite(length) || length < MinLength) return false;
            value /= length;
            return IsFinite(value);
        }

        internal static bool Normalize(ref Quaternion value)
        {
            if (!IsFinite(value)) return false;
            float mag = Mathf.Sqrt(value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w);
            if (!IsFinite(mag) || mag < MinLength) return false;
            value.x /= mag;
            value.y /= mag;
            value.z /= mag;
            value.w /= mag;
            return IsFinite(value);
        }

        internal static bool IsFinite(Vector3 value) =>
            IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);

        internal static bool IsFinite(Quaternion value) =>
            IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z) && IsFinite(value.w);

        internal static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
