using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Bone = UnityEngine.HumanBodyBones;
using Landmark = PhotoToPose.Editor.PoseData.Landmark;
using Object = UnityEngine.Object;

namespace PhotoToPose.Editor.Tests
{
    internal class PoseApplierTests
    {
        private readonly List<Object> generated = new List<Object>();
        private readonly Dictionary<Bone, Transform> bones = new Dictionary<Bone, Transform>();

        [SetUp]
        public void SetUp()
        {
            Undo.ClearAll();
            PoseApplier.ClearBaselines();
            bones.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            PoseApplier.ClearBaselines();
            Undo.ClearAll();
            foreach (var asset in generated)
                if (asset) Object.DestroyImmediate(asset);
            generated.Clear();
            bones.Clear();
        }

        [Test]
        public void AppliesSingleBone()
        {
            var animator = Rig(true, 1f);
            var restPose = Rotations(animator);
            var solution = Solve(animator, RaisedLeftArm());
            Assert.IsTrue(solution.TryGetLocalRotation(Bone.LeftUpperArm, out var target));
            var single = Single(animator, Bone.LeftUpperArm, target);
            Assert.IsTrue(PoseApplier.TryApply(animator, single));
            AssertRotation(bones[Bone.LeftUpperArm], target);
            foreach (var pair in restPose)
                if (pair.Key != bones[Bone.LeftUpperArm])
                    AssertRotation(pair.Key, pair.Value);
        }

        [Test]
        public void AppliesMultipleBones()
        {
            var animator = Rig(true, 1f);
            var solution = Solve(animator, BentLimbs());
            Assert.Greater(solution.Solved.Count, 1);
            Assert.IsTrue(PoseApplier.TryApply(animator, solution));
            foreach (var id in solution.Solved)
            {
                Assert.IsTrue(solution.TryGetLocalRotation(id, out var rotation));
                Assert.IsTrue(bones.TryGetValue(id, out var bone));
                AssertRotation(bone, rotation);
            }
        }

        [Test]
        public void AppliesFullBodyPose()
        {
            var animator = Rig(true, 1f);
            var solution = Solve(animator, RaisedLeftArm());
            Assert.IsTrue(PoseApplier.TryApply(animator, solution));
            Assert.Greater(bones[Bone.LeftHand].position.y, bones[Bone.LeftUpperArm].position.y + .15f);
            Assert.Less(bones[Bone.LeftHand].position.x, 0);
            Assert.Greater(bones[Bone.RightHand].position.x, 0);
        }

        [Test]
        public void RepeatsSamePoseWithoutDrift()
        {
            var animator = Rig(true, 1.2f);
            var first = Solve(animator, RaisedLeftArm());
            Assert.IsTrue(PoseApplier.TryApply(animator, first));
            var posed = Snapshot(animator);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(first.Rest.Matches(map));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, first.Rest, out var second));
            Assert.IsTrue(PoseApplier.TryApply(animator, second));
            CollectionAssert.AreEqual(posed, Snapshot(animator));
        }

        [Test]
        public void AppliesDifferentPosesInSequence()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, rest, out var raised));
            Assert.IsTrue(PoseApplier.TryApply(animator, raised));
            var afterFirst = bones[Bone.LeftHand].position;
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(BentLimbs()), map, rest, out var bent));
            Assert.IsTrue(PoseApplier.TryApply(animator, bent));
            Assert.AreNotEqual(afterFirst, bones[Bone.LeftHand].position);
            Assert.Greater((bones[Bone.LeftHand].position - bones[Bone.LeftLowerArm].position).normalized.z, .7f);
        }

        [Test]
        public void KeepsSkippedBones()
        {
            var animator = Rig(true, 1f);
            var pose = TPose();
            pose[13] = new Landmark(pose[13].X, pose[13].Y, pose[13].Z, .2f, 1);
            var skipped = bones[Bone.LeftUpperArm].localRotation;
            var hand = bones[Bone.LeftHand].localRotation;
            var solution = Solve(animator, pose);
            Assert.IsTrue(solution.WasSkipped(Bone.LeftUpperArm));
            Assert.IsTrue(PoseApplier.TryApply(animator, solution));
            AssertRotation(bones[Bone.LeftUpperArm], skipped);
            AssertRotation(bones[Bone.LeftHand], hand);
            Assert.IsTrue(solution.TryGetLocalRotation(Bone.RightUpperArm, out var right));
            AssertRotation(bones[Bone.RightUpperArm], right);
        }

        [Test]
        public void IsolatesMultipleAvatars()
        {
            var first = Rig(true, 1f);
            var firstBones = new Dictionary<Bone, Transform>(bones);
            var firstBefore = firstBones[Bone.LeftUpperArm].localRotation;
            var second = Rig(false, 1.4f);
            var secondBones = new Dictionary<Bone, Transform>(bones);
            Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
            Assert.AreNotEqual(firstBefore, firstBones[Bone.LeftUpperArm].localRotation);
            AssertRotation(secondBones[Bone.LeftUpperArm], Quaternion.identity);
            Assert.IsTrue(PoseApplier.TryApply(second, Solve(second, BentLimbs(), secondBones)));
            Assert.IsTrue(PoseApplier.TryReset(first));
            AssertRotation(firstBones[Bone.LeftUpperArm], firstBefore);
            Assert.AreNotEqual(Quaternion.identity, secondBones[Bone.LeftLowerArm].localRotation);
        }

        [Test]
        public void ApplyUndoRestoresPose()
        {
            var animator = Rig(true, 1f);
            var before = Snapshot(animator);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            CollectionAssert.AreNotEqual(before, Snapshot(animator));
            Undo.PerformUndo();
            CollectionAssert.AreEqual(before, Snapshot(animator));
        }

        [Test]
        public void ApplyUndoRedoReappliesPose()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            var posed = Snapshot(animator);
            Undo.PerformUndo();
            Undo.PerformRedo();
            CollectionAssert.AreEqual(posed, Snapshot(animator));
        }

        [Test]
        public void ApplyThenResetRestoresBaseline()
        {
            var animator = Rig(true, 1f);
            bones[Bone.LeftUpperArm].localRotation = Quaternion.Euler(0, 0, 18);
            var baseline = Snapshot(animator);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            CollectionAssert.AreNotEqual(baseline, Snapshot(animator));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(baseline, Snapshot(animator));
        }

        [Test]
        public void TwoAppliesThenResetRestoresOriginal()
        {
            var animator = Rig(true, 1f);
            var baseline = Snapshot(animator);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, rest, out var raised));
            Assert.IsTrue(PoseApplier.TryApply(animator, raised));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(BentLimbs()), map, rest, out var bent));
            Assert.IsTrue(PoseApplier.TryApply(animator, bent));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(baseline, Snapshot(animator));
        }

        [Test]
        public void ResetUndoRestoresAppliedPose()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            var posed = Snapshot(animator);
            Assert.IsTrue(PoseApplier.TryReset(animator));
            Undo.PerformUndo();
            CollectionAssert.AreEqual(posed, Snapshot(animator));
        }

        [Test]
        public void ResetUndoRedoRestoresBaseline()
        {
            var animator = Rig(true, 1f);
            var baseline = Snapshot(animator);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            Undo.PerformUndo();
            Undo.PerformRedo();
            CollectionAssert.AreEqual(baseline, Snapshot(animator));
        }

        [Test]
        public void ResetAfterManualAdjustmentRestoresBaseline()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            var appliedHead = bones[Bone.Head].localRotation;
            bones[Bone.Head].localRotation = Quaternion.Euler(12, 8, 0);
            var hand = Quaternion.Euler(0, 25, 0);
            bones[Bone.LeftHand].localRotation = hand;
            var posed = Snapshot(animator);
            Assert.IsFalse(PoseApplier.TryReset(animator));
            StringAssert.Contains(bones[Bone.Head].name, PoseApplier.LastConflict);
            CollectionAssert.AreEqual(posed, Snapshot(animator));
            AssertRotation(bones[Bone.LeftHand], hand);
            bones[Bone.Head].localRotation = appliedHead;
            Assert.IsTrue(PoseApplier.TryReset(animator));
            AssertRotation(bones[Bone.Head], Quaternion.identity);
            AssertRotation(bones[Bone.LeftHand], hand);
            foreach (var pair in bones)
                if (pair.Key != Bone.LeftHand && pair.Key != Bone.RightHand)
                    AssertRotation(pair.Value, Quaternion.identity);
        }

        [Test]
        public void ResetBeforeApplyDoesNothing()
        {
            var animator = Rig(true, 1f);
            var before = Snapshot(animator);
            Assert.IsFalse(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(before, Snapshot(animator));
        }

        [Test]
        public void ConsecutiveResetIsSafe()
        {
            var animator = Rig(true, 1f);
            var baseline = Snapshot(animator);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            Assert.IsFalse(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(baseline, Snapshot(animator));
        }

        [Test]
        public void ReapplyAfterResetCapturesNewBaseline()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            bones[Bone.RightUpperArm].localRotation = Quaternion.Euler(0, 0, -22);
            var next = Snapshot(animator);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, BentLimbs())));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(next, Snapshot(animator));
        }

        [Test]
        public void ResetAfterUndoDoesNotRewriteUnrelatedEdits()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            Undo.PerformUndo();
            bones[Bone.Head].localRotation = Quaternion.Euler(0, 15, 0);
            var edited = Snapshot(animator);
            Assert.IsFalse(PoseApplier.HasBaseline(animator));
            Assert.IsFalse(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(edited, Snapshot(animator));
        }

        [Test]
        public void ResetAfterAvatarSwitchUsesOwnBaseline()
        {
            var first = Rig(true, 1f);
            var firstBones = new Dictionary<Bone, Transform>(bones);
            var firstBaseline = firstBones.ToDictionary(p => p.Key, p => p.Value.localRotation);
            var second = Rig(true, 1f);
            var secondBones = new Dictionary<Bone, Transform>(bones);
            Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
            Assert.IsFalse(PoseApplier.TryReset(second));
            Assert.IsTrue(PoseApplier.TryReset(first));
            foreach (var pair in firstBaseline)
                AssertRotation(firstBones[pair.Key], pair.Value);
            AssertRotation(secondBones[Bone.LeftUpperArm], Quaternion.identity);
        }

        [Test]
        public void SecondApplyDoesNotOverwriteBaseline()
        {
            var animator = Rig(true, 1f);
            var baseline = Snapshot(animator);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, rest, out var raised));
            Assert.IsTrue(PoseApplier.TryApply(animator, raised));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(TPose()), map, rest, out var tpose));
            Assert.IsTrue(PoseApplier.TryApply(animator, tpose));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(baseline, Snapshot(animator));
        }

        [Test]
        public void SecondApplyWithSkippedKneeKeepsFootAndSupportsUndoRedoReset()
        {
            var animator = Rig(true, 1f);
            var baseline = Snapshot(animator);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            var pose = Warrior();
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var first));
            Assert.IsTrue(PoseApplier.TryApply(animator, first));
            var afterFirst = Snapshot(animator);
            var keptLower = bones[Bone.LeftLowerLeg].localRotation;
            pose[25] = new Landmark(pose[25].X, pose[25].Y, pose[25].Z, .2f, 1);
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var second));
            Assert.IsTrue(second.WasSkipped(Bone.LeftLowerLeg));
            Assert.IsTrue(first.TryGetLocalRotation(Bone.LeftFoot, out var firstFoot));
            Assert.IsTrue(second.TryGetLocalRotation(Bone.LeftFoot, out var secondFoot));
            Assert.Less(Quaternion.Angle(firstFoot, secondFoot), .05f);
            Assert.IsTrue(PoseApplier.TryApply(animator, second));
            AssertRotation(bones[Bone.LeftLowerLeg], keptLower);
            var expected = PoseRetargeter.ToUnity(pose[31]) - PoseRetargeter.ToUnity(pose[27]);
            Assert.IsTrue(PoseRetargeter.TryNormalize(ref expected));
            var actual = (bones[Bone.LeftToes].position - bones[Bone.LeftFoot].position).normalized;
            Assert.Greater(Vector3.Dot(actual, expected), .95f);
            var afterSecond = Snapshot(animator);
            Undo.PerformUndo();
            CollectionAssert.AreEqual(afterFirst, Snapshot(animator));
            Undo.PerformRedo();
            CollectionAssert.AreEqual(afterSecond, Snapshot(animator));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(baseline, Snapshot(animator));
        }

        [Test]
        public void PreservesPositionsScalesLengthsAndRoot()
        {
            var animator = Rig(false, .8f);
            var locals = animator.GetComponentsInChildren<Transform>(true)
                .Select(t => (t, t.localPosition, t.localScale)).ToArray();
            var lengths = new[]
            {
                Vector3.Distance(bones[Bone.LeftUpperArm].position, bones[Bone.LeftLowerArm].position),
                Vector3.Distance(bones[Bone.RightUpperLeg].position, bones[Bone.RightLowerLeg].position)
            };
            var root = animator.transform;
            var rootState = (root.localPosition, root.localRotation, root.localScale);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            foreach (var item in locals)
            {
                Assert.AreEqual(item.localPosition, item.t.localPosition);
                Assert.AreEqual(item.localScale, item.t.localScale);
            }
            Assert.AreEqual(lengths[0], Vector3.Distance(bones[Bone.LeftUpperArm].position, bones[Bone.LeftLowerArm].position), 1e-4);
            Assert.AreEqual(lengths[1], Vector3.Distance(bones[Bone.RightUpperLeg].position, bones[Bone.RightLowerLeg].position), 1e-4);
            Assert.AreEqual(rootState, (root.localPosition, root.localRotation, root.localScale));
        }

        [Test]
        public void PreservesBlendShapes()
        {
            var animator = Rig(true, 1f);
            var mesh = new Mesh();
            generated.Add(mesh);
            mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right };
            mesh.AddBlendShapeFrame("Smile", 100, new[] { Vector3.up, Vector3.zero, Vector3.zero }, null, null);
            var body = new GameObject("Body");
            body.transform.SetParent(animator.transform, false);
            var renderer = body.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = mesh;
            renderer.SetBlendShapeWeight(0, 42);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            Assert.AreEqual(42, renderer.GetBlendShapeWeight(0));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            Assert.AreEqual(42, renderer.GetBlendShapeWeight(0));
        }

        [Test]
        public void RejectsInvalidAnimator()
        {
            Assert.IsFalse(PoseApplier.TryApply(null, null));
            var animator = Rig(true, 1f);
            var solution = Solve(animator, TPose());
            Object.DestroyImmediate(animator);
            Assert.IsFalse(PoseApplier.TryApply(animator, solution));
            Assert.IsFalse(PoseApplier.TryReset(animator));
        }

        [Test]
        public void RejectsNonHumanoid()
        {
            var root = new GameObject("Generic");
            generated.Add(root);
            var avatar = AvatarBuilder.BuildGenericAvatar(root, "");
            generated.Add(avatar);
            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            var human = Rig(true, 1f);
            Assert.IsFalse(PoseApplier.TryApply(animator, Solve(human, TPose())));
        }

        [Test]
        public void RejectsDestroyedBone()
        {
            var animator = Rig(true, 1f);
            var solution = Solve(animator, RaisedLeftArm());
            var before = bones[Bone.RightUpperArm].localRotation;
            Object.DestroyImmediate(bones[Bone.LeftHand].gameObject);
            Assert.IsFalse(PoseApplier.TryApply(animator, solution));
            AssertRotation(bones[Bone.RightUpperArm], before);
        }

        [Test]
        public void RejectsInvalidQuaternionWithoutPartialApply()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            var before = Snapshot(animator);
            Assert.IsFalse(PoseApplier.TryApply(animator, Broken(rest, Bone.LeftUpperArm, new Quaternion(float.NaN, 0, 0, 1))));
            Assert.IsFalse(PoseApplier.TryApply(animator, Broken(rest, Bone.LeftUpperArm, new Quaternion(float.PositiveInfinity, 0, 0, 1))));
            Assert.IsFalse(PoseApplier.TryApply(animator, Broken(rest, Bone.LeftUpperArm, new Quaternion(0, 0, 0, 0))));
            CollectionAssert.AreEqual(before, Snapshot(animator));
        }

        [Test]
        public void RejectsSolutionForAnotherAvatar()
        {
            var first = Rig(true, 1f);
            var firstBones = new Dictionary<Bone, Transform>(bones);
            var solution = Solve(first, RaisedLeftArm(), firstBones);
            var second = Rig(true, 1f);
            var before = Snapshot(second);
            Assert.IsFalse(PoseApplier.TryApply(second, solution));
            CollectionAssert.AreEqual(before, Snapshot(second));
        }

        [Test]
        public void RejectsPrefabAssetAndKeepsPrefabUnchanged()
        {
            var original = Rig(true, 1f);
            var avatar = original.avatar;
            original.avatar = null;
            string path = "Assets/PoseApplier-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var prefab = PrefabUtility.SaveAsPrefabAsset(original.gameObject, path);
                var prefabAnimator = prefab.GetComponent<Animator>();
                var scene = Rig(true, 1f);
                var solution = Solve(scene, RaisedLeftArm());
                Assert.IsFalse(PoseApplier.TryApply(prefabAnimator, solution));
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                generated.Add(instance);
                var animator = instance.GetComponent<Animator>();
                animator.avatar = avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
                Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, rest, out var posed));
                string prefabJson = EditorJsonUtility.ToJson(prefab.transform);
                Assert.IsTrue(PoseApplier.TryApply(animator, posed));
                Assert.AreEqual(prefabJson, EditorJsonUtility.ToJson(prefab.transform));
                Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(instance));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void PrefabResetRestoresOverridesWithoutExistingBoneOverride()
        {
            AssertPrefabReset(false, Sequence.ApplyReset);
        }

        [Test]
        public void PrefabResetAfterReapplyRestoresOverrides()
        {
            AssertPrefabReset(false, Sequence.ApplyReapplyReset);
        }

        [Test]
        public void PrefabResetAfterUndoRedoRestoresOverrides()
        {
            AssertPrefabReset(false, Sequence.ApplyUndoRedoReset);
        }

        [Test]
        public void PrefabResetKeepsExistingBoneOverride()
        {
            AssertPrefabReset(true, Sequence.ApplyReset);
        }

        [Test]
        public void PrefabResetUndoRedoKeepsOverrideConsistency()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                var before = OverrideKeys(instance);
                var rest = Snapshot(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedOverrides = OverrideKeys(instance);
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Undo.PerformUndo();
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Undo.PerformRedo();
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.IsFalse(PoseApplier.HasBaseline(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabManualEditConflictDoesNotOverwrite()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                var before = OverrideKeys(instance);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var appliedHead = bones[Bone.Head].localRotation;
                bones[Bone.Head].localRotation = Quaternion.Euler(10f, 4f, 0f);
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.Head]);
                var edited = Snapshot(animator);
                var editedOverrides = OverrideKeys(instance);
                Assert.IsFalse(PoseApplier.TryReset(animator));
                StringAssert.Contains(bones[Bone.Head].name, PoseApplier.LastConflict);
                CollectionAssert.AreEqual(edited, Snapshot(animator));
                CollectionAssert.AreEqual(editedOverrides, OverrideKeys(instance));
                Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                CollectionAssert.AreEqual(edited, Snapshot(animator));
                bones[Bone.Head].localRotation = appliedHead;
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.Head]);
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabResetKeepsUnrelatedHandAndBlendShapeEdits()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                var mesh = new Mesh();
                generated.Add(mesh);
                mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right };
                mesh.AddBlendShapeFrame("Smile", 100, new[] { Vector3.up, Vector3.zero, Vector3.zero }, null, null);
                var body = new GameObject("Body");
                body.transform.SetParent(instance.transform, false);
                var renderer = body.AddComponent<SkinnedMeshRenderer>();
                renderer.sharedMesh = mesh;
                renderer.SetBlendShapeWeight(0, 42);
                var before = OverrideKeys(instance);
                var rest = Snapshot(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var hand = Quaternion.Euler(0f, 25f, 0f);
                bones[Bone.LeftHand].localRotation = hand;
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftHand]);
                renderer.SetBlendShapeWeight(0, 17);
                Assert.IsTrue(PoseApplier.TryReset(animator));
                AssertRotation(bones[Bone.LeftHand], hand);
                Assert.AreEqual(17, renderer.GetBlendShapeWeight(0));
                foreach (var pair in bones)
                    if (pair.Key != Bone.LeftHand && pair.Key != Bone.RightHand)
                        AssertRotation(pair.Value, Quaternion.identity);
                var after = OverrideKeys(instance);
                foreach (var item in before)
                    CollectionAssert.Contains(after, item);
                Assert.IsTrue(after.Any(item => item.StartsWith(bones[Bone.LeftHand].name + "|m_LocalRotation",
                    StringComparison.Ordinal)));
                CollectionAssert.AreNotEqual(rest, Snapshot(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabMultipleAvatarsKeepOwnOverrides()
        {
            GameObject firstPrefab = null, secondPrefab = null;
            string firstPath = "Assets/PoseOverrideA-" + Guid.NewGuid().ToString("N") + ".prefab";
            string secondPath = "Assets/PoseOverrideB-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var first = CreatePrefabInstance(firstPath, true, out firstPrefab);
                var firstBones = new Dictionary<Bone, Transform>(bones);
                var firstBefore = OverrideKeys(first.gameObject);
                var firstRest = Snapshot(first);
                var second = CreatePrefabInstance(secondPath, false, out secondPrefab);
                var secondBones = new Dictionary<Bone, Transform>(bones);
                var secondBefore = OverrideKeys(second.gameObject);
                Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
                Assert.IsTrue(PoseApplier.TryApply(second, Solve(second, BentLimbs(), secondBones)));
                Assert.IsTrue(PoseApplier.TryReset(first));
                CollectionAssert.AreEqual(firstRest, Snapshot(first));
                CollectionAssert.AreEqual(firstBefore, OverrideKeys(first.gameObject));
                CollectionAssert.AreNotEqual(secondBefore, OverrideKeys(second.gameObject));
                Assert.IsTrue(PoseApplier.TryReset(second));
                CollectionAssert.AreEqual(secondBefore, OverrideKeys(second.gameObject));
            }
            finally
            {
                AssetDatabase.DeleteAsset(firstPath);
                AssetDatabase.DeleteAsset(secondPath);
            }
        }

        [Test]
        public void PrefabReloadSessionRestoresOverridesOnReset()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                var before = OverrideKeys(instance);
                var rest = Snapshot(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabUnresolvedOverrideSurvivesSessionReloadAndUnrelatedUndoRedo()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                var bone = bones[Bone.LeftLowerArm];
                bone.localRotation = Quaternion.Euler(0f, 0f, 18f);
                var serialized = new SerializedObject(bone);
                serialized.FindProperty("m_LocalEulerAnglesHint").vector3Value = new Vector3(0f, 33f, 0f);
                serialized.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.RecordPrefabInstancePropertyModifications(bone);
                var existingOverrides = BoneOverrideKeys(instance, bone);
                Assert.IsNotEmpty(existingOverrides);
                Assert.IsTrue(existingOverrides.Any(item => item.Contains("|m_LocalRotation.")));
                Assert.IsTrue(existingOverrides.Any(item => item.Contains("|m_LocalEulerAnglesHint.")));
                var mesh = new Mesh();
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.AddBlendShapeFrame("Smile", 100, new[] { Vector3.up, Vector3.zero, Vector3.zero }, null, null);
                var renderer = instance.AddComponent<SkinnedMeshRenderer>();
                renderer.sharedMesh = mesh;
                renderer.SetBlendShapeWeight(0, 42);
                var rest = Snapshot(animator);
                string prefabJson = PrefabJson(prefab);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                Assert.AreEqual(42, renderer.GetBlendShapeWeight(0));
                var posed = Snapshot(animator);
                var posedLocals = LocalStates(animator);
                var posedOverrides = OverrideKeys(instance);
                bool dirty = instance.scene.isDirty;
                CollectionAssert.AreNotEqual(existingOverrides, BoneOverrideKeys(instance, bone));

                Undo.ClearAll();
                string json = SessionState.GetString(BaselineSessionKey, "");
                Assert.IsFalse(string.IsNullOrEmpty(json));
                StringAssert.Contains("\"targetId\":", json);
                SessionState.SetString(BaselineSessionKey, BreakOverrideTargetIds(json, MissingTargetId));
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                AssertUnresolvedResetBlocked(animator, instance, posed, posedLocals, posedOverrides, prefab, dirty);
                PerformUnrelatedUndoRedo();
                StringAssert.Contains("\"unresolved\":true", SessionState.GetString(BaselineSessionKey, ""));
                AssertUnresolvedResetBlocked(animator, instance, posed, posedLocals, posedOverrides, prefab, dirty);
                Assert.IsFalse(PoseApplier.TryReset(animator));
                Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                Assert.AreEqual(42, renderer.GetBlendShapeWeight(0));
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                CollectionAssert.AreNotEqual(rest, Snapshot(animator));
                Object.DestroyImmediate(mesh);
            });
        }

        [Test]
        public void PrefabUnresolvedObjectReferenceKeepsOverrides()
        {
            AssertUnresolvedSessionReset(json => BreakOverrideObjectReferenceIds(json, MissingTargetId));
        }

        [Test]
        public void PrefabInvalidGlobalObjectIdKeepsOverrides()
        {
            AssertUnresolvedSessionReset(json => BreakOverrideTargetIds(json, "not-a-valid-global-id"));
        }

        [Test]
        public void PrefabSingleUnresolvedOverrideAmongManyKeepsOverrides()
        {
            AssertUnresolvedSessionReset(json => BreakOverrideTargetIds(json, MissingTargetId, 1));
        }

        [Test]
        public void PrefabSingleUnresolvedBoneAmongManyKeepsOverrides()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                PrepareRotationAndHintOverrides(bones[Bone.LeftLowerArm]);
                PrepareRotationAndHintOverrides(bones[Bone.RightLowerArm], 22f, 11f);
                var left = BoneOverrideKeys(instance, bones[Bone.LeftLowerArm]);
                var right = BoneOverrideKeys(instance, bones[Bone.RightLowerArm]);
                Assert.IsNotEmpty(left);
                Assert.IsNotEmpty(right);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedOverrides = OverrideKeys(instance);
                Undo.ClearAll();
                string sourceId = GlobalObjectId.GetGlobalObjectIdSlow(
                    PrefabUtility.GetCorrespondingObjectFromSource(bones[Bone.LeftLowerArm])).ToString();
                string json = SessionState.GetString(BaselineSessionKey, "");
                StringAssert.Contains(sourceId, json);
                SessionState.SetString(BaselineSessionKey,
                    json.Replace("\"targetId\":\"" + sourceId + "\"", "\"targetId\":\"" + MissingTargetId + "\""));
                PoseApplier.ReloadSessionForTests();
                PoseApplier.ReloadSessionForTests();
                PerformUnrelatedUndoRedo();
                Assert.IsFalse(PoseApplier.TryReset(animator));
                Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabEmptyObjectReferenceIsNotTreatedAsUnresolved()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                var before = OverrideKeys(instance);
                var rest = Snapshot(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                string json = SessionState.GetString(BaselineSessionKey, "");
                StringAssert.Contains("\"objectReferenceId\":\"\"", json);
                PoseApplier.ReloadSessionForTests();
                PerformUnrelatedUndoRedo();
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabUnresolvedOverridesStayIsolatedAcrossAvatars()
        {
            GameObject firstPrefab = null, secondPrefab = null;
            string firstPath = "Assets/PoseUnresolvedA-" + Guid.NewGuid().ToString("N") + ".prefab";
            string secondPath = "Assets/PoseUnresolvedB-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var first = CreatePrefabInstance(firstPath, true, out firstPrefab);
                var firstBones = new Dictionary<Bone, Transform>(bones);
                Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
                var firstPosed = Snapshot(first);
                var firstOverrides = OverrideKeys(first.gameObject);
                Undo.ClearAll();
                string json = SessionState.GetString(BaselineSessionKey, "");
                SessionState.SetString(BaselineSessionKey, BreakOverrideTargetIds(json, MissingTargetId));
                PoseApplier.ReloadSessionForTests();

                var second = CreatePrefabInstance(secondPath, false, out secondPrefab);
                var secondBones = new Dictionary<Bone, Transform>(bones);
                var secondBefore = OverrideKeys(second.gameObject);
                var secondRest = Snapshot(second);
                Assert.IsTrue(PoseApplier.TryApply(second, Solve(second, BentLimbs(), secondBones)));
                PerformUnrelatedUndoRedo();
                Assert.IsFalse(PoseApplier.TryReset(first));
                CollectionAssert.AreEqual(firstPosed, Snapshot(first));
                CollectionAssert.AreEqual(firstOverrides, OverrideKeys(first.gameObject));
                Assert.IsTrue(PoseApplier.TryReset(second));
                CollectionAssert.AreEqual(secondRest, Snapshot(second));
                CollectionAssert.AreEqual(secondBefore, OverrideKeys(second.gameObject));
            }
            finally
            {
                AssetDatabase.DeleteAsset(firstPath);
                AssetDatabase.DeleteAsset(secondPath);
            }
        }

        [Test]
        public void PrefabRepeatedApplyThenResetRestoresOverrides()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                var before = OverrideKeys(instance);
                var rest = Snapshot(animator);
                Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var poseRest));
                Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, poseRest, out var raised));
                Assert.IsTrue(PoseApplier.TryApply(animator, raised));
                Assert.IsTrue(PoseRetargeter.TrySolve(Data(BentLimbs()), map, poseRest, out var bent));
                Assert.IsTrue(PoseApplier.TryApply(animator, bent));
                Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, poseRest, out var again));
                Assert.IsTrue(PoseApplier.TryApply(animator, again));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
            });
        }

        [Test]
        public void PrefabDeferredBoneManualOverrideSurvivesReset()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                var skippedPose = RaisedLeftArm();
                skippedPose[13] = new Landmark(skippedPose[13].X, skippedPose[13].Y, skippedPose[13].Z, .2f, 1);
                var first = SolvePrefab(animator, skippedPose);
                Assert.IsTrue(first.WasSkipped(Bone.LeftUpperArm));
                Assert.IsTrue(PoseApplier.TryApply(animator, first));
                var skipped = bones[Bone.LeftUpperArm].localRotation;
                var manual = Quaternion.Euler(0f, 0f, 27f);
                bones[Bone.LeftUpperArm].localRotation = manual;
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftUpperArm]);
                var manualOverrides = BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]);
                Assert.IsNotEmpty(manualOverrides);
                Assert.Greater(IndependentAngle(skipped, bones[Bone.LeftUpperArm].localRotation), 1.0);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                Assert.Greater(IndependentAngle(manual, bones[Bone.LeftUpperArm].localRotation), 1.0);
                Assert.IsTrue(PoseApplier.TryReset(animator));
                AssertIndependentRotation(bones[Bone.LeftUpperArm], manual);
                CollectionAssert.AreEqual(manualOverrides, BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void TinyManualRotationIsDetectedAsConflict()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            var applied = bones[Bone.Head].localRotation;
            var posed = Snapshot(animator);
            bones[Bone.Head].localRotation = applied * AxisAngle(Vector3.forward, .1f);
            double delta = IndependentAngle(applied, bones[Bone.Head].localRotation);
            Assert.Greater(delta, .05);
            Assert.Less(delta, .16);
            float unityAngle = Quaternion.Angle(applied, bones[Bone.Head].localRotation);
            var edited = Snapshot(animator);
            Assert.IsFalse(PoseApplier.TryReset(animator),
                "0.1 degree edit must conflict. independent=" + delta + " Quaternion.Angle=" + unityAngle);
            StringAssert.Contains(bones[Bone.Head].name, PoseApplier.LastConflict);
            CollectionAssert.AreEqual(edited, Snapshot(animator));
            Assert.IsFalse(PoseApplier.TryApply(animator, Solve(animator, BentLimbs())));
            CollectionAssert.AreEqual(edited, Snapshot(animator));
            Assert.IsTrue(PoseApplier.HasBaseline(animator));
            bones[Bone.Head].localRotation = applied;
            Assert.IsTrue(PoseApplier.TryReset(animator));
            CollectionAssert.AreNotEqual(posed, Snapshot(animator));
        }

        [Test]
        public void PrefabDeferredBoneWithoutManualEditResetsCleanly()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                var before = OverrideKeys(instance);
                var rest = Snapshot(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, SkipLeftUpperArm())));
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabDeferredBoneKeepsExistingOverride()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                var existing = Quaternion.Euler(0f, 0f, 18f);
                bones[Bone.LeftUpperArm].localRotation = existing;
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftUpperArm]);
                var existingOverrides = BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]);
                Assert.IsNotEmpty(existingOverrides);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, SkipLeftUpperArm())));
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                AssertIndependentRotation(bones[Bone.LeftUpperArm], existing);
                CollectionAssert.AreEqual(existingOverrides, BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabThreeAppliesChangingTargetsKeepFirstWriteBaselines()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                var rest = Snapshot(animator);
                var existing = BoneOverrideKeys(instance, bones[Bone.LeftLowerArm]);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, SkipLeftUpperArm())));
                var manual = Quaternion.Euler(12f, 0f, 0f);
                bones[Bone.LeftUpperArm].localRotation = manual;
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftUpperArm]);
                var manualOverrides = BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, SkipRightUpperArm(BentLimbs()))));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                AssertIndependentRotation(bones[Bone.LeftUpperArm], manual);
                CollectionAssert.AreEqual(manualOverrides, BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]));
                CollectionAssert.AreEqual(existing, BoneOverrideKeys(instance, bones[Bone.LeftLowerArm]));
                AssertIndependentRotation(bones[Bone.RightUpperArm], Quaternion.identity);
                CollectionAssert.AreNotEqual(rest, Snapshot(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabPartialRotationComponentOverrideSurvivesDeferredReset()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                SetPartialRotationOverride(instance, bones[Bone.LeftUpperArm], "m_LocalRotation.z", "0.2");
                var injected = BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]);
                Assert.IsTrue(injected.Any(item => item.Contains("|m_LocalRotation.z|")));
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, SkipLeftUpperArm())));
                var beforeRotation = bones[Bone.LeftUpperArm].localRotation;
                var beforeWrite = BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]);
                Assert.IsNotEmpty(beforeWrite);
                Assert.Greater(IndependentAngle(beforeRotation, Quaternion.identity), 1.0);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var appliedOverrides = BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]);
                CollectionAssert.AreNotEqual(beforeWrite, appliedOverrides);
                Assert.IsTrue(PoseApplier.TryReset(animator));
                AssertIndependentRotation(bones[Bone.LeftUpperArm], beforeRotation);
                var after = BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]);
                Assert.IsNotEmpty(after);
                Assert.IsTrue(after.Any(item => item.Contains("|m_LocalRotation.")));
                CollectionAssert.AreNotEqual(appliedOverrides, after);
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabEulerHintOverrideSurvivesDeferredReset()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                var serialized = new SerializedObject(bones[Bone.LeftUpperArm]);
                serialized.FindProperty("m_LocalEulerAnglesHint").vector3Value = new Vector3(0f, 33f, 0f);
                serialized.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftUpperArm]);
                var hint = BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]);
                Assert.IsTrue(hint.Any(item => item.Contains("|m_LocalEulerAnglesHint.")));
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, SkipLeftUpperArm())));
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(hint, BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabResetKeepsUnrelatedOverrideAddedAfterApply()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                bones[Bone.LeftHand].localRotation = Quaternion.Euler(0f, 21f, 0f);
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftHand]);
                var hand = BoneOverrideKeys(instance, bones[Bone.LeftHand]);
                Assert.IsNotEmpty(hand);
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(hand, BoneOverrideKeys(instance, bones[Bone.LeftHand]));
                AssertIndependentRotation(bones[Bone.LeftHand], Quaternion.Euler(0f, 21f, 0f));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabTwoInstancesOfSameAssetKeepOwnDeferredOverrides()
        {
            string path = "Assets/PoseOverrideShared-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var first = CreatePrefabInstance(path, false, out var prefab);
                var firstBones = new Dictionary<Bone, Transform>(bones);
                var secondInstance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                generated.Add(secondInstance);
                var second = secondInstance.GetComponent<Animator>();
                second.avatar = first.avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(second);
                Assert.IsTrue(BoneMapper.TryMap(second, out var secondMap, out _));
                var secondBones = new Dictionary<Bone, Transform>();
                foreach (Bone id in Enum.GetValues(typeof(Bone)))
                    if (secondMap.TryGetBone(id, out var bone)) secondBones[id] = bone;

                Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, SkipLeftUpperArm(), firstBones)));
                var manual = Quaternion.Euler(0f, 16f, 0f);
                firstBones[Bone.LeftUpperArm].localRotation = manual;
                PrefabUtility.RecordPrefabInstancePropertyModifications(firstBones[Bone.LeftUpperArm]);
                var firstManual = BoneOverrideKeys(first.gameObject, firstBones[Bone.LeftUpperArm]);
                Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
                Assert.IsTrue(PoseApplier.TryApply(second, Solve(second, RaisedLeftArm(), secondBones)));
                Assert.IsTrue(PoseApplier.TryReset(first));
                AssertIndependentRotation(firstBones[Bone.LeftUpperArm], manual);
                CollectionAssert.AreEqual(firstManual, BoneOverrideKeys(first.gameObject, firstBones[Bone.LeftUpperArm]));
                Assert.IsTrue(PoseApplier.TryReset(second));
                CollectionAssert.AreNotEqual(firstManual, BoneOverrideKeys(second.gameObject, secondBones[Bone.LeftUpperArm]));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void PrefabNestedAndVariantDeferredOverridesSurviveReset()
        {
            AssertNestedOrVariant(false);
            AssertNestedOrVariant(true);
        }

        [Test]
        public void TinyRotationConflictThresholdsMatchIndependentAngle()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            var applied = bones[Bone.Head].localRotation;
            float[] samples = { 0f, .01f, .04f, .049f, .05f, .051f, .06f, .1f, .15f, .2f, 1f };
            var axes = new[] { Vector3.right, Vector3.up, Vector3.forward, new Vector3(1f, 1f, 1f) };
            foreach (var axis in axes)
            {
                foreach (float sample in samples)
                {
                    bones[Bone.Head].localRotation = applied * AxisAngle(axis, sample);
                    double delta = IndependentAngle(applied, bones[Bone.Head].localRotation);
                    bool conflict = delta > .05;
                    if (Math.Abs(sample - .05f) < 1e-6f)
                        Assert.Less(Math.Abs(delta - .05), 1e-4, axis + " boundary");
                    var edited = Snapshot(animator);
                    if (conflict)
                    {
                        Assert.IsFalse(PoseApplier.TryReset(animator), axis + " " + sample + " delta=" + delta);
                        CollectionAssert.AreEqual(edited, Snapshot(animator));
                        Assert.IsTrue(PoseApplier.HasBaseline(animator));
                    }
                    else
                    {
                        Assert.IsTrue(PoseApplier.TryReset(animator), axis + " " + sample + " delta=" + delta);
                        Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
                        applied = bones[Bone.Head].localRotation;
                    }
                    bones[Bone.Head].localRotation = applied;
                }
            }

            var negated = new Quaternion(-applied.x, -applied.y, -applied.z, -applied.w);
            bones[Bone.Head].localRotation = negated;
            Assert.LessOrEqual(IndependentAngle(applied, bones[Bone.Head].localRotation), .05);
            Assert.IsTrue(PoseApplier.TryReset(animator));
        }

        [Test]
        public void ConflictAbortsApplyAndResetWithoutPartialWrites()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            var appliedHead = bones[Bone.Head].localRotation;
            bones[Bone.Head].localRotation = appliedHead * AxisAngle(Vector3.up, .12f);
            var edited = Snapshot(animator);
            Assert.Greater(IndependentAngle(appliedHead, bones[Bone.Head].localRotation), .05);
            Assert.IsFalse(PoseApplier.TryApply(animator, Solve(animator, BentLimbs())));
            CollectionAssert.AreEqual(edited, Snapshot(animator));
            Assert.IsFalse(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(edited, Snapshot(animator));
            Assert.IsTrue(PoseApplier.HasBaseline(animator));
            bones[Bone.Head].localRotation = appliedHead;
            Assert.IsTrue(PoseApplier.TryReset(animator));
        }

        [Test]
        public void InvalidConflictRotationIsNotTreatedAsClear()
        {
            var method = typeof(PoseApplier).GetMethod("TryRotationDelta",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method);
            object[] nan = { new Quaternion(float.NaN, 0f, 0f, 1f), Quaternion.identity, 0d };
            object[] inf = { new Quaternion(float.PositiveInfinity, 0f, 0f, 1f), Quaternion.identity, 0d };
            object[] zero = { new Quaternion(0f, 0f, 0f, 0f), Quaternion.identity, 0d };
            Assert.IsFalse((bool)method.Invoke(null, nan));
            Assert.IsFalse((bool)method.Invoke(null, inf));
            Assert.IsFalse((bool)method.Invoke(null, zero));
            object[] same = { Quaternion.identity, new Quaternion(0f, 0f, 0f, -1f), 0d };
            Assert.IsTrue((bool)method.Invoke(null, same));
            Assert.LessOrEqual((double)same[2], .05);
        }

        [Test]
        public void PrefabDeferredOverrideUndoRedoAndSessionReload()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, SkipLeftUpperArm())));
                var manual = Quaternion.Euler(0f, 0f, 19f);
                bones[Bone.LeftUpperArm].localRotation = manual;
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftUpperArm]);
                var manualOverrides = BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedOverrides = OverrideKeys(instance);
                Undo.PerformUndo();
                AssertIndependentRotation(bones[Bone.LeftUpperArm], manual);
                CollectionAssert.AreEqual(manualOverrides, BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]));
                Undo.PerformRedo();
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                AssertIndependentRotation(bones[Bone.LeftUpperArm], manual);
                CollectionAssert.AreEqual(manualOverrides, BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]));
                Undo.PerformUndo();
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                Undo.PerformRedo();
                AssertIndependentRotation(bones[Bone.LeftUpperArm], manual);
                CollectionAssert.AreEqual(manualOverrides, BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void ResetFailsSafelyWhenBaselineBoneIsDestroyed()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            var kept = bones[Bone.RightUpperArm].localRotation;
            Object.DestroyImmediate(bones[Bone.LeftUpperArm].gameObject);
            Assert.IsFalse(PoseApplier.TryReset(animator));
            AssertIndependentRotation(bones[Bone.RightUpperArm], kept);
        }

        [Test]
        public void PrefabUnresolvedBoneKeepsBaselineAndBlocksWrites()
        {
            AssertUnresolvedBoneSession(new[] { Bone.LeftLowerArm }, true);
        }

        [Test]
        public void PrefabMultipleUnresolvedBonesKeepBaselineAndBlocksWrites()
        {
            AssertUnresolvedBoneSession(new[] { Bone.LeftLowerArm, Bone.RightLowerArm }, true);
        }

        [Test]
        public void PrefabUnresolvedBoneAndOverrideKeepBaseline()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                PrepareRotationAndHintOverrides(bones[Bone.LeftLowerArm]);
                var rest = Snapshot(animator);
                var restOverrides = OverrideKeys(instance);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedLocals = LocalStates(animator);
                var posedOverrides = OverrideKeys(instance);
                bool dirty = instance.scene.isDirty;
                Undo.ClearAll();
                string json = SessionState.GetString(BaselineSessionKey, "");
                json = BreakBoneReferences(json, bones[Bone.RightLowerArm]);
                json = BreakOverrideTargetIds(json, MissingTargetId, 1);
                SessionState.SetString(BaselineSessionKey, json);
                PoseApplier.ReloadSessionForTests();
                PoseApplier.ReloadSessionForTests();
                PerformUnrelatedUndoRedo();
                AssertUnresolvedBaselineHeld(animator, instance, posed, posedLocals, posedOverrides, prefab, dirty);
                Assert.IsFalse(PoseApplier.TryCaptureReferenceRest(animator, out _));
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                CollectionAssert.AreNotEqual(rest, Snapshot(animator));
                CollectionAssert.AreNotEqual(restOverrides, OverrideKeys(instance));
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
            });
        }

        [Test]
        public void PrefabUnresolvedBoneSurvivesRepeatedSyncAndSessionReload()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedOverrides = OverrideKeys(instance);
                string keptId = GlobalObjectId.GetGlobalObjectIdSlow(bones[Bone.RightUpperArm]).ToString();
                Undo.ClearAll();
                string json = BreakBoneReferences(
                    SessionState.GetString(BaselineSessionKey, ""), bones[Bone.LeftUpperArm]);
                SessionState.SetString(BaselineSessionKey, json);
                PoseApplier.ReloadSessionForTests();
                for (int i = 0; i < 3; i++) PoseApplier.ReloadSessionForTests();
                PerformUnrelatedUndoRedo();
                string persisted = SessionState.GetString(BaselineSessionKey, "");
                StringAssert.Contains(keptId, persisted);
                StringAssert.Contains(MissingTargetId, persisted);
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.IsFalse(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabPartialBoneRecoveryStaysUnresolved()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                PrepareRotationAndHintOverrides(bones[Bone.LeftLowerArm]);
                var rest = Snapshot(animator);
                var before = OverrideKeys(instance);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedOverrides = OverrideKeys(instance);
                Undo.ClearAll();
                string original = SessionState.GetString(BaselineSessionKey, "");
                SessionState.SetString(BaselineSessionKey,
                    BreakBoneReferences(original, bones[Bone.LeftLowerArm], bones[Bone.RightLowerArm]));
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                SessionState.SetString(BaselineSessionKey,
                    BreakBoneReferences(original, bones[Bone.RightLowerArm]));
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.IsFalse(PoseApplier.TryReset(animator));
                Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                SessionState.SetString(BaselineSessionKey, original);
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabOverrideRecoveryRetriesOnResetWithoutReload()
        {
            AssertOverrideRecoveryWithoutReload(false);
        }

        [Test]
        public void PrefabOverrideRecoveryRetriesOnReapplyWithoutReload()
        {
            AssertOverrideRecoveryWithoutReload(true);
        }

        [Test]
        public void PrefabRecoveryThenManualConflictStillBlocks()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                PrepareRotationAndHintOverrides(bones[Bone.LeftLowerArm]);
                var rest = Snapshot(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var applied = bones[Bone.Head].localRotation;
                Undo.ClearAll();
                string original = SessionState.GetString(BaselineSessionKey, "");
                SessionState.SetString(BaselineSessionKey, BreakOverrideTargetIds(original, MissingTargetId));
                PoseApplier.ReloadSessionForTests();
                Assert.IsFalse(PoseApplier.TryReset(animator));
                SessionState.SetString(BaselineSessionKey, original);
                PoseApplier.ReloadSessionForTests();
                bones[Bone.Head].localRotation = applied * AxisAngle(Vector3.forward, .1f);
                var edited = Snapshot(animator);
                var editedOverrides = OverrideKeys(instance);
                Assert.IsFalse(PoseApplier.TryReset(animator));
                StringAssert.Contains(bones[Bone.Head].name, PoseApplier.LastConflict);
                CollectionAssert.AreEqual(edited, Snapshot(animator));
                CollectionAssert.AreEqual(editedOverrides, OverrideKeys(instance));
                Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                CollectionAssert.AreEqual(edited, Snapshot(animator));
                bones[Bone.Head].localRotation = applied;
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabUnresolvedBoneDoesNotReconnectToAnotherAvatar()
        {
            GameObject firstPrefab = null, secondPrefab = null;
            string firstPath = "Assets/PoseBoneUnresolvedA-" + Guid.NewGuid().ToString("N") + ".prefab";
            string secondPath = "Assets/PoseBoneUnresolvedB-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var first = CreatePrefabInstance(firstPath, true, out firstPrefab);
                var firstBones = new Dictionary<Bone, Transform>(bones);
                Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
                var firstPosed = Snapshot(first);
                var firstOverrides = OverrideKeys(first.gameObject);
                string firstBoneId = GlobalObjectId.GetGlobalObjectIdSlow(firstBones[Bone.LeftLowerArm]).ToString();
                Undo.ClearAll();
                SessionState.SetString(BaselineSessionKey,
                    BreakBoneReferences(SessionState.GetString(BaselineSessionKey, ""), firstBones[Bone.LeftLowerArm]));
                PoseApplier.ReloadSessionForTests();

                var second = CreatePrefabInstance(secondPath, false, out secondPrefab);
                var secondBones = new Dictionary<Bone, Transform>(bones);
                var secondBefore = OverrideKeys(second.gameObject);
                var secondRest = Snapshot(second);
                Assert.AreNotEqual(firstBoneId,
                    GlobalObjectId.GetGlobalObjectIdSlow(secondBones[Bone.LeftLowerArm]).ToString());
                Assert.AreEqual(firstBones[Bone.LeftLowerArm].name, secondBones[Bone.LeftLowerArm].name);
                Assert.IsTrue(PoseApplier.TryApply(second, Solve(second, BentLimbs(), secondBones)));
                PerformUnrelatedUndoRedo();
                Assert.IsTrue(PoseApplier.HasBaseline(first));
                Assert.IsFalse(PoseApplier.TryReset(first));
                Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                CollectionAssert.AreEqual(firstPosed, Snapshot(first));
                CollectionAssert.AreEqual(firstOverrides, OverrideKeys(first.gameObject));
                Assert.IsTrue(PoseApplier.TryReset(second));
                CollectionAssert.AreEqual(secondRest, Snapshot(second));
                CollectionAssert.AreEqual(secondBefore, OverrideKeys(second.gameObject));
                Assert.IsFalse(PoseApplier.HasBaseline(second));
                Assert.IsTrue(PoseApplier.HasBaseline(first));
            }
            finally
            {
                AssetDatabase.DeleteAsset(firstPath);
                AssetDatabase.DeleteAsset(secondPath);
            }
        }

        [Test]
        public void PrefabLegacySessionFormatStillResets()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                var rest = Snapshot(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                string json = SessionState.GetString(BaselineSessionKey, "");
                json = StripJsonArray(json, "boneOverrides");
                SessionState.SetString(BaselineSessionKey, json);
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabLegacySessionWithoutAppliedBlocksApplyAndReset()
        {
            AssertLegacyAppliedUnknownBlocks(json =>
            {
                json = ToLegacySessionWithoutApplied(json, CurrentPrefabModifications());
                StringAssert.DoesNotContain("\"applied\":[", json);
                StringAssert.DoesNotContain("\"boneOverrides\":[", json);
                return json;
            });
        }

        [Test]
        public void PrefabLegacySessionEmptyAppliedBlocksApplyAndReset()
        {
            AssertLegacyAppliedUnknownBlocks(json => ReplaceJsonArray(json, "applied", "[]"));
        }

        [Test]
        public void PrefabLegacySessionShortAppliedBlocksApplyAndReset()
        {
            AssertLegacyAppliedUnknownBlocks(json =>
                ReplaceJsonArray(json, "applied", "[{\"x\":0.0,\"y\":0.0,\"z\":0.0,\"w\":1.0}]"));
        }

        [Test]
        public void PrefabLegacySessionWithoutAppliedIsDistinctFromManualConflict()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var appliedHead = bones[Bone.Head].localRotation;
                bones[Bone.Head].localRotation = appliedHead * AxisAngle(Vector3.forward, .1f);
                Assert.IsFalse(PoseApplier.TryReset(animator));
                StringAssert.Contains(bones[Bone.Head].name, PoseApplier.LastConflict);
                Assert.AreNotEqual(PoseApplier.LegacyAppliedUnknownCode, PoseApplier.LastFailure);
                Assert.AreEqual(PoseApplier.BaselineState.Conflict, PoseApplier.GetState(animator));
                bones[Bone.Head].localRotation = appliedHead;
                Assert.AreEqual(PoseApplier.BaselineState.Active, PoseApplier.GetState(animator));

                string json = StripJsonArray(SessionState.GetString(BaselineSessionKey, ""), "applied");
                SessionState.SetString(BaselineSessionKey, json);
                PoseApplier.ReloadSessionForTests();
                Assert.AreEqual(PoseApplier.BaselineState.Legacy, PoseApplier.GetState(animator));
                Assert.IsFalse(PoseApplier.TryReset(animator));
                Assert.AreEqual(PoseApplier.LegacyAppliedUnknownCode, PoseApplier.LastFailure);
                Assert.IsTrue(string.IsNullOrEmpty(PoseApplier.LastConflict));
                StringAssert.DoesNotContain("edited after Apply", PoseEditorWindow.DescribeResetFailure());
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabLegacySessionWithoutAppliedSurvivesReserializeAndUndoRedo()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedOverrides = OverrideKeys(instance);
                Undo.ClearAll();
                string json = ToLegacySessionWithoutApplied(
                    SessionState.GetString(BaselineSessionKey, ""),
                    PrefabUtility.GetPropertyModifications(instance));
                SessionState.SetString(BaselineSessionKey, json);
                PoseApplier.ReloadSessionForTests();
                PoseApplier.ReloadSessionForTests();
                string persisted = SessionState.GetString(BaselineSessionKey, "");
                StringAssert.Contains("\"appliedUnknown\":true", persisted);
                PerformUnrelatedUndoRedo();
                Assert.AreEqual(PoseApplier.BaselineState.Legacy, PoseApplier.GetState(animator));
                Assert.IsFalse(PoseApplier.TryReset(animator));
                Assert.AreEqual(PoseApplier.LegacyAppliedUnknownCode, PoseApplier.LastFailure);
                Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                StringAssert.Contains("\"appliedUnknown\":true", SessionState.GetString(BaselineSessionKey, ""));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabLegacySessionWithoutAppliedDoesNotAffectOtherAvatar()
        {
            GameObject firstPrefab = null, secondPrefab = null;
            string firstPath = "Assets/PoseLegacyAppliedA-" + Guid.NewGuid().ToString("N") + ".prefab";
            string secondPath = "Assets/PoseLegacyAppliedB-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var first = CreatePrefabInstance(firstPath, true, out firstPrefab);
                var firstBones = new Dictionary<Bone, Transform>(bones);
                Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
                var firstPosed = Snapshot(first);
                var firstOverrides = OverrideKeys(first.gameObject);
                SessionState.SetString(BaselineSessionKey,
                    StripJsonArray(SessionState.GetString(BaselineSessionKey, ""), "applied"));
                PoseApplier.ReloadSessionForTests();

                var second = CreatePrefabInstance(secondPath, false, out secondPrefab);
                var secondBones = new Dictionary<Bone, Transform>(bones);
                var secondRest = Snapshot(second);
                var secondBefore = OverrideKeys(second.gameObject);
                Assert.IsTrue(PoseApplier.TryApply(second, Solve(second, BentLimbs(), secondBones)));
                Assert.IsFalse(PoseApplier.TryReset(first));
                Assert.AreEqual(PoseApplier.LegacyAppliedUnknownCode, PoseApplier.LastFailure);
                CollectionAssert.AreEqual(firstPosed, Snapshot(first));
                CollectionAssert.AreEqual(firstOverrides, OverrideKeys(first.gameObject));
                Assert.IsTrue(PoseApplier.TryReset(second));
                CollectionAssert.AreEqual(secondRest, Snapshot(second));
                CollectionAssert.AreEqual(secondBefore, OverrideKeys(second.gameObject));
                Assert.IsTrue(PoseApplier.HasBaseline(first));
                Assert.IsFalse(PoseApplier.HasBaseline(second));
            }
            finally
            {
                AssetDatabase.DeleteAsset(firstPath);
                AssetDatabase.DeleteAsset(secondPath);
            }
        }

        [Test]
        public void PrefabCurrentSessionStillAppliesAndResetsAfterReload()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                var rest = Snapshot(animator);
                var before = OverrideKeys(instance);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                PoseApplier.ReloadSessionForTests();
                Assert.AreEqual(PoseApplier.BaselineState.Active, PoseApplier.GetState(animator));
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabUnresolvedFailureLeavesBaselineUnchanged()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedOverrides = OverrideKeys(instance);
                Undo.ClearAll();
                SessionState.SetString(BaselineSessionKey,
                    BreakBoneReferences(SessionState.GetString(BaselineSessionKey, ""), bones[Bone.Head]));
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                string baseline = SessionState.GetString(BaselineSessionKey, "");
                Assert.IsFalse(PoseApplier.TryReset(animator));
                Assert.AreEqual(baseline, SessionState.GetString(BaselineSessionKey, ""));
                Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                Assert.AreEqual(baseline, SessionState.GetString(BaselineSessionKey, ""));
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void CaptureReferenceRestFailsWhenBaselineIsUnresolved()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                Undo.ClearAll();
                SessionState.SetString(BaselineSessionKey,
                    BreakBoneReferences(SessionState.GetString(BaselineSessionKey, ""), bones[Bone.LeftUpperArm]));
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.IsFalse(PoseApplier.TryCaptureReferenceRest(animator, out var rest));
                Assert.IsNull(rest);
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabStaleGlobalObjectIdKeepsBaselineOnReset()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                var rest = Snapshot(animator);
                var before = OverrideKeys(instance);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                PoseApplier.StaleStoredGlobalIdsForTests(animator);
                Assert.IsTrue(PoseApplier.HasBaseline(animator),
                    "A living avatar must keep its baseline after GlobalObjectIds change.");
                Assert.AreNotEqual(PoseApplier.BaselineState.Empty, PoseApplier.GetState(animator));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabStaleGlobalObjectIdReapplyKeepsOriginalBaseline()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                var rest = Snapshot(animator);
                var before = OverrideKeys(instance);
                Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var poseRest));
                Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, poseRest, out var raised));
                Assert.IsTrue(PoseApplier.TryApply(animator, raised));
                PoseApplier.StaleStoredGlobalIdsForTests(animator);
                Assert.IsTrue(PoseApplier.TryCaptureReferenceRest(animator, out var rebuilt));
                Assert.IsTrue(PoseRetargeter.TrySolve(Data(BentLimbs()), map, rebuilt, out var bent));
                Assert.IsTrue(PoseApplier.TryApply(animator, bent),
                    "Reapply must reuse the original baseline after GlobalObjectIds change.");
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabStaleGlobalObjectIdSurvivesSessionReload()
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                var rest = Snapshot(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                PoseApplier.StaleStoredGlobalIdsForTests(animator);
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void DestroyedAnimatorDoesNotTransferBaselineToReplacement()
        {
            string path = "Assets/PoseReplace-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var first = CreatePrefabInstance(path, true, out var prefab);
                var avatar = first.avatar;
                var firstBones = new Dictionary<Bone, Transform>(bones);
                var firstRest = Snapshot(first);
                Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
                Object.DestroyImmediate(first.gameObject);
                var replacement = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                generated.Add(replacement);
                replacement.name = "Applier";
                var animator = replacement.GetComponent<Animator>();
                animator.avatar = avatar;
                Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                var replacementBones = new Dictionary<Bone, Transform>();
                foreach (Bone id in Enum.GetValues(typeof(Bone)))
                    if (map.TryGetBone(id, out var bone)) replacementBones[id] = bone;
                var replacementRest = Snapshot(animator);
                Assert.AreNotEqual(PoseApplier.BaselineState.Active, PoseApplier.GetState(animator),
                    "A replacement avatar must not inherit a destroyed avatar's baseline.");
                Assert.IsFalse(PoseApplier.TryReset(animator));
                if (PoseApplier.TryApply(animator, Solve(animator, BentLimbs(), replacementBones)))
                {
                    Assert.IsTrue(PoseApplier.TryReset(animator));
                    CollectionAssert.AreEqual(replacementRest, Snapshot(animator));
                    CollectionAssert.AreNotEqual(firstRest, Snapshot(animator));
                }
                else
                {
                    Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                    CollectionAssert.AreEqual(replacementRest, Snapshot(animator));
                }
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void DuplicateAvatarDoesNotInheritBaseline()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                var rest = Snapshot(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var clone = Object.Instantiate(instance);
                generated.Add(clone);
                var cloneAnimator = clone.GetComponent<Animator>();
                Assert.IsFalse(PoseApplier.HasBaseline(cloneAnimator),
                    "Duplicating an avatar must not copy the original baseline.");
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.IsFalse(PoseApplier.TryReset(cloneAnimator));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void SameNameAvatarsKeepSeparateBaselinesAfterStaleIds()
        {
            var first = Rig(true, 1f);
            first.gameObject.name = "SameAvatar";
            var firstBones = new Dictionary<Bone, Transform>(bones);
            var firstRest = Snapshot(first);
            var second = Rig(true, 1f);
            second.gameObject.name = "SameAvatar";
            var secondBones = new Dictionary<Bone, Transform>(bones);
            Assert.AreEqual(first.gameObject.name, second.gameObject.name);
            Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
            PoseApplier.StaleStoredGlobalIdsForTests(first);
            Assert.IsTrue(PoseApplier.HasBaseline(first));
            Assert.IsFalse(PoseApplier.HasBaseline(second));
            Assert.IsFalse(PoseApplier.TryReset(second));
            Assert.IsTrue(PoseApplier.TryApply(second, Solve(second, BentLimbs(), secondBones)));
            Assert.IsTrue(PoseApplier.TryReset(first));
            CollectionAssert.AreEqual(firstRest, Snapshot(first));
            Assert.AreNotEqual(Quaternion.identity, secondBones[Bone.LeftLowerArm].localRotation);
        }

        [Test]
        public void MultiplePrefabInstancesStayIsolatedAfterStaleIds()
        {
            string path = "Assets/PoseMultiId-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var first = CreatePrefabInstance(path, true, out var prefab);
                var firstBones = new Dictionary<Bone, Transform>(bones);
                var firstRest = Snapshot(first);
                var secondObject = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                generated.Add(secondObject);
                var second = secondObject.GetComponent<Animator>();
                second.avatar = first.avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(second);
                Assert.IsTrue(BoneMapper.TryMap(second, out var secondMap, out _));
                var secondBones = new Dictionary<Bone, Transform>();
                foreach (Bone id in Enum.GetValues(typeof(Bone)))
                    if (secondMap.TryGetBone(id, out var bone)) secondBones[id] = bone;
                var secondRest = Snapshot(second);
                Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
                Assert.IsTrue(PoseApplier.TryApply(second, Solve(second, BentLimbs(), secondBones)));
                PoseApplier.StaleStoredGlobalIdsForTests(first);
                PoseApplier.StaleStoredGlobalIdsForTests(second);
                Assert.IsTrue(PoseApplier.TryReset(first));
                CollectionAssert.AreEqual(firstRest, Snapshot(first));
                CollectionAssert.AreNotEqual(secondRest, Snapshot(second));
                Assert.IsTrue(PoseApplier.TryReset(second));
                CollectionAssert.AreEqual(secondRest, Snapshot(second));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void PrefabStaleGlobalObjectIdUndoRedoKeepsOriginalBaseline()
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                var rest = Snapshot(animator);
                var before = OverrideKeys(instance);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                PoseApplier.StaleStoredGlobalIdsForTests(animator);
                Undo.PerformUndo();
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Undo.PerformRedo();
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                PoseApplier.StaleStoredGlobalIdsForTests(animator);
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabLegacyUnresolvedBoneFiltersOverridesOnRecovery()
        {
            AssertLegacyRecoveryProtectsUnrelatedEdits(true, false);
        }

        [Test]
        public void PrefabLegacyUnresolvedOverrideFiltersOverridesOnRecovery()
        {
            AssertLegacyRecoveryProtectsUnrelatedEdits(false, true);
        }

        [Test]
        public void PrefabLegacySessionReloadKeepsUnrelatedOverrides()
        {
            AssertLegacyRecoveryProtectsUnrelatedEdits(false, false);
        }

        [Test]
        public void ApplyAndResetPreserveFingerLocalsAndRoot()
        {
            var animator = Rig(true, 1f);
            var finger = new GameObject("IndexFinger").transform;
            finger.SetParent(bones[Bone.LeftHand], false);
            finger.localRotation = Quaternion.Euler(5f, 6f, 7f);
            var fingerRotation = finger.localRotation;
            var fingerPosition = finger.localPosition;
            var root = animator.transform;
            var rootState = (root.localPosition, root.localRotation, root.localScale);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            Assert.AreEqual(fingerRotation, finger.localRotation);
            Assert.AreEqual(fingerPosition, finger.localPosition);
            Assert.AreEqual(rootState, (root.localPosition, root.localRotation, root.localScale));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            Assert.AreEqual(fingerRotation, finger.localRotation);
            Assert.AreEqual(rootState, (root.localPosition, root.localRotation, root.localScale));
        }

        [Test]
        public void PrefabAddedBoneApplyResetRestoresRotation()
        {
            AssertAddedPrefabBoneReset(AddedBoneSetup.Direct, false, Sequence.ApplyReset);
        }

        [Test]
        public void PrefabAddedChildBoneApplyResetRestoresRotation()
        {
            AssertAddedPrefabBoneReset(AddedBoneSetup.Child, false, Sequence.ApplyReset);
        }

        [Test]
        public void PrefabMixedSourceAndAddedBonesApplyReset()
        {
            AssertAddedPrefabBoneReset(AddedBoneSetup.Direct, true, Sequence.ApplyReset);
        }

        [Test]
        public void PrefabAddedBoneReapplyResetRestoresRotation()
        {
            AssertAddedPrefabBoneReset(AddedBoneSetup.Direct, true, Sequence.ApplyReapplyReset);
        }

        [Test]
        public void PrefabAddedBoneUndoRedoResetRestoresRotation()
        {
            AssertAddedPrefabBoneReset(AddedBoneSetup.Child, true, Sequence.ApplyUndoRedoReset);
        }

        [Test]
        public void PrefabAddedBoneManualEditConflicts()
        {
            WithAddedPrefabBones(AddedBoneSetup.Direct, true, (prefab, instance, animator, added, child) =>
            {
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var applied = added.localRotation;
                added.localRotation = applied * AxisAngle(Vector3.forward, 2f);
                var edited = Snapshot(animator);
                var editedOverrides = OverrideKeys(instance);
                Assert.IsFalse(PoseApplier.TryReset(animator));
                StringAssert.Contains(added.name, PoseApplier.LastConflict);
                CollectionAssert.AreEqual(edited, Snapshot(animator));
                CollectionAssert.AreEqual(editedOverrides, OverrideKeys(instance));
                Assert.IsTrue(added);
                Assert.AreEqual(bones[Bone.Neck], added.parent);
                Assert.AreEqual(PrefabJson(prefab), PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabAddedBoneSessionReloadResetRestoresRotation()
        {
            WithAddedPrefabBones(AddedBoneSetup.Child, true, (prefab, instance, animator, added, child) =>
            {
                var rest = Snapshot(animator);
                var beforeOverrides = OverrideKeys(instance);
                string prefabJson = PrefabJson(prefab);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.AreEqual(PoseApplier.BaselineState.Active, PoseApplier.GetState(animator));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(beforeOverrides, OverrideKeys(instance));
                Assert.IsTrue(added);
                Assert.IsTrue(child);
                Assert.AreEqual(added, child.parent);
                Assert.AreEqual(prefabJson, PrefabJson(prefab));
            });
        }

        [Test]
        public void PrefabMissingSourceBoneStillBlocksApply()
        {
            string path = "Assets/PoseMissing-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var animator = CreatePrefabInstance(path, true, out _);
                var instance = animator.gameObject;
                var bone = bones[Bone.LeftUpperArm];
                var before = Snapshot(animator);
                var beforeOverrides = OverrideKeys(instance);
                AssetDatabase.DeleteAsset(path);
                Assert.AreEqual(PrefabInstanceStatus.MissingAsset, PrefabUtility.GetPrefabInstanceStatus(instance));
                Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(bone));
                Assert.IsFalse(PrefabUtility.IsAddedGameObjectOverride(bone.gameObject));
                Assert.IsNull(PrefabUtility.GetCorrespondingObjectFromSource(bone));
                Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                CollectionAssert.AreEqual(before, Snapshot(animator));
                CollectionAssert.AreEqual(
                    OverridePaths(beforeOverrides),
                    OverridePaths(OverrideKeys(instance)));
                Assert.IsFalse(PoseApplier.HasBaseline(animator));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void PrefabMissingSourceAfterApplyBlocksReapply()
        {
            AssertMissingSourceAfterApply(false, true, false, false);
        }

        [Test]
        public void PrefabMissingSourceAfterApplyWithExistingOverrideBlocksReapply()
        {
            AssertMissingSourceAfterApply(true, true, false, false);
        }

        [Test]
        public void PrefabMissingSourceAfterApplyBlocksReset()
        {
            AssertMissingSourceAfterApply(false, false, true, false);
        }

        [Test]
        public void PrefabMissingSourceRecoveryAllowsReapplyAndReset()
        {
            AssertMissingSourceAfterApply(false, true, true, true);
        }

        [Test]
        public void PrefabMissingSourceAfterSessionReloadBlocksReapply()
        {
            string path = "Assets/PoseMissingReload-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var animator = CreatePrefabInstance(path, false, out _);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedLocals = LocalStates(animator);
                Undo.ClearAll();
                BreakPrefabSource(path, animator.gameObject, bones[Bone.LeftUpperArm]);
                PoseApplier.ReloadSessionForTests();
                AssertMissingSourceWritesBlocked(animator, posed, posedLocals, true, true);
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void PrefabMissingSourceStaysIsolatedAcrossAvatars()
        {
            string firstPath = "Assets/PoseMissingA-" + Guid.NewGuid().ToString("N") + ".prefab";
            string secondPath = "Assets/PoseMissingB-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var first = CreatePrefabInstance(firstPath, false, out _);
                var firstBones = new Dictionary<Bone, Transform>(bones);
                Assert.IsTrue(PoseApplier.TryApply(first, Solve(first, RaisedLeftArm(), firstBones)));
                var firstPosed = Snapshot(first);
                var firstLocals = LocalStates(first);
                BreakPrefabSource(firstPath, first.gameObject, firstBones[Bone.LeftUpperArm]);

                var second = CreatePrefabInstance(secondPath, false, out _);
                var secondBones = new Dictionary<Bone, Transform>(bones);
                var secondRest = Snapshot(second);
                Assert.IsTrue(PoseApplier.TryApply(second, Solve(second, BentLimbs(), secondBones)));
                Assert.IsTrue(PoseApplier.TryReset(second));
                CollectionAssert.AreEqual(secondRest, Snapshot(second));
                AssertMissingSourceWritesBlocked(first, firstPosed, firstLocals, true, true);
            }
            finally
            {
                AssetDatabase.DeleteAsset(firstPath);
                AssetDatabase.DeleteAsset(secondPath);
            }
        }

        [Test]
        public void PrefabVariantMissingSourceAfterApplyBlocksReapply()
        {
            AssertNestedOrVariantMissingSourceAfterApply(true);
        }

        [Test]
        public void PrefabNestedMissingSourceAfterApplyBlocksReapply()
        {
            AssertNestedOrVariantMissingSourceAfterApply(false);
        }

        [Test]
        public void PrefabAddedBoneReapplyStillSucceedsWhenSourcesRemain()
        {
            AssertAddedPrefabBoneReset(AddedBoneSetup.Child, false, Sequence.ApplyReapplyReset);
        }

        [Test]
        public void NonPrefabHumanoidReapplyResetStillSucceeds()
        {
            var animator = Rig(true, 1f);
            var rest = Snapshot(animator);
            Assert.IsFalse(PrefabUtility.IsPartOfPrefabInstance(animator.gameObject));
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, BentLimbs())));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(rest, Snapshot(animator));
        }

        [Test]
        public void PrefabVariantAddedBoneApplyReset()
        {
            AssertNestedOrVariantAddedBone(true);
        }

        [Test]
        public void PrefabNestedAddedBoneApplyReset()
        {
            AssertNestedOrVariantAddedBone(false);
        }

        [Test]
        public void NonPrefabHumanoidApplyResetStillSucceeds()
        {
            var animator = Rig(true, 1f);
            var rest = Snapshot(animator);
            Assert.IsFalse(PrefabUtility.IsPartOfPrefabInstance(animator.gameObject));
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            Assert.IsTrue(PoseApplier.TryReset(animator));
            CollectionAssert.AreEqual(rest, Snapshot(animator));
        }

        [Test]
        public void PrefabAddedBoneApiDistinguishesAddedAndSourceBones()
        {
            WithAddedPrefabBones(AddedBoneSetup.Child, false, (prefab, instance, animator, added, child) =>
            {
                string dump =
                    "added=" + DescribeAddedBone(added) +
                    "; child=" + DescribeAddedBone(child) +
                    "; sourceArm=" + DescribeAddedBone(bones[Bone.LeftUpperArm]);
                Assert.IsTrue(PrefabUtility.IsAddedGameObjectOverride(added.gameObject), dump);
                Assert.IsFalse(PrefabUtility.IsAddedGameObjectOverride(child.gameObject), dump);
                Assert.IsNull(PrefabUtility.GetCorrespondingObjectFromSource(added), dump);
                Assert.IsNull(PrefabUtility.GetCorrespondingObjectFromSource(child), dump);
                Assert.IsNotNull(PrefabUtility.GetCorrespondingObjectFromSource(bones[Bone.LeftUpperArm]), dump);
                Assert.AreEqual(PrefabInstanceStatus.Connected, PrefabUtility.GetPrefabInstanceStatus(instance), dump);
                Assert.AreEqual(added, child.parent);
            });
        }

        private const string BaselineSessionKey = "PhotoToPose.PoseApplier.Baselines.v1";
        private const string MissingTargetId = "GlobalObjectId_V1-1-00000000000000000000000000000000-424242-0";

        private enum AddedBoneSetup { Direct, Child }

        private void AssertAddedPrefabBoneReset(AddedBoneSetup setup, bool existingOverride, Sequence sequence)
        {
            WithAddedPrefabBones(setup, existingOverride, (prefab, instance, animator, added, child) =>
            {
                var rest = Snapshot(animator);
                var restAdded = added.localRotation;
                var restChild = child.localRotation;
                var beforeOverrides = OverrideKeys(instance);
                string prefabJson = PrefabJson(prefab);
                var hand = bones[Bone.LeftHand].localRotation;
                var handPosition = bones[Bone.LeftHand].localPosition;
                var handScale = bones[Bone.LeftHand].localScale;
                var lowerArmPosition = bones[Bone.LeftLowerArm].localPosition;
                var lowerArmScale = bones[Bone.LeftLowerArm].localScale;
                float armLength = Vector3.Distance(bones[Bone.LeftUpperArm].position, bones[Bone.LeftLowerArm].position);
                var renderer = instance.GetComponent<SkinnedMeshRenderer>();
                float blend = renderer ? renderer.GetBlendShapeWeight(0) : 0f;
                var existingArm = existingOverride
                    ? BoneOverrideKeys(instance, bones[Bone.LeftLowerArm])
                    : Array.Empty<string>();
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())),
                    "Apply must succeed when a mapped bone is an added Prefab GameObject. failure=" +
                    PoseApplier.LastFailure);
                Assert.Greater(IndependentAngle(restAdded, added.localRotation), 1.0);
                if (setup == AddedBoneSetup.Child)
                    Assert.Greater(IndependentAngle(restChild, child.localRotation), 1.0);
                if (sequence == Sequence.ApplyReapplyReset)
                    Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                if (sequence == Sequence.ApplyUndoRedoReset)
                {
                    Undo.PerformUndo();
                    CollectionAssert.AreEqual(rest, Snapshot(animator));
                    CollectionAssert.AreEqual(beforeOverrides, OverrideKeys(instance));
                    Undo.PerformRedo();
                }
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                AssertIndependentRotation(added, restAdded);
                AssertIndependentRotation(child, restChild);
                Assert.IsTrue(added);
                Assert.IsTrue(child);
                if (setup == AddedBoneSetup.Direct) Assert.AreEqual(bones[Bone.Neck], added.parent);
                else
                {
                    Assert.AreEqual(added, child.parent);
                    Assert.AreEqual(bones[Bone.UpperChest], added.parent);
                }
                AssertRotation(bones[Bone.LeftHand], hand);
                Assert.AreEqual(handPosition, bones[Bone.LeftHand].localPosition);
                Assert.AreEqual(handScale, bones[Bone.LeftHand].localScale);
                Assert.AreEqual(lowerArmPosition, bones[Bone.LeftLowerArm].localPosition);
                Assert.AreEqual(lowerArmScale, bones[Bone.LeftLowerArm].localScale);
                Assert.AreEqual(armLength, Vector3.Distance(bones[Bone.LeftUpperArm].position, bones[Bone.LeftLowerArm].position), 1e-4);
                if (renderer) Assert.AreEqual(blend, renderer.GetBlendShapeWeight(0));
                if (existingOverride)
                    CollectionAssert.AreEqual(existingArm, BoneOverrideKeys(instance, bones[Bone.LeftLowerArm]));
                CollectionAssert.AreEqual(beforeOverrides, OverrideKeys(instance));
                Assert.AreEqual(prefabJson, PrefabJson(prefab));
            });
        }

        private void AssertNestedOrVariantAddedBone(bool variant)
        {
            string innerPath = "Assets/PoseAddedInner-" + Guid.NewGuid().ToString("N") + ".prefab";
            string outerPath = "Assets/PoseAddedOuter-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var original = Rig(true, 1f);
                var avatar = original.avatar;
                original.avatar = null;
                var inner = PrefabUtility.SaveAsPrefabAsset(original.gameObject, innerPath);
                GameObject sourcePrefab;
                if (variant)
                {
                    var variantInstance = (GameObject)PrefabUtility.InstantiatePrefab(inner);
                    sourcePrefab = PrefabUtility.SaveAsPrefabAsset(variantInstance, outerPath);
                    Object.DestroyImmediate(variantInstance);
                }
                else
                {
                    var outerRoot = new GameObject("PoseAddedOuter");
                    generated.Add(outerRoot);
                    var nested = (GameObject)PrefabUtility.InstantiatePrefab(inner);
                    nested.transform.SetParent(outerRoot.transform, false);
                    sourcePrefab = PrefabUtility.SaveAsPrefabAsset(outerRoot, outerPath);
                }

                var instance = (GameObject)PrefabUtility.InstantiatePrefab(sourcePrefab);
                generated.Add(instance);
                var animator = instance.GetComponentInChildren<Animator>();
                animator.avatar = avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                bones.Clear();
                Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                foreach (Bone id in Enum.GetValues(typeof(Bone)))
                    if (map.TryGetBone(id, out var bone)) bones[id] = bone;
                AttachAddedBones(animator, AddedBoneSetup.Direct, out var added, out var child);
                var rest = Snapshot(animator);
                string innerJson = PrefabJson(inner);
                string outerJson = PrefabJson(sourcePrefab);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                Assert.IsTrue(added);
                Assert.AreEqual(bones[Bone.Neck], added.parent);
                Assert.AreEqual(innerJson, PrefabJson(inner));
                Assert.AreEqual(outerJson, PrefabJson(sourcePrefab));
            }
            finally
            {
                AssetDatabase.DeleteAsset(outerPath);
                AssetDatabase.DeleteAsset(innerPath);
            }
        }

        private void WithAddedPrefabBones(
            AddedBoneSetup setup, bool existingOverride,
            Action<GameObject, GameObject, Animator, Transform, Transform> body)
        {
            string path = "Assets/PoseAdded-" + Guid.NewGuid().ToString("N") + ".prefab";
            string meshPath = "Assets/PoseAddedMesh-" + Guid.NewGuid().ToString("N") + ".asset";
            try
            {
                var animator = CreatePrefabInstanceWithBlendShape(path, meshPath, false, out var prefab);
                var instance = animator.gameObject;
                AttachAddedBones(animator, setup, out var added, out var child);
                if (existingOverride)
                {
                    bones[Bone.LeftLowerArm].localRotation = Quaternion.Euler(0f, 0f, 18f);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftLowerArm]);
                }
                body(prefab, instance, animator, added, child);
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.DeleteAsset(meshPath);
            }
        }

        private Animator CreatePrefabInstanceWithBlendShape(
            string path, string meshPath, bool existingOverride, out GameObject prefab)
        {
            var original = Rig(true, 1f);
            var avatar = original.avatar;
            original.avatar = null;
            var mesh = new Mesh();
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            mesh.triangles = new[] { 0, 1, 2 };
            mesh.AddBlendShapeFrame("Smile", 100, new[] { Vector3.up, Vector3.zero, Vector3.zero }, null, null);
            AssetDatabase.CreateAsset(mesh, meshPath);
            original.gameObject.AddComponent<SkinnedMeshRenderer>().sharedMesh =
                AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            prefab = PrefabUtility.SaveAsPrefabAsset(original.gameObject, path);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            generated.Add(instance);
            var animator = instance.GetComponent<Animator>();
            animator.avatar = avatar;
            PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
            var renderer = instance.GetComponent<SkinnedMeshRenderer>();
            renderer.SetBlendShapeWeight(0, 42);
            PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            bones.Clear();
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            foreach (Bone id in Enum.GetValues(typeof(Bone)))
                if (map.TryGetBone(id, out var bone)) bones[id] = bone;
            if (existingOverride)
            {
                bones[Bone.LeftLowerArm].localRotation = Quaternion.Euler(0f, 0f, 18f);
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftLowerArm]);
            }
            return animator;
        }

        private void AttachAddedBones(Animator animator, AddedBoneSetup setup, out Transform added, out Transform child)
        {
            var instance = animator.gameObject;
            var neck = bones[Bone.Neck];
            if (setup == AddedBoneSetup.Direct)
            {
                added = new GameObject("added_head").transform;
                added.SetParent(neck, false);
                added.localPosition = bones[Bone.Head].localPosition;
                added.localRotation = bones[Bone.Head].localRotation;
                child = added;
                bones[Bone.Head] = added;
            }
            else
            {
                added = new GameObject("added_neck").transform;
                added.SetParent(bones[Bone.UpperChest] ? bones[Bone.UpperChest] : bones[Bone.Spine], false);
                added.localPosition = neck.localPosition;
                added.localRotation = neck.localRotation;
                child = new GameObject("added_head").transform;
                child.SetParent(added, false);
                child.localPosition = bones[Bone.Head].localPosition;
                child.localRotation = bones[Bone.Head].localRotation;
                bones[Bone.Neck] = added;
                bones[Bone.Head] = child;
            }

            var avatar = RebuildMappedAvatar(instance, bones);
            animator.avatar = avatar;
            PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
            bones.Clear();
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out var issues),
                string.Join(", ", issues.Select(i => i.Issue + " " + i.BoneId)));
            foreach (Bone id in Enum.GetValues(typeof(Bone)))
                if (map.TryGetBone(id, out var bone)) bones[id] = bone;
        }

        private Avatar RebuildMappedAvatar(GameObject root, Dictionary<Bone, Transform> mapped)
        {
            var human = mapped.Select(pair => new HumanBone
            {
                boneName = pair.Value.name,
                humanName = pair.Key.ToString(),
                limit = new HumanLimit { useDefaultValues = true }
            }).ToArray();
            var skeleton = root.GetComponentsInChildren<Transform>(true).Select(t => new SkeletonBone
            {
                name = t.name,
                position = t.localPosition,
                rotation = t.localRotation,
                scale = t.localScale
            }).ToArray();
            var avatar = AvatarBuilder.BuildHumanAvatar(root, new HumanDescription
            {
                human = human,
                skeleton = skeleton
            });
            generated.Add(avatar);
            Assert.IsTrue(avatar && avatar.isValid && avatar.isHuman);
            return avatar;
        }

        private void AssertMissingSourceAfterApply(
            bool existingOverride, bool checkReapply, bool checkReset, bool recover)
        {
            string path = "Assets/PoseMissingAfter-" + Guid.NewGuid().ToString("N") + ".prefab";
            string stash = Path.Combine(Path.GetTempPath(), "PoseMissingAfter-" + Guid.NewGuid().ToString("N"));
            try
            {
                var animator = CreatePrefabInstance(path, existingOverride, out _);
                var instance = animator.gameObject;
                var bone = bones[Bone.LeftUpperArm];
                var restPose = Snapshot(animator);
                Assert.IsNotNull(PrefabUtility.GetCorrespondingObjectFromSource(bone));
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedLocals = LocalStates(animator);
                string baseline = SessionState.GetString(BaselineSessionKey, "");
                Undo.ClearAll();
                int group = Undo.GetCurrentGroup();
                StashPrefabAsset(path, stash);
                BreakPrefabSource(path, instance, bone);
                Assert.IsTrue(animator);
                Assert.IsTrue(animator.avatar);
                Assert.IsTrue(bone);
                Assert.IsTrue(BoneMapper.TryMap(animator, out _, out _));
                AssertMissingSourceWritesBlocked(animator, posed, posedLocals, checkReapply, checkReset);
                Assert.AreEqual(baseline, SessionState.GetString(BaselineSessionKey, ""));
                Assert.AreEqual(group, Undo.GetCurrentGroup());
                if (!recover) return;

                RestorePrefabAsset(path, stash);
                Assert.AreEqual(PrefabInstanceStatus.Connected, PrefabUtility.GetPrefabInstanceStatus(instance));
                Assert.IsNotNull(PrefabUtility.GetCorrespondingObjectFromSource(bone));
                Assert.AreEqual(PoseApplier.BaselineState.Active, PoseApplier.GetState(animator));
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())),
                    "Reapply must succeed after the Prefab source is restored.");
                Assert.IsTrue(PoseApplier.TryReset(animator),
                    "Reset must succeed after the Prefab source is restored.");
                CollectionAssert.AreEqual(restPose, Snapshot(animator));
                Assert.IsFalse(PoseApplier.HasBaseline(animator));
            }
            finally
            {
                if (Directory.Exists(stash)) Directory.Delete(stash, true);
                AssetDatabase.DeleteAsset(path);
            }
        }

        private void AssertMissingSourceWritesBlocked(
            Animator animator, string[] posed, string[] posedLocals, bool checkReapply, bool checkReset)
        {
            Assert.IsTrue(PoseApplier.HasBaseline(animator),
                "Missing Prefab sources must not discard the existing baseline.");
            if (checkReapply)
            {
                Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())),
                    "Reapply must stop before writing when a recorded Prefab bone lost its source.");
                Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                Assert.IsTrue(string.IsNullOrEmpty(PoseApplier.LastConflict));
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedLocals, LocalStates(animator));
            }
            if (checkReset)
            {
                Assert.IsFalse(PoseApplier.TryReset(animator),
                    "Reset must stop when a recorded Prefab bone lost its source.");
                Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
            }
            Assert.AreEqual(PoseApplier.BaselineState.Unresolved, PoseApplier.GetState(animator));
            Assert.IsFalse(PoseApplier.TryCaptureReferenceRest(animator, out var rest));
            Assert.IsNull(rest);
            Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
            CollectionAssert.AreEqual(posed, Snapshot(animator));
            CollectionAssert.AreEqual(posedLocals, LocalStates(animator));
            Assert.IsTrue(PoseApplier.HasBaseline(animator));
        }

        private void AssertNestedOrVariantMissingSourceAfterApply(bool variant)
        {
            string innerPath = "Assets/PoseMissingInner-" + Guid.NewGuid().ToString("N") + ".prefab";
            string outerPath = "Assets/PoseMissingOuter-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var original = Rig(true, 1f);
                var avatar = original.avatar;
                original.avatar = null;
                var inner = PrefabUtility.SaveAsPrefabAsset(original.gameObject, innerPath);
                GameObject sourcePrefab;
                if (variant)
                {
                    var variantInstance = (GameObject)PrefabUtility.InstantiatePrefab(inner);
                    sourcePrefab = PrefabUtility.SaveAsPrefabAsset(variantInstance, outerPath);
                    Object.DestroyImmediate(variantInstance);
                }
                else
                {
                    var outerRoot = new GameObject("PoseMissingOuter");
                    generated.Add(outerRoot);
                    var nested = (GameObject)PrefabUtility.InstantiatePrefab(inner);
                    nested.transform.SetParent(outerRoot.transform, false);
                    sourcePrefab = PrefabUtility.SaveAsPrefabAsset(outerRoot, outerPath);
                }

                var instance = (GameObject)PrefabUtility.InstantiatePrefab(sourcePrefab);
                generated.Add(instance);
                var animator = instance.GetComponentInChildren<Animator>();
                animator.avatar = avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                bones.Clear();
                Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                foreach (Bone id in Enum.GetValues(typeof(Bone)))
                    if (map.TryGetBone(id, out var bone)) bones[id] = bone;
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedLocals = LocalStates(animator);
                BreakPrefabSource(outerPath, instance, bones[Bone.LeftUpperArm]);
                Assert.IsTrue(animator);
                Assert.IsTrue(bones[Bone.LeftUpperArm]);
                AssertMissingSourceWritesBlocked(animator, posed, posedLocals, true, true);
                AssetDatabase.DeleteAsset(innerPath);
            }
            finally
            {
                AssetDatabase.DeleteAsset(outerPath);
                AssetDatabase.DeleteAsset(innerPath);
            }
        }

        private static void BreakPrefabSource(string path, GameObject instance, Transform bone)
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path))
                Assert.IsTrue(AssetDatabase.DeleteAsset(path));
            Assert.AreEqual(PrefabInstanceStatus.MissingAsset, PrefabUtility.GetPrefabInstanceStatus(instance));
            Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(bone));
            Assert.IsFalse(PrefabUtility.IsAddedGameObjectOverride(bone.gameObject));
            Assert.IsNull(PrefabUtility.GetCorrespondingObjectFromSource(bone));
            Assert.IsNull(PrefabUtility.GetCorrespondingObjectFromOriginalSource(bone));
        }

        private static void StashPrefabAsset(string path, string stash)
        {
            Directory.CreateDirectory(stash);
            File.Copy(path, Path.Combine(stash, Path.GetFileName(path)), true);
            File.Copy(path + ".meta", Path.Combine(stash, Path.GetFileName(path) + ".meta"), true);
        }

        private static void RestorePrefabAsset(string path, string stash)
        {
            File.Copy(Path.Combine(stash, Path.GetFileName(path)), path, true);
            File.Copy(Path.Combine(stash, Path.GetFileName(path) + ".meta"), path + ".meta", true);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.Refresh();
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        }

        private static string[] OverridePaths(string[] keys) =>
            keys.Select(item =>
            {
                var parts = item.Split('|');
                return parts.Length > 1 ? parts[1] : item;
            }).OrderBy(item => item, StringComparer.Ordinal).ToArray();

        private static string DescribeAddedBone(Transform bone)
        {
            if (!bone) return "null";
            var source = PrefabUtility.GetCorrespondingObjectFromSource(bone);
            var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(bone);
            return bone.name +
                " part=" + PrefabUtility.IsPartOfPrefabInstance(bone) +
                " added=" + PrefabUtility.IsAddedGameObjectOverride(bone.gameObject) +
                " source=" + (source ? source.name : "null") +
                " original=" + (original ? original.name : "null") +
                " status=" + PrefabUtility.GetPrefabInstanceStatus(bone.gameObject);
        }

        private enum Sequence { ApplyReset, ApplyReapplyReset, ApplyUndoRedoReset }

        private void AssertPrefabReset(bool existingOverride, Sequence sequence)
        {
            WithPrefab(existingOverride, (prefab, instance, animator) =>
            {
                var before = OverrideKeys(instance);
                var rest = Snapshot(animator);
                string prefabJson = PrefabJson(prefab);
                Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var poseRest));
                Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, poseRest, out var raised));
                Assert.IsTrue(PoseApplier.TryApply(animator, raised));
                CollectionAssert.AreNotEqual(before, OverrideKeys(instance));
                if (sequence == Sequence.ApplyReapplyReset)
                {
                    Assert.IsTrue(PoseRetargeter.TrySolve(Data(BentLimbs()), map, poseRest, out var bent));
                    Assert.IsTrue(PoseApplier.TryApply(animator, bent));
                }
                else if (sequence == Sequence.ApplyUndoRedoReset)
                {
                    Undo.PerformUndo();
                    CollectionAssert.AreEqual(before, OverrideKeys(instance));
                    Undo.PerformRedo();
                }
                Assert.IsTrue(PoseApplier.TryReset(animator));
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                CollectionAssert.AreEqual(before, OverrideKeys(instance));
                Assert.AreEqual(prefabJson, PrefabJson(prefab));
            });
        }

        private void WithPrefab(bool existingOverride, Action<GameObject, GameObject, Animator> body)
        {
            string path = "Assets/PoseOverride-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var animator = CreatePrefabInstance(path, existingOverride, out var prefab);
                body(prefab, animator.gameObject, animator);
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        private Animator CreatePrefabInstance(string path, bool existingOverride, out GameObject prefab)
        {
            var original = Rig(true, 1f);
            var avatar = original.avatar;
            original.avatar = null;
            prefab = PrefabUtility.SaveAsPrefabAsset(original.gameObject, path);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            generated.Add(instance);
            var animator = instance.GetComponent<Animator>();
            animator.avatar = avatar;
            PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
            bones.Clear();
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            foreach (Bone id in Enum.GetValues(typeof(Bone)))
                if (map.TryGetBone(id, out var bone)) bones[id] = bone;
            if (existingOverride)
            {
                bones[Bone.LeftLowerArm].localRotation = Quaternion.Euler(0f, 0f, 18f);
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftLowerArm]);
            }
            return animator;
        }

        private PoseSolution SolvePrefab(Animator animator, Landmark[] pose) =>
            Solve(animator, pose, new Dictionary<Bone, Transform>(bones));

        private static Landmark[] SkipLeftUpperArm()
        {
            var pose = RaisedLeftArm();
            pose[13] = new Landmark(pose[13].X, pose[13].Y, pose[13].Z, .2f, 1);
            return pose;
        }

        private static Landmark[] SkipRightUpperArm(Landmark[] source)
        {
            var pose = (Landmark[])source.Clone();
            pose[14] = new Landmark(pose[14].X, pose[14].Y, pose[14].Z, .2f, 1);
            return pose;
        }

        private static void SetPartialRotationOverride(GameObject instance, Transform bone, string path, string value)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(bone);
            Assert.IsNotNull(source);
            var current = PrefabUtility.GetPropertyModifications(instance) ?? Array.Empty<PropertyModification>();
            var next = current.Select(CloneModification).ToList();
            next.Add(new PropertyModification
            {
                target = source,
                propertyPath = path,
                value = value,
                objectReference = null
            });
            PrefabUtility.SetPropertyModifications(instance, next.ToArray());
        }

        private static PropertyModification CloneModification(PropertyModification source) =>
            new PropertyModification
            {
                target = source.target,
                propertyPath = source.propertyPath,
                value = source.value,
                objectReference = source.objectReference
            };

        private void AssertNestedOrVariant(bool variant)
        {
            string innerPath = "Assets/PoseInner-" + Guid.NewGuid().ToString("N") + ".prefab";
            string outerPath = "Assets/PoseOuter-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var original = Rig(true, 1f);
                var avatar = original.avatar;
                original.avatar = null;
                var inner = PrefabUtility.SaveAsPrefabAsset(original.gameObject, innerPath);
                GameObject sourcePrefab;
                if (variant)
                {
                    var variantInstance = (GameObject)PrefabUtility.InstantiatePrefab(inner);
                    sourcePrefab = PrefabUtility.SaveAsPrefabAsset(variantInstance, outerPath);
                    Object.DestroyImmediate(variantInstance);
                }
                else
                {
                    var outerRoot = new GameObject("PoseOuter");
                    generated.Add(outerRoot);
                    var nested = (GameObject)PrefabUtility.InstantiatePrefab(inner);
                    nested.transform.SetParent(outerRoot.transform, false);
                    sourcePrefab = PrefabUtility.SaveAsPrefabAsset(outerRoot, outerPath);
                }

                var instance = (GameObject)PrefabUtility.InstantiatePrefab(sourcePrefab);
                generated.Add(instance);
                var animator = instance.GetComponentInChildren<Animator>();
                animator.avatar = avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                bones.Clear();
                Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                foreach (Bone id in Enum.GetValues(typeof(Bone)))
                    if (map.TryGetBone(id, out var bone)) bones[id] = bone;

                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, SkipLeftUpperArm())));
                var manual = Quaternion.Euler(8f, 0f, 0f);
                bones[Bone.LeftUpperArm].localRotation = manual;
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.LeftUpperArm]);
                var manualOverrides = BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]);
                Assert.IsNotEmpty(manualOverrides);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                Assert.IsTrue(PoseApplier.TryReset(animator));
                AssertIndependentRotation(bones[Bone.LeftUpperArm], manual);
                CollectionAssert.AreEqual(manualOverrides, BoneOverrideKeys(instance, bones[Bone.LeftUpperArm]));
                Assert.AreEqual(EditorJsonUtility.ToJson(inner.transform), PrefabJson(inner));
                Assert.AreEqual(EditorJsonUtility.ToJson(sourcePrefab.transform), PrefabJson(sourcePrefab));
            }
            finally
            {
                AssetDatabase.DeleteAsset(outerPath);
                AssetDatabase.DeleteAsset(innerPath);
            }
        }

        private static string PrefabJson(GameObject prefab) => EditorJsonUtility.ToJson(prefab.transform);

        private static string[] OverrideKeys(GameObject instance)
        {
            var modifications = PrefabUtility.GetPropertyModifications(instance) ?? Array.Empty<PropertyModification>();
            return modifications.Select(item =>
                    (item.target ? item.target.name : "") + "|" + item.propertyPath + "|" + item.value + "|" +
                    (item.objectReference ? item.objectReference.name : ""))
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
        }

        private void AssertUnresolvedBoneSession(Bone[] unresolvedBones, bool checkReapply)
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                PrepareRotationAndHintOverrides(bones[Bone.LeftLowerArm]);
                var rest = Snapshot(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedLocals = LocalStates(animator);
                var posedOverrides = OverrideKeys(instance);
                bool dirty = instance.scene.isDirty;
                var targets = unresolvedBones.Select(id => bones[id]).ToArray();
                string keptId = GlobalObjectId.GetGlobalObjectIdSlow(bones[Bone.RightUpperArm]).ToString();
                Undo.ClearAll();
                SessionState.SetString(BaselineSessionKey,
                    BreakBoneReferences(SessionState.GetString(BaselineSessionKey, ""), targets));
                PoseApplier.ReloadSessionForTests();
                AssertUnresolvedBaselineHeld(animator, instance, posed, posedLocals, posedOverrides, prefab, dirty);
                StringAssert.Contains(keptId, SessionState.GetString(BaselineSessionKey, ""));
                StringAssert.Contains(MissingTargetId, SessionState.GetString(BaselineSessionKey, ""));
                if (checkReapply)
                {
                    Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                    Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                    CollectionAssert.AreEqual(posed, Snapshot(animator));
                    CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                    CollectionAssert.AreEqual(posedLocals, LocalStates(animator));
                }
                Assert.IsFalse(PoseApplier.TryCaptureReferenceRest(animator, out _));
                CollectionAssert.AreNotEqual(rest, Snapshot(animator));
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
            });
        }

        private void AssertUnresolvedBaselineHeld(
            Animator animator, GameObject instance, string[] posed, string[] posedLocals,
            string[] posedOverrides, GameObject prefab, bool dirty)
        {
            Assert.IsTrue(PoseApplier.HasBaseline(animator),
                "Unresolved restore records must not be treated as an empty baseline.");
            Assert.IsFalse(PoseApplier.TryReset(animator),
                "Reset must stop when a saved bone or override reference cannot be resolved.");
            Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
            CollectionAssert.AreEqual(posed, Snapshot(animator));
            CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
            CollectionAssert.AreEqual(posedLocals, LocalStates(animator));
            Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            Assert.AreEqual(dirty, instance.scene.isDirty);
            Assert.IsTrue(PoseApplier.HasBaseline(animator));
        }

        private void AssertOverrideRecoveryWithoutReload(bool reapply)
        {
            string prefabPath = "Assets/PoseRecover-" + Guid.NewGuid().ToString("N") + ".prefab";
            string referencePath = "Assets/PoseRecoverRef-" + Guid.NewGuid().ToString("N") + ".asset";
            string stash = Path.Combine(Path.GetTempPath(), "PoseRecover-" + Guid.NewGuid().ToString("N"));
            try
            {
                var animator = CreatePrefabInstance(prefabPath, true, out var prefab);
                var instance = animator.gameObject;
                var rest = Snapshot(animator);
                Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var poseRest));
                Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, poseRest, out var raised));
                Assert.IsTrue(PoseApplier.TryApply(animator, raised));
                var posed = Snapshot(animator);
                var posedOverrides = OverrideKeys(instance);
                var holder = new Texture2D(2, 2);
                AssetDatabase.CreateAsset(holder, referencePath);
                string referenceId = GlobalObjectId.GetGlobalObjectIdSlow(
                    AssetDatabase.LoadAssetAtPath<Texture2D>(referencePath)).ToString();
                Undo.ClearAll();
                SessionState.SetString(BaselineSessionKey,
                    BreakOverrideObjectReferenceIds(SessionState.GetString(BaselineSessionKey, ""), referenceId));
                Directory.CreateDirectory(stash);
                File.Copy(referencePath, Path.Combine(stash, Path.GetFileName(referencePath)), true);
                File.Copy(referencePath + ".meta", Path.Combine(stash, Path.GetFileName(referencePath) + ".meta"), true);
                Assert.IsTrue(AssetDatabase.DeleteAsset(referencePath));
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.IsFalse(PoseApplier.TryReset(animator));
                Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                File.Copy(Path.Combine(stash, Path.GetFileName(referencePath)), referencePath, true);
                File.Copy(Path.Combine(stash, Path.GetFileName(referencePath) + ".meta"), referencePath + ".meta", true);
                AssetDatabase.ImportAsset(referencePath, ImportAssetOptions.ForceSynchronousImport);
                AssetDatabase.Refresh();
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Texture2D>(referencePath));
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                if (reapply)
                {
                    Assert.IsTrue(PoseRetargeter.TrySolve(Data(BentLimbs()), map, poseRest, out var bent));
                    Assert.IsTrue(PoseApplier.TryApply(animator, bent),
                        "Reapply must retry saved override references without a domain reload.");
                    Assert.IsTrue(PoseApplier.TryReset(animator));
                }
                else
                {
                    Assert.IsTrue(PoseApplier.TryReset(animator),
                        "Reset must retry saved override references without a domain reload.");
                }
                CollectionAssert.AreEqual(rest, Snapshot(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            }
            finally
            {
                if (Directory.Exists(stash)) Directory.Delete(stash, true);
                AssetDatabase.DeleteAsset(referencePath);
                AssetDatabase.DeleteAsset(prefabPath);
            }
        }

        private void AssertLegacyRecoveryProtectsUnrelatedEdits(bool breakBone, bool breakOverride)
        {
            string path = "Assets/PoseLegacy-" + Guid.NewGuid().ToString("N") + ".prefab";
            string meshPath = "Assets/PoseLegacyMesh-" + Guid.NewGuid().ToString("N") + ".asset";
            try
            {
                var original = Rig(true, 1f);
                var avatar = original.avatar;
                original.avatar = null;
                var mesh = new Mesh();
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.AddBlendShapeFrame("Smile", 100, new[] { Vector3.up, Vector3.zero, Vector3.zero }, null, null);
                AssetDatabase.CreateAsset(mesh, meshPath);
                original.gameObject.AddComponent<SkinnedMeshRenderer>().sharedMesh =
                    AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                var prefab = PrefabUtility.SaveAsPrefabAsset(original.gameObject, path);
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                generated.Add(instance);
                var animator = instance.GetComponent<Animator>();
                animator.avatar = avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                bones.Clear();
                Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                foreach (Bone id in Enum.GetValues(typeof(Bone)))
                    if (map.TryGetBone(id, out var bone)) bones[id] = bone;

                PrepareRotationAndHintOverrides(bones[Bone.LeftLowerArm]);
                PrepareRotationAndHintOverrides(bones[Bone.RightUpperArm], 12f, 8f);
                instance.transform.localPosition = new Vector3(1.5f, 0.25f, -0.5f);
                instance.transform.localScale = new Vector3(1.1f, 0.9f, 1.2f);
                PrefabUtility.RecordPrefabInstancePropertyModifications(instance.transform);
                var renderer = instance.GetComponent<SkinnedMeshRenderer>();
                Assert.IsNotNull(renderer);
                Assert.IsNotNull(renderer.sharedMesh);
                Assert.Greater(renderer.sharedMesh.blendShapeCount, 0);
                renderer.SetBlendShapeWeight(0, 42);
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);

                var restRotations = Rotations(animator);
                var restLeft = bones[Bone.LeftLowerArm].localRotation;
                var restHead = bones[Bone.Head].localRotation;
                var legacyMods = PrefabUtility.GetPropertyModifications(instance);
                Assert.IsTrue(legacyMods.Any(item => (item.propertyPath ?? "").StartsWith("m_LocalPosition.", StringComparison.Ordinal)));
                Assert.AreEqual(42, renderer.GetBlendShapeWeight(0));
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, SkipRightUpperArm(RaisedLeftArm()))));
                Assert.AreNotEqual(restHead, bones[Bone.Head].localRotation);

                Undo.ClearAll();
                string cleanLegacy = ToLegacySession(SessionState.GetString(BaselineSessionKey, ""), legacyMods);
                string boneId = GlobalObjectId.GetGlobalObjectIdSlow(bones[Bone.LeftLowerArm]).ToString();
                int boneInstance = bones[Bone.LeftLowerArm].GetInstanceID();
                string overrideTargetId = GlobalObjectId.GetGlobalObjectIdSlow(
                    PrefabUtility.GetCorrespondingObjectFromSource(bones[Bone.LeftLowerArm])).ToString();
                string json = cleanLegacy;
                if (breakBone) json = BreakBoneReferences(json, bones[Bone.LeftLowerArm]);
                if (breakOverride)
                {
                    StringAssert.Contains("\"targetId\":\"" + overrideTargetId + "\"", json);
                    json = json.Replace("\"targetId\":\"" + overrideTargetId + "\"",
                        "\"targetId\":\"" + MissingTargetId + "\"");
                }
                SessionState.SetString(BaselineSessionKey, json);
                PoseApplier.ReloadSessionForTests();
                PoseApplier.ReloadSessionForTests();
                PerformUnrelatedUndoRedo();
                if (breakBone || breakOverride)
                {
                    Assert.IsTrue(PoseApplier.HasBaseline(animator));
                    Assert.IsFalse(PoseApplier.TryReset(animator));
                    Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
                    string persisted = SessionState.GetString(BaselineSessionKey, "");
                    StringAssert.Contains(MissingTargetId, persisted);
                    if (breakBone)
                    {
                        persisted = persisted.Replace("\"" + MissingTargetId + "\"", "\"" + boneId + "\"");
                        persisted = ReplaceBoneInstanceId(persisted, 0, boneInstance);
                    }
                    if (breakOverride)
                        persisted = persisted.Replace("\"targetId\":\"" + MissingTargetId + "\"",
                            "\"targetId\":\"" + overrideTargetId + "\"");
                    SessionState.SetString(BaselineSessionKey, persisted);
                    PoseApplier.ReloadSessionForTests();
                    PoseApplier.ReloadSessionForTests();
                    Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, SkipRightUpperArm(BentLimbs()))),
                        "Reapply must succeed after legacy references recover.");
                }

                instance.transform.localPosition = new Vector3(3f, 1f, 2f);
                instance.transform.localScale = new Vector3(1.4f, 1.3f, 1.2f);
                PrefabUtility.RecordPrefabInstancePropertyModifications(instance.transform);
                renderer.SetBlendShapeWeight(0, 77);
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                var skipped = Quaternion.Euler(0f, 0f, 31f);
                bones[Bone.RightUpperArm].localRotation = skipped;
                PrefabUtility.RecordPrefabInstancePropertyModifications(bones[Bone.RightUpperArm]);
                var editedRoot = instance.transform.localPosition;
                var editedScale = instance.transform.localScale;

                Assert.IsTrue(PoseApplier.TryReset(animator),
                    "Legacy recovery must restore only tool rotation overrides.");
                AssertIndependentRotation(bones[Bone.LeftLowerArm], restLeft);
                AssertIndependentRotation(bones[Bone.Head], restHead);
                foreach (var pair in restRotations)
                {
                    if (pair.Key == bones[Bone.RightUpperArm] || pair.Key == instance.transform) continue;
                    if (!pair.Key) continue;
                    AssertIndependentRotation(pair.Key, pair.Value);
                }
                Assert.AreEqual(editedRoot, instance.transform.localPosition);
                Assert.AreEqual(editedScale, instance.transform.localScale);
                Assert.AreEqual(77, renderer.GetBlendShapeWeight(0));
                AssertIndependentRotation(bones[Bone.RightUpperArm], skipped);
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.DeleteAsset(meshPath);
            }
        }

        private void AssertLegacyAppliedUnknownBlocks(Func<string, string> rewrite)
        {
            WithPrefab(true, (prefab, instance, animator) =>
            {
                PrepareRotationAndHintOverrides(bones[Bone.LeftLowerArm]);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedLocals = LocalStates(animator);
                var posedOverrides = OverrideKeys(instance);
                var existing = BoneOverrideKeys(instance, bones[Bone.LeftLowerArm]);
                string json = rewrite(SessionState.GetString(BaselineSessionKey, ""));
                SessionState.SetString(BaselineSessionKey, json);
                PoseApplier.ReloadSessionForTests();
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.AreEqual(PoseApplier.BaselineState.Legacy, PoseApplier.GetState(animator));
                Assert.IsFalse(PoseApplier.TryCaptureReferenceRest(animator, out var rest));
                Assert.IsNull(rest);
                Assert.AreEqual(PoseApplier.LegacyAppliedUnknownCode, PoseApplier.LastFailure);
                Assert.IsFalse(PoseApplier.TryReset(animator),
                    "Reset must stop when a legacy session has no applied rotations.");
                Assert.AreEqual(PoseApplier.LegacyAppliedUnknownCode, PoseApplier.LastFailure);
                Assert.IsTrue(string.IsNullOrEmpty(PoseApplier.LastConflict));
                Assert.AreEqual(PoseEditorWindow.DescribeLegacyAppliedUnknown(),
                    PoseEditorWindow.DescribeResetFailure());
                Assert.IsFalse(PoseApplier.TryApply(animator, SolvePrefab(animator, BentLimbs())));
                Assert.AreEqual(PoseApplier.LegacyAppliedUnknownCode, PoseApplier.LastFailure);
                Assert.IsTrue(string.IsNullOrEmpty(PoseApplier.LastConflict));
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                CollectionAssert.AreEqual(posedLocals, LocalStates(animator));
                CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
                CollectionAssert.AreEqual(existing, BoneOverrideKeys(instance, bones[Bone.LeftLowerArm]));
                Assert.IsTrue(PoseApplier.HasBaseline(animator));
                Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            });
        }

        private PropertyModification[] CurrentPrefabModifications()
        {
            Assert.IsTrue(bones[Bone.Hips]);
            var root = PrefabUtility.GetNearestPrefabInstanceRoot(bones[Bone.Hips].gameObject);
            Assert.IsNotNull(root);
            return PrefabUtility.GetPropertyModifications(root);
        }

        private static string ToLegacySessionWithoutApplied(string json, PropertyModification[] modifications)
        {
            if (modifications != null) json = ToLegacySession(json, modifications);
            if (json.Contains("\"applied\":[")) json = StripJsonArray(json, "applied");
            return json;
        }

        private static string ToLegacySession(string json, PropertyModification[] modifications)
        {
            if (json.Contains("\"boneOverrides\":["))
                json = StripJsonArray(json, "boneOverrides");
            return ReplaceJsonArray(json, "modifications", SerializeLegacyModifications(modifications));
        }

        private static string SerializeLegacyModifications(PropertyModification[] modifications)
        {
            var items = modifications ?? Array.Empty<PropertyModification>();
            var parts = new string[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                var item = items[i] ?? new PropertyModification();
                string targetId = item.target ? GlobalObjectId.GetGlobalObjectIdSlow(item.target).ToString() : "";
                string objectReferenceId = item.objectReference
                    ? GlobalObjectId.GetGlobalObjectIdSlow(item.objectReference).ToString()
                    : "";
                parts[i] = "{\"targetId\":\"" + targetId +
                           "\",\"propertyPath\":\"" + (item.propertyPath ?? "") +
                           "\",\"value\":\"" + (item.value ?? "") +
                           "\",\"objectReferenceId\":\"" + objectReferenceId + "\"}";
            }
            return "[" + string.Join(",", parts) + "]";
        }

        private static string ReplaceJsonArray(string json, string field, string replacement)
        {
            string prefix = "\"" + field + "\":";
            int found = json.IndexOf(prefix, StringComparison.Ordinal);
            Assert.GreaterOrEqual(found, 0, "Session JSON did not contain " + field);
            int cursor = found + prefix.Length;
            Assert.AreEqual('[', json[cursor]);
            int depth = 0;
            int start = cursor;
            do
            {
                if (json[cursor] == '[') depth++;
                else if (json[cursor] == ']') depth--;
                cursor++;
            } while (cursor < json.Length && depth > 0);
            Assert.AreEqual(0, depth);
            return json.Substring(0, start) + replacement + json.Substring(cursor);
        }

        private static string BreakBoneGlobalIds(string json, params Transform[] targets)
        {
            Assert.IsNotEmpty(targets);
            foreach (var bone in targets)
            {
                Assert.IsTrue(bone);
                string globalId = GlobalObjectId.GetGlobalObjectIdSlow(bone).ToString();
                Assert.IsTrue(json.Contains("\"" + globalId + "\""),
                    "Session JSON did not contain bone ID for " + bone.name);
                json = json.Replace("\"" + globalId + "\"", "\"" + MissingTargetId + "\"");
            }
            return json;
        }

        private static string BreakBoneReferences(string json, params Transform[] targets)
        {
            Assert.IsNotEmpty(targets);
            foreach (var bone in targets)
            {
                Assert.IsTrue(bone);
                string globalId = GlobalObjectId.GetGlobalObjectIdSlow(bone).ToString();
                Assert.IsTrue(json.Contains("\"" + globalId + "\""),
                    "Session JSON did not contain bone ID for " + bone.name);
                json = json.Replace("\"" + globalId + "\"", "\"" + MissingTargetId + "\"");
                json = ReplaceBoneInstanceId(json, bone.GetInstanceID(), 0);
            }
            return json;
        }

        private static string ReplaceBoneInstanceId(string json, int current, int replacement)
        {
            const string prefix = "\"boneInstanceIds\":[";
            var builder = new System.Text.StringBuilder();
            int index = 0;
            bool replaced = false;
            while (true)
            {
                int found = json.IndexOf(prefix, index, StringComparison.Ordinal);
                if (found < 0)
                {
                    builder.Append(json, index, json.Length - index);
                    break;
                }
                builder.Append(json, index, found + prefix.Length - index);
                int cursor = found + prefix.Length;
                int end = json.IndexOf(']', cursor);
                Assert.Greater(end, cursor);
                string[] parts = json.Substring(cursor, end - cursor).Split(',');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0) builder.Append(',');
                    if (!replaced && int.TryParse(parts[i], out var value) && value == current)
                    {
                        builder.Append(replacement);
                        replaced = true;
                    }
                    else builder.Append(parts[i]);
                }
                builder.Append(']');
                index = end + 1;
            }
            Assert.IsTrue(replaced, "Session JSON did not contain bone instance ID " + current);
            return builder.ToString();
        }

        private static string StripJsonArray(string json, string field)
        {
            string prefix = "\"" + field + "\":[";
            int found = json.IndexOf(prefix, StringComparison.Ordinal);
            Assert.GreaterOrEqual(found, 0, "Session JSON did not contain " + field);
            int cursor = found + prefix.Length;
            int depth = 1;
            while (cursor < json.Length && depth > 0)
            {
                if (json[cursor] == '[') depth++;
                else if (json[cursor] == ']') depth--;
                cursor++;
            }
            Assert.AreEqual(0, depth);
            int removeStart = found;
            if (removeStart > 0 && json[removeStart - 1] == ',' &&
                (cursor >= json.Length || json[cursor] != ','))
                removeStart--;
            else if (cursor < json.Length && json[cursor] == ',')
                cursor++;
            return json.Substring(0, removeStart) + json.Substring(cursor);
        }

        private void AssertUnresolvedSessionReset(Func<string, string> breakJson)
        {
            WithPrefab(false, (prefab, instance, animator) =>
            {
                PrepareRotationAndHintOverrides(bones[Bone.LeftLowerArm]);
                Assert.IsTrue(PoseApplier.TryApply(animator, SolvePrefab(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var posedLocals = LocalStates(animator);
                var posedOverrides = OverrideKeys(instance);
                string prefabJson = PrefabJson(prefab);
                bool dirty = instance.scene.isDirty;
                Undo.ClearAll();
                string json = SessionState.GetString(BaselineSessionKey, "");
                SessionState.SetString(BaselineSessionKey, breakJson(json));
                PoseApplier.ReloadSessionForTests();
                PerformUnrelatedUndoRedo();
                AssertUnresolvedResetBlocked(animator, instance, posed, posedLocals, posedOverrides, prefab, dirty);
                Assert.AreEqual(prefabJson, PrefabJson(prefab));
            });
        }

        private void AssertUnresolvedResetBlocked(
            Animator animator, GameObject instance, string[] posed, string[] posedLocals,
            string[] posedOverrides, GameObject prefab, bool dirty)
        {
            var hand = bones[Bone.LeftHand].localRotation;
            Assert.IsFalse(PoseApplier.TryReset(animator),
                "Reset must stop when a saved override reference cannot be resolved.");
            Assert.AreEqual(PoseApplier.UnresolvedOverrideCode, PoseApplier.LastFailure);
            Assert.IsTrue(string.IsNullOrEmpty(PoseApplier.LastConflict));
            Assert.AreEqual(
                "Unable to restore the original prefab overrides. " +
                "The saved reference could not be resolved. No changes were made.",
                PoseEditorWindow.DescribeResetFailure());
            StringAssert.DoesNotContain("Low confidence", PoseEditorWindow.DescribeResetFailure());
            StringAssert.DoesNotContain("edited after Apply", PoseEditorWindow.DescribeResetFailure());
            CollectionAssert.AreEqual(posed, Snapshot(animator));
            CollectionAssert.AreEqual(posedOverrides, OverrideKeys(instance));
            CollectionAssert.AreEqual(posedLocals, LocalStates(animator));
            Assert.AreEqual(hand, bones[Bone.LeftHand].localRotation);
            Assert.AreEqual(EditorJsonUtility.ToJson(prefab.transform), PrefabJson(prefab));
            Assert.AreEqual(dirty, instance.scene.isDirty);
            Assert.IsTrue(PoseApplier.HasBaseline(animator));
        }

        private static void PrepareRotationAndHintOverrides(Transform bone, float rotationZ = 18f, float hintY = 33f)
        {
            bone.localRotation = Quaternion.Euler(0f, 0f, rotationZ);
            var serialized = new SerializedObject(bone);
            serialized.FindProperty("m_LocalEulerAnglesHint").vector3Value = new Vector3(0f, hintY, 0f);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.RecordPrefabInstancePropertyModifications(bone);
        }

        private static string BreakOverrideTargetIds(string json, string replacement, int maxCount = int.MaxValue)
        {
            const string prefix = "\"targetId\":\"";
            var builder = new System.Text.StringBuilder();
            int index = 0;
            int replaced = 0;
            while (true)
            {
                int found = json.IndexOf(prefix, index, StringComparison.Ordinal);
                if (found < 0)
                {
                    builder.Append(json, index, json.Length - index);
                    break;
                }
                builder.Append(json, index, found - index);
                int valueStart = found + prefix.Length;
                int valueEnd = json.IndexOf('"', valueStart);
                Assert.Greater(valueEnd, valueStart);
                string current = json.Substring(valueStart, valueEnd - valueStart);
                builder.Append(prefix);
                if (!string.IsNullOrEmpty(current) && replaced < maxCount)
                {
                    builder.Append(replacement);
                    replaced++;
                }
                else builder.Append(current);
                builder.Append('"');
                index = valueEnd + 1;
            }
            Assert.Greater(replaced, 0, "Session JSON did not contain override target IDs.");
            return builder.ToString();
        }

        private static string BreakOverrideObjectReferenceIds(string json, string replacement)
        {
            const string empty = "\"objectReferenceId\":\"\"";
            int found = json.IndexOf(empty, StringComparison.Ordinal);
            Assert.GreaterOrEqual(found, 0, "Session JSON did not contain an empty object reference.");
            return json.Substring(0, found) + "\"objectReferenceId\":\"" + replacement + "\"" +
                   json.Substring(found + empty.Length);
        }

        private static void PerformUnrelatedUndoRedo()
        {
            var marker = new GameObject("UnrelatedUndoMarker");
            Undo.RegisterCreatedObjectUndo(marker, "Unrelated Edit");
            Undo.PerformUndo();
            Undo.PerformRedo();
            if (marker) Object.DestroyImmediate(marker);
        }

        private static string[] LocalStates(Animator animator) =>
            animator.GetComponentsInChildren<Transform>(true)
                .Select(t => t.name + "|" + t.localPosition + "|" + t.localRotation + "|" + t.localScale)
                .ToArray();

        private static string[] BoneOverrideKeys(GameObject instance, Transform bone)
        {
            var sources = new HashSet<Object>();
            var source = PrefabUtility.GetCorrespondingObjectFromSource(bone);
            if (source) sources.Add(source);
            var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(bone);
            if (original) sources.Add(original);
            var modifications = PrefabUtility.GetPropertyModifications(instance) ?? Array.Empty<PropertyModification>();
            return modifications.Where(item => item != null && item.target && sources.Contains(item.target) &&
                    ((item.propertyPath ?? "").StartsWith("m_LocalRotation.", StringComparison.Ordinal) ||
                     (item.propertyPath ?? "").StartsWith("m_LocalEulerAnglesHint.", StringComparison.Ordinal)))
                .Select(item =>
                    (item.target ? item.target.name : "") + "|" + item.propertyPath + "|" + item.value + "|" +
                    (item.objectReference ? item.objectReference.name : ""))
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
        }

        private static Quaternion AxisAngle(Vector3 axis, float degrees)
        {
            double length = Math.Sqrt((double)axis.x * axis.x + (double)axis.y * axis.y + (double)axis.z * axis.z);
            Assert.Greater(length, 0.0);
            double half = degrees * Math.PI / 360.0;
            double scale = Math.Sin(half) / length;
            return new Quaternion((float)(axis.x * scale), (float)(axis.y * scale), (float)(axis.z * scale),
                (float)Math.Cos(half));
        }

        private static double IndependentAngle(Quaternion a, Quaternion b)
        {
            Assert.IsTrue(TryIndependentAngle(a, b, out var degrees));
            return degrees;
        }

        private static bool TryIndependentAngle(Quaternion a, Quaternion b, out double degrees)
        {
            degrees = 0;
            if (!TryNormalize(ref a) || !TryNormalize(ref b)) return false;
            double rw = (double)a.w * b.w + (double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z;
            double rx = (double)a.w * b.x - (double)a.x * b.w - (double)a.y * b.z + (double)a.z * b.y;
            double ry = (double)a.w * b.y + (double)a.x * b.z - (double)a.y * b.w - (double)a.z * b.x;
            double rz = (double)a.w * b.z - (double)a.x * b.y + (double)a.y * b.x - (double)a.z * b.w;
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

        private static bool TryNormalize(ref Quaternion value)
        {
            if (float.IsNaN(value.x) || float.IsNaN(value.y) || float.IsNaN(value.z) || float.IsNaN(value.w) ||
                float.IsInfinity(value.x) || float.IsInfinity(value.y) || float.IsInfinity(value.z) ||
                float.IsInfinity(value.w))
                return false;
            double mag = Math.Sqrt((double)value.x * value.x + (double)value.y * value.y +
                (double)value.z * value.z + (double)value.w * value.w);
            if (mag < 1e-12) return false;
            value.x = (float)(value.x / mag);
            value.y = (float)(value.y / mag);
            value.z = (float)(value.z / mag);
            value.w = (float)(value.w / mag);
            return true;
        }

        private static void AssertIndependentRotation(Transform bone, Quaternion expected) =>
            Assert.Less(IndependentAngle(bone.localRotation, expected), .02, bone.name);

        [Test]
        public void CaptureReferenceRestDoesNotWriteTransforms()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var original));
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            var posed = Snapshot(animator);
            var rotations = Rotations(animator);
            Assert.IsTrue(PoseApplier.TryCaptureReferenceRest(animator, out var rebuilt));
            CollectionAssert.AreEqual(posed, Snapshot(animator));
            foreach (var pair in rotations)
                AssertRotation(pair.Key, pair.Value);
            foreach (var id in bones.Keys)
            {
                Assert.IsTrue(original.TryGetBone(id, out var bone));
                Assert.IsTrue(original.TryGetLocal(bone, out _, out var restLocal, out _));
                Assert.IsTrue(rebuilt.TryGetLocal(bone, out _, out var rebuiltLocal, out _));
                Assert.Less(Quaternion.Angle(restLocal, rebuiltLocal), .05f, bone.name);
            }
        }

        [Test]
        public void CaptureReferenceRestKeepsScenePrefabAndUndoClean()
        {
            var original = Rig(true, 1f);
            var avatar = original.avatar;
            original.avatar = null;
            string path = "Assets/PoseRest-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var prefab = PrefabUtility.SaveAsPrefabAsset(original.gameObject, path);
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                generated.Add(instance);
                var animator = instance.GetComponent<Animator>();
                animator.avatar = avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var modifications = PrefabUtility.GetPropertyModifications(instance);
                bool dirty = animator.gameObject.scene.isDirty;
                int group = Undo.GetCurrentGroup();
                Assert.IsTrue(PoseApplier.TryCaptureReferenceRest(animator, out _));
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                Assert.AreEqual(dirty, animator.gameObject.scene.isDirty);
                Assert.AreEqual(group, Undo.GetCurrentGroup());
                CollectionAssert.AreEqual(
                    ModificationKeys(modifications),
                    ModificationKeys(PrefabUtility.GetPropertyModifications(instance)));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void ReapplyAfterCacheLossDoesNotAccumulateRotation()
        {
            var animator = Rig(true, 1.1f);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, rest, out var first));
            Assert.IsTrue(PoseApplier.TryApply(animator, first));
            var posed = Snapshot(animator);
            Assert.IsTrue(PoseApplier.TryCaptureReferenceRest(animator, out var rebuilt));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, rebuilt, out var second));
            Assert.IsTrue(PoseApplier.TryApply(animator, second));
            CollectionAssert.AreEqual(posed, Snapshot(animator));
        }

        [Test]
        public void NonUniformScaleRebuildMatchesFirstCapture()
        {
            var animator = ScaledRig();
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var original));
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            var posed = Snapshot(animator);
            Assert.IsTrue(PoseApplier.TryCaptureReferenceRest(animator, out var rebuilt));
            CollectionAssert.AreEqual(posed, Snapshot(animator));
            AssertRestWorldsMatch(original, rebuilt, animator);
        }

        [Test]
        public void ReapplyAfterNonUniformRebuildKeepsHipsAndHead()
        {
            var animator = ScaledRig();
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, rest, out var first));
            Assert.IsTrue(PoseApplier.TryApply(animator, first));
            var hips = bones[Bone.Hips].localRotation;
            var head = bones[Bone.Head].localRotation;
            var posed = Snapshot(animator);
            Assert.IsTrue(PoseApplier.TryCaptureReferenceRest(animator, out var rebuilt));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(RaisedLeftArm()), map, rebuilt, out var second));
            Assert.IsTrue(PoseApplier.TryApply(animator, second));
            Assert.Less(Quaternion.Angle(hips, bones[Bone.Hips].localRotation), .05f);
            Assert.Less(Quaternion.Angle(head, bones[Bone.Head].localRotation), .05f);
            CollectionAssert.AreEqual(posed, Snapshot(animator));
        }

        [Test]
        public void NonUniformScaleUndoRedoAndReset()
        {
            var animator = ScaledRig();
            var restHips = bones[Bone.Hips].localRotation;
            var restHead = bones[Bone.Head].localRotation;
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            var posedHips = bones[Bone.Hips].localRotation;
            Undo.PerformUndo();
            Assert.Less(Quaternion.Angle(restHips, bones[Bone.Hips].localRotation), .05f);
            Assert.Less(Quaternion.Angle(restHead, bones[Bone.Head].localRotation), .05f);
            Undo.PerformRedo();
            Assert.Less(Quaternion.Angle(posedHips, bones[Bone.Hips].localRotation), .05f);
            Assert.IsTrue(PoseApplier.TryReset(animator));
            Assert.Less(Quaternion.Angle(restHips, bones[Bone.Hips].localRotation), .05f);
            Assert.Less(Quaternion.Angle(restHead, bones[Bone.Head].localRotation), .05f);
        }

        [Test]
        public void NonUniformScaleCaptureKeepsScenePrefabAndUndoClean()
        {
            var original = ScaledRig();
            var avatar = original.avatar;
            original.avatar = null;
            string path = "Assets/PoseRestScale-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var prefab = PrefabUtility.SaveAsPrefabAsset(original.gameObject, path);
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                generated.Add(instance);
                var animator = instance.GetComponent<Animator>();
                animator.avatar = avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
                var posed = Snapshot(animator);
                var modifications = PrefabUtility.GetPropertyModifications(instance);
                bool dirty = animator.gameObject.scene.isDirty;
                int group = Undo.GetCurrentGroup();
                Assert.IsTrue(PoseApplier.TryCaptureReferenceRest(animator, out _));
                CollectionAssert.AreEqual(posed, Snapshot(animator));
                Assert.AreEqual(dirty, animator.gameObject.scene.isDirty);
                Assert.AreEqual(group, Undo.GetCurrentGroup());
                CollectionAssert.AreEqual(
                    ModificationKeys(modifications),
                    ModificationKeys(PrefabUtility.GetPropertyModifications(instance)));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void CaptureReferenceRestFailsWhenBaselineBoneIsMissing()
        {
            var animator = Rig(true, 1f);
            Assert.IsTrue(PoseApplier.TryApply(animator, Solve(animator, RaisedLeftArm())));
            Object.DestroyImmediate(bones[Bone.LeftHand].gameObject);
            Assert.IsFalse(PoseApplier.TryCaptureReferenceRest(animator, out _));
        }

        [Test]
        public void RejectsPreviewScene()
        {
            var preview = EditorSceneManager.NewPreviewScene();
            try
            {
                var animator = Rig(true, 1f);
                var solution = Solve(animator, TPose());
                SceneManager.MoveGameObjectToScene(animator.gameObject, preview);
                Assert.IsFalse(PoseApplier.TryApply(animator, solution));
            }
            finally { EditorSceneManager.ClosePreviewScene(preview); }
        }

        private PoseSolution Solve(Animator animator, Landmark[] pose, Dictionary<Bone, Transform> mapBones = null)
        {
            if (mapBones != null)
            {
                bones.Clear();
                foreach (var pair in mapBones) bones[pair.Key] = pair.Value;
            }
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out var issues),
                string.Join(", ", issues.Select(i => i.Issue + " " + i.BoneId)));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            Assert.IsTrue(PoseRetargeter.TrySolve(Data(pose), map, rest, out var solution));
            return solution;
        }

        private static PoseSolution Single(Animator animator, Bone id, Quaternion rotation)
        {
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
            Assert.IsTrue(PoseRetargeter.TryCaptureRest(map, out var rest));
            return new PoseSolution(new Dictionary<Bone, Quaternion> { { id, rotation } },
                new HashSet<Bone>(), rest);
        }

        private static PoseSolution Broken(PoseRest rest, Bone id, Quaternion rotation) =>
            new PoseSolution(new Dictionary<Bone, Quaternion> { { id, rotation } }, new HashSet<Bone>(), rest);

        private static PoseData Data(Landmark[] pose) => new PoseData(1, pose, null);

        private static Dictionary<Transform, Quaternion> Rotations(Animator animator) =>
            animator.GetComponentsInChildren<Transform>(true).ToDictionary(t => t, t => t.localRotation);

        private static void AssertRotation(Transform bone, Quaternion expected) =>
            Assert.Less(Quaternion.Angle(bone.localRotation, expected), .05f, bone.name);

        private static string[] ModificationKeys(PropertyModification[] modifications)
        {
            if (modifications == null) return Array.Empty<string>();
            return modifications.Select(item =>
                (item.target ? item.target.name : "") + item.propertyPath + item.value).ToArray();
        }

        private string[] Snapshot(Animator animator) =>
            animator.GetComponentsInChildren<Transform>(true)
                .Select(t => t.name + t.localPosition + t.localRotation + t.localScale).ToArray();

        private Animator ScaledRig()
        {
            var animator = Rig(true, 1f);
            animator.transform.localScale = new Vector3(2f, 1f, 1f);
            bones[Bone.Hips].localScale = new Vector3(1f, 1.5f, 1f);
            bones[Bone.Hips].localRotation = Quaternion.Euler(0f, 0f, 45f);
            bones[Bone.Spine].localRotation = Quaternion.Euler(20f, 15f, -10f);
            bones[Bone.Chest].localScale = new Vector3(1.25f, 1f, .8f);
            return animator;
        }

        private void AssertRestWorldsMatch(PoseRest expected, PoseRest actual, Animator animator)
        {
            foreach (var bone in animator.GetComponentsInChildren<Transform>(true))
            {
                Assert.IsTrue(expected.TryGetWorld(bone, out var expectedPos, out var expectedRot), bone.name);
                Assert.IsTrue(actual.TryGetWorld(bone, out var actualPos, out var actualRot), bone.name);
                Assert.Less(Vector3.Distance(expectedPos, actualPos), 1e-4f, bone.name);
                Assert.Less(Quaternion.Angle(expectedRot, actualRot), .05f, bone.name);
            }
        }

        private Animator Rig(bool full, float scale)
        {
            bones.Clear();
            var root = new GameObject("Applier");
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

        private static Landmark[] TPose()
        {
            var p = new Landmark[33];
            for (int i = 0; i < p.Length; i++) p[i] = new Landmark(0, 0, -.05f, 1, 1);
            Set(p, 0, 0, -.72f, -.12f);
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

        private static Landmark[] RaisedLeftArm()
        {
            var pose = TPose();
            Set(pose, 13, .22f, -.85f, -.08f);
            Set(pose, 15, .22f, -1.15f, -.08f);
            return pose;
        }

        private static Landmark[] BentLimbs()
        {
            var pose = TPose();
            Set(pose, 13, .45f, -.5f, -.08f);
            Set(pose, 15, .45f, -.5f, -.38f);
            Set(pose, 26, -.12f, .35f, -.28f);
            Set(pose, 28, -.12f, .7f, -.08f);
            return pose;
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

        private static void Set(Landmark[] pose, int index, float x, float y, float z) =>
            pose[index] = new Landmark(x, y, z, 1, 1);
    }
}
