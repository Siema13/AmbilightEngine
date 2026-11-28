using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AmbilightEngine.Core.Cli;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.SystemState;
using AmbilightEngine.Services;
using WinRT.Interop;

namespace AmbilightEngine
{
    public sealed partial class MainWindow
    {
        private readonly SemaphoreSlim mqttLifecycleLock = new(1, 1);

        public MqttControlService? MqttService { get; private set; }
        public WebControlBridge? WebService { get; private set; }

        private void InitializeWebControlIntegration()
        {
            if (Settings.WebControlEnabled)
            {
                _ = ReloadWebControlServiceAsync();
            }
        }

        public async Task ReloadWebControlServiceAsync()
        {
            if (WebService is not null)
            {
                await WebService.StopAsync();
                WebService = null;
            }

            if (!Settings.WebControlEnabled) return;

            try
            {
                var bridge = new WebControlBridge(this);
                bridge.Start();
                WebService = bridge;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WEB] Nie udało się uruchomić serwera Web: {ex.Message}");
            }
        }

        private void InitializeMqttIntegration()
        {
            EngineHost.ProfileChanged += OnEngineProfileChangedForMqtt;
            EngineHost.StatusChanged += OnEngineStatusChangedForMqtt;

            if (Settings.MqttEnabled)
            {
                _ = ReloadMqttServiceAsync();
            }
        }

        private void OnEngineProfileChangedForMqtt(string profileName)
        {
            PublishMqttStateSafe();
        }

        private void OnEngineStatusChangedForMqtt(EngineStatusInfo status)
        {
            PublishMqttStateSafe();
        }

        private void PublishMqttStateSafe()
        {
            MqttControlService? service = MqttService;
            if (service is not { IsConnected: true })
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await service.PublishFullStateAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[MQTT] Błąd publikacji stanu: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Informuje integrację MQTT o zmianie listy profili, aby zaktualizować encję select w Home Assistant.
        /// </summary>
        public void NotifyProfilesChangedForMqtt()
        {
            MqttControlService? service = MqttService;
            if (service is not { IsConnected: true } || !Settings.MqttDiscoveryEnabled)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await service.PublishDiscoveryConfigsAsync().ConfigureAwait(false);
                    await service.PublishFullStateAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[MQTT] Błąd aktualizacji discovery profili: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Przeładowuje klienta MQTT (rozłącza poprzedniego i łączy na nowo według bieżących ustawień).
        /// </summary>
        public async Task<bool> ReloadMqttServiceAsync(CancellationToken cancellationToken = default)
        {
            await mqttLifecycleLock.WaitAsync(cancellationToken);
            try
            {
                if (MqttService is not null)
                {
                    await MqttService.DisposeAsync();
                    MqttService = null;
                }

                if (!Settings.MqttEnabled)
                {
                    return false;
                }

                IntPtr hwnd = WindowNative.GetWindowHandle(this);
                var service = new MqttControlService(Settings, EngineHost, () => hwnd);
                MqttService = service;

                await service.InitializeAsync(cancellationToken);
                return service.IsConnected;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MQTT] Błąd przeładowania usługi MQTT: {ex.Message}");
                return false;
            }
            finally
            {
                mqttLifecycleLock.Release();
            }
        }

        private void DisposeMqttIntegration()
        {
            EngineHost.ProfileChanged -= OnEngineProfileChangedForMqtt;
            EngineHost.StatusChanged -= OnEngineStatusChangedForMqtt;

            MqttControlService? service = MqttService;
            MqttService = null;
            if (service is not null)
            {
                try
                {
                    // Uruchamiamy na puli wątków, aby uniknąć zakleszczenia SynchronizationContext wątku UI WinUI.
                    Task.Run(() => service.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2));
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// Wykonuje sparsowaną komendę CLI (z uruchomienia startowego lub przez Named Pipe IPC)
        /// w wątku UI okna głównego.
        /// </summary>
        public Task<IpcCommandResponse> ExecuteCliCommandAsync(
            CliCommand command,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(command);

            var tcs = new TaskCompletionSource<IpcCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

            bool enqueued = DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    IpcCommandResponse response = await ExecuteCliCommandOnUiThreadAsync(command, cancellationToken);
                    tcs.TrySetResult(response);
                }
                catch (Exception ex)
                {
                    tcs.TrySetResult(IpcCommandResponse.Fail($"Błąd wykonania komendy CLI: {ex.Message}"));
                }
            });

            if (!enqueued)
            {
                tcs.TrySetResult(IpcCommandResponse.Fail("Nie udało się przekazać komendy do wątku UI."));
            }

            return tcs.Task;
        }

        private async Task<IpcCommandResponse> ExecuteCliCommandOnUiThreadAsync(
            CliCommand command,
            CancellationToken cancellationToken)
        {
            var executedActions = new List<string>();
            var warnings = new List<string>(command.Errors);
            IntPtr hwnd = WindowNative.GetWindowHandle(this);

            if (command.ShowWindow)
            {
                ShowAndFocusWindow();
                isWindowVisible = true;
                executedActions.Add("pokazano okno");
            }

            if (command.Blackout)
            {
                if (!EngineHost.IsRunning)
                {
                    await EngineHost.EnsureWledConnectionAsync(hwnd);
                }

                await EngineHost.ToggleBlackoutAsync(cancellationToken);
                executedActions.Add("przełączono blackout");
            }

            switch (command.PowerAction)
            {
                case CliPowerAction.On:
                    await StartAmbilightAsync();
                    executedActions.Add("włączono przechwytywanie");
                    break;

                case CliPowerAction.Off:
                    StopAmbilight();
                    executedActions.Add("zatrzymano przechwytywanie");
                    break;

                case CliPowerAction.Toggle:
                    await ToggleAmbilightAsync();
                    executedActions.Add(EngineHost.IsCapturing ? "włączono" : "wyłączono");
                    break;
            }

            if (!string.IsNullOrWhiteSpace(command.ProfileName))
            {
                AppProfile? profile = FindProfileByName(command.ProfileName);
                if (profile is not null)
                {
                    if (!EngineHost.IsRunning)
                    {
                        await EngineHost.EnsureWledConnectionAsync(hwnd);
                    }

                    EngineHost.ActivateProfile(profile, "CLI");
                    executedActions.Add($"profil: {profile.DisplayName}");
                }
                else
                {
                    warnings.Add($"Nie znaleziono profilu '{command.ProfileName}'.");
                }
            }

            if (!string.IsNullOrWhiteSpace(command.SceneName))
            {
                SceneProfile? scene = Settings.Scenes?.FirstOrDefault(s =>
                    string.Equals(s.Name, command.SceneName, StringComparison.OrdinalIgnoreCase));

                if (scene is not null)
                {
                    await EngineHost.ApplySceneAsync(scene, cancellationToken);
                    executedActions.Add($"scena: {scene.Name}");
                }
                else
                {
                    warnings.Add($"Nie znaleziono sceny '{command.SceneName}'.");
                }
            }

            if (command.WledPresetId.HasValue)
            {
                await EngineHost.EnsureWledConnectionAsync(hwnd);
                bool ok = await EngineHost.ActivateWledPresetAsync(command.WledPresetId.Value, setDisplayMode: true, cancellationToken: cancellationToken);
                if (ok)
                {
                    executedActions.Add($"preset WLED: {command.WledPresetId.Value}");
                }
                else
                {
                    warnings.Add($"Nie udało się aktywować presetu WLED nr {command.WledPresetId.Value}.");
                }
            }

            if (command.StaticColor.HasValue && (!command.Mode.HasValue || command.Mode == DisplayMode.StaticColor))
            {
                await EngineHost.EnsureWledConnectionAsync(hwnd);
                var (r, g, b) = command.StaticColor.Value;
                await EngineHost.ApplyStaticColorWithTransitionAsync(r, g, b, cancellationToken: cancellationToken);
                executedActions.Add($"kolor: #{r:X2}{g:X2}{b:X2}");
            }
            else if (command.Mode.HasValue)
            {
                await EngineHost.EnsureWledConnectionAsync(hwnd);
                await ApplyCliDisplayModeAsync(command.Mode.Value, command.StaticColor, hwnd, cancellationToken);
                executedActions.Add($"tryb: {command.Mode.Value}");
            }

            if (command.BrightnessPercent.HasValue)
            {
                await EngineHost.SetMasterBrightnessPercentAsync(command.BrightnessPercent.Value, cancellationToken);
                executedActions.Add($"jasność: {Settings.MasterBrightnessPercent}%");
            }
            else if (command.BrightnessDelta.HasValue)
            {
                int target = Math.Clamp(Settings.MasterBrightnessPercent + command.BrightnessDelta.Value, 0, 100);
                await EngineHost.SetMasterBrightnessPercentAsync(target, cancellationToken);
                executedActions.Add($"jasność: {Settings.MasterBrightnessPercent}%");
            }

            if (executedActions.Count > 0)
            {
                try
                {
                    SettingsApplyService.SaveOnly(Settings);
                }
                catch
                {
                }

                PublishMqttStateSafe();

                string summary = string.Join(", ", executedActions);
                if (!command.ShowWindow || executedActions.Count > 1)
                {
                    OsdService?.Show("\uE756", "Komenda CLI", summary);
                }

                return warnings.Count == 0
                    ? IpcCommandResponse.Ok($"Wykonano: {summary}")
                    : IpcCommandResponse.Ok($"Wykonano: {summary} (ostrzeżenia: {string.Join(" ", warnings)})");
            }

            return warnings.Count > 0
                ? IpcCommandResponse.Fail(string.Join(" ", warnings))
                : IpcCommandResponse.Ok("Brak akcji do wykonania.");
        }

        private async Task ApplyCliDisplayModeAsync(
            DisplayMode mode,
            (byte R, byte G, byte B)? colorOverride,
            IntPtr hwnd,
            CancellationToken cancellationToken)
        {
            switch (mode)
            {
                case DisplayMode.VideoSync:
                    Settings.ActiveDisplayMode = DisplayMode.VideoSync;
                    if (!EngineHost.IsCapturing)
                    {
                        await EngineHost.StartCaptureAsync(hwnd);
                    }
                    else
                    {
                        await EngineHost.ApplyVideoSyncWithTransitionAsync(cancellationToken: cancellationToken);
                    }
                    break;

                case DisplayMode.StaticColor:
                {
                    var (r, g, b) = colorOverride ?? (Settings.StaticColorR, Settings.StaticColorG, Settings.StaticColorB);
                    await EngineHost.ApplyStaticColorWithTransitionAsync(r, g, b, cancellationToken: cancellationToken);
                    break;
                }

                case DisplayMode.WledEffects:
                    if (Settings.ActiveWledPresetId is int presetId && presetId > 0)
                    {
                        await EngineHost.ActivateWledPresetAsync(presetId, setDisplayMode: true, cancellationToken: cancellationToken);
                    }
                    else
                    {
                        await EngineHost.ActivateWledEffectAsync(
                            fxId: Settings.LastWledEffectId,
                            speed: Settings.LastWledSpeed,
                            intensity: Settings.LastWledIntensity,
                            paletteId: Settings.LastWledPaletteId,
                            primaryColor: (Settings.LastWledPrimaryColorR, Settings.LastWledPrimaryColorG, Settings.LastWledPrimaryColorB),
                            secondaryColor: (Settings.LastWledSecondaryColorR, Settings.LastWledSecondaryColorG, Settings.LastWledSecondaryColorB),
                            brightness: Settings.LastWledBrightness,
                            cancellationToken: cancellationToken);
                    }
                    break;

                case DisplayMode.AudioReactive:
                    if (!EngineHost.IsCapturing)
                    {
                        await EngineHost.StartCaptureAsync(hwnd);
                    }
                    await EngineHost.ApplyAudioReactiveModeAsync(Settings.AudioReactiveMode, Settings.AudioReactiveSettings, cancellationToken);
                    break;
            }
        }

        private AppProfile? FindProfileByName(string profileName)
        {
            string trimmed = profileName.Trim();

            if (Settings.DefaultProfile is not null &&
                string.Equals(Settings.DefaultProfile.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return Settings.DefaultProfile;
            }

            return Settings.Profiles?.FirstOrDefault(p =>
                string.Equals(p.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase));
        }
    }
}
