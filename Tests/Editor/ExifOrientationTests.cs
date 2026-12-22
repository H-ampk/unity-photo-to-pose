using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace PhotoToPose.Editor.Tests
{
    public class ExifOrientationTests
    {
        private static byte[] Segment(byte value) => new byte[]
        {
            255,225,0,34,69,120,105,102,0,0,77,77,0,42,0,0,0,8,
            0,1,1,18,0,3,0,0,0,1,0,value,0,0,0,0,0,0
        };

        [TestCase(1, "123456")]
        [TestCase(2, "321654")]
        [TestCase(3, "654321")]
        [TestCase(4, "456123")]
        [TestCase(5, "142536")]
        [TestCase(6, "415263")]
        [TestCase(7, "635241")]
        [TestCase(8, "362514")]
        public void AsymmetricImage(int orientation, string expected)
        {
            var jpeg = new byte[] { 255, 216 }.Concat(Segment((byte)orientation)).ToArray();
            Assert.AreEqual(orientation, ExifOrientation.Read(jpeg));
            var image = new Texture2D(3, 2, TextureFormat.RGBA32, false);
            Texture2D result = null;
            try
            {
                image.SetPixels32(new byte[] { 4, 5, 6, 1, 2, 3 }
                    .Select(i => new Color32(i, 0, 0, 255)).ToArray());
                result = ExifOrientation.Transform(image, orientation);
                Assert.AreEqual(orientation >= 5 ? 2 : 3, result.width);
                Assert.AreEqual(orientation >= 5 ? 3 : 2, result.height);
                var pixels = result.GetPixels32();
                for (int i = 0; i < expected.Length; i++)
                    Assert.AreEqual(expected[i] - '0', pixels[(result.height - 1 - i / result.width)
                        * result.width + i % result.width].r);
            }
            finally
            {
                Object.DestroyImmediate(result);
                Object.DestroyImmediate(image);
            }
        }

        [Test]
        public void LittleEndianPngAndInvalidOffsets()
        {
            byte[] png = { 137,80,78,71,13,10,26,10, 0,0,0,26, 101,88,73,102,
                73,73,42,0,8,0,0,0,1,0,18,1,3,0,1,0,0,0,8,0,0,0,0,0,0,0, 0,0,0,0 };
            Assert.AreEqual(8, ExifOrientation.Read(png));
            for (int n = 0; n < png.Length; n++)
                Assert.AreEqual(1, ExifOrientation.Read(new System.ReadOnlySpan<byte>(png, 0, n)));
            png[23] = 255;
            Assert.AreEqual(1, ExifOrientation.Read(png));
            Assert.AreEqual(1, ExifOrientation.Read(new byte[] { 255, 216 }.Concat(Segment(9)).ToArray()));
        }

        [TestCase(16, 24)]
        [TestCase(24, 16)]
        [TestCase(24, 24)]
        public void LoaderReleasesIntermediate(int width, int height)
        {
            string path = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid() + ".jpg");
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            Texture2D result = null;
            try
            {
                var bytes = new List<byte>(image.EncodeToJPG());
                Assert.AreEqual(1, ExifOrientation.Read(bytes.ToArray()));
                bytes.InsertRange(2, Segment(6));
                File.WriteAllBytes(path, bytes.ToArray());
                int before = Resources.FindObjectsOfTypeAll<Texture2D>().Length;
                result = PreviewLoader.Load(path, out var error);
                Assert.IsNull(error);
                Assert.AreEqual(height, result.width);
                Assert.AreEqual(width, result.height);
                Assert.AreEqual(before + 1, Resources.FindObjectsOfTypeAll<Texture2D>().Length);
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            }
            finally
            {
                Object.DestroyImmediate(result);
                Object.DestroyImmediate(image);
                File.Delete(path);
            }
        }
    }
}
