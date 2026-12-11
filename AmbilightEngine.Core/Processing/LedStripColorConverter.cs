using System;
using AmbilightEngine.Core.Models;

namespace AmbilightEngine.Core.Processing
{
    public readonly struct RgbwColor
    {
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
        public byte W { get; }

        public RgbwColor(byte r, byte g, byte b, byte w)
        {
            R = r;
            G = g;
            B = b;
            W = w;
        }
    }

    /// <summary>
    /// Konwertuje kolory RGB na docelowy format taśmy adresowalnej (WS2812B, WS2814 RGBW 24V,
    /// SK6812 RGBW, WS2811, WS2815, APA102) z uwzględnieniem temperatury białej diody (WW/NW/CW),
    /// siły kanału W, gammy per kontroler oraz ewentualnego przemapowania kolejności kanałów.
    /// </summary>
    public static class LedStripColorConverter
    {
        public static bool IsRgbwChip(LedChipType chip) => chip is
            LedChipType.Ws2814RgbwWarm or
            LedChipType.Ws2814RgbwNeutral or
            LedChipType.Ws2814RgbwCool or
            LedChipType.Sk6812RgbwWarm or
            LedChipType.Sk6812RgbwNeutral or
            LedChipType.Sk6812RgbwCool;

        public static bool ShouldSendNativeRgbw(LedChipType chip, RgbwProtocolMode mode) => mode switch
        {
            RgbwProtocolMode.DdpRgbwNative => true,
            RgbwProtocolMode.DdpRgbLetWledCalcWhite => false,
            _ => IsRgbwChip(chip)
        };

        public static RgbColor ConvertToRgb(
            RgbColor input,
            double brightnessScale,
            double gammaCorrection,
            LedColorOrderOverride colorOrder)
        {
            (byte r, byte g, byte b) = ApplyBrightnessAndGamma(input, brightnessScale, gammaCorrection);
            return ReorderChannels(r, g, b, colorOrder);
        }

        /// <summary>
        /// Wydziela biały kanał W dla taśm RGBW (np. WS2814 24V WW/NW/CW, SK6812 RGBW)
        /// z kompensacją barwy diody białej, żeby biały ekran nie wpadał w pomarańcz ani zieleń.
        /// </summary>
        public static RgbwColor ConvertToRgbw(
            RgbColor input,
            LedChipType chip,
            double brightnessScale,
            double gammaCorrection,
            int whiteStrengthPercent,
            LedColorOrderOverride colorOrder)
        {
            (byte br, byte bg, byte bb) = ApplyBrightnessAndGamma(input, brightnessScale, gammaCorrection);

            double wStrength = Math.Clamp(whiteStrengthPercent, 0, 100) / 100.0;
            if (wStrength <= 0.001)
            {
                RgbColor ordOnly = ReorderChannels(br, bg, bb, colorOrder);
                return new RgbwColor(ordOnly.R, ordOnly.G, ordOnly.B, 0);
            }

            // Przybliżona barwa fizycznej diody W w zależności od wariantu taśmy:
            // Warm White (3000K): dużo czerwieni, średnio zieleni, mało niebieskiego
            // Neutral White (4000K): lekko ocieplona biel
            // Cool White (6500K): niemal równa biel RGB
            (double wr, double wg, double wb) = chip switch
            {
                LedChipType.Ws2814RgbwWarm or LedChipType.Sk6812RgbwWarm => (1.0, 0.78, 0.48),
                LedChipType.Ws2814RgbwNeutral or LedChipType.Sk6812RgbwNeutral => (1.0, 0.90, 0.75),
                _ => (0.98, 0.99, 1.0)
            };

            // Maksymalna ilość bieli W, jaką można wyjąć z (br, bg, bb) bez ujemnych kanałów RGB
            double maxW = Math.Min(br / wr, Math.Min(bg / wg, bb / wb));
            double wVal = Math.Clamp(maxW * wStrength, 0.0, 255.0);

            byte remR = (byte)Math.Clamp((int)Math.Round(br - wVal * wr), 0, 255);
            byte remG = (byte)Math.Clamp((int)Math.Round(bg - wVal * wg), 0, 255);
            byte remB = (byte)Math.Clamp((int)Math.Round(bb - wVal * wb), 0, 255);
            byte wByte = (byte)Math.Clamp((int)Math.Round(wVal), 0, 255);

            RgbColor reordered = ReorderChannels(remR, remG, remB, colorOrder);
            return new RgbwColor(reordered.R, reordered.G, reordered.B, wByte);
        }

        private static (byte R, byte G, byte B) ApplyBrightnessAndGamma(RgbColor c, double brightnessScale, double gammaCorrection)
        {
            double bScale = Math.Clamp(brightnessScale, 0.0, 1.0);
            double gamma = Math.Clamp(gammaCorrection, 0.4, 3.0);

            double r = (c.R / 255.0);
            double g = (c.G / 255.0);
            double b = (c.B / 255.0);

            if (Math.Abs(gamma - 1.0) > 0.01)
            {
                r = Math.Pow(r, gamma);
                g = Math.Pow(g, gamma);
                b = Math.Pow(b, gamma);
            }

            return (
                (byte)Math.Clamp((int)Math.Round(r * bScale * 255.0), 0, 255),
                (byte)Math.Clamp((int)Math.Round(g * bScale * 255.0), 0, 255),
                (byte)Math.Clamp((int)Math.Round(b * bScale * 255.0), 0, 255)
            );
        }

        private static RgbColor ReorderChannels(byte r, byte g, byte b, LedColorOrderOverride order) => order switch
        {
            LedColorOrderOverride.Grb => new RgbColor(g, r, b),
            LedColorOrderOverride.Brg => new RgbColor(b, r, g),
            LedColorOrderOverride.Rbg => new RgbColor(r, b, g),
            LedColorOrderOverride.Bgr => new RgbColor(b, g, r),
            _ => new RgbColor(r, g, b)
        };
    }
}
