using System.Runtime.InteropServices;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Tests;

public sealed class HdrToneMapperTests
{
    [Theory]
    [InlineData(HdrToneMappingAlgorithm.Aces)]
    [InlineData(HdrToneMappingAlgorithm.Reinhard)]
    public void ToneMapChannel_IsMonotonicAndBounded(HdrToneMappingAlgorithm algorithm)
    {
        float v0 = HdrToneMapper.ToneMapChannel(0.0f, 1.0f, algorithm);
        float vMid = HdrToneMapper.ToneMapChannel(0.5f, 1.0f, algorithm);
        float vSdrWhite = HdrToneMapper.ToneMapChannel(1.0f, 1.0f, algorithm);
        float vHdrPeak = HdrToneMapper.ToneMapChannel(6.0f, 1.0f, algorithm);

        Assert.Equal(0f, v0, 4);
        Assert.True(vMid > v0 && vMid < vSdrWhite);
        Assert.True(vSdrWhite > vMid && vSdrWhite < vHdrPeak);
        Assert.True(vHdrPeak <= 1.0f);
    }

    [Fact]
    public void ConvertRgba16FToBgra8_MapsHdrColorsWithoutOverflowOrColorSwap()
    {
        // 2x1 obraz RGBA16F: piksel 0 = HDR czerwony (R=4.0, G=0, B=0), piksel 1 = czarny (0,0,0)
        ushort[] halfPixels =
        {
            BitConverter.HalfToUInt16Bits((Half)4.0f),
            BitConverter.HalfToUInt16Bits((Half)0.0f),
            BitConverter.HalfToUInt16Bits((Half)0.0f),
            BitConverter.HalfToUInt16Bits((Half)1.0f),

            BitConverter.HalfToUInt16Bits((Half)0.0f),
            BitConverter.HalfToUInt16Bits((Half)0.0f),
            BitConverter.HalfToUInt16Bits((Half)0.0f),
            BitConverter.HalfToUInt16Bits((Half)1.0f)
        };

        ReadOnlySpan<byte> srcBytes = MemoryMarshal.AsBytes(halfPixels.AsSpan());
        var mapper = new HdrToneMapper();
        ReadOnlySpan<byte> bgra = mapper.ConvertRgba16FToBgra8(
            srcBytes,
            width: 2,
            height: 1,
            sourceStride: 16,
            algorithm: HdrToneMappingAlgorithm.Aces,
            exposure: 1.0f);

        Assert.Equal(8, bgra.Length);
        // Piksel 0 w BGRA: B=0, G=0, R>220, A=255
        Assert.Equal(0, bgra[0]);
        Assert.Equal(0, bgra[1]);
        Assert.True(bgra[2] > 220, $"Oczekiwano jasnej czerwieni HDR, uzyskano R={bgra[2]}");
        Assert.Equal(255, bgra[3]);

        // Piksel 1: czarny
        Assert.Equal(0, bgra[4]);
        Assert.Equal(0, bgra[5]);
        Assert.Equal(0, bgra[6]);
        Assert.Equal(255, bgra[7]);
    }
}
