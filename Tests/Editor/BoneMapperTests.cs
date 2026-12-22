using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Bone = UnityEngine.HumanBodyBones;
using Object = UnityEngine.Object;

namespace PhotoToPose.Editor.Tests
{
    internal class BoneMapperTests
    {
        private readonly List<Object> generated = new List<Object>();
        private readonly Dictionary<Bone, Transform> expected = new Dictionary<Bone, Transform>();

        [SetUp]
        public void SetUp()
        {
            expected.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var asset in generated)
                if (asset) Object.DestroyImmediate(asset);
            generated.Clear();
        }

        private GameObject Root()
        {
            var root = new GameObject("Sample");
            generated.Add(root);
            return root;
        }

        private Animator Rig(bool full = true, Dictionary<Bone, Transform> bones = null)
        {
            var root = Root();
            var avatar = BuildRig(root, full, bones ?? expected);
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
                    expected.Add(id.Value, t);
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

        [Test]
        public void UnityRequirements()
        {
            var required = Enumerable.Range(0, HumanTrait.BoneCount)
                .Where(HumanTrait.RequiredBone).Select(i => (Bone)i).ToArray();
            CollectionAssert.AreEquivalent(BoneMap.Required, required);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MapsOnlyAssignedBones(bool full)
        {
            var animator = Rig(full);
            Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out var issues),
                string.Join(", ", issues.Select(i => i.Issue + " " + i.BoneId)));
            foreach (var id in BoneMap.Required.Concat(BoneMap.Optional))
            {
                Assert.AreEqual(expected.TryGetValue(id, out var original), map.TryGetBone(id, out var actual));
                Assert.AreSame(original, actual, id.ToString());
            }
            Assert.AreEqual(full ? 22 : 15, expected.Count);
            Assert.AreEqual(full ? 0 : 7, issues.Count);
            Assert.IsTrue(issues.All(i => i.IsWarning));
            if (!full) CollectionAssert.AreEquivalent(BoneMap.Optional, issues.Select(i => i.BoneId.Value));
            Assert.IsFalse(map.TryGetBone((Bone)(-1), out _));
            Assert.IsFalse(map.TryGetBone(Bone.LastBone, out _));
            Assert.IsFalse(map.TryGetBone(Bone.LeftEye, out _));
        }

        [TestCase(false, true)]
        [TestCase(true, false)]
        public void InactiveOrDisabled(bool active, bool enabled)
        {
            var animator = Rig();
            animator.enabled = enabled;
            animator.gameObject.SetActive(active);
            bool success = BoneMapper.TryMap(animator, out var map, out var issues);
            Assert.IsTrue(success, string.Join(", ", issues.Select(i => i.Issue)));
            Assert.IsTrue(map.TryGetBone(Bone.Head, out _));
            Assert.AreEqual(active, animator.gameObject.activeSelf);
            Assert.AreEqual(enabled, animator.enabled);
        }

        private static void Reject(Animator animator, BoneIssue error)
        {
            Assert.IsFalse(BoneMapper.TryMap(animator, out var map, out var issues));
            Assert.IsNull(map);
            Assert.AreEqual(error, issues.Single().Issue);
        }

        [Test]
        public void MissingAndDestroyedAnimator()
        {
            Reject(null, BoneIssue.MissingAnimator);
            var animator = Root().AddComponent<Animator>();
            Reject(animator, BoneIssue.MissingAvatar);
            Object.DestroyImmediate(animator);
            Reject(animator, BoneIssue.MissingAnimator);
        }

        [Test]
        public void GenericAvatar()
        {
            var root = Root();
            var avatar = AvatarBuilder.BuildGenericAvatar(root, "");
            generated.Add(avatar);
            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            Reject(animator, BoneIssue.NotHumanoid);
        }

        [Test]
        public void InvalidAvatar()
        {
            var root = Root();
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error,
                "AvatarBuilder 'Sample': Required human bone 'Hips' not found");
            var avatar = AvatarBuilder.BuildHumanAvatar(root, new HumanDescription
            {
                human = Array.Empty<HumanBone>(),
                skeleton = new[] { new SkeletonBone { name = root.name,
                    rotation = Quaternion.identity, scale = Vector3.one } }
            });
            generated.Add(avatar);
            Assert.IsTrue(avatar && !avatar.isValid);
            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            Reject(animator, BoneIssue.InvalidAvatar);
        }

        [Test]
        public void PreviewSceneRejected()
        {
            var preview = EditorSceneManager.NewPreviewScene();
            try
            {
                var root = Root();
                SceneManager.MoveGameObjectToScene(root, preview);
                Reject(root.AddComponent<Animator>(), BoneIssue.InvalidSceneObject);
            }
            finally { EditorSceneManager.ClosePreviewScene(preview); }
        }

        [Test]
        public void MultipleAvatarsAndStaleReferences()
        {
            var first = Rig();
            var other = new Dictionary<Bone, Transform>();
            var second = Rig(false, other);
            Assert.IsTrue(BoneMapper.TryMap(first, out var a, out _));
            Assert.IsTrue(BoneMapper.TryMap(second, out var b, out _));
            Assert.IsTrue(a.TryGetBone(Bone.RightFoot, out var foot));
            Assert.IsTrue(b.TryGetBone(Bone.RightFoot, out var otherFoot));
            Assert.AreNotSame(foot, otherFoot);
            first.avatar = second.avatar;
            Assert.IsFalse(a.TryGetBone(Bone.Head, out _));
            Object.DestroyImmediate(second);
            Assert.IsFalse(b.TryGetBone(Bone.Head, out _));
        }

        [TestCase(BoneIssue.MissingRequiredBone)]
        [TestCase(BoneIssue.DuplicateBone)]
        [TestCase(BoneIssue.InvalidHierarchy)]
        [TestCase(BoneIssue.DestroyedBone)]
        public void InvalidAssignments(BoneIssue issue)
        {
            var animator = Rig();
            const Bone id = Bone.LeftHand;
            switch (issue)
            {
                case BoneIssue.MissingRequiredBone: expected.Remove(id); break;
                case BoneIssue.DuplicateBone: expected[id] = expected[Bone.RightHand]; break;
                case BoneIssue.InvalidHierarchy: expected[id] = Root().transform; break;
                case BoneIssue.DestroyedBone:
                    Assert.IsTrue(BoneMapper.TryMap(animator, out var map, out _));
                    Object.DestroyImmediate(expected[id].gameObject);
                    Assert.IsFalse(map.TryGetBone(id, out _));
                    break;
            }
            var issues = new List<BoneDiagnostic>();
            Assert.IsFalse(BoneMapper.Validate(animator.transform, expected, issues));
            Assert.IsTrue(issues.Any(i => i.Issue == issue && i.BoneId.HasValue));
        }

        [Test]
        public void RejectsCrossedArms()
        {
            var animator = Rig();
            (expected[Bone.LeftHand], expected[Bone.RightHand]) =
                (expected[Bone.RightHand], expected[Bone.LeftHand]);
            var issues = new List<BoneDiagnostic>();
            Assert.IsFalse(BoneMapper.Validate(animator.transform, expected, issues));
            Assert.AreEqual(2, issues.Count(i => i.Issue == BoneIssue.InvalidHierarchy));
        }

        [Test]
        public void RejectsOptionalBoneOnWrongSide()
        {
            var animator = Rig();
            (expected[Bone.LeftToes], expected[Bone.RightToes]) =
                (expected[Bone.RightToes], expected[Bone.LeftToes]);
            var issues = new List<BoneDiagnostic>();
            Assert.IsFalse(BoneMapper.Validate(animator.transform, expected, issues));
            Assert.IsTrue(issues.Any(i => i.Issue == BoneIssue.InvalidHierarchy &&
                i.BoneId == Bone.LeftToes));
        }

        [Test]
        public void UnrelatedClothingRigDoesNotReplaceMappedBones()
        {
            var outer = Rig();
            var clothing = Rig(false, new Dictionary<Bone, Transform>());
            clothing.transform.SetParent(outer.transform);
            Assert.IsTrue(BoneMapper.TryMap(outer, out var map, out _));
            foreach (var entry in expected)
            {
                Assert.IsTrue(map.TryGetBone(entry.Key, out var actual));
                Assert.AreSame(entry.Value, actual);
            }
        }

        [Test]
        public void NestedAvatarCannotSupplyBones()
        {
            var outer = Rig();
            var inner = Rig(false, new Dictionary<Bone, Transform>());
            inner.transform.SetParent(outer.transform);
            expected[Bone.Head] = inner.GetBoneTransform(Bone.Head);
            Assert.IsFalse(BoneMapper.BelongsTo(outer.transform, expected[Bone.Head]));
            Assert.IsFalse(BoneMapper.Validate(outer.transform, expected, new List<BoneDiagnostic>()));
        }

        private static void AssertUnchanged(Animator animator)
        {
            var root = animator.gameObject;
            var scene = root.scene;
            var transforms = root.GetComponentsInChildren<Transform>(true);
            var before = transforms.Select(t => (t.name, t.parent, t.localPosition, t.localRotation,
                t.localScale, t.position, t.rotation, t.GetSiblingIndex())).ToArray();
            var avatar = animator.avatar;
            var controller = animator.runtimeAnimatorController;
            string settings = EditorJsonUtility.ToJson(animator);
            string avatarSettings = EditorJsonUtility.ToJson(avatar);
            bool dirty = scene.isDirty;
            for (int i = 0; i < 3; i++)
                Assert.IsTrue(BoneMapper.TryMap(animator, out _, out _));
            Assert.AreEqual(dirty, scene.isDirty);
            Assert.AreSame(avatar, animator.avatar);
            Assert.AreSame(controller, animator.runtimeAnimatorController);
            Assert.AreEqual(settings, EditorJsonUtility.ToJson(animator));
            Assert.AreEqual(avatarSettings, EditorJsonUtility.ToJson(avatar));
            CollectionAssert.AreEqual(transforms, root.GetComponentsInChildren<Transform>(true));
            CollectionAssert.AreEqual(before, transforms.Select(t => (t.name, t.parent,
                t.localPosition, t.localRotation, t.localScale, t.position, t.rotation, t.GetSiblingIndex())));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PreservesRigAndBlendShapes(bool full)
        {
            var animator = Rig(full);
            var controller = new UnityEditor.Animations.AnimatorController();
            generated.Add(controller);
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = true;
            animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            var body = new GameObject("Extra clothing");
            body.transform.SetParent(animator.transform, false);
            var mesh = new Mesh();
            generated.Add(mesh);
            mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right };
            mesh.AddBlendShapeFrame("Shape", 100, new[] { Vector3.up, Vector3.zero, Vector3.zero }, null, null);
            var renderer = body.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = mesh;
            renderer.SetBlendShapeWeight(0, 37);
            expected[Bone.LeftLowerArm].localScale = new Vector3(.95f, 1.1f, 1);
            expected[Bone.RightHand].localEulerAngles = new Vector3(10, 20, 30);
            AssertUnchanged(animator);
            Assert.AreEqual(37, renderer.GetBlendShapeWeight(0));
        }

        [Test]
        public void RejectsPrefabAssetAndPreservesInstanceOverrides()
        {
            var original = Rig();
            var avatar = original.avatar;
            original.avatar = null;
            string path = "Assets/BoneMapper-" + Guid.NewGuid().ToString("N") + ".prefab";
            try
            {
                var prefab = PrefabUtility.SaveAsPrefabAsset(original.gameObject, path);
                Reject(prefab.GetComponent<Animator>(), BoneIssue.InvalidSceneObject);
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                generated.Add(instance);
                var animator = instance.GetComponent<Animator>();
                animator.avatar = avatar;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                string[] Overrides() => PrefabUtility.GetPropertyModifications(instance)
                    .Select(m => $"{m.target.GetInstanceID()}:{m.propertyPath}:{m.value}:{m.objectReference}").ToArray();
                var before = Overrides();
                var status = PrefabUtility.GetPrefabInstanceStatus(instance);
                AssertUnchanged(animator);
                Assert.AreEqual(status, PrefabUtility.GetPrefabInstanceStatus(instance));
                CollectionAssert.AreEqual(before, Overrides());
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }
    }
}
