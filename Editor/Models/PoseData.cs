using System;
using System.Collections.Generic;

namespace PhotoToPose.Editor
{
    internal sealed class PoseData
    {
        internal const int LandmarkCount = 33;
        internal int SchemaVersion { get; }
        internal IReadOnlyList<Landmark> WorldLandmarks { get; }
        internal IReadOnlyList<ImageLandmark> ImageLandmarks { get; }
        internal bool HasImageLandmarks => ImageLandmarks != null;

        internal PoseData(int version, Landmark[] landmarks, ImageLandmark[] image)
        {
            if (landmarks.Length != LandmarkCount)
                throw new ArgumentException(nameof(landmarks));
            if (version != 1 && version != 2)
                throw new ArgumentOutOfRangeException(nameof(version));
            if (version == 1 ? image != null : image?.Length != LandmarkCount)
                throw new ArgumentException(nameof(image));

            SchemaVersion = version;
            WorldLandmarks = Array.AsReadOnly((Landmark[])landmarks.Clone());
            if (image != null)
                ImageLandmarks = Array.AsReadOnly((ImageLandmark[])image.Clone());
        }

        internal readonly struct ImageLandmark
        {
            internal float X { get; }
            internal float Y { get; }
            internal float Visibility { get; }
            internal float Presence { get; }

            internal ImageLandmark(float x, float y, float visibility, float presence)
            {
                X = x;
                Y = y;
                Visibility = visibility;
                Presence = presence;
            }
        }

        internal readonly struct Landmark
        {
            internal float X { get; }
            internal float Y { get; }
            internal float Z { get; }
            internal float Visibility { get; }
            internal float Presence { get; }

            internal Landmark(float x, float y, float z, float visibility, float presence)
            {
                X = x;
                Y = y;
                Z = z;
                Visibility = visibility;
                Presence = presence;
            }
        }
    }
}
