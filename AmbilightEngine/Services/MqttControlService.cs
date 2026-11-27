using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AmbilightEngine.Core.Integrations;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.SystemState;
using MQTTnet;
using MQTTnet.Protocol;

namespace AmbilightEngine.Services
{
    public sealed class MqttControlService : IAsyncDisposable
    {
        private readonly AmbilightSettings settings;
        private readonly AppEngineHost engineHost;
        private readonly Func<IntPtr> windowHandleProvider;
        private readonly SemaphoreSlim commandLock = new(1, 1);

        private IMqttClient? client;
        private int connectedPort = 1883;
        private DisplayMode? lastModeBeforeOff;
        private (byte R, byte G, byte B)? lastStaticColorBeforeOff;
        private bool disposed;

        public bool IsConnected => client?.IsConnected == true;

        public event Action<bool, string>? ConnectionStateChanged;

        public MqttControlService(
            AmbilightSettings settings,
            AppEngineHost engineHost,
            Func<IntPtr> windowHandleProvider)
        {
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
            this.engineHost = engineHost ?? throw new ArgumentNullException(nameof(engineHost));
            this.windowHandleProvider = windowHandleProvider ?? throw new ArgumentNullException(nameof(windowHandleProvider));
        }

        public async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            if (disposed || !settings.MqttEnabled)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(settings.MqttHost))
            {
                ConnectionStateChanged?.Invoke(false, "Nie podano adresu hosta brokera MQTT.");
                return;
            }

            IMqttClient? createdClient = null;
            try
            {
                var factory = new MqttClientFactory();
                createdClient = factory.CreateMqttClient();
                client = createdClient;

                createdClient.ConnectedAsync += OnConnectedAsync;
                createdClient.DisconnectedAsync += OnDisconnectedAsync;
                createdClient.ApplicationMessageReceivedAsync += OnMessageReceivedAsync;

                int port = settings.MqttPort is >= 1 and <= 65535 ? settings.MqttPort : 1883;
                connectedPort = port;
                string availabilityTopic = HomeAssistantDiscoveryBuilder.BuildAvailabilityTopic(settings.MqttTopicPrefix);

                var optionsBuilder = new MqttClientOptionsBuilder()
                    .WithClientId(BuildClientId())
                    .WithTcpServer(settings.MqttHost.Trim(), port)
                    .WithCleanSession()
                    .WithWillTopic(availabilityTopic)
                    .WithWillPayload("offline")
                    .WithWillRetain(true)
                    .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce);

                if (!string.IsNullOrWhiteSpace(settings.MqttUsername))
                {
                    optionsBuilder.WithCredentials(settings.MqttUsername, settings.MqttPassword);
                }

                var options = optionsBuilder.Build();
                await createdClient.ConnectAsync(options, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (createdClient is not null)
                {
                    try
                    {
                        createdClient.ConnectedAsync -= OnConnectedAsync;
                        createdClient.DisconnectedAsync -= OnDisconnectedAsync;
                        createdClient.ApplicationMessageReceivedAsync -= OnMessageReceivedAsync;
                        createdClient.Dispose();
                    }
                    catch
                    {
                    }

                    if (ReferenceEquals(client, createdClient))
                    {
                        client = null;
                    }
                }

                System.Diagnostics.Debug.WriteLine($"[MQTT] Błąd inicjalizacji MQTT: {ex}");
                ConnectionStateChanged?.Invoke(false, $"Błąd połączenia z brokerem MQTT: {ex.Message}");
            }
        }

        private async Task OnConnectedAsync(MqttClientConnectedEventArgs args)
        {
            if (client is null)
            {
                return;
            }

            try
            {
                var subscribeBuilder = new MqttClientSubscribeOptionsBuilder()
                    .WithTopicFilter(f => f
                        .WithTopic(HomeAssistantDiscoveryBuilder.BuildLightCommandTopic(settings.MqttTopicPrefix))
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                    .WithTopicFilter(f => f
                        .WithTopic(BuildCommandTopic("power"))
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                    .WithTopicFilter(f => f
                        .WithTopic(BuildCommandTopic("brightness"))
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                    .WithTopicFilter(f => f
                        .WithTopic(BuildCommandTopic("profile"))
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce));

                // Subskrybuj temat narodzin Home Assistant (homeassistant/status), aby po restarcie HA
                // automatycznie ponownie rozgłosić konfiguracje discovery i aktualny stan.
                if (settings.MqttDiscoveryEnabled)
                {
                    subscribeBuilder.WithTopicFilter(f => f
                        .WithTopic(HomeAssistantDiscoveryBuilder.BuildHomeAssistantBirthTopic(settings.MqttDiscoveryPrefix))
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce));
                }

                await client.SubscribeAsync(subscribeBuilder.Build(), CancellationToken.None).ConfigureAwait(false);

                await PublishRawAsync(
                    HomeAssistantDiscoveryBuilder.BuildAvailabilityTopic(settings.MqttTopicPrefix),
                    "online",
                    retain: true).ConfigureAwait(false);

                if (settings.MqttDiscoveryEnabled)
                {
                    await PublishDiscoveryConfigsAsync().ConfigureAwait(false);
                }

                await PublishFullStateAsync().ConfigureAwait(false);
                ConnectionStateChanged?.Invoke(true, $"Połączono z brokerem {settings.MqttHost}:{connectedPort}.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MQTT] Błąd po połączeniu: {ex}");
                ConnectionStateChanged?.Invoke(false, $"Błąd konfiguracji po połączeniu: {ex.Message}");
            }
        }

        private Task OnDisconnectedAsync(MqttClientDisconnectedEventArgs args)
        {
            System.Diagnostics.Debug.WriteLine("[MQTT] Rozłączono z brokerem.");
            ConnectionStateChanged?.Invoke(false, "Rozłączono z brokerem MQTT.");
            return Task.CompletedTask;
        }

        private async Task OnMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs args)
        {
            if (disposed)
            {
                return;
            }

            string topic = args.ApplicationMessage.Topic ?? string.Empty;
            string payload = args.ApplicationMessage.Payload.IsEmpty
                ? string.Empty
                : Encoding.UTF8.GetString(args.ApplicationMessage.Payload.ToArray());

            bool lockAcquired = false;
            try
            {
                await commandLock.WaitAsync().ConfigureAwait(false);
                lockAcquired = true;

                if (disposed)
                {
                    return;
                }

                if (topic.Equals(HomeAssistantDiscoveryBuilder.BuildLightCommandTopic(settings.MqttTopicPrefix), StringComparison.OrdinalIgnoreCase))
                {
                    await HandleLightCommandAsync(payload).ConfigureAwait(false);
                }
                else if (topic.Equals(BuildCommandTopic("power"), StringComparison.OrdinalIgnoreCase))
                {
                    await HandlePowerCommandAsync(payload).ConfigureAwait(false);
                }
                else if (topic.Equals(BuildCommandTopic("brightness"), StringComparison.OrdinalIgnoreCase))
                {
                    await HandleBrightnessCommandAsync(payload).ConfigureAwait(false);
                }
                else if (topic.Equals(BuildCommandTopic("profile"), StringComparison.OrdinalIgnoreCase))
                {
                    await HandleProfileCommandAsync(payload).ConfigureAwait(false);
                }
                else if (settings.MqttDiscoveryEnabled &&
                         topic.Equals(HomeAssistantDiscoveryBuilder.BuildHomeAssistantBirthTopic(settings.MqttDiscoveryPrefix), StringComparison.OrdinalIgnoreCase) &&
                         payload.Trim().Equals("online", StringComparison.OrdinalIgnoreCase))
                {
                    await PublishDiscoveryConfigsAsync().ConfigureAwait(false);
                    await PublishFullStateAsync().ConfigureAwait(false);
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MQTT] Błąd obsługi wiadomości '{topic}': {ex}");
            }
            finally
            {
                if (lockAcquired)
                {
                    try
                    {
                        commandLock.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }
        }

        /// <summary>
        /// Publikuje konfiguracje Home Assistant MQTT Discovery dla encji light i select (profile).
        /// </summary>
        public async Task<bool> PublishDiscoveryConfigsAsync(CancellationToken cancellationToken = default)
        {
            if (client is null || !client.IsConnected)
            {
                return false;
            }

            try
            {
                string nodeId = BuildNodeId();
                string lightTopic = HomeAssistantDiscoveryBuilder.BuildLightDiscoveryTopic(settings.MqttDiscoveryPrefix, nodeId);
                string lightPayload = HomeAssistantDiscoveryBuilder.BuildLightDiscoveryPayload(
                    settings.MqttTopicPrefix,
                    nodeId);

                await PublishRawAsync(lightTopic, lightPayload, retain: true, cancellationToken);

                string profileTopic = HomeAssistantDiscoveryBuilder.BuildProfileSelectDiscoveryTopic(settings.MqttDiscoveryPrefix, nodeId);
                string profilePayload = HomeAssistantDiscoveryBuilder.BuildProfileSelectDiscoveryPayload(
                    settings.MqttTopicPrefix,
                    nodeId,
                    CollectProfileNames());

                await PublishRawAsync(profileTopic, profilePayload, retain: true, cancellationToken);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MQTT] Błąd publikacji discovery: {ex}");
                return false;
            }
        }

        /// <summary>
        /// Publikuje kompletny bieżący stan (JSON encji light + kompatybilne tematy status/power, brightness, profile).
        /// </summary>
        public async Task PublishFullStateAsync(CancellationToken cancellationToken = default)
        {
            if (client is null || !client.IsConnected)
            {
                return;
            }

            bool isLightOn = IsLightEffectivelyOn();

            string stateJson = HomeAssistantDiscoveryBuilder.BuildLightStatePayload(
                isLightOn,
                settings.MasterBrightnessPercent,
                settings.StaticColorR,
                settings.StaticColorG,
                settings.StaticColorB,
                settings.ActiveDisplayMode);

            await PublishRawAsync(
                HomeAssistantDiscoveryBuilder.BuildLightStateTopic(settings.MqttTopicPrefix),
                stateJson,
                retain: settings.MqttRetainStatus,
                cancellationToken);

            await PublishStatusAsync("power", isLightOn ? "ON" : "OFF", cancellationToken);
            await PublishStatusAsync("brightness", settings.MasterBrightnessPercent.ToString(), cancellationToken);

            if (!string.IsNullOrWhiteSpace(engineHost.CurrentProfileName))
            {
                await PublishStatusAsync("profile", engineHost.CurrentProfileName, cancellationToken);
            }
        }

        private async Task HandleLightCommandAsync(string payload)
        {
            HomeAssistantLightCommand? cmd = HomeAssistantDiscoveryBuilder.ParseLightCommand(payload);
            if (cmd is null)
            {
                return;
            }

            if (cmd.TurnOn == false)
            {
                // Zapamiętaj tryb i kolor sprzed wyłączenia, aby kolejne {"state":"ON"}
                // przywróciło dokładnie poprzedni stan zamiast trwale nadpisywać go czernią.
                if (IsLightEffectivelyOn())
                {
                    lastModeBeforeOff = settings.ActiveDisplayMode;
                    if (settings.ActiveDisplayMode == DisplayMode.StaticColor &&
                        (settings.StaticColorR > 0 || settings.StaticColorG > 0 || settings.StaticColorB > 0))
                    {
                        lastStaticColorBeforeOff = (settings.StaticColorR, settings.StaticColorG, settings.StaticColorB);
                    }
                }

                if (engineHost.IsCapturing)
                {
                    engineHost.StopCapture();
                }

                if (engineHost.IsRunning)
                {
                    await engineHost.ActivateStaticColorAsync(0, 0, 0).ConfigureAwait(false);
                }
                else if (settings.ActiveDisplayMode == DisplayMode.StaticColor)
                {
                    settings.StaticColorR = 0;
                    settings.StaticColorG = 0;
                    settings.StaticColorB = 0;
                }

                await PublishFullStateAsync().ConfigureAwait(false);
                return;
            }

            if (cmd.BrightnessPercent.HasValue)
            {
                await engineHost.SetMasterBrightnessPercentAsync(cmd.BrightnessPercent.Value).ConfigureAwait(false);
            }

            if (cmd.Color.HasValue && (!cmd.EffectMode.HasValue || cmd.EffectMode == DisplayMode.StaticColor))
            {
                if (!engineHost.IsRunning)
                {
                    await engineHost.EnsureWledConnectionAsync(windowHandleProvider()).ConfigureAwait(false);
                }

                var (r, g, b) = cmd.Color.Value;
                lastModeBeforeOff = DisplayMode.StaticColor;
                lastStaticColorBeforeOff = (r, g, b);
                await engineHost.ApplyStaticColorWithTransitionAsync(r, g, b).ConfigureAwait(false);
            }
            else if (cmd.EffectMode.HasValue)
            {
                await ApplyDisplayModeAsync(cmd.EffectMode.Value, cmd.Color).ConfigureAwait(false);
            }
            else if (cmd.TurnOn == true)
            {
                DisplayMode targetMode = lastModeBeforeOff ?? settings.ActiveDisplayMode;
                (byte R, byte G, byte B)? restoreColor = null;
                if (targetMode == DisplayMode.StaticColor)
                {
                    restoreColor = lastStaticColorBeforeOff
                        ?? (settings.StaticColorR > 0 || settings.StaticColorG > 0 || settings.StaticColorB > 0
                            ? (settings.StaticColorR, settings.StaticColorG, settings.StaticColorB)
                            : ((byte)255, (byte)255, (byte)255));
                }

                await ApplyDisplayModeAsync(targetMode, restoreColor).ConfigureAwait(false);
            }

            await PublishFullStateAsync().ConfigureAwait(false);
        }

        private async Task ApplyDisplayModeAsync(DisplayMode mode, (byte R, byte G, byte B)? colorOverride)
        {
            if (!engineHost.IsRunning)
            {
                await engineHost.EnsureWledConnectionAsync(windowHandleProvider()).ConfigureAwait(false);
            }

            switch (mode)
            {
                case DisplayMode.VideoSync:
                    settings.ActiveDisplayMode = DisplayMode.VideoSync;
                    if (!engineHost.IsCapturing)
                    {
                        await engineHost.StartCaptureAsync(windowHandleProvider()).ConfigureAwait(false);
                    }
                    else
                    {
                        await engineHost.ApplyVideoSyncWithTransitionAsync().ConfigureAwait(false);
                    }
                    break;

                case DisplayMode.StaticColor:
                {
                    var (r, g, b) = colorOverride ?? (settings.StaticColorR, settings.StaticColorG, settings.StaticColorB);
                    await engineHost.ApplyStaticColorWithTransitionAsync(r, g, b).ConfigureAwait(false);
                    break;
                }

                case DisplayMode.WledEffects:
                    if (settings.ActiveWledPresetId is int presetId && presetId > 0)
                    {
                        await engineHost.ActivateWledPresetAsync(presetId, setDisplayMode: true).ConfigureAwait(false);
                    }
                    else
                    {
                        await engineHost.ActivateWledEffectAsync(
                            fxId: settings.LastWledEffectId,
                            speed: settings.LastWledSpeed,
                            intensity: settings.LastWledIntensity,
                            paletteId: settings.LastWledPaletteId,
                            primaryColor: (settings.LastWledPrimaryColorR, settings.LastWledPrimaryColorG, settings.LastWledPrimaryColorB),
                            secondaryColor: (settings.LastWledSecondaryColorR, settings.LastWledSecondaryColorG, settings.LastWledSecondaryColorB),
                            brightness: settings.LastWledBrightness).ConfigureAwait(false);
                    }
                    break;

                case DisplayMode.AudioReactive:
                    if (!engineHost.IsCapturing)
                    {
                        await engineHost.StartCaptureAsync(windowHandleProvider()).ConfigureAwait(false);
                    }
                    await engineHost.ApplyAudioReactiveModeAsync(settings.AudioReactiveMode, settings.AudioReactiveSettings).ConfigureAwait(false);
                    break;
            }
        }

        // Komendy "power" sterują przechwytywaniem ekranu (StartCaptureAsync/StopCapture) —
        // połączenie z WLED pozostaje aktywne.
        private async Task HandlePowerCommandAsync(string payload)
        {
            string command = (payload ?? string.Empty).Trim().ToUpperInvariant();

            switch (command)
            {
                case "ON":
                    if (!engineHost.IsCapturing)
                    {
                        await engineHost.StartCaptureAsync(windowHandleProvider());
                    }
                    await PublishFullStateAsync();
                    break;

                case "OFF":
                    if (engineHost.IsCapturing)
                    {
                        engineHost.StopCapture();
                    }
                    await PublishFullStateAsync();
                    break;

                case "TOGGLE":
                    if (engineHost.IsCapturing)
                    {
                        engineHost.StopCapture();
                    }
                    else
                    {
                        await engineHost.StartCaptureAsync(windowHandleProvider());
                    }
                    await PublishFullStateAsync();
                    break;
            }
        }

        private async Task HandleBrightnessCommandAsync(string payload)
        {
            if (!int.TryParse(payload?.Trim(), out int brightness))
            {
                return;
            }

            brightness = Math.Clamp(brightness, 0, 100);
            await engineHost.SetMasterBrightnessPercentAsync(brightness);
            await PublishFullStateAsync();
        }

        private async Task HandleProfileCommandAsync(string payload)
        {
            string requestedProfile = (payload ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(requestedProfile))
            {
                return;
            }

            AppProfile? profile = null;

            if (settings.DefaultProfile != null &&
                string.Equals(settings.DefaultProfile.DisplayName, requestedProfile, StringComparison.OrdinalIgnoreCase))
            {
                profile = settings.DefaultProfile;
            }
            else if (settings.Profiles != null)
            {
                profile = settings.Profiles.Find(p =>
                    string.Equals(p.DisplayName, requestedProfile, StringComparison.OrdinalIgnoreCase));
            }

            if (profile == null)
            {
                return;
            }

            if (!engineHost.IsRunning)
            {
                await engineHost.EnsureWledConnectionAsync(windowHandleProvider()).ConfigureAwait(false);
            }

            engineHost.ActivateProfile(profile, "MQTT");
            await PublishFullStateAsync().ConfigureAwait(false);
        }

        public Task PublishPowerStateAsync(bool isCapturing)
        {
            return PublishFullStateAsync();
        }

        public Task PublishProfileStateAsync(string profileName)
        {
            if (string.IsNullOrWhiteSpace(profileName))
            {
                return Task.CompletedTask;
            }

            return PublishStatusAsync("profile", profileName);
        }

        private bool IsLightEffectivelyOn()
        {
            if (engineHost.IsCapturing)
            {
                return true;
            }

            if (settings.ActiveDisplayMode == DisplayMode.StaticColor)
            {
                return settings.StaticColorR > 0 || settings.StaticColorG > 0 || settings.StaticColorB > 0;
            }

            return settings.ActiveDisplayMode == DisplayMode.WledEffects && engineHost.IsRunning;
        }

        private IEnumerable<string> CollectProfileNames()
        {
            var names = new List<string>();
            if (!string.IsNullOrWhiteSpace(settings.DefaultProfile?.DisplayName))
            {
                names.Add(settings.DefaultProfile.DisplayName);
            }

            if (settings.Profiles is not null)
            {
                foreach (AppProfile p in settings.Profiles)
                {
                    if (!string.IsNullOrWhiteSpace(p.DisplayName))
                    {
                        names.Add(p.DisplayName);
                    }
                }
            }

            return names;
        }

        private Task PublishStatusAsync(string suffix, string payload, CancellationToken cancellationToken = default)
        {
            return PublishRawAsync(BuildStatusTopic(suffix), payload, settings.MqttRetainStatus, cancellationToken);
        }

        private async Task PublishRawAsync(string topic, string payload, bool retain, CancellationToken cancellationToken = default)
        {
            if (client is null || !client.IsConnected)
            {
                return;
            }

            var message = new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(payload)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .WithRetainFlag(retain)
                .Build();

            await client.PublishAsync(message, cancellationToken).ConfigureAwait(false);
        }

        private string BuildClientId()
        {
            if (!string.IsNullOrWhiteSpace(settings.MqttClientId))
            {
                return settings.MqttClientId.Trim();
            }

            return $"AmbilightEngine-{Environment.MachineName}";
        }

        private string BuildNodeId() => HomeAssistantDiscoveryBuilder.SanitizeNodeId(BuildClientId());

        private string BuildCommandTopic(string suffix) => $"{NormalizePrefix()}/command/{suffix}";
        private string BuildStatusTopic(string suffix) => $"{NormalizePrefix()}/status/{suffix}";

        private string NormalizePrefix() => HomeAssistantDiscoveryBuilder.NormalizeTopicSegment(settings.MqttTopicPrefix, "ambilight");

        public async ValueTask DisposeAsync()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;

            try
            {
                if (client is not null)
                {
                    client.ConnectedAsync -= OnConnectedAsync;
                    client.DisconnectedAsync -= OnDisconnectedAsync;
                    client.ApplicationMessageReceivedAsync -= OnMessageReceivedAsync;

                    if (client.IsConnected)
                    {
                        try
                        {
                            await PublishRawAsync(
                                HomeAssistantDiscoveryBuilder.BuildAvailabilityTopic(settings.MqttTopicPrefix),
                                "offline",
                                retain: true).ConfigureAwait(false);
                        }
                        catch
                        {
                        }

                        await client.DisconnectAsync().ConfigureAwait(false);
                    }

                    client.Dispose();
                    client = null;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MQTT] Błąd podczas DisposeAsync: {ex}");
            }

            commandLock.Dispose();
        }
    }
}
