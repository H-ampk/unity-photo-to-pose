using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;
using Landmark = PhotoToPose.Editor.PoseData.Landmark;
using Object = UnityEngine.Object;

namespace PhotoToPose.Editor.Tests
{
    internal class PoseRetargeterTests
    {
        private readonly List<Object> generated = new List<Object>();
        private readonly Dictionary<Bone, Transform> bones = new Dictionary<Bone, Transform>();

        [TearDown]
        public void TearDown()
        {
            foreach (var asset in generated)
                if (asset) Object.DestroyImmediate(asset);
            generated.Clear();
            bones.Clear();
        }

        [Test]
        public void ConvertsMeasuredMediaPipeAxes()
        {
            var left = PoseRetargeter.ToUnity(new Landmark(.2f, -.5f, -.1f, 1, 1));
            var right = PoseRetargeter.ToUnity(new Landmark(-.2f, -.5f, -.1f, 1, 1));
            var nose = PoseRetargeter.ToUnity(new Landmark(0, -.7f, -.12f, 1, 1));
            var ankle = PoseRetargeter.ToUnity(new Landmark(.1f, .9f, 0, 1, 1));
            Assert.Less(left.x, 0);
            Assert.Greater(right.x, 0);
            Assert.Greater(nose.y, 0);
            Assert.Less(ankle.y, 0);
            Assert.Greater(nose.z, 0);
        }

        [TestCase(false, 1f)]
        [TestCase(true, 1f)]
        [TestCase(true, 1.6f)]
        public void TPoseKeepsLimbSides(bool full, float scale)
        {
            var animator = Rig(full, scale);
            var solution = Solve(animator, TPose());
            Apply(animator, solution);
            AssertDirection(Bone.LeftUpperArm, Bone.LeftLowerArm, Vector3.left);
            AssertDirection(Bone.RightUpperArm, Bone.RightLowerArm, Vector3.right);
            AssertDirection(Bone.LeftUpperLeg, Bone.LeftLowerLeg, Vector3.down);
            AssertDirection(Bone.RightUpperLeg, Bone.RightLowerLeg, Vector3.down);
            Assert.Less(bones[Bone.LeftHand].position.x, bones[Bone.RightHand].position.x);
            AssertFinite(solution);
        }

        [Test]
        public void RaisesLeftArmOnly()
        {
            var animator = Rig(true, 1f);
            var pose = TPose();
            Set(pose, 13, .22f, -.85f, -.08f);
            Set(pose, 15, .22f, -1.15f, -.08f);
            Apply(animator, Solve(animator, pose));
            Assert.Greater(bones[Bone.LeftHand].position.y, bones[Bone.LeftUpperArm].position.y + .15f);
            Assert.Less(Mathf.Abs(bones[Bone.RightHand].position.y - bones[Bone.RightUpperArm].position.y), .12f);
            Assert.Less(bones[Bone.LeftHand].position.x, 0);
        }

        [Test]
        public void BendsElbowAndKnee()
        {
            var animator = Rig(true, 1f);
            var pose = TPose();
            Set(pose, 13, .45f, -.5f, -.08f);
            Set(pose, 15, .45f, -.5f, -.38f);
            Set(pose, 26, -.12f, .35f, -.28f);
            Set(pose, 28, -.12f, .7f, -.08f);
            Apply(animator, Solve(animator, pose));
            var leftFore = (bones[Bone.LeftHand].position - bones[Bone.LeftLowerArm].position).normalized;
            var rightThigh = (bones[Bone.RightLowerLeg].position - bones[Bone.RightUpperLeg].position).normalized;
            Assert.Greater(leftFore.z, .7f);
            Assert.Greater(rightThigh.z, .35f);
            Assert.Greater(bones[Bone.RightLowerLeg].position.z, bones[Bone.RightUpperLeg].position.z + .05f);
            Assert.Less(bones[Bone.LeftHand].position.x, 0);
            Assert.Greater(bones[Bone.RightFoot].position.x, 0);
        }

        [Test]
        public void FacesForwardAndKeepsDepth()
        {
            var animator = Rig(true, 1f);
            var pose = TPose();
            Set(pose, 0, 0, -.7f, -.28f);
            Set(pose, 15, .7f, -.5f, -.4f);
            Set(pose, 16, -.7f, -.5f, .05f);
            Apply(animator, Solve(animator, pose));
            Assert.Greater(bones[Bone.LeftHand].position.z, bones[Bone.LeftUpperArm].position.z + .1f);
            Assert.Less(bones[Bone.RightHand].position.z, bones[Bone.LeftHand].position.z);
            var head = (bones[Bone.Head].position - bones[Bone.Spine].position).normalized;
            Assert.Greater(head.y, .5f);
        }

        [Test]
        public void DifferentBoneAxesStillFollowLandmarks()
        {
            var animator = Rig(true, 1f);
            Twist(bones[Bone.LeftUpperArm], bones[Bone.LeftLowerArm], Quaternion.Euler(0, 0, 90));
            Twist(bones[Bone.RightUpperLeg], bones[Bone.RightLowerLeg], Quaternion.Euler(25, 40, 15));
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            var pose = TPose();
            Set(pose, 13, .22f, -.85f, -.08f);
            Set(pose, 15, .22f, -1.15f, -.08f);
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var solution));
            Apply(animator, solution);
            Assert.Greater(bones[Bone.LeftHand].position.y, bones[Bone.LeftUpperArm].position.y + .15f);
            AssertDirection(Bone.RightUpperLeg, Bone.RightLowerLeg, Vector3.down);
        }

        [Test]
        public void SchemaV1AndV2ShareWorldRotations()
        {
            var animator = Rig(true, 1f);
            var landmarks = TPose();
            Set(landmarks, 13, .22f, -.85f, -.08f);
            Set(landmarks, 15, .22f, -1.15f, -.08f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            var v1 = new PoseData(1, landmarks, null);
            var v2 = new PoseData(2, landmarks, ImagePoints(.2f, .3f));
            var v2OtherImage = new PoseData(2, landmarks, ImagePoints(.8f, .7f));
            Assert.IsFalse(v1.HasImageLandmarks);
            Assert.IsTrue(v2.HasImageLandmarks);
            Assert.AreEqual(1, v1.SchemaVersion);
            Assert.AreEqual(2, v2.SchemaVersion);
            Assert.IsTrue(PoseRetargeter.TrySolve(v1, map, rest, out var first));
            Assert.IsTrue(PoseRetargeter.TrySolve(v2, map, rest, out var second));
            Assert.IsTrue(PoseRetargeter.TrySolve(v2OtherImage, map, rest, out var third));
            CollectionAssert.AreEqual(Quats(first), Quats(second));
            CollectionAssert.AreEqual(Quats(first), Quats(third));
            CollectionAssert.AreEquivalent(first.Skipped, second.Skipped);
            Apply(animator, first);
            Assert.Greater(bones[Bone.LeftHand].position.y, bones[Bone.LeftUpperArm].position.y + .15f);
            Assert.Less(bones[Bone.LeftHand].position.x, 0);
            Assert.Greater(bones[Bone.RightHand].position.x, 0);
        }

        [Test]
        public void RepeatedSolveDoesNotAccumulate()
        {
            var animator = Rig(true, 1.25f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            var pose = Data(TPose());
            Assert.IsTrue(PoseRetargeter.TrySolve(pose, map, rest, out var first));
            Apply(animator, first);
            var posed = Snapshot(animator);
            Assert.IsTrue(BoneMapper.TryMap(animator, out map, out _));
            Assert.IsTrue(PoseRetargeter.TrySolve(pose, map, rest, out var second));
            CollectionAssert.AreEqual(Quats(first), Quats(second));
            Restore(animator, rest);
            Apply(animator, second);
            CollectionAssert.AreEqual(posed, Snapshot(animator));
        }

        [Test]
        public void SolveDoesNotWriteTransforms()
        {
            var animator = Rig(true, 1f);
            var before = Snapshot(animator);
            var scales = animator.GetComponentsInChildren<Transform>(true).Select(t => t.localScale).ToArray();
            var lengths = BoneMap.Required.Select(id => Length(id)).ToArray();
            Solve(animator, TPose());
            CollectionAssert.AreEqual(before, Snapshot(animator));
            CollectionAssert.AreEqual(scales, animator.GetComponentsInChildren<Transform>(true).Select(t => t.localScale));
            CollectionAssert.AreEqual(lengths, BoneMap.Required.Select(id => Length(id)));
        }

        [Test]
        public void ApplyPreservesPositionsScalesAndLengths()
        {
            var animator = Rig(false, .75f);
            var locals = animator.GetComponentsInChildren<Transform>(true)
                .Select(t => (t, t.localPosition, t.localScale)).ToArray();
            var lengths = new[]
            {
                Length(Bone.LeftUpperArm, Bone.LeftLowerArm),
                Length(Bone.RightUpperArm, Bone.RightLowerArm),
                Length(Bone.LeftUpperLeg, Bone.LeftLowerLeg)
            };
            var pose = TPose();
            Set(pose, 13, .22f, -.85f, -.08f);
            Set(pose, 15, .22f, -1.15f, -.08f);
            Apply(animator, Solve(animator, pose));
            foreach (var item in locals)
            {
                Assert.AreEqual(item.localPosition, item.t.localPosition);
                Assert.AreEqual(item.localScale, item.t.localScale);
            }
            Assert.AreEqual(lengths[0], Length(Bone.LeftUpperArm, Bone.LeftLowerArm), 1e-4);
            Assert.AreEqual(lengths[1], Length(Bone.RightUpperArm, Bone.RightLowerArm), 1e-4);
            Assert.AreEqual(lengths[2], Length(Bone.LeftUpperLeg, Bone.LeftLowerLeg), 1e-4);
        }

        [Test]
        public void SkipsLowConfidenceZeroLengthAndMissingOptional()
        {
            var animator = Rig(false, 1f);
            var pose = TPose();
            pose[13] = new Landmark(pose[13].X, pose[13].Y, pose[13].Z, .2f, 1);
            pose[15] = pose[13];
            var solution = Solve(animator, pose);
            Assert.IsTrue(solution.WasSkipped(Bone.LeftUpperArm));
            Assert.IsTrue(solution.WasSkipped(Bone.LeftLowerArm));
            Assert.IsTrue(solution.WasSkipped(Bone.LeftShoulder));
            Assert.IsTrue(solution.WasSkipped(Bone.Neck));
            Assert.IsTrue(solution.TryGetLocalRotation(Bone.RightUpperArm, out var right));
            Assert.IsTrue(PoseRetargeter.IsFinite(right));
            Assert.IsFalse(solution.TryGetLocalRotation(Bone.LeftHand, out _));
        }

        [Test]
        public void UprightKeepsHeadAndFeetForward()
        {
            var animator = Rig(true, 1f);
            Apply(animator, Solve(animator, Upright()));
            AssertDirection(Bone.LeftUpperLeg, Bone.LeftLowerLeg, Vector3.down);
            AssertDirection(Bone.RightUpperLeg, Bone.RightLowerLeg, Vector3.down);
            Assert.Greater(bones[Bone.Head].forward.z, .7f);
            Assert.Greater((bones[Bone.Head].position - bones[Bone.Neck].position).normalized.y, .7f);
            Assert.Greater(bones[Bone.LeftToes].position.z, bones[Bone.LeftFoot].position.z);
            Assert.Greater(bones[Bone.RightToes].position.z, bones[Bone.RightFoot].position.z);
        }

        [Test]
        public void AsymmetricPoseMovesOneSideOnly()
        {
            var animator = Rig(true, 1f);
            var pose = TPose();
            Set(pose, 13, .22f, -.85f, -.08f);
            Set(pose, 15, .22f, -1.15f, -.08f);
            Set(pose, 26, -.18f, .28f, -.22f);
            Set(pose, 28, -.22f, .62f, -.06f);
            Apply(animator, Solve(animator, pose));
            Assert.Greater(bones[Bone.LeftHand].position.y, bones[Bone.LeftUpperArm].position.y + .15f);
            Assert.Less(Mathf.Abs(bones[Bone.RightHand].position.y - bones[Bone.RightUpperArm].position.y), .12f);
            Assert.Greater(bones[Bone.RightLowerLeg].position.z, bones[Bone.RightUpperLeg].position.z + .05f);
            Assert.Less(bones[Bone.LeftFoot].position.z, bones[Bone.RightFoot].position.z);
        }

        [Test]
        public void WarriorPoseBendsRightKneeAndKeepsLeftStraighter()
        {
            var animator = Rig(true, 1f);
            Apply(animator, Solve(animator, Warrior()));
            var leftThigh = (bones[Bone.LeftLowerLeg].position - bones[Bone.LeftUpperLeg].position).normalized;
            var leftShin = (bones[Bone.LeftFoot].position - bones[Bone.LeftLowerLeg].position).normalized;
            var rightThigh = (bones[Bone.RightLowerLeg].position - bones[Bone.RightUpperLeg].position).normalized;
            var rightShin = (bones[Bone.RightFoot].position - bones[Bone.RightLowerLeg].position).normalized;
            float leftBend = Vector3.Angle(leftThigh, leftShin);
            float rightBend = Vector3.Angle(rightThigh, rightShin);
            Assert.Less(leftBend, 40f);
            Assert.Greater(rightBend, 60f);
            Assert.Greater(Vector3.Distance(bones[Bone.LeftFoot].position, bones[Bone.RightFoot].position), .45f);
            Assert.Greater(bones[Bone.Head].forward.z, .35f);
        }

        [Test]
        public void HeadYawTurnsFaceWithoutDraggingNeckToTheNose()
        {
            var animator = Rig(true, 1f);
            var restNeck = bones[Bone.Neck].localRotation;
            var pose = TPose();
            YawHead(pose, .1f);
            var solution = Solve(animator, pose);
            Apply(animator, solution);
            Assert.IsTrue(solution.TryGetLocalRotation(Bone.Neck, out var neck));
            Assert.IsTrue(solution.TryGetLocalRotation(Bone.Head, out var head));
            Assert.Greater(Quaternion.Angle(neck, head), 1f);
            Assert.Less(bones[Bone.Head].forward.x, -.25f);
            var neckDir = (bones[Bone.Head].position - bones[Bone.Neck].position).normalized;
            Assert.Greater(neckDir.y, .7f);
            Assert.Less(Mathf.Abs(neckDir.x), .35f);
            Assert.AreNotEqual(restNeck, bones[Bone.Neck].localRotation);
        }

        [Test]
        public void LowHeadConfidenceKeepsRestNeckAndHead()
        {
            var animator = Rig(true, 1f);
            var restNeck = bones[Bone.Neck].localRotation;
            var restHead = bones[Bone.Head].localRotation;
            var pose = TPose();
            pose[0] = new Landmark(pose[0].X, pose[0].Y, pose[0].Z, .2f, 1);
            pose[2] = new Landmark(pose[2].X, pose[2].Y, pose[2].Z, .2f, 1);
            pose[5] = new Landmark(pose[5].X, pose[5].Y, pose[5].Z, .2f, 1);
            pose[7] = new Landmark(pose[7].X, pose[7].Y, pose[7].Z, .2f, 1);
            pose[8] = new Landmark(pose[8].X, pose[8].Y, pose[8].Z, .2f, 1);
            var solution = Solve(animator, pose);
            Assert.IsTrue(solution.WasSkipped(Bone.Neck));
            Assert.IsTrue(solution.WasSkipped(Bone.Head));
            Apply(animator, solution);
            Assert.AreEqual(restNeck, bones[Bone.Neck].localRotation);
            Assert.AreEqual(restHead, bones[Bone.Head].localRotation);
        }

        [Test]
        public void DifferentInitialBoneRotationsStillFollowLandmarks()
        {
            var animator = Rig(true, 1f);
            Rebase(bones[Bone.Hips], Quaternion.Euler(90f, 0f, 0f));
            Twist(bones[Bone.Neck], bones[Bone.Head], Quaternion.Euler(0f, 25f, 0f));
            bones[Bone.Head].localRotation = Quaternion.Euler(12f, 18f, 8f) * bones[Bone.Head].localRotation;
            Twist(bones[Bone.LeftFoot], bones[Bone.LeftToes], Quaternion.Euler(0f, 30f, 0f));
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(TPose()), map, rest, out var solution));
            Apply(animator, solution);
            AssertDirection(Bone.LeftUpperLeg, Bone.LeftLowerLeg, Vector3.down);
            AssertDirection(Bone.RightUpperLeg, Bone.RightLowerLeg, Vector3.down);
            Assert.Greater(bones[Bone.Head].forward.z, .65f);
            Assert.Greater(bones[Bone.LeftToes].position.z, bones[Bone.LeftFoot].position.z);
        }

        [Test]
        public void MissingUpperChestAndToesStillSolveFeetFromRestAxis()
        {
            var animator = Rig(false, 1f);
            var solution = Solve(animator, TPose());
            Assert.IsTrue(solution.WasSkipped(Bone.UpperChest));
            Assert.IsTrue(solution.WasSkipped(Bone.LeftToes));
            Assert.IsTrue(solution.WasSkipped(Bone.RightToes));
            Assert.IsFalse(solution.WasSkipped(Bone.LeftFoot));
            Assert.IsFalse(solution.WasSkipped(Bone.RightFoot));
            Apply(animator, solution);
            Assert.Greater(bones[Bone.LeftFoot].forward.z, .55f);
            Assert.Greater(bones[Bone.RightFoot].forward.z, .55f);
            AssertDirection(Bone.LeftUpperLeg, Bone.LeftLowerLeg, Vector3.down);
        }

        [Test]
        public void UnmappedFootChildAimsTheFoot()
        {
            var animator = Rig(false, 1f);
            var leftTip = new GameObject("tip_l").transform;
            leftTip.SetParent(bones[Bone.LeftFoot], false);
            leftTip.localPosition = new Vector3(0f, 0f, .12f);
            var rightTip = new GameObject("tip_r").transform;
            rightTip.SetParent(bones[Bone.RightFoot], false);
            rightTip.localPosition = new Vector3(0f, 0f, .12f);
            var pose = TPose();
            Set(pose, 31, .12f, .84f, -.22f);
            Set(pose, 32, -.12f, .84f, -.22f);
            Apply(animator, Solve(animator, pose));
            var leftDir = (leftTip.position - bones[Bone.LeftFoot].position).normalized;
            var rightDir = (rightTip.position - bones[Bone.RightFoot].position).normalized;
            Assert.Greater(leftDir.z, .7f);
            Assert.Greater(rightDir.z, .7f);
        }

        [Test]
        public void RepeatedApplyDoesNotAccumulate()
        {
            var animator = Rig(true, 1.1f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            var pose = Data(Warrior());
            Assert.IsTrue(PoseRetargeter.TrySolve(pose, map, rest, out var first));
            Apply(animator, first);
            var posed = Snapshot(animator);
            Assert.IsTrue(PoseRetargeter.TrySolve(pose, map, rest, out var second));
            Apply(animator, second);
            CollectionAssert.AreEqual(Quats(first), Quats(second));
            CollectionAssert.AreEqual(posed, Snapshot(animator));
            Restore(animator, rest);
            Apply(animator, second);
            CollectionAssert.AreEqual(posed, Snapshot(animator));
        }

        [Test]
        public void SecondApplyWithLowConfidenceKneeKeepsFootAligned()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            var pose = Warrior();
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var first));
            Apply(animator, first);
            var keptUpper = bones[Bone.LeftUpperLeg].localRotation;
            var keptLower = bones[Bone.LeftLowerLeg].localRotation;
            pose[25] = new Landmark(pose[25].X, pose[25].Y, pose[25].Z, .2f, 1);
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var second));
            Assert.IsTrue(second.WasSkipped(Bone.LeftUpperLeg));
            Assert.IsTrue(second.WasSkipped(Bone.LeftLowerLeg));
            Assert.IsFalse(second.WasSkipped(Bone.LeftFoot));
            Assert.IsTrue(first.TryGetLocalRotation(Bone.LeftFoot, out var firstFoot));
            Assert.IsTrue(second.TryGetLocalRotation(Bone.LeftFoot, out var secondFoot));
            Assert.Less(Quaternion.Angle(firstFoot, secondFoot), .05f);
            Apply(animator, second);
            Assert.Less(Quaternion.Angle(keptUpper, bones[Bone.LeftUpperLeg].localRotation), .05f);
            Assert.Less(Quaternion.Angle(keptLower, bones[Bone.LeftLowerLeg].localRotation), .05f);
            AssertFootFollowsLandmark(Bone.LeftFoot, Bone.LeftToes, pose, 27, 31);
        }

        [Test]
        public void ReapplyAfterManualParentEditUsesActualParent()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            var pose = Warrior();
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var first));
            Apply(animator, first);
            bones[Bone.LeftLowerLeg].localRotation =
                Quaternion.Euler(18f, 12f, -8f) * bones[Bone.LeftLowerLeg].localRotation;
            var edited = bones[Bone.LeftLowerLeg].localRotation;
            pose[25] = new Landmark(pose[25].X, pose[25].Y, pose[25].Z, .2f, 1);
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var second));
            Assert.IsTrue(second.WasSkipped(Bone.LeftLowerLeg));
            Apply(animator, second);
            Assert.Less(Quaternion.Angle(edited, bones[Bone.LeftLowerLeg].localRotation), .05f);
            AssertFootFollowsLandmark(Bone.LeftFoot, Bone.LeftToes, pose, 27, 31);
        }

        [Test]
        public void UnmappedIntermediateRotationIsUsedForChildLocal()
        {
            var animator = Rig(true, 1f);
            var twist = bones[Bone.LeftUpperArm].GetChild(0);
            Assert.AreNotEqual(bones[Bone.LeftLowerArm], twist);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            twist.localRotation = Quaternion.Euler(0f, 35f, 20f);
            var pose = TPose();
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var solution));
            Apply(animator, solution);
            Assert.Less(Quaternion.Angle(Quaternion.Euler(0f, 35f, 20f), twist.localRotation), .05f);
            AssertDirection(Bone.LeftUpperArm, Bone.LeftLowerArm, Vector3.left);
            AssertDirection(Bone.LeftLowerArm, Bone.LeftHand, Vector3.left);
        }

        [Test]
        public void FootWithoutToesOrChildrenAimsAlongLandmark()
        {
            var animator = Rig(false, 1f);
            Assert.AreEqual(0, bones[Bone.LeftFoot].childCount);
            Assert.AreEqual(0, bones[Bone.RightFoot].childCount);
            var pose = TPose();
            Apply(animator, Solve(animator, pose));
            AssertFootFollowsLandmark(Bone.LeftFoot, Bone.LeftFoot, pose, 27, 31);
            AssertFootFollowsLandmark(Bone.RightFoot, Bone.RightFoot, pose, 28, 32);
            Assert.Greater(bones[Bone.LeftFoot].forward.z, .55f);
            Assert.Greater(bones[Bone.RightFoot].forward.z, .55f);
        }

        [TestCase(30f)]
        [TestCase(45f)]
        public void TiltedFootAxesStillAimAlongCharacterForward(float yaw)
        {
            var animator = Rig(false, 1f);
            bones[Bone.LeftFoot].localRotation = Quaternion.Euler(0f, yaw, 0f);
            bones[Bone.RightFoot].localRotation = Quaternion.Euler(0f, -yaw, 0f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            var leftRest = bones[Bone.LeftFoot].rotation;
            var rightRest = bones[Bone.RightFoot].rotation;
            var pose = TPose();
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var solution));
            Apply(animator, solution);
            var leftLocal = Quaternion.Inverse(leftRest) * Vector3.forward;
            var rightLocal = Quaternion.Inverse(rightRest) * Vector3.forward;
            Assert.Greater(Vector3.Dot((bones[Bone.LeftFoot].rotation * leftLocal).normalized, Vector3.forward), .9f);
            Assert.Greater(Vector3.Dot((bones[Bone.RightFoot].rotation * rightLocal).normalized, Vector3.forward), .9f);
        }

        [Test]
        public void NonUniformParentScaleRebuildsWorldsFromMatrices()
        {
            var animator = Rig(true, 1f);
            animator.transform.localScale = new Vector3(2f, 1f, 1f);
            bones[Bone.Hips].localRotation = Quaternion.Euler(0f, 0f, 45f);
            AssertRebuildMatchesLiveWorlds(animator);
        }

        [Test]
        public void NestedNonUniformScaleAndRotationRebuildsWorlds()
        {
            var animator = Rig(true, 1f);
            animator.transform.localScale = new Vector3(2f, 1f, 1f);
            bones[Bone.Hips].localScale = new Vector3(1f, 1.5f, 1f);
            bones[Bone.Hips].localRotation = Quaternion.Euler(0f, 0f, 45f);
            bones[Bone.Spine].localRotation = Quaternion.Euler(20f, 15f, -10f);
            bones[Bone.Chest].localScale = new Vector3(1.25f, 1f, .8f);
            bones[Bone.LeftUpperArm].localRotation = Quaternion.Euler(0f, 35f, 20f);
            var twist = bones[Bone.LeftUpperArm].GetChild(0);
            Assert.AreNotEqual(bones[Bone.LeftLowerArm], twist);
            twist.localRotation = Quaternion.Euler(12f, -18f, 8f);
            AssertRebuildMatchesLiveWorlds(animator);
        }

        [Test]
        public void RejectsInvalidInputs()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            Assert.IsFalse(PoseRetargeter.TrySolve(null, map, rest, out _));
            Assert.IsFalse(PoseRetargeter.TryCaptureRest(null, out _));
            var other = Rig(false, 1f);
            Assert.IsTrue(BoneMapper.TryMap(other, out var otherMap, out _));
            Assert.IsFalse(PoseRetargeter.TrySolve(Data(TPose()), otherMap, rest, out _));
        }

        private void AssertRebuildMatchesLiveWorlds(Animator animator)
        {
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var live));
            var restLocals = animator.GetComponentsInChildren<Transform>(true)
                .ToDictionary(t => t, t => t.localRotation);
            var before = Snapshot(animator);
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, restLocals, out var rebuilt));
            CollectionAssert.AreEqual(before, Snapshot(animator));
            foreach (var bone in animator.GetComponentsInChildren<Transform>(true))
            {
                Assert.IsTrue(live.TryGetWorld(bone, out var livePos, out var liveRot), bone.name);
                Assert.IsTrue(rebuilt.TryGetWorld(bone, out var rebuiltPos, out var rebuiltRot), bone.name);
                Assert.Less(Vector3.Distance(livePos, bone.position), 1e-4f, bone.name);
                Assert.Less(Vector3.Distance(rebuiltPos, bone.position), 1e-4f, bone.name + " rebuilt");
                Assert.Less(Quaternion.Angle(liveRot, bone.rotation), .05f, bone.name);
                Assert.Less(Quaternion.Angle(rebuiltRot, bone.rotation), .05f, bone.name + " rebuilt");
                Assert.Less(Vector3.Distance(livePos, rebuiltPos), 1e-4f, bone.name + " match");
            }
        }

        private PoseSolution Solve(Animator animator, Landmark[] pose)
        {
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out var issues),
                string.Join(", ", issues.Select(i => i.Issue + " " + i.BoneId)));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var solution));
            return solution;
        }

        private static PoseData Data(Landmark[] pose) => new PoseData(1, pose, null);

        private static PoseData.ImageLandmark[] ImagePoints(float x, float y)
        {
            var image = new PoseData.ImageLandmark[PoseData.LandmarkCount];
            for (int i = 0; i < image.Length; i++)
                image[i] = new PoseData.ImageLandmark(x, y, 1, 1);
            return image;
        }

        private void Apply(Animator animator, PoseSolution solution)
        {
            foreach (var id in new[]
            {
                Bone.Hips, Bone.Spine, Bone.Chest, Bone.UpperChest, Bone.Neck, Bone.Head,
                Bone.LeftShoulder, Bone.LeftUpperArm, Bone.LeftLowerArm,
                Bone.RightShoulder, Bone.RightUpperArm, Bone.RightLowerArm,
                Bone.LeftUpperLeg, Bone.LeftLowerLeg, Bone.LeftFoot, Bone.LeftToes,
                Bone.RightUpperLeg, Bone.RightLowerLeg, Bone.RightFoot, Bone.RightToes
            })
            {
                if (!bones.TryGetValue(id, out var bone) || !bone) continue;
                if (solution.TryGetLocalRotation(id, out var rotation))
                    bone.localRotation = rotation;
            }
        }

        private static void Restore(Animator animator, PoseRest rest)
        {
            foreach (var t in animator.GetComponentsInChildren<Transform>(true))
                if (rest.TryGetLocal(t, out _, out var rotation, out _))
                    t.localRotation = rotation;
        }

        private void AssertDirection(Bone from, Bone to, Vector3 expected)
        {
            var actual = (bones[to].position - bones[from].position).normalized;
            Assert.Greater(Vector3.Dot(actual, expected), .85f, from + " " + actual);
        }

        private void AssertFootFollowsLandmark(Bone foot, Bone tip, Landmark[] pose, int ankle, int toe)
        {
            var expected = PoseRetargeter.ToUnity(pose[toe]) - PoseRetargeter.ToUnity(pose[ankle]);
            Assert.IsTrue(PoseRetargeter.TryNormalize(ref expected));
            Vector3 actual;
            if (tip != foot && bones.TryGetValue(tip, out var tipBone) && tipBone)
                actual = (tipBone.position - bones[foot].position).normalized;
            else
                actual = bones[foot].forward;
            Assert.Greater(Vector3.Dot(actual, expected), .95f, foot + " " + actual + " vs " + expected);
        }

        private static void AssertFinite(PoseSolution solution)
        {
            foreach (var id in solution.Solved)
            {
                Assert.IsTrue(solution.TryGetLocalRotation(id, out var q), id.ToString());
                float mag = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
                Assert.AreEqual(1f, mag, 1e-4, id.ToString());
            }
        }

        private float Length(Bone id)
        {
            if (id == Bone.Hips || id == Bone.Head || id == Bone.LeftHand || id == Bone.RightHand ||
                id == Bone.LeftFoot || id == Bone.RightFoot) return 0;
            Bone child = id == Bone.Spine ? Bone.Head :
                id == Bone.LeftUpperArm ? Bone.LeftLowerArm :
                id == Bone.LeftLowerArm ? Bone.LeftHand :
                id == Bone.RightUpperArm ? Bone.RightLowerArm :
                id == Bone.RightLowerArm ? Bone.RightHand :
                id == Bone.LeftUpperLeg ? Bone.LeftLowerLeg :
                id == Bone.LeftLowerLeg ? Bone.LeftFoot :
                id == Bone.RightUpperLeg ? Bone.RightLowerLeg : Bone.RightFoot;
            return Length(id, child);
        }

        private float Length(Bone a, Bone b) => Vector3.Distance(bones[a].position, bones[b].position);

        private static Quaternion[] Quats(PoseSolution solution) =>
            solution.Solved.OrderBy(id => id).Select(id =>
            {
                solution.TryGetLocalRotation(id, out var q);
                return q;
            }).ToArray();

        private string[] Snapshot(Animator animator) =>
            animator.GetComponentsInChildren<Transform>(true)
                .Select(t => t.name + t.localPosition + t.localRotation + t.localScale + t.position).ToArray();

        private static void Twist(Transform bone, Transform child, Quaternion twist)
        {
            var world = child.position;
            var rot = child.rotation;
            bone.localRotation = twist * bone.localRotation;
            child.position = world;
            child.rotation = rot;
        }

        private static void Rebase(Transform bone, Quaternion delta)
        {
            bone.localRotation = delta * bone.localRotation;
            for (int i = 0; i < bone.childCount; i++)
            {
                var child = bone.GetChild(i);
                child.localRotation = Quaternion.Inverse(delta) * child.localRotation;
            }
        }

        private Animator Rig(bool full, float scale)
        {
            bones.Clear();
            var root = new GameObject("Retarget");
            generated.Add(root);
            root.transform.localScale = Vector3.one * scale;
            var avatar = BuildRig(root, full, bones);
            generated.Add(avatar);
            Assert.IsTrue(avatar.isValid && avatar.isHuman);
            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            return animator;
        }

        private static Avatar BuildRig(GameObject root, bool full, Dictionary<Bone, Transform> expected)
        {
            var human = new List<HumanBone>();
            var skeleton = new List<SkeletonBone>();
            float height = full ? 1.1f : .8f;
            Transform Add(Transform parent, Bone? id, float x, float y, float z = 0)
            {
                var t = parent ? new GameObject((full ? "part_" : "node-") + skeleton.Count).transform
                    : root.transform;
                if (parent)
                {
                    t.SetParent(parent, false);
                    t.localPosition = new Vector3(x, y * height, z);
                }
                if (id.HasValue)
                {
                    expected[id.Value] = t;
                    human.Add(new HumanBone { boneName = t.name, humanName = id.Value.ToString(),
                        limit = new HumanLimit { useDefaultValues = true } });
                }
                skeleton.Add(new SkeletonBone { name = t.name, position = t.localPosition,
                    rotation = t.localRotation, scale = t.localScale });
                return t;
            }

            var armature = Add(Add(null, null, 0, 0), null, 0, 0);
            var hips = Add(armature, Bone.Hips, 0, 1);
            var spine = Add(hips, Bone.Spine, 0, .2f);
            var torso = spine;
            if (full)
            {
                torso = Add(spine, Bone.Chest, 0, .15f);
                torso = Add(torso, null, 0, .05f);
                torso = Add(torso, Bone.UpperChest, 0, .1f);
            }
            var neck = full ? Add(torso, Bone.Neck, 0, .12f) : torso;
            Add(neck, Bone.Head, 0, full ? .15f : .55f);
            foreach (bool left in new[] { true, false })
            {
                int side = left ? -1 : 1;
                var thigh = Add(hips, left ? Bone.LeftUpperLeg : Bone.RightUpperLeg, side * .1f, 0);
                var shin = Add(thigh, left ? Bone.LeftLowerLeg : Bone.RightLowerLeg, 0, -.45f);
                var foot = Add(shin, left ? Bone.LeftFoot : Bone.RightFoot, 0, -.45f);
                if (full) Add(foot, left ? Bone.LeftToes : Bone.RightToes, 0, -.05f, .15f);
                var shoulder = full ? Add(torso, left ? Bone.LeftShoulder : Bone.RightShoulder,
                    side * .08f, .05f) : torso;
                var arm = Add(shoulder, left ? Bone.LeftUpperArm : Bone.RightUpperArm,
                    side * (full ? .12f : .2f), full ? 0 : .35f);
                if (full) arm = Add(arm, null, side * .1f, 0);
                var forearm = Add(arm, left ? Bone.LeftLowerArm : Bone.RightLowerArm, side * .2f, 0);
                Add(forearm, left ? Bone.LeftHand : Bone.RightHand, side * .25f, 0);
            }
            return AvatarBuilder.BuildHumanAvatar(root, new HumanDescription
                { human = human.ToArray(), skeleton = skeleton.ToArray() });
        }

        // MediaPipe world: +X subject's left, +Y down, -Z front. Subject faces the camera in T-pose.
        private static Landmark[] TPose()
        {
            var p = new Landmark[33];
            for (int i = 0; i < p.Length; i++) p[i] = new Landmark(0, 0, -.05f, 1, 1);
            Set(p, 0, 0, -.72f, -.12f);
            Set(p, 1, .03f, -.71f, -.11f);
            Set(p, 2, .05f, -.71f, -.11f);
            Set(p, 3, .07f, -.71f, -.10f);
            Set(p, 4, -.03f, -.71f, -.11f);
            Set(p, 5, -.05f, -.71f, -.11f);
            Set(p, 6, -.07f, -.71f, -.10f);
            Set(p, 7, .08f, -.7f, -.04f);
            Set(p, 8, -.08f, -.7f, -.04f);
            Set(p, 11, .22f, -.5f, -.06f);
            Set(p, 12, -.22f, -.5f, -.06f);
            Set(p, 13, .48f, -.5f, -.06f);
            Set(p, 14, -.48f, -.5f, -.06f);
            Set(p, 15, .74f, -.5f, -.06f);
            Set(p, 16, -.74f, -.5f, -.06f);
            Set(p, 23, .1f, 0, 0);
            Set(p, 24, -.1f, 0, 0);
            Set(p, 25, .12f, .42f, 0);
            Set(p, 26, -.12f, .42f, 0);
            Set(p, 27, .12f, .86f, 0);
            Set(p, 28, -.12f, .86f, 0);
            Set(p, 29, .12f, .9f, .04f);
            Set(p, 30, -.12f, .9f, .04f);
            Set(p, 31, .12f, .88f, -.1f);
            Set(p, 32, -.12f, .88f, -.1f);
            return p;
        }

        private static Landmark[] Upright()
        {
            var p = TPose();
            Set(p, 13, .24f, -.18f, -.06f);
            Set(p, 14, -.24f, -.18f, -.06f);
            Set(p, 15, .24f, .12f, -.06f);
            Set(p, 16, -.24f, .12f, -.06f);
            return p;
        }

        private static Landmark[] Warrior()
        {
            var p = TPose();
            Set(p, 23, .16f, 0f, 0f);
            Set(p, 24, -.16f, 0f, 0f);
            Set(p, 25, .34f, .36f, -.08f);
            Set(p, 27, .50f, .72f, .02f);
            Set(p, 29, .50f, .76f, .06f);
            Set(p, 31, .48f, .74f, -.12f);
            Set(p, 26, -.40f, .10f, -.14f);
            Set(p, 28, -.38f, .50f, .06f);
            Set(p, 30, -.38f, .54f, .10f);
            Set(p, 32, -.42f, .48f, -.08f);
            return p;
        }

        private static void YawHead(Landmark[] pose, float amount)
        {
            Set(pose, 0, amount, -.72f, -.08f);
            Set(pose, 2, .05f + amount, -.71f, -.08f);
            Set(pose, 5, -.05f + amount, -.71f, -.10f);
            Set(pose, 7, .08f, -.7f, .02f);
            Set(pose, 8, -.08f, -.7f, -.08f);
        }

        private static void Set(Landmark[] pose, int index, float x, float y, float z) =>
            pose[index] = new Landmark(x, y, z, 1, 1);
    }
}
