using System;
using System.Buffers.Binary;
using UnityEngine;

namespace PhotoToPose.Editor
{
    internal static class ExifOrientation
    {
        // Only inspect IFD0 inside JPEG APP1 or PNG eXIf. Never follow child IFDs.
        internal static int Read(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 8) return 1;
            if (bytes[0] == 0x89)
            {
                var chunks = bytes.Slice(8);
                while (chunks.Length >= 12)
                {
                    uint size = BinaryPrimitives.ReadUInt32BigEndian(chunks);
                    if (size > chunks.Length - 12) return 1;
                    if (BinaryPrimitives.ReadUInt32BigEndian(chunks.Slice(4)) == 0x65584966)
                        return ReadTiff(chunks.Slice(8, (int)size));
                    chunks = chunks.Slice(12 + (int)size);
                }
                return 1;
            }

            var segments = bytes.Slice(2);
            while (segments.Length >= 4 && segments[0] == 0xff)
            {
                if (segments[1] == 0xff)
                {
                    segments = segments.Slice(1);
                    continue;
                }
                int length = BinaryPrimitives.ReadUInt16BigEndian(segments.Slice(2));
                if (segments[1] == 0xda || length < 2 || length > segments.Length - 2) break;
                if (segments[1] == 0xe1 && length >= 8 &&
                    BinaryPrimitives.ReadUInt32BigEndian(segments.Slice(4)) == 0x45786966 &&
                    segments[8] == 0 && segments[9] == 0)
                    return ReadTiff(segments.Slice(10, length - 8));
                segments = segments.Slice(length + 2);
            }
            return 1;
        }

        private static int ReadTiff(ReadOnlySpan<byte> data)
        {
            if (data.Length < 10) return 1;
            bool little = data[0] == 'I';
            if ((!little && data[0] != 'M') || data[1] != data[0]) return 1;

            ushort Short(ReadOnlySpan<byte> s) => little ?
                BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
            uint Long(ReadOnlySpan<byte> s) => little ?
                BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);

            if (Short(data.Slice(2)) != 42) return 1;
            uint offset = Long(data.Slice(4));
            if (offset < 8 || offset > data.Length - 2) return 1;
            var directory = data.Slice((int)offset);
            int count = Short(directory);
            if (count > (directory.Length - 2) / 12) return 1;
            for (int i = 0; i < count; i++)
            {
                var entry = directory.Slice(2 + i * 12, 12);
                if (Short(entry) != 0x112) continue;
                if (Short(entry.Slice(2)) != 3 || Long(entry.Slice(4)) != 1) return 1;
                int value = Short(entry.Slice(8));
                return value >= 1 && value <= 8 ? value : 1;
            }
            return 1;
        }

        // Unity stores rows bottom-up. Map source pixels in EXIF's top-left coordinates.
        internal static Texture2D Transform(Texture2D source, int orientation)
        {
            int w = source.width, h = source.height;
            bool swap = orientation >= 5;
            int width = swap ? h : w, height = swap ? w : h;
            bool flipX = orientation == 2 || orientation == 3 || orientation == 6 || orientation == 7;
            bool flipY = orientation == 3 || orientation == 4 || orientation == 7 || orientation == 8;
            var output = new Texture2D(width, height, TextureFormat.RGBA32, false)
                { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var pixels = source.GetPixels32();
                var result = output.GetPixelData<Color32>(0);
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int u = swap ? y : x, v = swap ? x : y;
                    if (flipX) u = width - 1 - u;
                    if (flipY) v = height - 1 - v;
                    result[(height - 1 - v) * width + u] = pixels[(h - 1 - y) * w + x];
                }
                return output;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(output);
                throw;
            }
        }
    }
}
