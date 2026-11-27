# AmbilightEngine — Zasady pracy dla agentów AI (`AGENTS.md`)

## 1. Architektura i środowisko
- **Stack:** WinUI 3 (unpackaged, Windows App SDK), .NET 8 (`net8.0-windows10.0.22621.0`), Direct3D 11 / DXGI (`Vortice.Direct3D11`, `Vortice.DXGI`), Win2D (`Microsoft.Graphics.Win2D`), `H.NotifyIcon.WinUI`, `MQTTnet`, `NAudio`.
- **Projekty:**
  - `AmbilightEngine` — aplikacja UI (WinUI 3) + orkiestrator `AppEngineHost`.
  - `AmbilightEngine.Core` — logika przechwytywania WGC, GPU Downscaling, HDR→SDR Tone Mapping, `ImageProcessor`, `PipelineManager`, Audio Reactive, WLED DDP/JSON/mDNS, Home Assistant MQTT Discovery, CLI/IPC Named Pipe, harmonogram nocny.
  - `AmbilightEngine.Core.Tests` — testy jednostkowe xUnit.

## 2. Zasady budowania i testów
- Zawsze buduj z jawną platformą **`-p:Platform=x64`**:
  ```powershell
  Get-Process AmbilightEngine -ErrorAction SilentlyContinue | Stop-Process -Force
  dotnet build AmbilightEngine.slnx -c Debug -p:Platform=x64 --no-restore
  dotnet build AmbilightEngine.slnx -c Release -p:Platform=x64 --no-restore
  dotnet test AmbilightEngine.Core.Tests\AmbilightEngine.Core.Tests.csproj -c Debug --no-restore
  ```
- `<PublishTrimmed>` w `AmbilightEngine.csproj` **MUSI pozostać `False`** (trimming w unpackaged WinUI 3 usuwa `resources.pri`).
- Przed `dotnet build` zawsze zatrzymuj działający proces `AmbilightEngine.exe`.
- W PowerShell nie używaj operatora `&&` — rozdzielaj polecenia nowymi liniami i sprawdzaj `$LASTEXITCODE`.

## 3. Zasady kodu i kompatybilności
- **Nie łam publicznych sygnatur** klas `AppEngineHost`, `ImageProcessor` i `PipelineManager` (dodawaj nowe metody/właściwości wyłącznie addytywnie).
- Zachowuj polskie znaki diakrytyczne i kodowanie UTF-8 w plikach XAML i komunikatach UI.
- Celuj w **0 błędów i 0 ostrzeżeń kompilacji**.
- Nie używaj `ElementCompositionPreview.SetElementChildVisual` na `Button`/`Border` (powoduje prostokątne artefakty i psuje hit-testing w WinUI 3).
- Zachowanie traya: klik LPM i dwuklik LPM zawsze przywracają okno na ostatnio otwartą zakładkę; ręczne uruchomienie `.exe` zawsze otwiera okno (start schowany do traya wyłącznie z argumentem `--tray` z autostartu Windows).

## 4. Git i komunikacja
- Odpowiadaj użytkownikowi po polsku.
- Commity w formacie **Conventional Commits po polsku bez polskich znaków** (np. `feat(hdr): dodaj tone mapping`).
- **NIGDY nie wykonuj `git push`** bez wyraźnego polecenia użytkownika.
- **Nie proponuj ponownie funkcji, które już istnieją w kodzie** — przed planowaniem zawsze sprawdź repozytorium.

## 5. Funkcje już zaimplementowane w repozytorium
- Home Assistant MQTT Discovery (`MqttControlService.cs`, `HomeAssistantDiscoveryBuilder.cs`).
- Automatyczne wykrywanie WLED w sieci przez mDNS / `_wled._tcp` (`WledMdnsDiscoveryService.cs`, `MdnsPacketCodec.cs`).
- CLI + Named Pipe IPC pod Stream Deck / makra (`CliArgumentParser.cs`, `NamedPipeIpcService.cs`).
- GPU Downscaling w `WgcCaptureEngine.cs` (`ID3D11VideoProcessor` z fallbackiem) + proporcjonalne skalowanie stref w `ImageProcessor.cs`.
- Natywny HDR → SDR Tone Mapping (`HdrDisplayDetector.cs`, `HdrToneMapper.cs` — ACES/Reinhard LUT).
- Low-FPS Watchdog (`PipelineManager.cs`) + dynamiczna ikona zasobnika z kropką statusu (`TrayIconBadgeService.cs`).
- Harmonogram nocny / tryb nocny (`NightScheduleEvaluator.cs` — jasność + ocieplenie punktu bieli).
- Fizycznie poprawny potok kalibracji taśmy LED (`SixAxisColorCalibrator.cs`, `ImageProcessor.cs`, 3-zakładkowy `CalibrationOverlayWindow` — kalibracja sprzętowa wykonywana zawsze na końcu potoku, 6-osiowe HSV nie dotyka bieli/szarości, szarość 50% nie przesuwa bieli 100%, czysty tor referencyjny podczas kalibracji).
- Własne efekty ambientowe C# 60 FPS (`CustomAmbientEffectGenerator.cs`, `SystemThermalMonitor.cs`, `DisplayMode.CustomEffects`: Kominek, Zorza polarna, Fala, Obciążenie/Temp CPU) + Wall Distance Blending (`ImageProcessor.SetWallDistanceBlend`).
