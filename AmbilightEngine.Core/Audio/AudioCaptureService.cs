using System;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace AmbilightEngine.Core.Audio
{
    public sealed class AudioCaptureService : IDisposable, IMMNotificationClient
    {
        private readonly object stateLock = new object();
        private MMDeviceEnumerator? deviceEnumerator;
        private WasapiLoopbackCapture? capture;
        private string? currentDeviceId;
        private bool isDisposed;
        private bool isRestartPending;
        private bool isStoppedByCaller;

        public event Action<float[], int, WaveFormat>? SamplesAvailable;
        public event Action<Exception?>? CaptureFailed;

        public bool IsCapturing { get; private set; }

        public void Start()
        {
            lock (stateLock)
            {
                if (isDisposed || IsCapturing) return;

                isStoppedByCaller = false;
                EnsureNotificationRegistered();
                StartInternal();
            }
        }

        private void EnsureNotificationRegistered()
        {
            if (deviceEnumerator is not null) return;

            try
            {
                deviceEnumerator = new MMDeviceEnumerator();
                deviceEnumerator.RegisterEndpointNotificationCallback(this);
            }
            catch
            {
                // Jeśli rejestracja powiadomień się nie powiedzie, capture nadal działa na bieżącym urządzeniu.
            }
        }

        private void StartInternal()
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                currentDeviceId = defaultDevice.ID;

                capture = new WasapiLoopbackCapture(defaultDevice);
                capture.DataAvailable += OnDataAvailable;
                capture.RecordingStopped += OnRecordingStopped;
                capture.StartRecording();

                IsCapturing = true;
            }
            catch (Exception ex)
            {
                IsCapturing = false;
                currentDeviceId = null;
                capture?.Dispose();
                capture = null;
                CaptureFailed?.Invoke(ex);
            }
        }

        private void OnDataAvailable(object? sender, WaveInEventArgs e)
        {
            var handler = SamplesAvailable;
            if (handler is null || capture is null) return;

            // Format loopback WASAPI jest zawsze IEEE float (WaveFormatEncoding.IeeeFloat) -
            // konwertujemy bajty na float bez pośredniego bufora, żeby nie alokować na każdym
            // pakiecie (kilkadziesiąt razy na sekundę).
            int sampleCount = e.BytesRecorded / sizeof(float);
            float[] samples = new float[sampleCount];
            Buffer.BlockCopy(e.Buffer, 0, samples, 0, e.BytesRecorded);

            handler.Invoke(samples, sampleCount, capture.WaveFormat);
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            lock (stateLock)
            {
                IsCapturing = false;

                if (capture is not null)
                {
                    capture.DataAvailable -= OnDataAvailable;
                    capture.RecordingStopped -= OnRecordingStopped;
                    capture.Dispose();
                    capture = null;
                }

                if (isDisposed || isStoppedByCaller || isRestartPending) return;

                isRestartPending = true;
            }

            // Krótkie opóźnienie poza lockiem, aby sterownik nowego urządzenia zdążył się zainicjalizować.
            _ = Task.Run(async () =>
            {
                await Task.Delay(150).ConfigureAwait(false);
                lock (stateLock)
                {
                    try
                    {
                        if (!isDisposed && !isStoppedByCaller && !IsCapturing)
                        {
                            StartInternal();
                        }
                    }
                    finally
                    {
                        isRestartPending = false;
                    }

                    if (!isDisposed && !isStoppedByCaller && !IsCapturing && e.Exception is not null)
                    {
                        CaptureFailed?.Invoke(e.Exception);
                    }
                }
            });
        }

        private void SwitchToDefaultDeviceAsync()
        {
            lock (stateLock)
            {
                if (isDisposed || isStoppedByCaller || isRestartPending) return;
                isRestartPending = true;
            }

            _ = Task.Run(async () =>
            {
                await Task.Delay(120).ConfigureAwait(false);
                lock (stateLock)
                {
                    try
                    {
                        if (isDisposed || isStoppedByCaller) return;

                        if (capture is not null)
                        {
                            capture.DataAvailable -= OnDataAvailable;
                            capture.RecordingStopped -= OnRecordingStopped;
                            try { capture.StopRecording(); } catch { }
                            capture.Dispose();
                            capture = null;
                            IsCapturing = false;
                        }

                        StartInternal();
                    }
                    finally
                    {
                        isRestartPending = false;
                    }
                }
            });
        }

        public void Stop()
        {
            lock (stateLock)
            {
                isStoppedByCaller = true;
                if (capture is null) return;

                try
                {
                    capture.StopRecording();
                }
                catch (Exception)
                {
                }
            }
        }

        public void Dispose()
        {
            lock (stateLock)
            {
                if (isDisposed) return;
                isDisposed = true;
                isStoppedByCaller = true;

                if (deviceEnumerator is not null)
                {
                    try { deviceEnumerator.UnregisterEndpointNotificationCallback(this); } catch { }
                    deviceEnumerator.Dispose();
                    deviceEnumerator = null;
                }

                if (capture is not null)
                {
                    capture.DataAvailable -= OnDataAvailable;
                    capture.RecordingStopped -= OnRecordingStopped;

                    try
                    {
                        capture.StopRecording();
                    }
                    catch (Exception)
                    {
                    }

                    capture.Dispose();
                    capture = null;
                }

                IsCapturing = false;
            }
        }

        // IMMNotificationClient — automatyczna reakcja na zmianę domyślnego urządzenia odtwarzania w Windows.
        void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow != DataFlow.Render || (role != Role.Multimedia && role != Role.Console)) return;
            if (string.Equals(defaultDeviceId, currentDeviceId, StringComparison.OrdinalIgnoreCase)) return;

            SwitchToDefaultDeviceAsync();
        }

        void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) { }
        void IMMNotificationClient.OnDeviceRemoved(string deviceId) { }
        void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
