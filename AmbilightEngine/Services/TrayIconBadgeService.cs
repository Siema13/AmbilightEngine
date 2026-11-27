using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using AmbilightEngine.Core.SystemState;
using Microsoft.Graphics.Canvas;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.UI;

namespace AmbilightEngine.Services
{
    /// <summary>
    /// Generuje i keszuje warianty ikony zasobnika systemowego z kolorową kropką statusu
    /// (Aktywny / Ambient / Błąd / Gotowy) w formacie PNG-in-ICO.
    /// </summary>
    public sealed class TrayIconBadgeService
    {
        private readonly ConcurrentDictionary<EngineRunState, Uri> cachedIcons = new();
        private readonly string cacheDirectory;
        private readonly string baseIconPath;

        public TrayIconBadgeService()
        {
            cacheDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AmbilightEngine",
                "TrayIcons");

            baseIconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        }

        public async Task<Uri?> GetIconUriAsync(EngineRunState state)
        {
            if (cachedIcons.TryGetValue(state, out Uri? existing))
            {
                return existing;
            }

            try
            {
                Directory.CreateDirectory(cacheDirectory);
                string outputPath = Path.Combine(cacheDirectory, $"tray_{state.ToString().ToLowerInvariant()}_v1.ico");

                if (!File.Exists(outputPath))
                {
                    byte[] icoBytes = await BuildBadgedIcoAsync(state).ConfigureAwait(false);
                    await File.WriteAllBytesAsync(outputPath, icoBytes).ConfigureAwait(false);
                }

                var uri = new Uri(outputPath);
                cachedIcons[state] = uri;
                return uri;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DIAG] TrayIconBadgeService: fallback do bazowej ikony ({ex.Message})");
                return File.Exists(baseIconPath) ? new Uri(baseIconPath) : null;
            }
        }

        private async Task<byte[]> BuildBadgedIcoAsync(EngineRunState state)
        {
            const int size = 32;
            CanvasDevice device = CanvasDevice.GetSharedDevice();

            using CanvasBitmap? baseBitmap = await TryLoadBaseIconAsync(device).ConfigureAwait(false);
            using var renderTarget = new CanvasRenderTarget(device, size, size, 96f);

            using (CanvasDrawingSession ds = renderTarget.CreateDrawingSession())
            {
                ds.Clear(Color.FromArgb(0, 0, 0, 0));

                if (baseBitmap is not null)
                {
                    ds.DrawImage(baseBitmap, new Rect(0, 0, size, size));
                }
                else
                {
                    ds.FillCircle(size / 2f, size / 2f, 13f, Color.FromArgb(255, 99, 102, 241));
                }

                // Kropka statusu w prawym dolnym rogu z ciemną obwódką dla kontrastu na jasnym i ciemnym pasku.
                const float cx = 24.5f;
                const float cy = 24.5f;
                ds.FillCircle(cx, cy, 6.8f, Color.FromArgb(235, 16, 18, 24));
                ds.FillCircle(cx, cy, 5.0f, GetBadgeColor(state));
            }

            using var pngStream = new InMemoryRandomAccessStream();
            await renderTarget.SaveAsync(pngStream, CanvasBitmapFileFormat.Png).AsTask().ConfigureAwait(false);
            pngStream.Seek(0);

            byte[] pngBytes = new byte[pngStream.Size];
            using (var reader = new DataReader(pngStream))
            {
                await reader.LoadAsync((uint)pngBytes.Length).AsTask().ConfigureAwait(false);
                reader.ReadBytes(pngBytes);
            }

            return WrapPngAsIco(pngBytes, size, size);
        }

        private async Task<CanvasBitmap?> TryLoadBaseIconAsync(CanvasDevice device)
        {
            if (!File.Exists(baseIconPath))
            {
                return null;
            }

            byte[] icoData = await File.ReadAllBytesAsync(baseIconPath).ConfigureAwait(false);
            // Szukamy osadzonego obrazu PNG wewnątrz pliku .ico (sygnatura 89 50 4E 47).
            int pngOffset = FindPngSignature(icoData);
            if (pngOffset < 0)
            {
                return null;
            }

            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(icoData.AsSpan(pngOffset).ToArray());
                await writer.StoreAsync().AsTask().ConfigureAwait(false);
                writer.DetachStream();
            }

            stream.Seek(0);
            return await CanvasBitmap.LoadAsync(device, stream).AsTask().ConfigureAwait(false);
        }

        private static int FindPngSignature(byte[] data)
        {
            for (int i = 0; i <= data.Length - 8; i++)
            {
                if (data[i] == 0x89 && data[i + 1] == 0x50 && data[i + 2] == 0x4E && data[i + 3] == 0x47 &&
                    data[i + 4] == 0x0D && data[i + 5] == 0x0A && data[i + 6] == 0x1A && data[i + 7] == 0x0A)
                {
                    return i;
                }
            }

            return -1;
        }

        private static Color GetBadgeColor(EngineRunState state) => state switch
        {
            EngineRunState.Running => Color.FromArgb(255, 52, 211, 153),
            EngineRunState.Ambient or EngineRunState.Starting => Color.FromArgb(255, 251, 191, 36),
            EngineRunState.Error => Color.FromArgb(255, 248, 113, 113),
            _ => Color.FromArgb(255, 148, 163, 184)
        };

        private static byte[] WrapPngAsIco(byte[] pngBytes, int width, int height)
        {
            using var ms = new MemoryStream(22 + pngBytes.Length);
            using var bw = new BinaryWriter(ms);

            // ICONDIR (6 bajtów)
            bw.Write((ushort)0); // reserved
            bw.Write((ushort)1); // type = 1 (ICO)
            bw.Write((ushort)1); // count = 1

            // ICONDIRENTRY (16 bajtów)
            bw.Write((byte)(width >= 256 ? 0 : width));
            bw.Write((byte)(height >= 256 ? 0 : height));
            bw.Write((byte)0);   // color count
            bw.Write((byte)0);   // reserved
            bw.Write((ushort)1); // color planes
            bw.Write((ushort)32);// bits per pixel
            bw.Write((uint)pngBytes.Length);
            bw.Write((uint)22);  // offset danych PNG

            bw.Write(pngBytes);
            bw.Flush();
            return ms.ToArray();
        }
    }
}
