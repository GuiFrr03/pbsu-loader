using System.Numerics;

namespace PBSLoaderCommonMultiplayer.Server.Session
{
    internal static class InterestPolicy
    {
        public const float NearMetres = 200f;
        public const float MidMetres = 600f;
        public const int NearIntervalMs = 50;
        public const int CrowdedNearIntervalMs = 100;
        public const int CrowdedNearThreshold = 12;
        public const int MidIntervalMs = 200;
        public const int FarIntervalMs = 1000;

        /// <summary>Intervalo de perto (20 Hz até 12 vizinhos no raio de 200 m; 10 Hz em terminal lotado).</summary>
        public static int NearIntervalFor(int nearCount) =>
            nearCount > CrowdedNearThreshold ? CrowdedNearIntervalMs : NearIntervalMs;

        /// <summary>
        /// Tempo mínimo entre dois repasses. Enquanto quem recebe ainda não mandou posição, vale a taxa do meio:
        /// todos nascem perto do entrypoint do mapa, então longe é improvável e perto gastaria banda à toa.
        /// </summary>
        public static int IntervalMs(Vector3? receiver, Vector3 sender, int nearCount = 0)
        {
            if (receiver is not Vector3 position) return MidIntervalMs;
            float distance = Vector3.Distance(position, sender);
            if (distance <= NearMetres) return NearIntervalFor(nearCount);
            return distance <= MidMetres ? MidIntervalMs : FarIntervalMs;
        }
    }
}
