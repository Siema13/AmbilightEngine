; ============================================================================
; Skrypt instalatora Inno Setup dla Ambilight Engine
; ============================================================================
;
; Wymaga wcześniejszego wygenerowania folderu "publish" przez:
;   dotnet publish AmbilightEngine/AmbilightEngine.csproj -c Release -r win-x64 ^
;     -p:Platform=x64 --self-contained true -p:WindowsAppSDKSelfContained=true -p:PublishReadyToRun=true -o publish
;
; WAŻNE: jawne -p:Platform=x64 jest wymagane, bo .csproj deklaruje
; <Platforms>x86;x64;ARM64</Platforms> - bez tej flagi MSBuild może wyliczyć
; PlatformTarget z aktywnej konfiguracji solucji w Visual Studio (np. ARM64),
; co powoduje błąd NETSDK1032 albo cichą niekompatybilność binarki z procesorem.

#define MyAppName "Ambilight Engine"
#define MyAppVersion "2.22.0"
#define MyAppPublisher "Siema13"
#define MyAppExeName "AmbilightEngine.exe"

[Setup]
AppId={{8F3A2C1E-4B7D-4E9A-9C2F-1A6B5D8E3F70}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppName}
UsePreviousAppDir=no
DirExistsWarning=no
UsePreviousTasks=yes
CloseApplications=force
RestartApplications=no
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
; Instalacja bez uprawnień administratora - w katalogu użytkownika (%LocalAppData%\Programs).
PrivilegesRequired=lowest
SetupIconFile=Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
OutputDir=installer_output
OutputBaseFilename=AmbilightEngine-Setup-{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Architektura x64 - self-contained publish generuje binaria natywne dla win-x64.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Utwórz ikonę na pulpicie"; GroupDescription: "Dodatkowe ikony:"
Name: "startupicon"; Description: "Uruchamiaj Ambilight Engine razem z systemem Windows"; GroupDescription: "Opcje uruchamiania:"; Flags: unchecked

[Files]
; Ścieżka relatywna do zweryfikowanego folderu publish (x64, self-contained).
; Plik .iss leży w tym samym katalogu co AmbilightEngine.csproj, więc ścieżka
; zaczyna się bezpośrednio od "bin\", bez dodatkowych poziomów katalogów.
Source: "bin\x64\Release\net8.0-windows10.0.22621.0\win-x64\*"; DestDir: "{app}"; Excludes: "publish,publish\*"; Flags: ignoreversion recursesubdirs createallsubdirs
[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Odinstaluj {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
; Wpis w Run Registry dla autostartu - alternatywa/dodatek do wewnętrznego
; ustawienia StartWithWindows w samej aplikacji (AmbilightSettings.StartWithWindows).
; Ta pozycja instalatora jest niezależna i włączana jawnie przez użytkownika
; podczas instalacji, a nie automatycznie z opcji w UI aplikacji.
Name: "{userstartup}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: startupicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Uruchom {#MyAppName} teraz"; Flags: nowait postinstall skipifsilent

; Zachowujemy ustawienia użytkownika ({userappdata}\AmbilightEngine) przy odinstalowaniu i aktualizacji.

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  // Zamykamy działający proces AmbilightEngine.exe (np. z traya), żeby aktualizacja przebiegła bez błędów dostępu.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#MyAppExeName} /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(400);
  Result := '';
end;
