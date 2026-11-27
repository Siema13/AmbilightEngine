using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Processing
{
    /// <summary>
    /// Szybki konwerter HDR (R16G16B16A16_Float / scRGB liniowy) -> SDR (B8G8R8A8_UNorm / sRGB)
    /// z pre-kalkulowanymi tablicami LUT dla dekodowania FP16 i krzywej sRGB (zero alokacji na klatkę).
    /// </summary>
    public sealed class HdrToneMapper
    {
        private const int SrgbLutSize = 4096;
        private static readonly float[] HalfToFloatLut = BuildHalfToFloatLut();
        private static readonly byte[] LinearToSrgbLut = BuildLinearToSrgbLut();

        private byte[]? outputBuffer;

        private static float[] BuildHalfToFloatLut()
        {
            var lut = new float[65536];
            for (int i = 0; i < 65536; i++)
            {
                float val = (float)BitConverter.UInt16BitsToHalf((ushort)i);
                lut[i] = float.IsFinite(val) ? val : 0f;
            }
            return lut;
        }

        private static byte[] BuildLinearToSrgbLut()
        {
            var lut = new byte[SrgbLutSize];
            for (int i = 0; i < SrgbLutSize; i++)
            {
                float linear = i / (float)(SrgbLutSize - 1);
                float srgb = linear <= 0.0031308f
                    ? 12.92f * linear
                    : 1.055f * MathF.Pow(linear, 1.0f / 2.4f) - 0.055f;
                lut[i] = (byte)Math.Clamp(MathF.Round(srgb * 255f), 0f, 255f);
            }
            return lut;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ToneMapChannel(float linearValue, float exposure, HdrToneMappingAlgorithm algorithm)
        {
            float x = MathF.Max(0f, linearValue * exposure);
            if (algorithm == HdrToneMappingAlgorithm.Reinhard)
            {
                return x / (1.0f + x);
            }

            // ACES Filmic (krzywa Narkowicza) - zachowuje nasycenie i kontrast bez przepalania bieli.
            const float a = 2.51f;
            const float b = 0.03f;
            const float c = 2.43f;
            const float d = 0.59f;
            const float e = 0.14f;
            return Math.Clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0f, 1f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static byte LinearToSrgbByte(float mappedLinear)
        {
            int idx = (int)(Math.Clamp(mappedLinear, 0f, 1f) * (SrgbLutSize - 1));
            return LinearToSrgbLut[idx];
        }

        /// <summary>
        /// Konwertuje bufor RGBA16F (8 bajtów / piksel) do kompaktowego bufora BGRA8888 (4 bajty / piksel).
        /// </summary>
        public ReadOnlySpan<byte> ConvertRgba16FToBgra8(
            ReadOnlySpan<byte> sourceRgba16F,
            int width,
            int height,
            int sourceStride,
            HdrToneMappingAlgorithm algorithm,
            float exposure = 1.0f)
        {
            int dstStride = width * 4;
            int requiredBytes = dstStride * height;
            if (outputBuffer is null || outputBuffer.Length < requiredBytes)
            {
                outputBuffer = new byte[requiredBytes];
            }

            float safeExposure = Math.Clamp(exposure, 0.2f, 4.0f);
            Span<byte> dst = outputBuffer.AsSpan(0, requiredBytes);

            for (int y = 0; y < height; y++)
            {
                int srcRowOffset = y * sourceStride;
                int dstRowOffset = y * dstStride;
                if (srcRowOffset + width * 8 > sourceRgba16F.Length)
                {
                    break;
                }

                ReadOnlySpan<ushort> srcRowHalfs = MemoryMarshal.Cast<byte, ushort>(
                    sourceRgba16F.Slice(srcRowOffset, width * 8));

                for (int x = 0; x < width; x++)
                {
                    int s = x * 4;
                    float r = HalfToFloatLut[srcRowHalfs[s]];
                    float g = HalfToFloatLut[srcRowHalfs[s + 1]];
                    float b = HalfToFloatLut[srcRowHalfs[s + 2]];

                    byte outR = LinearToSrgbByte(ToneMapChannel(r, safeExposure, algorithm));
                    byte outG = LinearToSrgbByte(ToneMapChannel(g, safeExposure, algorithm));
                    byte outB = LinearToSrgbByte(ToneMapChannel(b, safeExposure, algorithm));

                    int dIdx = dstRowOffset + x * 4;
                    dst[dIdx] = outB;
                    dst[dIdx + 1] = outG;
                    dst[dIdx + 2] = outR;
                    dst[dIdx + 3] = 255;
                }
            }

            return dst;
        }
    }
}
