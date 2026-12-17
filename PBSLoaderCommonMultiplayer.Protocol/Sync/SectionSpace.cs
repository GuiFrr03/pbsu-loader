using System;
using System.Collections.Generic;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Protocol.Sync
{
    /// <summary>
    /// Coordenadas de uma seção do ônibus só pela posição e rotação dela, em metros: o fantoche monta cada seção com escala 1,
    /// então a escala do ônibus em jogo não pode entrar na conta.
    /// </summary>
    public static class SectionSpace
    {
        public static Vector3 ToLocal(Vector3 world, Vector3 sectionPosition, Quaternion sectionRotation) =>
            Vector3.Transform(world - sectionPosition, Quaternion.Inverse(sectionRotation));

        /// <summary>
        /// O colisor cabe na caixa das malhas da seção com folga de <paramref name="marginMetres"/>. A lista de colisores vem
        /// do outro jogador; as malhas vêm do pacote visual do servidor, que ele não controla.
        /// </summary>
        public static bool FitsMeshBounds(ColliderBox collider, IReadOnlyList<SectionBox> sectionBoxes, float marginMetres)
        {
            if (collider.Section >= sectionBoxes.Count) return false;
            SectionBox bounds = sectionBoxes[collider.Section];
            Vector3 half = collider.Size * 0.5f;
            Vector3 low = bounds.Min - new Vector3(marginMetres), high = bounds.Max + new Vector3(marginMetres);
            Vector3 colliderLow = collider.Center - half, colliderHigh = collider.Center + half;
            return colliderLow.X >= low.X && colliderLow.Y >= low.Y && colliderLow.Z >= low.Z
                && colliderHigh.X <= high.X && colliderHigh.Y <= high.Y && colliderHigh.Z <= high.Z;
        }

        /// <summary>Caixa alinhada à seção que contém os cantos (no mundo) de um colisor.</summary>
        public static ColliderBox Box(byte section, IReadOnlyList<Vector3> worldCorners, Vector3 sectionPosition, Quaternion sectionRotation)
        {
            if (worldCorners.Count == 0) throw new ArgumentException("no corners", nameof(worldCorners));
            Vector3 min = new(float.MaxValue);
            Vector3 max = new(float.MinValue);
            foreach (Vector3 corner in worldCorners)
            {
                Vector3 local = ToLocal(corner, sectionPosition, sectionRotation);
                min = Vector3.Min(min, local);
                max = Vector3.Max(max, local);
            }
            return new ColliderBox(section, (min + max) * 0.5f, max - min);
        }

        public static SeatPlace Seat(byte section, Vector3 worldPosition, Vector3 worldForward, Vector3 sectionPosition, Quaternion sectionRotation)
        {
            Vector3 forward = Vector3.Transform(worldForward, Quaternion.Inverse(sectionRotation));
            float yaw = MathF.Atan2(forward.X, forward.Z) * (180f / MathF.PI);
            return new SeatPlace(section, ToLocal(worldPosition, sectionPosition, sectionRotation), yaw);
        }

        /// <summary>Os oito cantos de uma caixa local de centro e tamanho dados, para passar pela matriz do objeto.</summary>
        public static Vector3[] Corners(Vector3 center, Vector3 size)
        {
            Vector3 half = size * 0.5f;
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
            {
                corners[i] = center + new Vector3(
                    (i & 1) == 0 ? -half.X : half.X,
                    (i & 2) == 0 ? -half.Y : half.Y,
                    (i & 4) == 0 ? -half.Z : half.Z);
            }
            return corners;
        }
    }
}
