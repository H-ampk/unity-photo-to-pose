using System;
using System.IO;
using UnityEngine;

namespace PhotoToPose.Editor
{
    internal static class PreviewLoader
    {
        private const int MaxBytes = 32 * 1024 * 1024;
        private const int MaxPixels = 16 * 1024 * 1024;

        internal static Texture2D Load(string path, out string error)
        {
            Texture2D candidate = null;
            try
            {
                error = "Choose a PNG or JPEG image.";
                string extension = Path.GetExtension(path).ToLowerInvariant();
                bool png = extension == ".png";
                if (!png && extension != ".jpg" && extension != ".jpeg") return null;

                byte[] bytes;
                using (var stream = File.OpenRead(path))
                {
                    error = "Image exceeds 32 MiB.";
                    if (stream.Length > MaxBytes) return null;
                    bytes = new BinaryReader(stream).ReadBytes((int)stream.Length);
                }

                error = "Invalid or damaged image.";
                if (!Dimensions(bytes, png, out int width, out int height)) return null;
                if (width <= 0 || height <= 0) return null;
                int limit = Math.Min(8192, SystemInfo.maxTextureSize);
                if (width > limit || height > limit || (long)width * height > MaxPixels)
                {
                    error = "Image too large. Use up to 16 MP and 8192 pixels per side.";
                    return null;
                }

                candidate = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                    { hideFlags = HideFlags.HideAndDontSave };
                int orientation = ExifOrientation.Read(bytes);
                if (!candidate.LoadImage(bytes, orientation == 1) ||
                    candidate.width != width || candidate.height != height) return null;

                if (orientation != 1)
                {
                    var corrected = ExifOrientation.Transform(candidate, orientation);
                    UnityEngine.Object.DestroyImmediate(candidate);
                    candidate = corrected;
                    candidate.Apply(false, true);
                }
                var result = candidate;
                candidate = null; // Ownership transfers to the window.
                error = null;
                return result;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is NotSupportedException || ex is UnityException ||
                ex is System.Security.SecurityException)
            {
                error = "Cannot read image. Check the file and permissions.";
                return null;
            }
            finally
            {
                if (candidate) UnityEngine.Object.DestroyImmediate(candidate);
            }
        }

        private static int Word(byte[] data, int i) => (data[i] << 8) | data[i + 1];

        // Inspect PNG IHDR or JPEG SOF before allowing the native decoder to allocate.
        private static bool Dimensions(byte[] data, bool png, out int width, out int height)
        {
            width = height = 0;
            if (data.Length < 24) return false;
            if (png)
            {
                if (Word(data, 0) != 0x8950 || Word(data, 2) != 0x4E47 ||
                    Word(data, 4) != 0x0D0A || Word(data, 6) != 0x1A0A ||
                    Word(data, 12) != 0x4948 || Word(data, 14) != 0x4452) return false;
                width = (Word(data, 16) << 16) | Word(data, 18);
                height = (Word(data, 20) << 16) | Word(data, 22);
                return true;
            }

            if (Word(data, 0) != 0xFFD8) return false;
            int offset = 2;
            while (offset + 4 <= data.Length && data[offset++] == 0xFF)
            {
                while (offset < data.Length && data[offset] == 0xFF) offset++;
                if (offset + 3 > data.Length) return false;
                int marker = data[offset++];
                int length = Word(data, offset);
                if (length < 2 || offset + length > data.Length || marker == 0xDA) return false;
                if (marker >= 0xC0 && marker <= 0xC2 && length >= 8)
                {
                    height = Word(data, offset + 3);
                    width = Word(data, offset + 5);
                    return true;
                }
                offset += length;
            }
            return false;
        }
    }
}
