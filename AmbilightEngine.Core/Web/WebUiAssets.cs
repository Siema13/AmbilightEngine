namespace AmbilightEngine.Core.Web
{
    /// <summary>
    /// Osadzone zasoby aplikacji Web SPA + PWA (HTML/CSS/JS, manifest, ikony PNG/SVG, Service Worker).
    /// </summary>
    public static class WebUiAssets
    {
        public static readonly byte[] Icon192Png = CreateGradientIconPng(192);
        public static readonly byte[] Icon512Png = CreateGradientIconPng(512);

        public const string ServiceWorkerJs = """
self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', e => e.waitUntil(self.clients.claim()));
self.addEventListener('fetch', e => {
  if (e.request.method !== 'GET') return;
  e.respondWith(fetch(e.request));
});
""";

        public const string ManifestJson = """
{
  "id": "/",
  "name": "Ambilight Engine",
  "short_name": "Ambilight",
  "start_url": "/",
  "scope": "/",
  "display": "standalone",
  "background_color": "#0d1017",
  "theme_color": "#0d1017",
  "icons": [
    {
      "src": "/icon-192.png",
      "sizes": "192x192",
      "type": "image/png",
      "purpose": "any maskable"
    },
    {
      "src": "/icon-512.png",
      "sizes": "512x512",
      "type": "image/png",
      "purpose": "any maskable"
    },
    {
      "src": "/icon.svg",
      "sizes": "any",
      "type": "image/svg+xml"
    }
  ]
}
""";

        public const string IconSvg = """
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128">
  <defs>
    <linearGradient id="g" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0%" stop-color="#3b82f6"/>
      <stop offset="50%" stop-color="#a855f7"/>
      <stop offset="100%" stop-color="#ec4899"/>
    </linearGradient>
  </defs>
  <rect width="128" height="128" rx="28" fill="#0d1017"/>
  <rect x="18" y="26" width="92" height="62" rx="12" fill="none" stroke="url(#g)" stroke-width="10"/>
  <rect x="44" y="100" width="40" height="8" rx="4" fill="#94a3b8"/>
</svg>
""";

        public const string IndexHtml = """
<!DOCTYPE html>
<html lang="pl">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no, viewport-fit=cover" />
  <meta name="theme-color" content="#0d1017" />
  <meta name="mobile-web-app-capable" content="yes" />
  <meta name="apple-mobile-web-app-capable" content="yes" />
  <meta name="apple-mobile-web-app-status-bar-style" content="black-translucent" />
  <link rel="manifest" href="/manifest.webmanifest" />
  <link rel="icon" href="/icon-192.png" type="image/png" />
  <link rel="apple-touch-icon" href="/icon-192.png" />
  <title>Ambilight Engine — Web</title>
  <style>
    :root {
      --bg: #0d1017;
      --card: #161b26;
      --card-border: rgba(255,255,255,0.1);
      --text: #f8fafc;
      --muted: #94a3b8;
      --accent: #3b82f6;
      --accent2: #8b5cf6;
      --danger: #ef4444;
      --ok: #22c55e;
    }
    * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
    body {
      margin: 0; font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif;
      background: var(--bg); color: var(--text); font-size: 15px;
      padding-bottom: 96px;
    }
    .topbar {
      position: sticky; top: 0; z-index: 20;
      background: rgba(13,16,23,0.94); backdrop-filter: blur(14px);
      border-bottom: 1px solid var(--card-border);
      padding: 12px 16px 12px;
    }
    .row { display: flex; align-items: center; justify-content: space-between; gap: 8px; flex-wrap: wrap; }
    .title { font-size: 17px; font-weight: 700; display: flex; align-items: center; gap: 8px; }
    .pill {
      font-size: 12px; padding: 4px 10px; border-radius: 999px;
      background: rgba(255,255,255,0.08); color: var(--muted); font-weight: 600;
    }
    .pill.on { background: rgba(34,197,94,0.18); color: #86efac; }
    .pill.blackout { background: rgba(239,68,68,0.22); color: #fca5a5; }
    .led-strip {
      display: flex; gap: 3px; margin-top: 10px; height: 12px;
      background: #07090d; border-radius: 7px; padding: 2px; overflow: hidden;
    }
    .led-dot { flex: 1; border-radius: 4px; background: #1e293b; transition: background 0.08s linear; }
    .container { max-width: 720px; margin: 0 auto; padding: 14px 14px; display: flex; flex-direction: column; gap: 14px; }
    .card {
      background: var(--card); border: 1px solid var(--card-border);
      border-radius: 16px; padding: 16px; display: flex; flex-direction: column; gap: 14px;
    }
    .card h3 { margin: 0; font-size: 15px; font-weight: 700; color: #f1f5f9; }
    .grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
    .grid3 { display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; }
    .chips { display: flex; flex-wrap: wrap; gap: 8px; }
    button, select, input[type="number"], input[type="time"] {
      font-family: inherit; font-size: 14px; border-radius: 12px; border: 1px solid rgba(255,255,255,0.14);
      background: rgba(255,255,255,0.07); color: var(--text); padding: 12px 14px; min-height: 46px; cursor: pointer;
    }
    .topbar button { min-height: 40px; padding: 8px 14px; font-size: 13px; }
    button:active { transform: scale(0.97); }
    button.primary { background: var(--accent); border-color: transparent; font-weight: 600; }
    button.danger { background: rgba(239,68,68,0.22); border-color: rgba(239,68,68,0.45); color: #fecaca; font-weight: 600; }
    button.active { background: rgba(59,130,246,0.32); border-color: #60a5fa; color: #fff; font-weight: 600; box-shadow: 0 0 0 1px rgba(96,165,250,0.35); }
    select { width: 100%; background: #1e2536; }
    .slider-wrap { display: flex; flex-direction: column; gap: 8px; padding: 2px 0; }
    .slider-head { display: flex; justify-content: space-between; font-size: 13px; color: var(--muted); }
    .slider-head b { color: var(--text); font-weight: 700; font-size: 14px; }
    input[type="range"] {
      -webkit-appearance: none; appearance: none; width: 100%; height: 8px;
      touch-action: pan-y;
      border-radius: 999px; background: rgba(255,255,255,0.14); outline: none; margin: 12px 0;
    }
    input[type="range"]::-webkit-slider-thumb {
      -webkit-appearance: none; appearance: none; width: 28px; height: 28px; border-radius: 50%;
      background: #60a5fa; border: 3px solid #fff; box-shadow: 0 2px 8px rgba(0,0,0,0.45); cursor: pointer;
    }
    input[type="range"]::-moz-range-thumb {
      width: 28px; height: 28px; border-radius: 50%;
      background: #60a5fa; border: 3px solid #fff; box-shadow: 0 2px 8px rgba(0,0,0,0.45); cursor: pointer;
    }
    input[type="color"] { width: 100%; height: 48px; border: none; border-radius: 12px; background: transparent; cursor: pointer; }
    .toggle-row { display: flex; justify-content: space-between; align-items: center; font-size: 14px; min-height: 46px; gap: 12px; }
    input[type="checkbox"] {
      -webkit-appearance: none; appearance: none; width: 50px; height: 28px; flex-shrink: 0;
      border-radius: 999px; background: rgba(255,255,255,0.16); position: relative; cursor: pointer; transition: background 0.2s;
    }
    input[type="checkbox"]::after {
      content: ''; position: absolute; top: 3px; left: 3px; width: 22px; height: 22px;
      border-radius: 50%; background: #fff; transition: transform 0.2s;
    }
    input[type="checkbox"]:checked { background: var(--accent); }
    input[type="checkbox"]:checked::after { transform: translateX(22px); }
    .nav {
      position: fixed; bottom: 0; left: 0; right: 0; z-index: 30;
      display: grid; grid-template-columns: repeat(4, 1fr); gap: 4px;
      background: rgba(16,20,29,0.97); backdrop-filter: blur(16px);
      border-top: 1px solid var(--card-border); padding: 8px 8px calc(10px + env(safe-area-inset-bottom));
    }
    .nav button {
      border: none; background: transparent; color: var(--muted); min-height: 50px;
      font-size: 13px; font-weight: 600; padding: 8px 4px; display: flex; flex-direction: column; align-items: center; justify-content: center;
    }
    .nav button.active { color: #60a5fa; background: rgba(59,130,246,0.16); border-radius: 12px; }
    .tab { display: none; }
    .tab.active { display: flex; flex-direction: column; gap: 14px; }
    .toast {
      position: fixed; bottom: 84px; left: 50%; transform: translateX(-50%);
      background: #1e293b; border: 1px solid #475569; padding: 9px 16px; border-radius: 999px;
      font-size: 13px; font-weight: 600; opacity: 0; pointer-events: none; transition: opacity 0.2s; z-index: 40;
    }
    .toast.show { opacity: 1; }
  </style>
</head>
<body>
  <div class="topbar">
    <div class="row">
      <div class="title">Ambilight Engine <span id="statusPill" class="pill">...</span> <span id="fpsPill" class="pill">0 FPS</span></div>
      <div style="display:flex;gap:6px;">
        <button id="btnPower" onclick="act({type:'togglePower'})">Start</button>
        <button id="btnBlackout" onclick="act({type:'toggleBlackout'})">Blackout</button>
      </div>
    </div>
    <div id="ledStrip" class="led-strip"></div>
  </div>

  <div class="container">
    <!-- TAB 1: PILOT -->
    <div id="tab-pilot" class="tab active">
      <div class="card">
        <h3>Tryb pracy</h3>
        <div class="grid2" id="modeButtons">
          <button data-mode="VideoSync" onclick="act({type:'setMode', mode:'VideoSync'})">Ekran (Video Sync)</button>
          <button data-mode="StaticColor" onclick="act({type:'setMode', mode:'StaticColor'})">Stały kolor</button>
          <button data-mode="AudioReactive" onclick="act({type:'setMode', mode:'AudioReactive'})">Audio Reactive</button>
          <button data-mode="CustomEffects" onclick="act({type:'setMode', mode:'CustomEffects'})">Efekty C# / DIY</button>
          <button data-mode="WledEffects" onclick="act({type:'setMode', mode:'WledEffects'})">Efekty WLED</button>
        </div>
      </div>

      <div class="card">
        <div class="slider-wrap">
          <div class="slider-head"><span>Jasność główna</span><b id="valMasterBright">100%</b></div>
          <input id="slMasterBright" type="range" min="0" max="100" oninput="valMasterBright.textContent=this.value+'%'" onchange="act({type:'setBrightness', value:+this.value})" />
        </div>
      </div>

      <div class="card">
        <h3>Zapisane Sceny (1 klik)</h3>
        <div id="scenesPanel" class="chips"></div>
      </div>

      <div class="card">
        <h3>Aplikacja Android (.apk)</h3>
        <div class="hint" style="margin-bottom:10px">Zainstaluj natywny pilot bezpośrednio na telefonie, bez flag Chrome.</div>
        <button onclick="window.location.href='/app.apk'" style="width:100%">Pobierz aplikację Android (.apk)</button>
      </div>
    </div>

    <!-- TAB 2: OBRAZ I PRZECHWYTYWANIE -->
    <div id="tab-image" class="tab">
      <div class="card">
        <h3>Szybkie tryby obrazu (1 klik)</h3>
        <div class="grid2">
          <button onclick="act({type:'applyImagePreset', preset:'game'})">Tryb Gry (niska latencja)</button>
          <button onclick="act({type:'applyImagePreset', preset:'movie'})">Tryb Filmu (kino + pasy)</button>
        </div>
      </div>

      <div class="card">
        <h3>Przechwytywanie i HDR</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Monitor źródłowy</span></div>
          <select id="selMonitor" onchange="setImg({selectedMonitorDeviceId:this.value})"></select>
        </div>
        <div class="grid2">
          <div class="slider-wrap">
            <div class="slider-head"><span>Tryb HDR → SDR</span></div>
            <select id="selHdrMode" onchange="setImg({hdrToneMappingMode:+this.value})">
              <option value="0">Auto (wykryj HDR)</option>
              <option value="1">Wyłączony (SDR)</option>
              <option value="2">Wymuś HDR</option>
            </select>
          </div>
          <div class="slider-wrap">
            <div class="slider-head"><span>Algorytm HDR</span></div>
            <select id="selHdrAlgo" onchange="setImg({hdrToneMappingAlgorithm:+this.value})">
              <option value="0">ACES Filmic</option>
              <option value="1">Reinhard</option>
            </select>
          </div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Ekspozycja HDR</span><b id="valHdrExp">1.0</b></div>
          <input id="slHdrExp" type="range" min="0.5" max="3.0" step="0.05" oninput="valHdrExp.textContent=Number(this.value).toFixed(2)" onchange="setImg({hdrExposure:+this.value})" />
        </div>
        <label class="toggle-row">
          <span>Wykrywanie czarnych pasów kinowych</span>
          <input id="chkBlackBars" type="checkbox" onchange="setImg({enableBlackBarDetection:this.checked})" />
        </label>
        <div class="grid2">
          <div class="slider-wrap">
            <div class="slider-head"><span>Próg czerni pasów</span><b id="valBbThr">18</b></div>
            <input id="slBbThr" type="range" min="5" max="50" step="1" oninput="valBbThr.textContent=this.value" onchange="setImg({blackBarThreshold:+this.value})" />
          </div>
          <div class="slider-wrap">
            <div class="slider-head"><span>Limit FPS przechwytywania</span></div>
            <select id="selMaxFps" onchange="setImg({captureMaxFps:+this.value})">
              <option value="0">Bez limitu</option>
              <option value="30">30 FPS</option>
              <option value="60">60 FPS</option>
              <option value="90">90 FPS</option>
              <option value="120">120 FPS</option>
              <option value="144">144 FPS</option>
            </select>
          </div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>GPU Downscaling (wydajność)</span></div>
          <select id="selGpuQuality" onchange="setImg({gpuDownscaleQuality:+this.value})">
            <option value="0">Wyłączony (pełna rozdzielczość)</option>
            <option value="1">Ultra Light (320×180)</option>
            <option value="2">Balanced (640×360)</option>
            <option value="3">High (960×540)</option>
          </select>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Głębokość próbkowania (px)</span><b id="valDepth">80</b></div>
          <input id="slDepth" type="range" min="20" max="260" step="5" oninput="valDepth.textContent=this.value" onchange="setImg({samplingDepth:+this.value})" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Krok pikseli (wydajność)</span><b id="valSkip">4</b></div>
          <input id="slSkip" type="range" min="1" max="12" step="1" oninput="valSkip.textContent=this.value" onchange="setImg({pixelSkipStep:+this.value})" />
        </div>
      </div>

      <div class="card">
        <h3>Barwy i profil obrazu</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Nasycenie kolorów</span><b id="valSat">1.00</b></div>
          <input id="slSat" type="range" min="0.2" max="2.5" step="0.05" oninput="valSat.textContent=Number(this.value).toFixed(2)" onchange="setImg({saturationBoost:+this.value})" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Gamma</span><b id="valGamma">2.20</b></div>
          <input id="slGamma" type="range" min="1.0" max="3.5" step="0.05" oninput="valGamma.textContent=Number(this.value).toFixed(2)" onchange="setImg({gammaValue:+this.value})" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Temperatura bieli (K)</span><b id="valTempK">6500K</b></div>
          <input id="slTempK" type="range" min="2700" max="9300" step="100" oninput="valTempK.textContent=this.value+'K'" onchange="setImg({colorTemperatureKelvin:+this.value})" />
        </div>
        <div class="grid2">
          <div class="slider-wrap">
            <div class="slider-head"><span>Szczyt strefy (Peak)</span><b id="valPeakW">0.30</b></div>
            <input id="slPeakW" type="range" min="0" max="1" step="0.05" oninput="valPeakW.textContent=Number(this.value).toFixed(2)" onchange="setImg({zonePeakWeight:+this.value})" />
          </div>
          <div class="slider-wrap">
            <div class="slider-head"><span>Podbicie cieni</span><b id="valShadow">1.00</b></div>
            <input id="slShadow" type="range" min="1.0" max="4.0" step="0.1" oninput="valShadow.textContent=Number(this.value).toFixed(2)" onchange="setImg({shadowBoostStrength:+this.value})" />
          </div>
        </div>
        <div class="grid2">
          <div class="slider-wrap">
            <div class="slider-head"><span>Odcięcie czerni</span><b id="valBlackCut">8</b></div>
            <input id="slBlackCut" type="range" min="0" max="40" step="1" oninput="valBlackCut.textContent=this.value" onchange="setImg({blackCutoffThreshold:+this.value})" />
          </div>
          <div class="slider-wrap">
            <div class="slider-head"><span>Bramka szumu</span><b id="valNoise">4</b></div>
            <input id="slNoise" type="range" min="0" max="30" step="1" oninput="valNoise.textContent=this.value" onchange="setImg({noiseFloor:+this.value})" />
          </div>
        </div>
      </div>

      <div class="card">
        <h3>Dynamika, wygładzanie i zachowanie przy czerni</h3>
        <div class="grid2">
          <div class="slider-wrap">
            <div class="slider-head"><span>Algorytm wygładzania</span></div>
            <select id="selSmoothAlgo" onchange="setImg({smoothingAlgorithm:+this.value})">
              <option value="0">Wykładniczy (EMA)</option>
              <option value="1">Liniowy</option>
            </select>
          </div>
          <div class="slider-wrap">
            <div class="slider-head"><span>Przy pełnej czerni</span></div>
            <select id="selBlackBeh" onchange="setImg({blackBehavior:+this.value})">
              <option value="0">Wygaś diody</option>
              <option value="1">Delikatna łuna (Glow)</option>
            </select>
          </div>
        </div>
        <div class="grid2">
          <div class="slider-wrap">
            <div class="slider-head"><span>Kolor łuny czerni</span></div>
            <input id="colBlackGlow" type="color" onchange="setImg({blackGlowHex:this.value})" />
          </div>
          <div class="slider-wrap">
            <div class="slider-head"><span>Jasność łuny</span><b id="valBlackGlowBr">5%</b></div>
            <input id="slBlackGlowBr" type="range" min="1" max="30" step="1" oninput="valBlackGlowBr.textContent=this.value+'%'" onchange="setImg({blackGlowBrightnessPercent:+this.value})" />
          </div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Czas wygładzania profilu (ms)</span><b id="valSmoothMs">120 ms</b></div>
          <input id="slSmoothMs" type="range" min="0" max="500" step="10" oninput="valSmoothMs.textContent=this.value+' ms'" onchange="setImg({smoothingSpeedMs:+this.value})" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wygładzanie ruchu</span><b id="valSmooth">0.30</b></div>
          <input id="slSmooth" type="range" min="0" max="0.95" step="0.02" oninput="valSmooth.textContent=Number(this.value).toFixed(2)" onchange="setImg({smoothingFactor:+this.value})" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Szybkość rozjaśniania (Attack)</span><b id="valAttack">0.60</b></div>
          <input id="slAttack" type="range" min="0.1" max="1.0" step="0.05" oninput="valAttack.textContent=Number(this.value).toFixed(2)" onchange="setImg({motionAttackSpeed:+this.value})" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Szybkość wygaszania (Decay)</span><b id="valDecay">0.30</b></div>
          <input id="slDecay" type="range" min="0.05" max="1.0" step="0.05" oninput="valDecay.textContent=Number(this.value).toFixed(2)" onchange="setImg({motionDecaySpeed:+this.value})" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Czułość kolorów</span><b id="valColorSens">1.00</b></div>
          <input id="slColorSens" type="range" min="0.4" max="2.5" step="0.05" oninput="valColorSens.textContent=Number(this.value).toFixed(2)" onchange="setImg({colorSensitivity:+this.value})" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Minimalna jasność (podłoga)</span><b id="valMinFloor">5</b></div>
          <input id="slMinFloor" type="range" min="0" max="40" step="1" oninput="valMinFloor.textContent=this.value" onchange="setImg({minimumBrightnessFloor:+this.value})" />
        </div>
      </div>

      <div class="card">
        <h3>Ściana i harmonogram nocny</h3>
        <div class="grid2">
          <div class="slider-wrap">
            <div class="slider-head"><span>Kolor ściany</span></div>
            <input id="colWall" type="color" onchange="setImg({wallColorHex:this.value})" />
          </div>
          <div class="slider-wrap">
            <div class="slider-head"><span>Siła kompensacji</span><b id="valWallStr">50%</b></div>
            <input id="slWallStr" type="range" min="0" max="100" oninput="valWallStr.textContent=this.value+'%'" onchange="setImg({wallColorStrength:this.value/100})" />
          </div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Rozmycie od odległości ściany</span><b id="valWallDist">0%</b></div>
          <input id="slWallDist" type="range" min="0" max="100" oninput="valWallDist.textContent=this.value+'%'" onchange="setImg({wallDistanceBlend:this.value/100})" />
        </div>
        <hr style="border:none;border-top:1px solid rgba(255,255,255,0.08);width:100%" />
        <label class="toggle-row">
          <span>Harmonogram nocny (tryb nocny)</span>
          <input id="chkNight" type="checkbox" onchange="setNight()" />
        </label>
        <div class="grid2">
          <div class="slider-wrap">
            <div class="slider-head"><span>Start (godzina)</span><b id="valNightStart">22:00</b></div>
            <input id="slNightStart" type="range" min="0" max="23" oninput="valNightStart.textContent=String(this.value).padStart(2,'0')+':00'" onchange="setNight()" />
          </div>
          <div class="slider-wrap">
            <div class="slider-head"><span>Koniec (godzina)</span><b id="valNightEnd">07:00</b></div>
            <input id="slNightEnd" type="range" min="0" max="23" oninput="valNightEnd.textContent=String(this.value).padStart(2,'0')+':00'" onchange="setNight()" />
          </div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Jasność nocna</span><b id="valNightBright">50%</b></div>
          <input id="slNightBright" type="range" min="10" max="100" oninput="valNightBright.textContent=this.value+'%'" onchange="setNight()" />
        </div>
      </div>
    </div>

    <!-- TAB 3: AUDIO -->
    <div id="tab-audio" class="tab">
      <div class="card">
        <h3>Wizualizacja Audio (21 trybów)</h3>
        <select id="selAudioMode" onchange="act({type:'setAudioMode', mode:+this.value})"></select>
        <div class="grid2">
          <select id="selAudioDir" onchange="act({type:'setAudioDirection', direction:+this.value})">
            <option value="0">Normalny</option>
            <option value="1">Odwrócony</option>
            <option value="2">Od krawędzi do środka</option>
            <option value="3">Od środka na zewnątrz</option>
          </select>
          <div class="slider-wrap">
            <div class="slider-head"><span>Środek / Start</span><b id="valAudioOff">0%</b></div>
            <input id="slAudioOff" type="range" min="0" max="100" oninput="valAudioOff.textContent=this.value+'%'" onchange="act({type:'setAudioOffset', offset:+this.value})" />
          </div>
        </div>
      </div>

      <div class="card">
        <h3>Scenariusze (1 klik)</h3>
        <div id="audioScenarios" class="chips"></div>
      </div>

      <div class="card">
        <h3>Palety kolorów (1 klik)</h3>
        <div class="chips">
          <button onclick="act({type:'applyAudioPalette', palette:'Cyberpunk'})">Cyberpunk</button>
          <button onclick="act({type:'applyAudioPalette', palette:'Fire'})">Ogień</button>
          <button onclick="act({type:'applyAudioPalette', palette:'Aurora'})">Zorza</button>
          <button onclick="act({type:'applyAudioPalette', palette:'Ocean'})">Ocean</button>
          <button onclick="act({type:'applyAudioPalette', palette:'Sunset'})">Zachód</button>
          <button onclick="act({type:'applyAudioPalette', palette:'NeonMatrix'})">Neon</button>
          <button onclick="act({type:'applyAudioPalette', palette:'ClassicVu'})">Classic VU</button>
        </div>
      </div>

      <div class="card">
        <h3>Strojenie makro</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Reakcja na dźwięk</span><b id="valMacroReact">50%</b></div>
          <input id="slMacroReact" type="range" min="0" max="100" oninput="valMacroReact.textContent=this.value+'%'" onchange="sendMacro()" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Charakter ruchu (Płynny ↔ Ostry)</span><b id="valMacroPunch">50%</b></div>
          <input id="slMacroPunch" type="range" min="0" max="100" oninput="valMacroPunch.textContent=this.value+'%'" onchange="sendMacro()" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Skupienie na basie</span><b id="valMacroBass">50%</b></div>
          <input id="slMacroBass" type="range" min="0" max="100" oninput="valMacroBass.textContent=this.value+'%'" onchange="sendMacro()" />
        </div>
      </div>
    </div>

    <!-- TAB 4: EFEKTY -->
    <div id="tab-effects" class="tab">
      <div class="card">
        <h3>Stały kolor i temperatura bieli</h3>
        <input id="colStatic" type="color" onchange="act({type:'setStaticColor', hex:this.value})" />
        <div class="chips">
          <button onclick="act({type:'setWhiteKelvin', kelvin:2700})">2700K</button>
          <button onclick="act({type:'setWhiteKelvin', kelvin:4000})">4000K</button>
          <button onclick="act({type:'setWhiteKelvin', kelvin:5000})">5000K</button>
          <button onclick="act({type:'setWhiteKelvin', kelvin:6500})">6500K</button>
          <button onclick="act({type:'setWhiteKelvin', kelvin:9300})">9300K</button>
        </div>
      </div>

      <div class="card">
        <h3>Własne efekty C# i DIY Studio</h3>
        <div class="chips" id="customBuiltins">
          <button onclick="act({type:'setCustomEffect', builtin:0})">Kominek</button>
          <button onclick="act({type:'setCustomEffect', builtin:1})">Zorza polarna</button>
          <button onclick="act({type:'setCustomEffect', builtin:2})">Fala</button>
          <button onclick="act({type:'setCustomEffect', builtin:3})">Temp / CPU</button>
        </div>
        <div id="diyPresetsPanel" class="chips"></div>
      </div>

      <div class="card">
        <h3>Efekty WLED</h3>
        <select id="selWledEffect" onchange="act({type:'setWledEffect', effectId:+this.value})"></select>
      </div>
    </div>
  </div>

  <div class="nav">
    <button class="active" onclick="switchTab('pilot', this)">
      <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4"/></svg>
      <span>Pilot</span>
    </button>
    <button onclick="switchTab('image', this)">
      <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9c.26.6.77 1.02 1.51 1H21a2 2 0 0 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z"/></svg>
      <span>Obraz</span>
    </button>
    <button onclick="switchTab('audio', this)">
      <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M9 18V5l12-2v13"/><circle cx="6" cy="18" r="3"/><circle cx="18" cy="16" r="3"/></svg>
      <span>Audio</span>
    </button>
    <button onclick="switchTab('effects', this)">
      <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M12 2l2.4 7.4H22l-6.2 4.5 2.4 7.4L12 16.8l-6.2 4.5 2.4-7.4L2 9.4h7.6z"/></svg>
      <span>Efekty</span>
    </button>
  </div>

  <div id="toast" class="toast">Zapisano</div>

  <script>
    const AUDIO_MODES = [
      'VU Meter','Spectrum Bar','Beat Pulse','Energy','Wave','Bass Strobe',
      'Multi Color Spectrum','Bar','Scroll','Fade','Blocks','Wavelength',
      'Center Pulse','VU Rainbow','Fire Beats','Audio Sparkle','EQ Bands',
      'Audio Meteor','Dual Clash','Audio Plasma','Classic VU (Ziel→Żół→Czerw)'
    ];
    let state = null;
    function switchTab(id, btn) {
      document.querySelectorAll('.tab').forEach(t => t.classList.remove('active'));
      document.querySelectorAll('.nav button').forEach(b => b.classList.remove('active'));
      document.getElementById('tab-' + id).classList.add('active');
      btn.classList.add('active');
    }
    function toast(msg) {
      const el = document.getElementById('toast');
      el.textContent = msg || 'Zaktualizowano';
      el.classList.add('show');
      setTimeout(() => el.classList.remove('show'), 1400);
    }
    async function loadState() {
      const r = await fetch('/api/state');
      state = await r.json();
      renderState();
    }
    async function act(payload) {
      try {
        const r = await fetch('/api/action', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const data = await r.json();
        if (!r.ok || data.error) {
          toast('Błąd: ' + (data.error || r.status));
          return;
        }
        state = data;
        renderState();
        toast('Zastosowano');
      } catch (e) {
        toast('Brak połączenia z aplikacją');
      }
    }
    let imgDebounceTimer = null;
    function setImg(patch) { act(Object.assign({ type: 'setImageSettings' }, patch)); }
    function setImgLive(patch) {
      clearTimeout(imgDebounceTimer);
      imgDebounceTimer = setTimeout(() => setImg(patch), 90);
    }
    function setNight() {
      act({
        type: 'setNightSchedule',
        enabled: document.getElementById('chkNight').checked,
        startHour: +document.getElementById('slNightStart').value,
        endHour: +document.getElementById('slNightEnd').value,
        brightness: +document.getElementById('slNightBright').value
      });
    }
    function sendMacro() {
      act({
        type: 'setAudioMacro',
        reaction: +document.getElementById('slMacroReact').value,
        punch: +document.getElementById('slMacroPunch').value,
        bassFocus: +document.getElementById('slMacroBass').value
      });
    }
    function renderLeds(leds) {
      const strip = document.getElementById('ledStrip');
      if (!leds || !leds.length) return;
      if (strip.children.length !== leds.length) {
        strip.innerHTML = leds.map(() => '<div class="led-dot"></div>').join('');
      }
      for (let i = 0; i < leds.length; i++) {
        strip.children[i].style.background = leds[i];
      }
    }
    function renderState() {
      if (!state) return;
      const pill = document.getElementById('statusPill');
      pill.textContent = state.isBlackout ? 'Blackout' : (state.isRunning ? 'Działa' : 'Zatrzymany');
      pill.className = 'pill ' + (state.isBlackout ? 'blackout' : (state.isRunning ? 'on' : ''));
      document.getElementById('fpsPill').textContent = Math.round(state.fps || 0) + ' FPS';
      document.getElementById('btnPower').textContent = state.isRunning ? 'Stop' : 'Start';
      document.getElementById('btnPower').className = state.isRunning ? 'danger' : 'primary';
      document.getElementById('btnBlackout').className = state.isBlackout ? 'active' : '';

      document.querySelectorAll('#modeButtons button').forEach(b => {
        b.classList.toggle('active', b.dataset.mode === state.activeMode);
      });
      document.getElementById('slMasterBright').value = state.masterBrightness;
      document.getElementById('valMasterBright').textContent = state.masterBrightness + '%';

      const sp = document.getElementById('scenesPanel');
      sp.innerHTML = (state.scenes || []).length
        ? state.scenes.map(s => `<button onclick="act({type:'applyScene', id:'${s.id}'})">${s.name}</button>`).join('')
        : '<span style="color:#94a3b8;font-size:12px">Brak zapisanych scen</span>';

      // Obraz
      const selMon = document.getElementById('selMonitor');
      selMon.innerHTML = '<option value="">Domyślny monitor główny</option>' +
        (state.monitors || []).map(m => `<option value="${m.id}">${m.label}</option>`).join('');
      selMon.value = state.image.selectedMonitorDeviceId || '';
      document.getElementById('selHdrMode').value = state.image.hdrToneMappingMode;
      document.getElementById('selHdrAlgo').value = state.image.hdrToneMappingAlgorithm;
      document.getElementById('slHdrExp').value = state.image.hdrExposure;
      document.getElementById('valHdrExp').textContent = Number(state.image.hdrExposure).toFixed(2);
      document.getElementById('chkBlackBars').checked = state.image.enableBlackBarDetection;
      document.getElementById('slBbThr').value = state.image.blackBarThreshold;
      document.getElementById('valBbThr').textContent = state.image.blackBarThreshold;
      document.getElementById('selMaxFps').value = state.image.captureMaxFps;
      document.getElementById('selGpuQuality').value = state.image.gpuDownscaleQuality;
      document.getElementById('slDepth').value = state.image.samplingDepth;
      document.getElementById('valDepth').textContent = state.image.samplingDepth;
      document.getElementById('slSkip').value = state.image.pixelSkipStep;
      document.getElementById('valSkip').textContent = state.image.pixelSkipStep;
      document.getElementById('slSat').value = state.image.saturationBoost;
      document.getElementById('valSat').textContent = Number(state.image.saturationBoost).toFixed(2);
      document.getElementById('slGamma').value = state.image.gammaValue;
      document.getElementById('valGamma').textContent = Number(state.image.gammaValue).toFixed(2);
      document.getElementById('slTempK').value = state.image.colorTemperatureKelvin;
      document.getElementById('valTempK').textContent = state.image.colorTemperatureKelvin + 'K';
      document.getElementById('slPeakW').value = state.image.zonePeakWeight;
      document.getElementById('valPeakW').textContent = Number(state.image.zonePeakWeight).toFixed(2);
      document.getElementById('slShadow').value = state.image.shadowBoostStrength;
      document.getElementById('valShadow').textContent = Number(state.image.shadowBoostStrength).toFixed(2);
      document.getElementById('slBlackCut').value = state.image.blackCutoffThreshold;
      document.getElementById('valBlackCut').textContent = state.image.blackCutoffThreshold;
      document.getElementById('slNoise').value = state.image.noiseFloor;
      document.getElementById('valNoise').textContent = state.image.noiseFloor;
      document.getElementById('selSmoothAlgo').value = state.image.smoothingAlgorithm;
      document.getElementById('selBlackBeh').value = state.image.blackBehavior;
      document.getElementById('colBlackGlow').value = state.image.blackGlowHex || '#ffffff';
      document.getElementById('slBlackGlowBr').value = state.image.blackGlowBrightnessPercent;
      document.getElementById('valBlackGlowBr').textContent = state.image.blackGlowBrightnessPercent + '%';
      document.getElementById('slSmoothMs').value = state.image.smoothingSpeedMs;
      document.getElementById('valSmoothMs').textContent = state.image.smoothingSpeedMs + ' ms';
      document.getElementById('slSmooth').value = state.image.smoothingFactor;
      document.getElementById('valSmooth').textContent = Number(state.image.smoothingFactor).toFixed(2);
      document.getElementById('slAttack').value = state.image.motionAttackSpeed;
      document.getElementById('valAttack').textContent = Number(state.image.motionAttackSpeed).toFixed(2);
      document.getElementById('slDecay').value = state.image.motionDecaySpeed;
      document.getElementById('valDecay').textContent = Number(state.image.motionDecaySpeed).toFixed(2);
      document.getElementById('slColorSens').value = state.image.colorSensitivity;
      document.getElementById('valColorSens').textContent = Number(state.image.colorSensitivity).toFixed(2);
      document.getElementById('slMinFloor').value = state.image.minimumBrightnessFloor;
      document.getElementById('valMinFloor').textContent = state.image.minimumBrightnessFloor;
      document.getElementById('colWall').value = state.image.wallColorHex || '#ffffff';
      document.getElementById('slWallStr').value = Math.round((state.image.wallColorStrength || 0) * 100);
      document.getElementById('valWallStr').textContent = Math.round((state.image.wallColorStrength || 0) * 100) + '%';
      document.getElementById('slWallDist').value = Math.round((state.image.wallDistanceBlend || 0) * 100);
      document.getElementById('valWallDist').textContent = Math.round((state.image.wallDistanceBlend || 0) * 100) + '%';

      document.getElementById('chkNight').checked = state.night.enabled;
      document.getElementById('slNightStart').value = state.night.startHour;
      document.getElementById('valNightStart').textContent = String(state.night.startHour).padStart(2,'0') + ':00';
      document.getElementById('slNightEnd').value = state.night.endHour;
      document.getElementById('valNightEnd').textContent = String(state.night.endHour).padStart(2,'0') + ':00';
      document.getElementById('slNightBright').value = state.night.brightness;
      document.getElementById('valNightBright').textContent = state.night.brightness + '%';

      // Audio
      const sam = document.getElementById('selAudioMode');
      if (sam.options.length === 0) {
        sam.innerHTML = AUDIO_MODES.map((n, i) => `<option value="${i}">${n}</option>`).join('');
      }
      sam.value = state.audio.mode;
      document.getElementById('selAudioDir').value = state.audio.direction;
      document.getElementById('slAudioOff').value = state.audio.offset;
      document.getElementById('valAudioOff').textContent = state.audio.offset + '%';
      document.getElementById('slMacroReact').value = state.audio.macroReaction;
      document.getElementById('valMacroReact').textContent = state.audio.macroReaction + '%';
      document.getElementById('slMacroPunch').value = state.audio.macroPunch;
      document.getElementById('valMacroPunch').textContent = state.audio.macroPunch + '%';
      document.getElementById('slMacroBass').value = state.audio.macroBass;
      document.getElementById('valMacroBass').textContent = state.audio.macroBass + '%';
      document.getElementById('audioScenarios').innerHTML = (state.audioScenarios || [])
        .map(sc => `<button onclick="act({type:'applyAudioScenario', id:'${sc.id}'})">${sc.title}</button>`).join('');

      // Efekty
      document.getElementById('colStatic').value = state.staticColorHex || '#ffffff';
      document.getElementById('diyPresetsPanel').innerHTML = (state.diyPresets || [])
        .map(p => `<button onclick="act({type:'setDiyPreset', name:${JSON.stringify(p)}})">DIY: ${p}</button>`).join('');
      const swe = document.getElementById('selWledEffect');
      if (swe.options.length !== (state.wledEffects || []).length) {
        swe.innerHTML = (state.wledEffects || []).map((n, i) => `<option value="${i}">${n}</option>`).join('');
      }
      swe.value = state.wledEffectId || 0;
      renderLeds(state.leds);
    }

    setInterval(async () => {
      try {
        const r = await fetch('/api/live');
        const live = await r.json();
        document.getElementById('fpsPill').textContent = Math.round(live.fps || 0) + ' FPS';
        renderLeds(live.leds);
      } catch {}
    }, 150);

    if ('serviceWorker' in navigator) {
      navigator.serviceWorker.register('/sw.js').catch(() => {});
    }

    // Ochrona suwaków na ekranach dotykowych: pionowy scroll (góra-dół) cofa przypadkową
    // zmianę suwaka i nie wysyła żądania do serwera.
    document.querySelectorAll('input[type="range"]').forEach(sl => {
      let startVal = sl.value;
      let startX = 0, startY = 0;
      let verticalScroll = false;

      sl.addEventListener('touchstart', e => {
        if (e.touches.length !== 1) return;
        startVal = sl.value;
        startX = e.touches[0].clientX;
        startY = e.touches[0].clientY;
        verticalScroll = false;
      }, { passive: true });

      sl.addEventListener('touchmove', e => {
        if (e.touches.length !== 1) return;
        const dx = Math.abs(e.touches[0].clientX - startX);
        const dy = Math.abs(e.touches[0].clientY - startY);
        if (dy > 8 && dy > dx * 1.1) {
          verticalScroll = true;
          sl.value = startVal;
          sl.dispatchEvent(new Event('input'));
        }
      }, { passive: true });

      const origOnChange = sl.onchange;
      sl.onchange = function(ev) {
        if (verticalScroll) {
          sl.value = startVal;
          sl.dispatchEvent(new Event('input'));
          verticalScroll = false;
          return;
        }
        if (origOnChange) origOnChange.call(this, ev);
      };
    });

    loadState();
  </script>
</body>
</html>
""";

        private static byte[] CreateGradientIconPng(int size)
        {
            byte[] raw = new byte[size * (1 + size * 4)];
            int pad = size / 6;
            int stroke = Math.Max(8, size / 12);
            int innerPad = pad + stroke;
            for (int y = 0; y < size; y++)
            {
                int rowStart = y * (1 + size * 4);
                raw[rowStart] = 0;
                for (int x = 0; x < size; x++)
                {
                    bool inOuter = x >= pad && x < size - pad && y >= pad && y < size - pad;
                    bool inInner = x >= innerPad && x < size - innerPad && y >= innerPad && y < size - innerPad;
                    bool onBorder = inOuter && !inInner;

                    byte r = 13, g = 16, b = 23, a = 255;
                    if (onBorder)
                    {
                        double t = (x + y) / (double)(2 * size);
                        r = (byte)(59 + t * (236 - 59));
                        g = (byte)(130 + t * (72 - 130));
                        b = (byte)(246 + t * (153 - 246));
                    }
                    else if (inInner)
                    {
                        r = 22; g = 27; b = 38;
                    }

                    int px = rowStart + 1 + x * 4;
                    raw[px] = r;
                    raw[px + 1] = g;
                    raw[px + 2] = b;
                    raw[px + 3] = a;
                }
            }

            using var ms = new System.IO.MemoryStream();
            ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

            byte[] ihdr = new byte[13];
            WriteBigEndianInt(ihdr, 0, size);
            WriteBigEndianInt(ihdr, 4, size);
            ihdr[8] = 8; // bit depth
            ihdr[9] = 6; // RGBA
            WritePngChunk(ms, "IHDR", ihdr);

            byte[] compressed;
            using (var idatStream = new System.IO.MemoryStream())
            {
                using (var zlib = new System.IO.Compression.ZLibStream(idatStream, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                {
                    zlib.Write(raw, 0, raw.Length);
                }
                compressed = idatStream.ToArray();
            }
            WritePngChunk(ms, "IDAT", compressed);

            WritePngChunk(ms, "IEND", System.Array.Empty<byte>());
            return ms.ToArray();
        }

        private static void WriteBigEndianInt(byte[] buf, int offset, int val)
        {
            buf[offset] = (byte)((val >> 24) & 0xFF);
            buf[offset + 1] = (byte)((val >> 16) & 0xFF);
            buf[offset + 2] = (byte)((val >> 8) & 0xFF);
            buf[offset + 3] = (byte)(val & 0xFF);
        }

        private static void WritePngChunk(System.IO.Stream s, string type, byte[] data)
        {
            byte[] len = new byte[4];
            WriteBigEndianInt(len, 0, data.Length);
            s.Write(len, 0, 4);

            byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
            s.Write(typeBytes, 0, 4);
            if (data.Length > 0) s.Write(data, 0, data.Length);

            uint crc = 0xFFFFFFFFu;
            crc = UpdateCrc32(crc, typeBytes);
            crc = UpdateCrc32(crc, data);
            crc ^= 0xFFFFFFFFu;

            byte[] crcBytes = new byte[4];
            WriteBigEndianInt(crcBytes, 0, (int)crc);
            s.Write(crcBytes, 0, 4);
        }

        private static uint UpdateCrc32(uint crc, byte[] data)
        {
            foreach (byte b in data)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }
            }
            return crc;
        }
    }
}
