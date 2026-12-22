using System;
using System.Collections.Generic;

namespace PhotoToPose.Editor
{
    internal sealed class PoseData
    {
        internal const int CurrentVersion = 1;
        internal const int LandmarkCount = 33;
        internal int SchemaVersion => CurrentVersion;
        internal IReadOnlyList<Landmark> WorldLandmarks { get; }

        internal PoseData(Landmark[] landmarks)
        {
            if (landmarks.Length != LandmarkCount)
                throw new ArgumentException(nameof(landmarks));

            WorldLandmarks = Array.AsReadOnly((Landmark[])landmarks.Clone());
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
