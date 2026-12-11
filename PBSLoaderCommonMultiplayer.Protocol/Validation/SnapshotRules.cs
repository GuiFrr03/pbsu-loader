using System;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Protocol.Validation
{
    public static class SnapshotRules
    {
        /// <summary>
        /// Cópia do snapshot com rotações unitárias quando ele é plausível para um veículo de
        /// <paramref name="expectedSections"/> seções; caso contrário, null.
        /// </summary>
        public static VehicleSnapshot? Sanitize(VehicleSnapshot snapshot, int expectedSections)
        {
            if (snapshot.Sections.Count != expectedSections) return null;
            var sections = new SectionPose[snapshot.Sections.Count];
            for (int i = 0; i < sections.Length; i++)
            {
                SectionPose pose = snapshot.Sections[i];
                if (!IsInsideWorld(pose.Position) || pose.Velocity.Length() > ProtocolLimits.MaxSpeed) return null;
                float length = pose.Rotation.Length();
                if (length < 0.5f || length > 1.5f) return null;
                sections[i] = pose with { Rotation = Quaternion.Normalize(pose.Rotation) };
            }
            return snapshot with { Sections = sections };
        }

        /// <summary>True quando <paramref name="next"/> é mais novo que <paramref name="last"/>, com volta em 2^32.</summary>
        public static bool IsNewer(uint next, uint last) => unchecked((int)(next - last)) > 0;

        static bool IsInsideWorld(Vector3 p) =>
            Math.Abs(p.X) <= ProtocolLimits.MaxCoordinate &&
            Math.Abs(p.Y) <= ProtocolLimits.MaxCoordinate &&
            Math.Abs(p.Z) <= ProtocolLimits.MaxCoordinate;
    }
}
