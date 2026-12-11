using System;
using System.Numerics;

namespace PBSLoaderCommonMultiplayer.Protocol.Wire
{
    public static class CompactEncoding
    {
        const int ComponentBits = 10;
        const uint ComponentMask = (1 << ComponentBits) - 1;
        const int ComponentHalfSteps = 511;
        const float ComponentRange = 0.70710678f;

        /// <summary>
        /// Quatérnio unitário em 32 bits: índice do maior componente e os outros três em 10 bits cada.
        /// O maior é refeito pelo comprimento unitário; o erro fica abaixo de 0,25° (menos de 6 cm na ponta de um ônibus de 13 m).
        /// </summary>
        public static uint PackRotation(Quaternion rotation)
        {
            float length = rotation.Length();
            Quaternion q = float.IsFinite(length) && length > 1e-6f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
            Span<float> c = stackalloc float[] { q.X, q.Y, q.Z, q.W };
            int largest = 0;
            for (int i = 1; i < 4; i++)
                if (Math.Abs(c[i]) > Math.Abs(c[largest])) largest = i;
            float sign = c[largest] < 0 ? -1f : 1f;

            uint packed = (uint)largest << (3 * ComponentBits);
            int shift = 2 * ComponentBits;
            for (int i = 0; i < 4; i++)
            {
                if (i == largest) continue;
                packed |= Quantize(c[i] * sign) << shift;
                shift -= ComponentBits;
            }
            return packed;
        }

        /// <summary>Inverso de <see cref="PackRotation"/>; sempre devolve um quatérnio unitário.</summary>
        public static Quaternion UnpackRotation(uint packed)
        {
            int largest = (int)(packed >> (3 * ComponentBits)) & 3;
            Span<float> c = stackalloc float[4];
            int shift = 2 * ComponentBits;
            float sum = 0;
            for (int i = 0; i < 4; i++)
            {
                if (i == largest) continue;
                c[i] = Dequantize((packed >> shift) & ComponentMask);
                sum += c[i] * c[i];
                shift -= ComponentBits;
            }
            c[largest] = MathF.Sqrt(Math.Max(0f, 1f - sum));
            return Quaternion.Normalize(new Quaternion(c[0], c[1], c[2], c[3]));
        }

        // Escala simétrica (-511..511 em torno de 511) para o zero ser exato: a rotação identidade volta identidade.
        static uint Quantize(float value)
        {
            float clamped = Math.Clamp(value, -ComponentRange, ComponentRange);
            return (uint)(MathF.Round(clamped / ComponentRange * ComponentHalfSteps) + ComponentHalfSteps);
        }

        static float Dequantize(uint bits) =>
            (Math.Min((int)bits, 2 * ComponentHalfSteps) - ComponentHalfSteps) / (float)ComponentHalfSteps * ComponentRange;

        /// <summary>Bits de meia precisão de um float (uns 3 dígitos significativos; basta para velocidade em m/s).</summary>
        public static ushort ToHalfBits(float value) => unchecked((ushort)BitConverter.HalfToInt16Bits((Half)value));

        public static float FromHalfBits(ushort bits) => (float)BitConverter.Int16BitsToHalf(unchecked((short)bits));
    }
}
