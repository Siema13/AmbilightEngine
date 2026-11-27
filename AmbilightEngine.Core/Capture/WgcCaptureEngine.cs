using System;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using SharpGen.Runtime;
using WinRT;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Capture
{
    public interface ICaptureSource : IDisposable
    {
        void Start(GraphicsCaptureItem targetItem);

        void Stop();

        delegate void FrameCapturedHandler(ReadOnlySpan<byte> rawPixels, int width, int height, int stride);

        event FrameCapturedHandler OnFrameCaptured;
    }

    public sealed class WgcCaptureEngine : ICaptureSource
    {
        private ID3D11Device? d3dDevice;
        private ID3D11DeviceContext? d3dContext;
        private IDirect3DDevice? winrtDevice;

        private Direct3D11CaptureFramePool? framePool;
        private GraphicsCaptureSession? captureSession;
        private ID3D11Texture2D? stagingTexture;

        // Zasoby sprzętowego skalowania na GPU (ID3D11VideoProcessor) - redukują transfer GPU->CPU >100x.
        private ID3D11VideoDevice? videoDevice;
        private ID3D11VideoContext? videoContext;
        private ID3D11VideoProcessorEnumerator? videoProcessorEnumerator;
        private ID3D11VideoProcessor? videoProcessor;
        private ID3D11VideoProcessorOutputView? videoProcessorOutputView;
        private ID3D11Texture2D? downscaleTargetTexture;
        private bool isGpuDownscalingActive;
        private bool isHdrActive;
        private readonly HdrToneMapper hdrToneMapper = new();

        private readonly object frameLock = new object();
        private bool isRunning;
        private int currentWidth;
        private int currentHeight;
        private int outputWidth;
        private int outputHeight;
        private long lastDispatchedFrameTicks;

        public event ICaptureSource.FrameCapturedHandler? OnFrameCaptured;
        public bool IsBorderRequired { get; set; } = true;
        public bool EnableGpuDownscaling { get; set; } = true;
        public int DownscaleMaxWidth { get; set; } = 640;
        public int DownscaleMaxHeight { get; set; } = 360;
        public int MaxCaptureFps { get; set; } = 60;
        public bool EnableHdrCapture { get; set; } = false;
        public HdrToneMappingAlgorithm HdrAlgorithm { get; set; } = HdrToneMappingAlgorithm.Aces;
        public float HdrExposure { get; set; } = 1.0f;
        public int SourceWidth => currentWidth;
        public int SourceHeight => currentHeight;
        public int OutputWidth => outputWidth;
        public int OutputHeight => outputHeight;
        public bool IsGpuDownscalingActive => isGpuDownscalingActive;
        public bool IsHdrActive => isHdrActive;

        public static (bool Enabled, int MaxWidth, int MaxHeight) GetDownscaleBounds(GpuDownscaleQuality quality) => quality switch
        {
            GpuDownscaleQuality.UltraLight320x180 => (true, 320, 180),
            GpuDownscaleQuality.Balanced640x360 => (true, 640, 360),
            GpuDownscaleQuality.High960x540 => (true, 960, 540),
            _ => (false, 0, 0)
        };

        public void SetGpuDownscalingEnabled(bool enabled)
        {
            SetGpuDownscaling(enabled, DownscaleMaxWidth, DownscaleMaxHeight);
        }

        public void SetGpuDownscaling(bool enabled, int maxWidth, int maxHeight)
        {
            lock (frameLock)
            {
                bool changed = EnableGpuDownscaling != enabled ||
                               (enabled && (DownscaleMaxWidth != maxWidth || DownscaleMaxHeight != maxHeight));
                if (!changed)
                {
                    return;
                }

                EnableGpuDownscaling = enabled;
                if (maxWidth > 0 && maxHeight > 0)
                {
                    DownscaleMaxWidth = maxWidth;
                    DownscaleMaxHeight = maxHeight;
                }

                if (isRunning && currentWidth > 0 && currentHeight > 0)
                {
                    CreateStagingTexture(currentWidth, currentHeight);
                }
            }
        }

        public static (int Width, int Height) CalculateDownscaledSize(
            int sourceWidth,
            int sourceHeight,
            int maxWidth,
            int maxHeight,
            bool enabled = true)
        {
            if (!enabled || sourceWidth <= 0 || sourceHeight <= 0 || maxWidth <= 0 || maxHeight <= 0)
            {
                return (Math.Max(1, sourceWidth), Math.Max(1, sourceHeight));
            }

            if (sourceWidth <= maxWidth && sourceHeight <= maxHeight)
            {
                return (sourceWidth, sourceHeight);
            }

            double scale = Math.Min(maxWidth / (double)sourceWidth, maxHeight / (double)sourceHeight);
            int w = Math.Max(2, ((int)Math.Round(sourceWidth * scale)) & ~1);
            int h = Math.Max(2, ((int)Math.Round(sourceHeight * scale)) & ~1);
            return (w, h);
        }
        public WgcCaptureEngine()
        {
            InitializeDirectX();
        }

        private void InitializeDirectX()
        {
            try
            {
                var featureLevels = new FeatureLevel[]
                {
                    FeatureLevel.Level_11_1,
                    FeatureLevel.Level_11_0
                };

                Result result = D3D11.D3D11CreateDevice(
                    null,
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    featureLevels,
                    out ID3D11Device device,
                    out FeatureLevel obtainedLevel,
                    out ID3D11DeviceContext context);

                if (result.Failure)
                {
                    throw new InvalidOperationException("D3D11CreateDevice zwróciło błąd HRESULT: 0x" + result.Code.ToString("X"));
                }

                d3dDevice = device;
                d3dContext = context;
                videoDevice = d3dDevice.QueryInterfaceOrNull<ID3D11VideoDevice>();
                videoContext = d3dContext.QueryInterfaceOrNull<ID3D11VideoContext>();

                winrtDevice = Direct3D11Helper.CreateDirect3DDeviceFromD3D11Device(d3dDevice);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Inicjalizacja podsystemu DirectX 11 zakończyła się krytycznym błędem.", ex);
            }
        }

        public void Start(GraphicsCaptureItem targetItem)
        {
            if (targetItem == null) throw new ArgumentNullException(nameof(targetItem));
            if (isRunning) return;

            lock (frameLock)
            {
                currentWidth = targetItem.Size.Width;
                currentHeight = targetItem.Size.Height;

                DirectXPixelFormat pixelFormat = DirectXPixelFormat.B8G8R8A8UIntNormalized;
                isHdrActive = false;

                if (EnableHdrCapture)
                {
                    try
                    {
                        framePool = Direct3D11CaptureFramePool.Create(
                            winrtDevice!,
                            DirectXPixelFormat.R16G16B16A16Float,
                            2,
                            targetItem.Size);
                        pixelFormat = DirectXPixelFormat.R16G16B16A16Float;
                        isHdrActive = true;
                        System.Diagnostics.Debug.WriteLine("[DIAG] WgcCaptureEngine: uruchomiono przechwytywanie HDR (R16G16B16A16Float).");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[DIAG] WgcCaptureEngine: fallback z HDR do SDR ({ex.Message}).");
                        framePool = null;
                        isHdrActive = false;
                    }
                }

                CreateStagingTexture(currentWidth, currentHeight);

                framePool ??= Direct3D11CaptureFramePool.Create(
                    winrtDevice!,
                    pixelFormat,
                    2,
                    targetItem.Size);

                framePool.FrameArrived += OnFrameArrived;

                captureSession = framePool.CreateCaptureSession(targetItem);
                captureSession.IsBorderRequired = IsBorderRequired;

                captureSession.StartCapture();
                isRunning = true;
            }
        }

        public void Stop()
        {
            if (!isRunning) return;

            lock (frameLock)
            {
                isRunning = false;
                captureSession?.Dispose();

                if (framePool != null)
                {
                    framePool.FrameArrived -= OnFrameArrived;
                    framePool.Dispose();
                }

                captureSession = null;
                framePool = null;
            }
        }

        private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            if (!System.Threading.Monitor.TryEnter(frameLock)) return;

            try
            {
                using Direct3D11CaptureFrame? frame = sender.TryGetNextFrame();
                if (frame == null) return;

                // Limiter FPS przechwytywania (Frame Cap): odrzuca nadmiarowe klatki z monitorów
                // 144-240 Hz PRZED kopiowaniem GPU->CPU (CopyResource/Map), obniżając obciążenie bez straty jakości.
                int maxFps = MaxCaptureFps;
                if (maxFps > 0)
                {
                    long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                    long minIntervalTicks = System.Diagnostics.Stopwatch.Frequency / maxFps;
                    if (lastDispatchedFrameTicks > 0 && (nowTicks - lastDispatchedFrameTicks) < minIntervalTicks)
                    {
                        return;
                    }
                    lastDispatchedFrameTicks = nowTicks;
                }

                if (frame.ContentSize.Width != currentWidth || frame.ContentSize.Height != currentHeight)
                {
                    currentWidth = frame.ContentSize.Width;
                    currentHeight = frame.ContentSize.Height;
                    CreateStagingTexture(currentWidth, currentHeight);
                    DirectXPixelFormat format = isHdrActive
                        ? DirectXPixelFormat.R16G16B16A16Float
                        : DirectXPixelFormat.B8G8R8A8UIntNormalized;
                    framePool?.Recreate(winrtDevice!, format, 2, frame.ContentSize);
                    return;
                }

                ProcessAndDispatchFrame(frame);
            }
            catch (Exception)
            {
                // Log w pełnej wersji. Nie ubijamy procesu przy błędzie jednej klatki.
            }
            finally
            {
                System.Threading.Monitor.Exit(frameLock);
            }
        }

        private void ProcessAndDispatchFrame(Direct3D11CaptureFrame frame)
        {
            if (d3dContext == null || stagingTexture == null) return;

            using var sourceTexture = Direct3D11Helper.GetD3D11Texture2DFromWinRTFrame(frame.Surface);

            if (isGpuDownscalingActive &&
                videoDevice != null &&
                videoContext != null &&
                videoProcessorEnumerator != null &&
                videoProcessor != null &&
                videoProcessorOutputView != null &&
                downscaleTargetTexture != null)
            {
                try
                {
                    var inputViewDesc = new VideoProcessorInputViewDescription
                    {
                        FourCC = 0,
                        ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                        Texture2D = new Texture2DVideoProcessorInputView
                        {
                            MipSlice = 0,
                            ArraySlice = 0
                        }
                    };

                    videoDevice.CreateVideoProcessorInputView(
                        sourceTexture,
                        videoProcessorEnumerator,
                        inputViewDesc,
                        out ID3D11VideoProcessorInputView inputView);

                    using (inputView)
                    {
                        var stream = new VideoProcessorStream
                        {
                            Enable = true,
                            InputSurface = inputView
                        };

                        videoContext.VideoProcessorBlt(
                            videoProcessor,
                            videoProcessorOutputView,
                            0,
                            1,
                            new[] { stream });
                    }

                    d3dContext.CopyResource(stagingTexture, downscaleTargetTexture);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[DIAG] WgcCaptureEngine: GPU Downscaling fallback do pełnej rozdzielczości ({ex.Message})");
                    DisableGpuDownscalingAndRecreateStaging();
                    d3dContext.CopyResource(stagingTexture, sourceTexture);
                }
            }
            else
            {
                d3dContext.CopyResource(stagingTexture, sourceTexture);
            }

            MappedSubresource mappedResource = d3dContext.Map(stagingTexture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);

            try
            {
                int stride = (int)mappedResource.RowPitch;
                int effectiveWidth = outputWidth > 0 ? outputWidth : currentWidth;
                int effectiveHeight = outputHeight > 0 ? outputHeight : currentHeight;
                int totalBytes = stride * effectiveHeight;

                unsafe
                {
                    var rawPixels = new ReadOnlySpan<byte>(mappedResource.DataPointer.ToPointer(), totalBytes);
                    if (isHdrActive)
                    {
                        ReadOnlySpan<byte> sdrBgra = hdrToneMapper.ConvertRgba16FToBgra8(
                            rawPixels,
                            effectiveWidth,
                            effectiveHeight,
                            stride,
                            HdrAlgorithm,
                            HdrExposure);
                        OnFrameCaptured?.Invoke(sdrBgra, effectiveWidth, effectiveHeight, effectiveWidth * 4);
                    }
                    else
                    {
                        OnFrameCaptured?.Invoke(rawPixels, effectiveWidth, effectiveHeight, stride);
                    }
                }
            }
            finally
            {
                d3dContext.Unmap(stagingTexture, 0);
            }
        }

        private void CreateStagingTexture(int width, int height)
        {
            if (d3dDevice == null) return;

            DisposeGpuDownscaleResources();

            (int dstWidth, int dstHeight) = CalculateDownscaledSize(
                width,
                height,
                DownscaleMaxWidth,
                DownscaleMaxHeight,
                EnableGpuDownscaling);

            bool shouldDownscale = EnableGpuDownscaling &&
                                   videoDevice != null &&
                                   videoContext != null &&
                                   (dstWidth < width || dstHeight < height);

            if (shouldDownscale && TryInitializeGpuDownscaler(width, height, dstWidth, dstHeight))
            {
                outputWidth = dstWidth;
                outputHeight = dstHeight;
                isGpuDownscalingActive = true;
            }
            else
            {
                outputWidth = width;
                outputHeight = height;
                isGpuDownscalingActive = false;
            }

            stagingTexture?.Dispose();

            Format textureFormat = isHdrActive ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm;

            var textureDesc = new Texture2DDescription
            {
                Width = (uint)outputWidth,
                Height = (uint)outputHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = textureFormat,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read
            };

            stagingTexture = d3dDevice.CreateTexture2D(textureDesc);
        }

        private bool TryInitializeGpuDownscaler(int srcWidth, int srcHeight, int dstWidth, int dstHeight)
        {
            if (d3dDevice == null || videoDevice == null) return false;

            try
            {
                var targetDesc = new Texture2DDescription
                {
                    Width = (uint)dstWidth,
                    Height = (uint)dstHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = isHdrActive ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget,
                    CPUAccessFlags = CpuAccessFlags.None
                };

                downscaleTargetTexture = d3dDevice.CreateTexture2D(targetDesc);

                var contentDesc = new VideoProcessorContentDescription
                {
                    InputFrameFormat = VideoFrameFormat.Progressive,
                    InputWidth = (uint)srcWidth,
                    InputHeight = (uint)srcHeight,
                    OutputWidth = (uint)dstWidth,
                    OutputHeight = (uint)dstHeight,
                    Usage = VideoUsage.PlaybackNormal
                };

                videoDevice.CreateVideoProcessorEnumerator(ref contentDesc, out videoProcessorEnumerator);
                videoDevice.CreateVideoProcessor(videoProcessorEnumerator, 0, out videoProcessor);

                var outputViewDesc = new VideoProcessorOutputViewDescription
                {
                    ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
                    Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 }
                };

                videoDevice.CreateVideoProcessorOutputView(
                    downscaleTargetTexture,
                    videoProcessorEnumerator,
                    outputViewDesc,
                    out videoProcessorOutputView);

                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WgcCaptureEngine: GPU Downscaling aktywny ({srcWidth}x{srcHeight} -> {dstWidth}x{dstHeight}).");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WgcCaptureEngine: nie udało się zainicjalizować GPU Downscalingu ({ex.Message}) - używam pełnej rozdzielczości.");
                DisposeGpuDownscaleResources();
                return false;
            }
        }

        private void DisableGpuDownscalingAndRecreateStaging()
        {
            DisposeGpuDownscaleResources();
            isGpuDownscalingActive = false;
            outputWidth = currentWidth;
            outputHeight = currentHeight;

            if (d3dDevice == null) return;

            stagingTexture?.Dispose();
            var textureDesc = new Texture2DDescription
            {
                Width = (uint)currentWidth,
                Height = (uint)currentHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = isHdrActive ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read
            };
            stagingTexture = d3dDevice.CreateTexture2D(textureDesc);
        }

        private void DisposeGpuDownscaleResources()
        {
            videoProcessorOutputView?.Dispose();
            videoProcessorOutputView = null;
            videoProcessor?.Dispose();
            videoProcessor = null;
            videoProcessorEnumerator?.Dispose();
            videoProcessorEnumerator = null;
            downscaleTargetTexture?.Dispose();
            downscaleTargetTexture = null;
        }

        public void Dispose()
        {
            Stop();
            DisposeGpuDownscaleResources();
            stagingTexture?.Dispose();
            videoContext?.Dispose();
            videoDevice?.Dispose();
            d3dContext?.Dispose();
            d3dDevice?.Dispose();
            winrtDevice?.Dispose();
        }
    }

    internal static class Direct3D11Helper
    {
        [ComImport]
        [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDirect3DDxgiInterfaceAccess
        {
            IntPtr GetInterface([In] ref Guid iid);
        }

        [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", SetLastError = true,
            CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        private static extern int CreateDirect3D11DeviceFromDXGIDeviceNative(IntPtr dxgiDevice, out IntPtr graphicsDevice);

        public static IDirect3DDevice CreateDirect3DDeviceFromD3D11Device(ID3D11Device d3dDevice)
        {
            using var dxgiDevice = d3dDevice.QueryInterface<Vortice.DXGI.IDXGIDevice>();
            int hr = CreateDirect3D11DeviceFromDXGIDeviceNative(dxgiDevice.NativePointer, out IntPtr inspectablePtr);

            if (hr != 0)
            {
                throw new Exception("Błąd CreateDirect3D11DeviceFromDXGIDevice, HRESULT: 0x" + hr.ToString("X"));
            }

            var winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectablePtr);
            return winrtDevice;
        }

        public static ID3D11Texture2D GetD3D11Texture2DFromWinRTFrame(IDirect3DSurface surface)
        {
            var access = WinRT.CastExtensions.As<IDirect3DDxgiInterfaceAccess>(surface);
            var guid = typeof(ID3D11Texture2D).GUID;
            IntPtr ptr = access.GetInterface(ref guid);
            return new ID3D11Texture2D(ptr);
        }
    }
}