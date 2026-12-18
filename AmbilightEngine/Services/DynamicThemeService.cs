using System;
using System.Collections.Generic;
using System.Linq;
using AmbilightEngine.Core.SystemState;
using AmbilightEngine.Models;
using MaterialColorUtilities.Palettes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AmbilightEngine.Services
{
    public sealed class DynamicThemeService
    {
        private static readonly Dictionary<string, Color> SourceColors = new()
        {
            ["Indigo"] = Color.FromArgb(255, 99, 102, 241),
            ["Blue"] = Color.FromArgb(255, 59, 130, 246),
            ["Cyan"] = Color.FromArgb(255, 6, 182, 212),
            ["Teal"] = Color.FromArgb(255, 20, 184, 166),
            ["Green"] = Color.FromArgb(255, 34, 197, 94),
            ["Orange"] = Color.FromArgb(255, 245, 158, 11),
            ["Rose"] = Color.FromArgb(255, 244, 63, 94),
            ["Purple"] = Color.FromArgb(255, 139, 92, 246),
        };

        public IReadOnlyList<string> AvailableThemes => SourceColors.Keys.ToList();

        public static bool ResolveIsDarkMode(string? themeMode)
        {
            return themeMode switch
            {
                "Light" => false,
                "Dark" => true,
                _ => Application.Current.RequestedTheme == ApplicationTheme.Dark
            };
        }

        public List<ThemeOption> GetAvailableThemes()
        {
            return SourceColors
                .Select(kvp => new ThemeOption
                {
                    ThemeName = kvp.Key,
                    SwatchBrush = new SolidColorBrush(kvp.Value)
                })
                .ToList();
        }

        public void ApplyTheme(
            string themeName,
            bool isDarkMode,
            string cardStyle = "Frosted",
            double cardStyleStrength = 0.65,
            double cardBlur = 0.65,
            double buttonBlur = 0.60)
        {
            if (!SourceColors.TryGetValue(themeName, out var sourceColor))
            {
                sourceColor = SourceColors["Indigo"];
            }

            ApplyFromSourceColor(sourceColor, isDarkMode, cardStyle, cardStyleStrength, cardBlur, buttonBlur);

            if (Application.Current is App app && app.MainAppWindow != null)
            {
                app.MainAppWindow.UpdateBackdropForCustomTheme(false);
            }
        }

        public void ApplyFromSourceColor(
            Color sourceColor,
            bool isDarkMode,
            string cardStyle = "Frosted",
            double cardStyleStrength = 0.65,
            double cardBlur = 0.65,
            double buttonBlur = 0.60)
        {
            uint argb = (uint)((sourceColor.A << 24) | (sourceColor.R << 16) | (sourceColor.G << 8) | sourceColor.B);
            var palette = CorePalette.Of(argb);

            Color primary = sourceColor;
            Color onPrimary = Color.FromArgb(255, 255, 255, 255);
            Color primaryContainer = Color.FromArgb(isDarkMode ? (byte)42 : (byte)32, sourceColor.R, sourceColor.G, sourceColor.B);
            Color onPrimaryContainer = isDarkMode ? Lighten(sourceColor, 0.30) : Darken(sourceColor, 0.25);

            Color secondary = ToWinUiColor(palette.Secondary.Tone((uint)(isDarkMode ? 75 : 45)));
            Color onSecondary = ToWinUiColor(palette.Secondary.Tone((uint)(isDarkMode ? 20 : 100)));
            Color secondaryContainer = isDarkMode
                ? Color.FromArgb(255, 30, 34, 48)
                : Color.FromArgb(255, 238, 242, 248);
            Color onSecondaryContainer = isDarkMode
                ? Color.FromArgb(255, 226, 232, 240)
                : Color.FromArgb(255, 30, 41, 59);

            Color surface = isDarkMode
                ? Color.FromArgb(255, 11, 12, 16)
                : Color.FromArgb(255, 248, 250, 252);

            Color surfaceContainer = isDarkMode
                ? Color.FromArgb(255, 14, 16, 22)
                : Color.FromArgb(255, 244, 246, 250);

            Color surfaceContainerHigh = isDarkMode
                ? Color.FromArgb(255, 21, 24, 33)
                : Color.FromArgb(255, 255, 255, 255);

            Color sidebarSurface = isDarkMode
                ? Color.FromArgb(255, 17, 19, 27)
                : Color.FromArgb(255, 238, 242, 247);

            Color innerTile = isDarkMode
                ? Color.FromArgb(255, 14, 16, 22)
                : Color.FromArgb(255, 241, 245, 249);

            Color onSurface = isDarkMode
                ? Color.FromArgb(255, 241, 245, 249)
                : Color.FromArgb(255, 15, 23, 42);

            Color onSurfaceVariant = isDarkMode
                ? Color.FromArgb(255, 148, 163, 184)
                : Color.FromArgb(255, 100, 116, 139);

            Color outline = isDarkMode
                ? Color.FromArgb(255, 71, 85, 105)
                : Color.FromArgb(255, 148, 163, 184);

            Color cardBorder = isDarkMode
                ? Color.FromArgb(32, 255, 255, 255)
                : Color.FromArgb(26, 15, 23, 42);

            Color successColor = isDarkMode
                ? Color.FromArgb(255, 52, 211, 153)
                : Color.FromArgb(255, 22, 163, 74);

            Color successContainer = Color.FromArgb(38, successColor.R, successColor.G, successColor.B);

            var resources = Application.Current.Resources;

            SetBrushColor(resources, "M3PrimaryBrush", primary);
            SetBrushColor(resources, "M3OnPrimaryBrush", onPrimary);
            SetBrushColor(resources, "M3PrimaryContainerBrush", primaryContainer);
            SetBrushColor(resources, "M3OnPrimaryContainerBrush", onPrimaryContainer);

            SetBrushColor(resources, "M3SecondaryBrush", secondary);
            SetBrushColor(resources, "M3OnSecondaryBrush", onSecondary);
            SetBrushColor(resources, "M3SecondaryContainerBrush", secondaryContainer);
            SetBrushColor(resources, "M3OnSecondaryContainerBrush", onSecondaryContainer);

            SetBrushColor(resources, "M3SurfaceBrush", Color.FromArgb(0, 0, 0, 0));
            SetBrushColor(resources, "M3SurfaceContainerBrush", Color.FromArgb(0, 0, 0, 0));
            SetBrushColor(resources, "M3SurfaceContainerHighBrush", surfaceContainerHigh, tintOpacity: isDarkMode ? 0.22 : 0.36, tintLuminosityOpacity: isDarkMode ? 0.38 : 0.52);
            SetBrushColor(resources, "M3NavigationPanelBrush", sidebarSurface, tintOpacity: isDarkMode ? 0.16 : 0.28, tintLuminosityOpacity: isDarkMode ? 0.28 : 0.42);
            SetBrushColor(resources, "M3SurfaceVariantBrush", sidebarSurface);
            double btnBlur = Math.Clamp(buttonBlur, 0.0, 1.0);
            Color effectiveBtnTint = isDarkMode
                ? Lighten(innerTile, btnBlur * 0.24)
                : Lighten(innerTile, btnBlur * 0.14);
            double btnTintOpacity = Math.Clamp(0.68 - btnBlur * 0.56, 0.10, 0.74);
            double btnBlurAmount = Math.Clamp(btnBlur * 60.0, 0.0, 72.0);
            SetBrushColor(resources, "M3InnerTileBrush", effectiveBtnTint, btnTintOpacity, null, btnBlurAmount);
            SetBrushColor(resources, "M3OnSurfaceBrush", onSurface);
            SetBrushColor(resources, "M3OnSurfaceVariantBrush", onSurfaceVariant);
            SetBrushColor(resources, "M3OutlineBrush", outline);
            SetBrushColor(resources, "M3CardBorderBrush", cardBorder);

            UpdateDefaultWindowBackgroundBrush(resources, surface, sidebarSurface, isDarkMode);
            ApplyCardStyle(
                cardStyle,
                isDarkMode,
                surfaceContainerHigh,
                tintOpacity: isDarkMode ? 0.22 : 0.36,
                tintLuminosity: isDarkMode ? 0.38 : 0.52,
                cardStyleStrength: cardStyleStrength,
                cardBlur: cardBlur);
            ApplySystemAccentColors(sourceColor, isDarkMode);
        }

        private static void UpdateDefaultWindowBackgroundBrush(ResourceDictionary resources, Color surface, Color sidebarSurface, bool isDarkMode)
        {
            if (resources.TryGetValue("M3WindowBackgroundBrush", out var resource) &&
                resource is LinearGradientBrush lgb &&
                lgb.GradientStops.Count >= 3)
            {
                lgb.GradientStops[0].Color = surface;
                lgb.GradientStops[1].Color = sidebarSurface;
                lgb.GradientStops[2].Color = isDarkMode ? Lighten(sidebarSurface, 0.04) : Darken(sidebarSurface, 0.03);
            }
        }

        public static Color AdaptSurfaceForThemeMode(Color color, bool isDarkMode, bool isCard)
        {
            if (isDarkMode)
            {
                return color;
            }

            double luminance = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
            if (luminance >= 0.45)
            {
                return color;
            }

            Color lightBase = isCard
                ? Color.FromArgb(255, 255, 255, 255)
                : Color.FromArgb(255, 241, 245, 249);
            Color tinted = Lighten(color, 0.84);
            double tintWeight = isCard ? 0.14 : 0.22;

            return Color.FromArgb(
                255,
                (byte)Math.Clamp(lightBase.R + (tinted.R - lightBase.R) * tintWeight, 0, 255),
                (byte)Math.Clamp(lightBase.G + (tinted.G - lightBase.G) * tintWeight, 0, 255),
                (byte)Math.Clamp(lightBase.B + (tinted.B - lightBase.B) * tintWeight, 0, 255));
        }

        private static Color Lighten(Color color, double amount)
        {
            return Color.FromArgb(
                255,
                (byte)Math.Clamp(color.R + (255 - color.R) * amount, 0, 255),
                (byte)Math.Clamp(color.G + (255 - color.G) * amount, 0, 255),
                (byte)Math.Clamp(color.B + (255 - color.B) * amount, 0, 255));
        }

        private static Color Darken(Color color, double amount)
        {
            return Color.FromArgb(
                255,
                (byte)Math.Clamp(color.R * (1 - amount), 0, 255),
                (byte)Math.Clamp(color.G * (1 - amount), 0, 255),
                (byte)Math.Clamp(color.B * (1 - amount), 0, 255));
        }

        public void ApplyCustomTheme(AmbilightSettings settings, bool isDarkMode)
        {
            var resources = Application.Current.Resources;

            Color accentColor = Color.FromArgb(settings.CustomAccentA, settings.CustomAccentR, settings.CustomAccentG, settings.CustomAccentB);
            Color rawContentBackground = Color.FromArgb(settings.CustomContentBackgroundA, settings.CustomContentBackgroundR, settings.CustomContentBackgroundG, settings.CustomContentBackgroundB);
            Color rawCardSurface = Color.FromArgb(settings.CustomCardSurfaceA, settings.CustomCardSurfaceR, settings.CustomCardSurfaceG, settings.CustomCardSurfaceB);

            rawContentBackground = AdaptSurfaceForThemeMode(rawContentBackground, isDarkMode, isCard: false);
            rawCardSurface = AdaptSurfaceForThemeMode(rawCardSurface, isDarkMode, isCard: true);
            rawContentBackground.A = settings.CustomContentBackgroundA;
            rawCardSurface.A = settings.CustomCardSurfaceA;

            uint argb = (uint)((accentColor.A << 24) | (accentColor.R << 16) | (accentColor.G << 8) | accentColor.B);
            var palette = CorePalette.Of(argb);

            Color primary = accentColor;
            Color onPrimary = Color.FromArgb(255, 255, 255, 255);
            double accentAlphaScale = accentColor.A / 255.0;
            Color primaryContainer = Color.FromArgb((byte)Math.Clamp((isDarkMode ? 44 : 32) * accentAlphaScale, 0, 255), accentColor.R, accentColor.G, accentColor.B);
            Color onPrimaryContainer = isDarkMode ? Lighten(accentColor, 0.30) : Darken(accentColor, 0.25);

            SetBrushColor(resources, "ToggleSwitchFillOn", primary);
            SetBrushColor(resources, "ToggleSwitchFillOnPointerOver", primary);
            SetBrushColor(resources, "ToggleSwitchFillOnPressed", primary);

            Color secondary = ToWinUiColor(palette.Secondary.Tone((uint)(isDarkMode ? 75 : 45)));
            Color onSecondary = ToWinUiColor(palette.Secondary.Tone((uint)(isDarkMode ? 20 : 100)));
            Color secondaryContainer = isDarkMode
                ? Darken(rawCardSurface, 0.15)
                : Lighten(rawCardSurface, 0.15);
            Color onSecondaryContainer = isDarkMode
                ? Color.FromArgb(255, 226, 232, 240)
                : Color.FromArgb(255, 30, 41, 59);

            Color onSurface = isDarkMode ? Color.FromArgb(255, 241, 245, 249) : Color.FromArgb(255, 15, 23, 42);
            Color onSurfaceVariant = isDarkMode ? Color.FromArgb(255, 148, 163, 184) : Color.FromArgb(255, 100, 116, 139);
            Color outline = isDarkMode ? Color.FromArgb(255, 71, 85, 105) : Color.FromArgb(255, 148, 163, 184);

            SetBrushColor(resources, "M3PrimaryBrush", primary);
            SetBrushColor(resources, "M3OnPrimaryBrush", onPrimary);
            SetBrushColor(resources, "M3PrimaryContainerBrush", primaryContainer);
            SetBrushColor(resources, "M3OnPrimaryContainerBrush", onPrimaryContainer);

            SetBrushColor(resources, "M3SecondaryBrush", secondary);
            SetBrushColor(resources, "M3OnSecondaryBrush", onSecondary);
            SetBrushColor(resources, "M3SecondaryContainerBrush", secondaryContainer);
            SetBrushColor(resources, "M3OnSecondaryContainerBrush", onSecondaryContainer);

            SetBrushColor(resources, "M3SurfaceBrush", Color.FromArgb(0, 0, 0, 0));

            double glassOpacity = Math.Clamp(settings.UiGlassOpacity > 1.0 ? settings.UiGlassOpacity / 100.0 : settings.UiGlassOpacity, 0.0, 1.0);
            double cardOpacitySetting = Math.Clamp(settings.UiCardOpacity > 1.0 ? settings.UiCardOpacity / 100.0 : settings.UiCardOpacity, 0.0, 1.0);

            byte alpha = (byte)Math.Clamp(85 - (glassOpacity * 80), 0, 110);

            Color contentBg = Color.FromArgb(alpha, rawContentBackground.R, rawContentBackground.G, rawContentBackground.B);
            SetBrushColor(resources, "M3SurfaceContainerBrush", contentBg);

            double cardGlassOpacity = 0.08 + cardOpacitySetting * 0.78;
            double cardLuminosity = 0.12 + cardOpacitySetting * 0.68;
            Color cardBorder = isDarkMode
                ? Color.FromArgb(34, 255, 255, 255)
                : Color.FromArgb(26, 15, 23, 42);

            Color innerTile = isDarkMode
                ? Color.FromArgb((byte)Math.Clamp(alpha + 25, 40, 235), Darken(rawCardSurface, 0.25).R, Darken(rawCardSurface, 0.25).G, Darken(rawCardSurface, 0.25).B)
                : Color.FromArgb((byte)Math.Clamp(alpha + 35, 60, 245), Lighten(rawCardSurface, 0.1).R, Lighten(rawCardSurface, 0.1).G, Lighten(rawCardSurface, 0.1).B);

            double cardBlur = Math.Clamp(settings.UiCardBlur, 0.0, 1.0);
            double buttonBlur = Math.Clamp(settings.UiButtonBlur, 0.0, 1.0);
            Color effectiveBtnTint = isDarkMode
                ? Lighten(innerTile, buttonBlur * 0.26)
                : Lighten(innerTile, buttonBlur * 0.14);
            double btnTintOpacity = Math.Clamp(0.70 - buttonBlur * 0.58, 0.10, 0.76);
            double btnBlurAmount = Math.Clamp(buttonBlur * 60.0, 0.0, 72.0);

            SetBrushColor(resources, "M3SurfaceContainerHighBrush", rawCardSurface, cardGlassOpacity, cardLuminosity, cardBlur * 85.0);
            SetBrushColor(resources, "M3NavigationPanelBrush", rawContentBackground, cardGlassOpacity, cardLuminosity);
            ApplyCardStyle(
                settings.UiCardStyle,
                isDarkMode,
                rawCardSurface,
                cardGlassOpacity,
                cardLuminosity,
                settings.UiCardStyleStrength,
                cardBlur);
            SetBrushColor(resources, "M3SurfaceVariantBrush", rawContentBackground);
            SetBrushColor(resources, "M3InnerTileBrush", effectiveBtnTint, btnTintOpacity, null, btnBlurAmount);
            SetBrushColor(resources, "M3OnSurfaceBrush", onSurface);
            SetBrushColor(resources, "M3OnSurfaceVariantBrush", onSurfaceVariant);
            SetBrushColor(resources, "M3OutlineBrush", outline);
            SetBrushColor(resources, "M3CardBorderBrush", cardBorder);

            Color successColor = isDarkMode
                ? Color.FromArgb(255, 52, 211, 153)
                : Color.FromArgb(255, 22, 163, 74);
            Color successContainer = Color.FromArgb(38, successColor.R, successColor.G, successColor.B);
            SetBrushColor(resources, "M3SuccessBrush", successColor);
            SetBrushColor(resources, "M3SuccessContainerBrush", successContainer);

            ApplySystemAccentColors(accentColor, isDarkMode);

            if (Application.Current is App app && app.MainAppWindow != null)
            {
                app.MainAppWindow.UpdateBackdropForCustomTheme(true);
            }
        }

        public static void ApplyCardStyle(
            string? cardStyle,
            bool isDarkMode,
            Color baseCardColor,
            double tintOpacity,
            double tintLuminosity,
            double cardStyleStrength = 0.65,
            double cardBlur = 0.65)
        {
            var resources = Application.Current.Resources;
            string normalized = string.IsNullOrWhiteSpace(cardStyle) ? "Frosted" : cardStyle;
            double strength = Math.Clamp(cardStyleStrength, 0.0, 1.0);
            double blur = Math.Clamp(cardBlur, 0.0, 1.0);
            double edgeScale = 0.25 + strength * 1.15;

            // Aktualizacja M3GlassBorderBrush w miejscu (LinearGradientBrush zachowuje powiazania StaticResource)
            if (resources.TryGetValue("M3GlassBorderBrush", out var borderRes) &&
                borderRes is LinearGradientBrush lgb &&
                lgb.GradientStops.Count >= 4)
            {
                static byte ScaleAlpha(int baseAlpha, double scale) => (byte)Math.Clamp(baseAlpha * scale, 0, 245);

                switch (normalized)
                {
                    case "Smoked":
                        // Ciemny glassmorphism: blask u gory i na dole, wygaszony srodek
                        lgb.GradientStops[0].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(108, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(145, edgeScale), 255, 255, 255);
                        lgb.GradientStops[1].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(8, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(14, edgeScale), 255, 255, 255);
                        lgb.GradientStops[2].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(4, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(8, edgeScale), 15, 23, 42);
                        lgb.GradientStops[3].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(46, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(68, edgeScale), 255, 255, 255);
                        break;

                    case "Glass3D":
                        // Wyrazisty blask gora-dol jak na wzorze Frosted Glass Button
                        lgb.GradientStops[0].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(172, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(215, edgeScale), 255, 255, 255);
                        lgb.GradientStops[1].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(14, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(24, edgeScale), 255, 255, 255);
                        lgb.GradientStops[2].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(8, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(14, edgeScale), 15, 23, 42);
                        lgb.GradientStops[3].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(74, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(110, edgeScale), 255, 255, 255);
                        break;

                    case "Frosted":
                    default:
                        // Mleczne szklo bez twardej ramki po bokach, delikatny polysk gora-dol
                        lgb.GradientStops[0].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(82, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(165, edgeScale), 255, 255, 255);
                        lgb.GradientStops[1].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(6, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(14, edgeScale), 255, 255, 255);
                        lgb.GradientStops[2].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(3, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(6, edgeScale), 255, 255, 255);
                        lgb.GradientStops[3].Color = isDarkMode
                            ? Color.FromArgb(ScaleAlpha(36, edgeScale), 255, 255, 255)
                            : Color.FromArgb(ScaleAlpha(76, edgeScale), 255, 255, 255);
                        break;
                }
            }

            // Dopasowanie mlecznosci, przydymienia i przepuszczalnosci swiatla pod kartami
            double tintShift = 0.4 + strength * 0.9;
            Color effectiveTint = normalized switch
            {
                "Frosted" => isDarkMode ? Lighten(baseCardColor, 0.16 * tintShift) : Lighten(baseCardColor, 0.10 * tintShift),
                "Smoked" => isDarkMode ? Darken(baseCardColor, Math.Clamp(0.28 * tintShift, 0.05, 0.65)) : Darken(baseCardColor, 0.06 * tintShift),
                _ => baseCardColor
            };

            // Prawdziwy promien rozmycia Gaussa (0..85 px) sterowany suwakiem Blur kart oraz zmieszanie koloru tafli (Krycie kart + Moc stylu)
            double gaussianBlurAmount = Math.Clamp(blur * 85.0, 0.0, 100.0);
            double effectiveOpacity = normalized switch
            {
                "Frosted" => Math.Clamp(tintOpacity * 0.52 + 0.08 * strength, 0.02, 0.85),
                "Smoked" => Math.Clamp(tintOpacity * 0.62 + 0.16 * strength, 0.04, 0.90),
                _ => Math.Clamp(tintOpacity * 0.45 + 0.04, 0.02, 0.80)
            };

            SetBrushColor(resources, "M3SurfaceContainerHighBrush", effectiveTint, effectiveOpacity, null, gaussianBlurAmount);

            // Synchronizacja wbudowanych pędzli SettingsCard / Expander (CommunityToolkit) z żywym szkłem aplikacji
            byte hoverAlpha = (byte)Math.Clamp((effectiveOpacity + 0.08) * 255.0, 22, 235);
            byte pressedAlpha = (byte)Math.Clamp((effectiveOpacity - 0.04) * 255.0, 12, 210);
            byte contentAlpha = (byte)Math.Clamp(effectiveOpacity * 0.65 * 255.0, 16, 180);
            Color baseGlassColor = Color.FromArgb((byte)Math.Clamp(effectiveOpacity * 255.0, 16, 220), effectiveTint.R, effectiveTint.G, effectiveTint.B);
            Color hoverGlassColor = Color.FromArgb(hoverAlpha, Lighten(effectiveTint, isDarkMode ? 0.12 : 0.04).R, Lighten(effectiveTint, isDarkMode ? 0.12 : 0.04).G, Lighten(effectiveTint, isDarkMode ? 0.12 : 0.04).B);
            Color pressedGlassColor = Color.FromArgb(pressedAlpha, Darken(effectiveTint, 0.06).R, Darken(effectiveTint, 0.06).G, Darken(effectiveTint, 0.06).B);
            Color contentGlassColor = Color.FromArgb(contentAlpha, Darken(effectiveTint, isDarkMode ? 0.10 : 0.02).R, Darken(effectiveTint, isDarkMode ? 0.10 : 0.02).G, Darken(effectiveTint, isDarkMode ? 0.10 : 0.02).B);
            Color subtleBorder = isDarkMode
                ? Color.FromArgb((byte)Math.Clamp(34 * edgeScale, 14, 96), 255, 255, 255)
                : Color.FromArgb((byte)Math.Clamp(26 * edgeScale, 12, 72), 15, 23, 42);

            SetBrushColor(resources, "SettingsCardBackground", effectiveTint, effectiveOpacity, null, gaussianBlurAmount);
            SetOrCreateBrush(resources, "SettingsCardBackgroundPointerOver", hoverGlassColor);
            SetOrCreateBrush(resources, "SettingsCardBackgroundPressed", pressedGlassColor);
            SetOrCreateBrush(resources, "SettingsCardBorderBrush", subtleBorder);

            SetOrCreateBrush(resources, "CardBackgroundFillColorDefaultBrush", baseGlassColor);
            SetOrCreateBrush(resources, "CardBackgroundFillColorSecondaryBrush", contentGlassColor);
            SetOrCreateBrush(resources, "CardStrokeColorDefaultBrush", subtleBorder);

            SetBrushColor(resources, "ExpanderHeaderBackground", effectiveTint, effectiveOpacity, null, gaussianBlurAmount);
            SetOrCreateBrush(resources, "ExpanderHeaderBackgroundPointerOver", hoverGlassColor);
            SetOrCreateBrush(resources, "ExpanderHeaderBackgroundPressed", pressedGlassColor);
            SetOrCreateBrush(resources, "ExpanderContentBackground", contentGlassColor);
            SetOrCreateBrush(resources, "ExpanderHeaderBorderBrush", subtleBorder);
            SetOrCreateBrush(resources, "ExpanderContentBorderBrush", subtleBorder);
        }

        private static void ApplySystemAccentColors(Color accentColor, bool isDarkMode)
        {
            var resources = Application.Current.Resources;

            Color light1 = Lighten(accentColor, 0.15);
            Color light2 = Lighten(accentColor, 0.30);
            Color light3 = Lighten(accentColor, 0.45);
            Color dark1 = Darken(accentColor, 0.15);
            Color dark2 = Darken(accentColor, 0.30);
            Color dark3 = Darken(accentColor, 0.45);

            resources["SystemAccentColor"] = accentColor;
            resources["SystemAccentColorLight1"] = light1;
            resources["SystemAccentColorLight2"] = light2;
            resources["SystemAccentColorLight3"] = light3;
            resources["SystemAccentColorDark1"] = dark1;
            resources["SystemAccentColorDark2"] = dark2;
            resources["SystemAccentColorDark3"] = dark3;

            Color hoverColor = isDarkMode ? light1 : dark1;
            Color pressedColor = isDarkMode ? light2 : dark2;
            Color disabledColor = Color.FromArgb(92, 255, 255, 255);

            SetOrCreateBrush(resources, "AccentFillColorDefaultBrush", accentColor);
            SetOrCreateBrush(resources, "AccentFillColorSecondaryBrush", hoverColor);
            SetOrCreateBrush(resources, "AccentFillColorTertiaryBrush", pressedColor);
            SetOrCreateBrush(resources, "AccentFillColorDisabledBrush", disabledColor);
        }

        private static void SetOrCreateBrush(ResourceDictionary resources, string key, Color color)
        {
            if (resources.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
            {
                brush.Color = color;
            }
            else
            {
                resources[key] = new SolidColorBrush(color);
            }
        }

        private static void SetBrushColor(
            ResourceDictionary resources,
            string key,
            Color color,
            double? tintOpacity = null,
            double? tintLuminosityOpacity = null,
            double? blurAmount = null)
        {
            try
            {
                if (!resources.TryGetValue(key, out var resource))
                {
                    return;
                }

                if (resource is SolidColorBrush solidBrush)
                {
                    solidBrush.Color = color;
                }
                else if (resource is AmbilightEngine.Helpers.GaussianGlassBrush gaussianBrush)
                {
                    gaussianBrush.TintColor = color;
                    gaussianBrush.FallbackColor = color;

                    if (tintOpacity.HasValue)
                    {
                        gaussianBrush.TintOpacity = tintOpacity.Value;
                    }

                    if (blurAmount.HasValue)
                    {
                        gaussianBrush.BlurAmount = blurAmount.Value;
                    }
                }
                else if (resource is AcrylicBrush acrylicBrush)
                {
                    acrylicBrush.TintColor = color;
                    acrylicBrush.FallbackColor = color;

                    if (tintOpacity.HasValue)
                    {
                        acrylicBrush.TintOpacity = tintOpacity.Value;
                    }

                    if (tintLuminosityOpacity.HasValue)
                    {
                        acrylicBrush.TintLuminosityOpacity = tintLuminosityOpacity.Value;
                    }
                }
            }
            catch (Exception)
            {
                // Ignorujemy brak klucza, zapobiegając crashem aplikacji.
            }
        }

        private static Color ToWinUiColor(uint argb)
        {
            byte a = (byte)((argb >> 24) & 0xFF);
            byte r = (byte)((argb >> 16) & 0xFF);
            byte g = (byte)((argb >> 8) & 0xFF);
            byte b = (byte)(argb & 0xFF);
            return Color.FromArgb(a, r, g, b);
        }
    }
}
