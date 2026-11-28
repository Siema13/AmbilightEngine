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
  <title>Ambilight Engine — Pilot</title>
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
      padding-bottom: 92px;
    }
    .topbar {
      position: sticky; top: 0; z-index: 20;
      background: rgba(13, 16, 23, 0.94); backdrop-filter: blur(12px);
      border-bottom: 1px solid var(--card-border);
      padding: 12px 14px 10px;
    }
    .row { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; }
    .title { font-weight: 700; font-size: 17px; display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .pill { font-size: 12px; padding: 4px 10px; border-radius: 999px; background: #1e293b; color: var(--muted); font-weight: 600; }
    .pill.on { background: rgba(34,197,94,0.18); color: #4ade80; }
    .pill.off { background: rgba(239,68,68,0.18); color: #f87171; }
    .led-strip {
      display: flex; height: 12px; border-radius: 6px; overflow: hidden;
      background: #090b10; margin-top: 10px; border: 1px solid var(--card-border);
    }
    .led-seg { flex: 1; min-width: 1px; }
    .container { max-width: 760px; margin: 0 auto; padding: 14px; display: flex; flex-direction: column; gap: 14px; }
    .card {
      background: var(--card); border: 1px solid var(--card-border);
      border-radius: 16px; padding: 16px; display: flex; flex-direction: column; gap: 12px;
    }
    .card h3 { margin: 0 0 2px; font-size: 14px; text-transform: uppercase; letter-spacing: 0.6px; color: #cbd5e1; }
    .grid2 { display: grid; grid-template-columns: repeat(2, 1fr); gap: 10px; }
    .grid3 { display: grid; grid-template-columns: repeat(3, 1fr); gap: 8px; }
    button {
      border: 1px solid var(--card-border); background: #1f2636; color: var(--text);
      padding: 12px 14px; min-height: 46px; border-radius: 12px; font-size: 14px; font-weight: 600;
      cursor: pointer; transition: transform 0.08s, background 0.15s;
    }
    button:active { transform: scale(0.97); }
    button.active { background: rgba(59,130,246,0.22); border-color: var(--accent); color: #93c5fd; }
    button.primary { background: var(--accent); border-color: var(--accent); color: #fff; }
    button.danger { background: rgba(239,68,68,0.2); border-color: rgba(239,68,68,0.5); color: #fca5a5; }
    .slider-wrap { display: flex; flex-direction: column; gap: 6px; padding: 4px 0; }
    .slider-head { display: flex; justify-content: space-between; align-items: center; font-size: 14px; font-weight: 500; }
    .slider-head b { color: #93c5fd; font-variant-numeric: tabular-nums; }
    input[type="range"] {
      width: 100%; height: 34px; margin: 0; accent-color: var(--accent);
      cursor: pointer; touch-action: pan-y;
    }
    select, input[type="text"], input[type="number"], input[type="password"] {
      width: 100%; min-height: 44px; padding: 10px 12px; border-radius: 10px;
      border: 1px solid var(--card-border); background: #0f131d; color: var(--text);
      font-size: 14px;
    }
    input[type="color"] {
      width: 100%; height: 48px; border-radius: 12px; border: 1px solid var(--card-border);
      background: #0f131d; padding: 4px; cursor: pointer;
    }
    .toggle {
      display: flex; align-items: center; justify-content: space-between; gap: 12px;
      min-height: 44px; padding: 4px 0; cursor: pointer;
    }
    .toggle input[type="checkbox"] {
      width: 24px; height: 24px; accent-color: var(--accent); cursor: pointer; flex-shrink: 0;
    }
    .hint { font-size: 12px; color: var(--muted); line-height: 1.4; }
    .chips { display: flex; flex-wrap: wrap; gap: 8px; }
    .chip { padding: 10px 14px; min-height: 42px; border-radius: 12px; font-size: 13px; background: #1e293b; border: 1px solid var(--card-border); color: var(--text); }
    .scene-row { display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 8px 10px; border-radius: 12px; background: #10141f; border: 1px solid var(--card-border); }
    .scene-row .name { font-weight: 600; flex: 1; }
    .nav {
      position: fixed; bottom: 0; left: 0; right: 0; z-index: 30;
      display: flex; background: rgba(16, 20, 29, 0.96); backdrop-filter: blur(12px);
      border-top: 1px solid var(--card-border); padding: 6px 4px;
    }
    .nav button {
      flex: 1; background: transparent; border: none; color: var(--muted);
      padding: 8px 2px; min-height: 50px; font-size: 11px; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 3px;
    }
    .nav button span { font-size: 18px; line-height: 1; }
    .nav button.active { color: #60a5fa; background: rgba(59,130,246,0.16); border-radius: 12px; }
    .tab { display: none; }
    .tab.active { display: flex; flex-direction: column; gap: 14px; }
    .toast {
      position: fixed; bottom: 80px; left: 50%; transform: translateX(-50%);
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
        <div class="hint">Wybierz główne źródło kolorów dla taśmy LED.</div>
        <div class="grid2" id="modeButtons">
          <button data-mode="VideoSync" onclick="act({type:'setMode', mode:'VideoSync'})">Ekran (Video Sync)</button>
          <button data-mode="StaticColor" onclick="act({type:'setMode', mode:'StaticColor'})">Stały kolor</button>
          <button data-mode="AudioReactive" onclick="act({type:'setMode', mode:'AudioReactive'})">Audio Reactive</button>
          <button data-mode="CustomEffects" onclick="act({type:'setMode', mode:'CustomEffects'})">Efekty C# / DIY</button>
          <button data-mode="WledEffects" onclick="act({type:'setMode', mode:'WledEffects'})">Efekty WLED</button>
        </div>
      </div>

      <div class="card">
        <h3>Jasność</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Jasność główna (Master)</span><b id="valMasterBright">100%</b></div>
          <input id="slMasterBright" type="range" min="0" max="100" oninput="valMasterBright.textContent=this.value+'%'" onchange="act({type:'setBrightness', value:+this.value})" />
          <div class="hint">Globalny mnożnik jasności dla Video Sync, stałego koloru, Audio i efektów WLED.</div>
        </div>
      </div>

      <div class="card">
        <h3>Zapisane Sceny i Profile</h3>
        <div class="hint">Jednym kliknięciem przywrócisz zapisany tryb, jasność i kolor lub zapiszesz obecne ustawienia jako nową scenę.</div>
        <div id="scenesPanel" class="chips"></div>
        <div style="display:flex;gap:8px;margin-top:4px;">
          <input id="inpSceneName" type="text" placeholder="Nazwa nowej sceny..." />
          <button class="primary" onclick="saveNewScene()" style="white-space:nowrap;">Zapisz</button>
        </div>
        <div id="scenesManagePanel" style="display:flex;flex-direction:column;gap:8px;margin-top:4px;"></div>
      </div>

      <div class="card">
        <h3>Aplikacja Android (.apk)</h3>
        <div class="hint">Pobierz instalator natywnego pilota na telefon bez używania flag Chrome.</div>
        <button onclick="window.location.href='/app.apk'" style="width:100%">Pobierz aplikację Android (.apk)</button>
      </div>
    </div>

    <!-- TAB 2: OBRAZ -->
    <div id="tab-image" class="tab">
      <div class="card">
        <h3>Szybkie tryby obrazu (1 klik)</h3>
        <div class="hint">Gotowe profile parametrów obrazu zoptymalizowane pod gry lub seanse filmowe.</div>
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
          <div class="hint">Ekran, z którego przechwytywane są kolory w trybie Video Sync.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Tryb HDR → SDR</span></div>
          <select id="selHdrMode" onchange="setImg({hdrToneMappingMode:+this.value})">
            <option value="0">Auto (wykryj HDR)</option>
            <option value="1">Wyłączony (SDR)</option>
            <option value="2">Wymuszony HDR</option>
          </select>
          <div class="hint">Zapobiega wyblakłym lub przepalonym kolorom podczas grania i oglądania w HDR.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Algorytm Tone Mappingu</span></div>
          <select id="selHdrAlgo" onchange="setImg({hdrToneMappingAlgorithm:+this.value})">
            <option value="0">ACES Filmic (kinowy)</option>
            <option value="1">Reinhard (naturalny)</option>
          </select>
          <div class="hint">ACES mocniej podbija kontrast, Reinhard daje bardziej miękkie przejścia.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Ekspozycja HDR</span><b id="valHdrExp">1.00</b></div>
          <input id="slHdrExp" type="range" min="0.5" max="3.0" step="0.05" oninput="valHdrExp.textContent=Number(this.value).toFixed(2)" onchange="setImg({hdrExposure:+this.value})" />
          <div class="hint">Korekta ogólnej jasności obrazu HDR przed mapowaniem kolorów na LED.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Maksymalny FPS przechwytywania</span></div>
          <select id="selMaxFps" onchange="setImg({captureMaxFps:+this.value})">
            <option value="30">30 FPS (oszczędny)</option>
            <option value="60">60 FPS (standard)</option>
            <option value="90">90 FPS</option>
            <option value="120">120 FPS (płynny)</option>
            <option value="0">Bez limitu (maks.)</option>
          </select>
          <div class="hint">Ogranicza częstotliwość odświeżania przechwytywania obrazu i zużycie GPU/CPU.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>GPU Downscaling</span></div>
          <select id="selGpuQuality" onchange="setImg({gpuDownscaleQuality:+this.value})">
            <option value="0">Wyłączony (CPU)</option>
            <option value="1">Wysoka (960×540)</option>
            <option value="2">Zbalansowana (640×360)</option>
            <option value="3">Ultra lekka (320×180)</option>
          </select>
          <div class="hint">Skalowanie klatki na karcie graficznej — zmniejsza obciążenie procesora i opóźnienia.</div>
        </div>
      </div>

      <div class="card">
        <h3>Strefy krawędzi i czarne pasy</h3>
        <label class="toggle">
          <span>Wykrywanie czarnych pasów (Letterbox)</span>
          <input id="chkBlackBars" type="checkbox" onchange="setImg({enableBlackBarDetection:this.checked})" />
        </label>
        <div class="hint">Automatycznie omija czarne pasy u góry i dołu w filmach 21:9, pobierając kolor głębiej z kadru.</div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Próg czerni pasów</span><b id="valBbThr">18</b></div>
          <input id="slBbThr" type="range" min="5" max="50" step="1" oninput="valBbThr.textContent=this.value" onchange="setImg({blackBarThreshold:+this.value})" />
          <div class="hint">Maksymalna jasność piksela uznawanego jeszcze za czarny pas filmowy.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Minimalny udział czarnych pasów</span><b id="valBbRatio">92%</b></div>
          <input id="slBbRatio" type="range" min="50" max="99" step="1" oninput="valBbRatio.textContent=this.value+'%'" onchange="setImg({blackBarMinRatio:(+this.value)/100})" />
          <div class="hint">Jaki procent szerokości linii musi być czarny, aby uznać ją za pas kinowy.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Głębokość próbkowania krawędzi</span><b id="valDepth">80 px</b></div>
          <input id="slDepth" type="range" min="20" max="260" step="5" oninput="valDepth.textContent=this.value+' px'" onchange="setImg({samplingDepth:+this.value})" />
          <div class="hint">Szerokość pasa przy krawędzi monitora, z którego uśredniane są kolory LED.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wtapianie krawędzi (Edge Feather)</span><b id="valEdgeFeather">2 px</b></div>
          <input id="slEdgeFeather" type="range" min="0" max="40" step="1" oninput="valEdgeFeather.textContent=this.value+' px'" onchange="setImg({edgeFeatherPixels:+this.value})" />
          <div class="hint">Nakładanie się sąsiednich stref LED dla płynniejszych przejść kolorów wzdłuż krawędzi.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Krok pomijania pikseli</span><b id="valSkip">4 px</b></div>
          <input id="slSkip" type="range" min="1" max="12" step="1" oninput="valSkip.textContent=this.value+' px'" onchange="setImg({pixelSkipStep:+this.value})" />
          <div class="hint">Wyższa wartość przyspiesza analizę obrazu (próbkuje co N-ty piksel).</div>
        </div>
      </div>

      <div class="card">
        <h3>Kolor, balans RGB i dynamika</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Nasycenie kolorów</span><b id="valSat">1.00×</b></div>
          <input id="slSat" type="range" min="0.2" max="2.5" step="0.05" oninput="valSat.textContent=Number(this.value).toFixed(2)+'×'" onchange="setImg({saturationBoost:+this.value})" />
          <div class="hint">Wzmacnia lub osłabia żywość barw na diodach względem ekranu.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Gamma</span><b id="valGamma">2.20</b></div>
          <input id="slGamma" type="range" min="1.0" max="3.5" step="0.05" oninput="valGamma.textContent=Number(this.value).toFixed(2)" onchange="setImg({gammaValue:+this.value})" />
          <div class="hint">Krzywa odpowiedzi jasności — wyższa gamma przyciemnia półtony i podbija kontrast.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Temperatura bieli</span><b id="valTempK">6500 K</b></div>
          <input id="slTempK" type="range" min="2700" max="9300" step="100" oninput="valTempK.textContent=this.value+' K'" onchange="setImg({colorTemperatureKelvin:+this.value})" />
          <div class="hint">Ciepły (2700–4500K) lub chłodny (7000–9300K) punkt bieli taśmy LED.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wzmocnienie kanału Czerwonego (R)</span><b id="valGainR">100%</b></div>
          <input id="slGainR" type="range" min="20" max="200" step="5" oninput="valGainR.textContent=this.value+'%'" onchange="setImg({channelGainR:(+this.value)/100})" />
          <div class="hint">Indywidualna korekta siły czerwonych diod.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wzmocnienie kanału Zielonego (G)</span><b id="valGainG">100%</b></div>
          <input id="slGainG" type="range" min="20" max="200" step="5" oninput="valGainG.textContent=this.value+'%'" onchange="setImg({channelGainG:(+this.value)/100})" />
          <div class="hint">Indywidualna korekta siły zielonych diod.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wzmocnienie kanału Niebieskiego (B)</span><b id="valGainB">100%</b></div>
          <input id="slGainB" type="range" min="20" max="200" step="5" oninput="valGainB.textContent=this.value+'%'" onchange="setImg({channelGainB:(+this.value)/100})" />
          <div class="hint">Indywidualna korekta siły niebieskich diod.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Dominacja szczytu strefy</span><b id="valPeakW">0.35</b></div>
          <input id="slPeakW" type="range" min="0" max="1" step="0.05" oninput="valPeakW.textContent=Number(this.value).toFixed(2)" onchange="setImg({zonePeakWeight:+this.value})" />
          <div class="hint">0 = pełna średnia strefy, 1 = przewaga najjaśniejszego punktu w strefie (efektowne rozbłyski).</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Podbicie ciemnych scen (Shadow Boost)</span><b id="valShadow">1.0×</b></div>
          <input id="slShadow" type="range" min="1.0" max="4.0" step="0.1" oninput="valShadow.textContent=Number(this.value).toFixed(1)+'×'" onchange="setImg({shadowBoostStrength:+this.value})" />
          <div class="hint">Rozjaśnia ciemne fragmenty obrazu, żeby ledy nie gasły całkowicie w mrocznych grach.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Próg odcięcia czerni</span><b id="valBlackCut">8</b></div>
          <input id="slBlackCut" type="range" min="0" max="40" step="1" oninput="valBlackCut.textContent=this.value" onchange="setImg({blackCutoffThreshold:+this.value})" />
          <div class="hint">Piksle ciemniejsze niż ten próg są traktowane jako czysta czerń (wyłączają LED).</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Próg szumu (Noise Floor)</span><b id="valNoise">0</b></div>
          <input id="slNoise" type="range" min="0" max="30" step="1" oninput="valNoise.textContent=this.value" onchange="setImg({noiseFloor:+this.value})" />
          <div class="hint">Ignoruje drobny szum kompresji wideo w ciemnych scenach, zapobiegając migotaniu diod.</div>
        </div>
      </div>

      <div class="card">
        <h3>Wygładzanie, reakcja i zachowanie przy czerni</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Algorytm wygładzania</span></div>
          <select id="selSmoothAlgo" onchange="setImg({smoothingAlgorithm:+this.value})">
            <option value="0">EMA (wykładnicze)</option>
            <option value="1">Liniowe (czasowe)</option>
          </select>
          <div class="hint">EMA reaguje naturalniej na nagłe zmiany, liniowe daje stałą prędkość przejść.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Zachowanie przy czarnym obrazie</span></div>
          <select id="selBlackBeh" onchange="setImg({blackBehavior:+this.value})">
            <option value="0">Wygaś diody (0%)</option>
            <option value="1">Delikatna łuna (Poświata)</option>
          </select>
          <div class="hint">Określa, czy przy całkowicie czarnym ekranie taśma gaśnie, czy utrzymuje subtelną poświatę.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Kolor łuny czerni</span></div>
          <input id="inpBlackGlowCol" type="color" onchange="setImg({blackGlowHex:this.value})" />
          <div class="hint">Barwa delikatnej poświaty, gdy wybrano tryb „Delikatna łuna”.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Jasność łuny czerni</span><b id="valBlackGlowBr">5%</b></div>
          <input id="slBlackGlowBr" type="range" min="1" max="30" step="1" oninput="valBlackGlowBr.textContent=this.value+'%'" onchange="setImg({blackGlowBrightnessPercent:+this.value})" />
          <div class="hint">Intensywność łuny (1–30%) podczas wyświetlania czarnych scen.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Czas wygładzania (Liniowe)</span><b id="valSmoothMs">120 ms</b></div>
          <input id="slSmoothMs" type="range" min="0" max="500" step="10" oninput="valSmoothMs.textContent=this.value+' ms'" onchange="setImg({smoothingSpeedMs:+this.value})" />
          <div class="hint">Czas przejścia między kolorami przy algorytmie liniowym.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Współczynnik EMA (0 = brak)</span><b id="valSmooth">0.50</b></div>
          <input id="slSmooth" type="range" min="0" max="0.95" step="0.02" oninput="valSmooth.textContent=Number(this.value).toFixed(2)" onchange="setImg({smoothingFactor:+this.value})" />
          <div class="hint">Wyższa wartość mocniej wygładza migotanie kosztem odrobiny opóźnienia.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wygładzanie fazowe</span><b id="valPhaseSmooth">25%</b></div>
          <input id="slPhaseSmooth" type="range" min="0" max="100" step="5" oninput="valPhaseSmooth.textContent=this.value+'%'" onchange="setImg({phaseSmoothingStrength:(+this.value)/100})" />
          <div class="hint">Stabilizuje drobne drgania odcieni między kolejnymi klatkami wideo.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Szybkość ataku (rozjaśnianie)</span><b id="valAttack">0.60</b></div>
          <input id="slAttack" type="range" min="0.1" max="1.0" step="0.05" oninput="valAttack.textContent=Number(this.value).toFixed(2)" onchange="setImg({motionAttackSpeed:+this.value})" />
          <div class="hint">Jak szybko diody reagują na nagłe rozbłyski i wzrost jasności.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Szybkość opadania (wygaszanie)</span><b id="valDecay">0.30</b></div>
          <input id="slDecay" type="range" min="0.05" max="1.0" step="0.05" oninput="valDecay.textContent=Number(this.value).toFixed(2)" onchange="setImg({motionDecaySpeed:+this.value})" />
          <div class="hint">Jak łagodnie gasną kolory po zniknięciu jasnego obiektu z ekranu.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Czułość na zmiany koloru</span><b id="valColorSens">1.00</b></div>
          <input id="slColorSens" type="range" min="0.4" max="2.5" step="0.05" oninput="valColorSens.textContent=Number(this.value).toFixed(2)" onchange="setImg({colorSensitivity:+this.value})" />
          <div class="hint">Mnożnik szybkości reakcji przy zmianie barwy bez zmiany jasności.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Minimalna jasność (podłoga)</span><b id="valMinFloor">0</b></div>
          <input id="slMinFloor" type="range" min="0" max="40" step="1" oninput="valMinFloor.textContent=this.value" onchange="setImg({minimumBrightnessFloor:+this.value})" />
          <div class="hint">Minimalny poziom świecenia utrzymywany podczas działania Video Sync.</div>
        </div>
      </div>

      <div class="card">
        <h3>Ściana i Watchdog niskiego FPS</h3>
        <label class="toggle">
          <span>Kompensacja koloru ściany</span>
          <input id="chkWallEnabled" type="checkbox" onchange="setImg({wallColorEnabled:this.checked})" />
        </label>
        <div class="hint">Neutralizuje odcień kolorowej ściany za monitorem, aby barwy LED były wierniejsze.</div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Kolor ściany</span></div>
          <input id="inpWallColor" type="color" onchange="setImg({wallColorHex:this.value, wallColorEnabled:true})" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Siła kompensacji ściany</span><b id="valWallStr">0%</b></div>
          <input id="slWallStr" type="range" min="0" max="100" oninput="valWallStr.textContent=this.value+'%'" onchange="setImg({wallColorStrength:(+this.value)/100})" />
          <div class="hint">Jak mocno program koryguje barwę światła względem koloru ściany.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Odległość od ściany (blending)</span><b id="valWallDist">0%</b></div>
          <input id="slWallDist" type="range" min="0" max="100" oninput="valWallDist.textContent=this.value+'%'" onchange="setImg({wallDistanceBlend:(+this.value)/100})" />
          <div class="hint">Rozmywa sąsiednie strefy LED — im dalej monitor stoi od ściany, tym wyższe ustawienie.</div>
        </div>

        <label class="toggle">
          <span>Watchdog niskiego FPS</span>
          <input id="chkWatchdog" type="checkbox" onchange="setImg({enableLowFpsWatchdog:this.checked})" />
        </label>
        <div class="hint">Chroni taśmę przed zawieszeniem na jednej klatce, gdy gra lub okno przestanie odświeżać obraz.</div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Akcja Watchdoga</span></div>
          <select id="selWatchdogAction" onchange="setImg({lowFpsWatchdogAction:+this.value})">
            <option value="0">Zatrzymaj ostatnią klatkę</option>
            <option value="1">Łagodnie wygaś taśmę</option>
          </select>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Próg czasu bez klatki</span><b id="valWatchdogMs">2000 ms</b></div>
          <input id="slWatchdogMs" type="range" min="500" max="10000" step="250" oninput="valWatchdogMs.textContent=this.value+' ms'" onchange="setImg({lowFpsWatchdogThresholdMs:+this.value})" />
          <div class="hint">Po ilu milisekundach bez nowej klatki uruchamia się akcja Watchdoga.</div>
        </div>

        <div class="grid2" style="margin-top:6px;">
          <button class="primary" onclick="act({type:'saveDefaultProfile'})">Zapisz jako domyślny</button>
          <button class="danger" onclick="if(confirm('Przywrócić domyślne ustawienia obrazu?')) act({type:'resetImageDefaults'})">Resetuj domyślne</button>
        </div>
      </div>

      <div class="card">
        <h3>Harmonogram nocny</h3>
        <label class="toggle">
          <span>Włącz automatyczny tryb nocny</span>
          <input id="chkNight" type="checkbox" onchange="setNight()" />
        </label>
        <div class="hint">W wyznaczonych godzinach automatycznie przyciemnia taśmę i ociepla biel, nie męcząc wzroku.</div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Godzina rozpoczęcia</span><b id="valNightStart">22:00</b></div>
          <input id="slNightStart" type="range" min="0" max="23" oninput="valNightStart.textContent=String(this.value).padStart(2,'0')+':00'" onchange="setNight()" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Godzina zakończenia</span><b id="valNightEnd">07:00</b></div>
          <input id="slNightEnd" type="range" min="0" max="23" oninput="valNightEnd.textContent=String(this.value).padStart(2,'0')+':00'" onchange="setNight()" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Jasność nocna</span><b id="valNightBright">35%</b></div>
          <input id="slNightBright" type="range" min="10" max="100" oninput="valNightBright.textContent=this.value+'%'" onchange="setNight()" />
        </div>
      </div>
    </div>

    <!-- TAB 3: AUDIO -->
    <div id="tab-audio" class="tab">
      <div class="card">
        <h3>Tryb i kierunek Audio Reactive</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wizualizacja audio</span></div>
          <select id="selAudioMode" onchange="act({type:'setAudioMode', mode:+this.value})"></select>
          <div class="hint">Algorytm animacji reagującej na dźwięk z systemu Windows.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Kierunek rozchodzenia</span></div>
          <select id="selAudioDir" onchange="act({type:'setAudioDirection', direction:+this.value})">
            <option value="0">Od środka na zewnątrz</option>
            <option value="1">Od lewej do prawej</option>
            <option value="2">Od prawej do lewej</option>
            <option value="3">Od krawędzi do środka</option>
          </select>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Przesunięcie na pasku</span><b id="valAudioOff">0%</b></div>
          <input id="slAudioOff" type="range" min="0" max="100" oninput="valAudioOff.textContent=this.value+'%'" onchange="act({type:'setAudioOffset', offset:+this.value})" />
          <div class="hint">Przesuwa punkt startowy efektu wzdłuż paska LED.</div>
        </div>
      </div>

      <div class="card">
        <h3>Scenariusze i palety (1 klik)</h3>
        <div class="hint">Gotowe profile pod muzykę klubową, gry, ambient lub kino.</div>
        <div id="audioScenarios" class="chips"></div>
        <div class="chips" style="margin-top:4px;">
          <button class="chip" onclick="act({type:'applyAudioPalette', palette:'Neon'})">Neon</button>
          <button class="chip" onclick="act({type:'applyAudioPalette', palette:'Fire'})">Ogień</button>
          <button class="chip" onclick="act({type:'applyAudioPalette', palette:'Ocean'})">Ocean</button>
          <button class="chip" onclick="act({type:'applyAudioPalette', palette:'Cyberpunk'})">Cyberpunk</button>
          <button class="chip" onclick="act({type:'applyAudioPalette', palette:'Emerald'})">Szmaragd</button>
        </div>
      </div>

      <div class="card">
        <h3>Makra i parametry Audio</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Reaktywność ogólna</span><b id="valMacroReact">50%</b></div>
          <input id="slMacroReact" type="range" min="0" max="100" oninput="valMacroReact.textContent=this.value+'%'" onchange="sendAudioMacro()" />
          <div class="hint">Balans między spokojnym płynięciem a żywą reakcją na głośność.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Uderzenie (Punch)</span><b id="valMacroPunch">50%</b></div>
          <input id="slMacroPunch" type="range" min="0" max="100" oninput="valMacroPunch.textContent=this.value+'%'" onchange="sendAudioMacro()" />
          <div class="hint">Siła impulsów świetlnych podczas uderzeń perkusji i bitów.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Skupienie na basie</span><b id="valMacroBass">50%</b></div>
          <input id="slMacroBass" type="range" min="0" max="100" oninput="valMacroBass.textContent=this.value+'%'" onchange="sendAudioMacro()" />
          <div class="hint">Jak bardzo efekt faworyzuje niskie tony kosztem środka i góry.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Czułość wejścia (Sensitivity)</span><b id="valAudioSens">1.00×</b></div>
          <input id="slAudioSens" type="range" min="0.2" max="4.0" step="0.05" oninput="valAudioSens.textContent=Number(this.value).toFixed(2)+'×'" onchange="sendAudioParams()" />
          <div class="hint">Zwiększ przy cichej muzyce, zmniejsz przy bardzo głośnym sygnale.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wygaszanie (Decay)</span><b id="valAudioDecay">0.90</b></div>
          <input id="slAudioDecay" type="range" min="0.50" max="0.99" step="0.01" oninput="valAudioDecay.textContent=Number(this.value).toFixed(2)" onchange="sendAudioParams()" />
          <div class="hint">Wyższa wartość wydłuża czas wygasania słupków i błysków po dźwięku.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Próg wykrywania beatu</span><b id="valAudioBeat">0.22</b></div>
          <input id="slAudioBeat" type="range" min="0.05" max="0.80" step="0.01" oninput="valAudioBeat.textContent=Number(this.value).toFixed(2)" onchange="sendAudioParams()" />
          <div class="hint">Niższy próg wyłapuje subtelniejsze uderzenia rytmu.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wzmocnienie Basów</span><b id="valBassGain">1.00×</b></div>
          <input id="slBassGain" type="range" min="0.2" max="3.0" step="0.05" oninput="valBassGain.textContent=Number(this.value).toFixed(2)+'×'" onchange="sendAudioParams()" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wzmocnienie Średnich</span><b id="valMidGain">1.00×</b></div>
          <input id="slMidGain" type="range" min="0.2" max="3.0" step="0.05" oninput="valMidGain.textContent=Number(this.value).toFixed(2)+'×'" onchange="sendAudioParams()" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Wzmocnienie Wysokich</span><b id="valTrebleGain">1.00×</b></div>
          <input id="slTrebleGain" type="range" min="0.2" max="3.0" step="0.05" oninput="valTrebleGain.textContent=Number(this.value).toFixed(2)+'×'" onchange="sendAudioParams()" />
        </div>
      </div>
    </div>

    <!-- TAB 4: KOLOR / FX -->
    <div id="tab-fx" class="tab">
      <div class="card">
        <h3>Stały kolor i biel</h3>
        <div class="hint">Wybierz dowolny odcień z palety lub szybki odcień bieli w Kelwinach.</div>
        <input id="colorPicker" type="color" onchange="act({type:'setStaticColor', hex:this.value})" />
        <div class="grid3">
          <button onclick="act({type:'setWhiteKelvin', kelvin:2700})">2700K Ciepła</button>
          <button onclick="act({type:'setWhiteKelvin', kelvin:4000})">4000K Neutralna</button>
          <button onclick="act({type:'setWhiteKelvin', kelvin:6500})">6500K Dzienna</button>
        </div>
      </div>

      <div class="card">
        <h3>Wbudowane efekty C# (60 FPS) i presety DIY</h3>
        <div class="hint">Płynne animacje generowane przez komputer i wysyłane przez DDP.</div>
        <div class="grid2">
          <button onclick="act({type:'setCustomEffect', builtin:0})">Kominek</button>
          <button onclick="act({type:'setCustomEffect', builtin:1})">Zorza polarna</button>
          <button onclick="act({type:'setCustomEffect', builtin:2})">Fala</button>
          <button onclick="act({type:'setCustomEffect', builtin:3})">Temp. / CPU</button>
        </div>
        <div id="diyPresets" class="chips"></div>
      </div>

      <div class="card">
        <h3>Efekty i Presety WLED</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Efekt WLED (FX)</span></div>
          <select id="selWledEffect" onchange="act({type:'setWledEffect', effectId:+this.value})"></select>
          <div class="hint">Wbudowane efekty procesora WLED (działają bezpośrednio na sterowniku).</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Prędkość efektu WLED</span><b id="valWledSpeed">128</b></div>
          <input id="slWledSpeed" type="range" min="0" max="255" step="1" oninput="valWledSpeed.textContent=this.value" onchange="sendWledParams()" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Intensywność efektu WLED</span><b id="valWledInt">128</b></div>
          <input id="slWledInt" type="range" min="0" max="255" step="1" oninput="valWledInt.textContent=this.value" onchange="sendWledParams()" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Jasność efektu WLED</span><b id="valWledBri">128</b></div>
          <input id="slWledBri" type="range" min="1" max="255" step="1" oninput="valWledBri.textContent=this.value" onchange="sendWledParams()" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Zapisany Preset / Playlista WLED</span></div>
          <select id="selWledPreset" onchange="if(this.value) act({type:'setWledPreset', presetId:+this.value})"></select>
          <div class="hint">Uruchamia gotowy preset lub playlistę zapisaną bezpośrednio w pamięci WLED.</div>
        </div>
        <button onclick="act({type:'refreshWledLists'})">Odśwież listy efektów i presetów z WLED</button>
      </div>
    </div>

    <!-- TAB 5: SYSTEM -->
    <div id="tab-system" class="tab">
      <div class="card">
        <h3>Sterownik WLED i Połączenie</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Adres IP kontrolera WLED</span></div>
          <input id="inpWledIp" type="text" placeholder="np. 192.168.1.38" />
          <div class="hint">Adres lokalny ESP32/WLED, do którego wysyłane są klatki DDP i polecenia JSON.</div>
        </div>
        <div class="grid2">
          <button class="primary" onclick="saveWledSettings()">Zapisz ustawienia WLED</button>
          <button onclick="act({type:'scanWledMdns'})">Szukaj WLED (mDNS)</button>
        </div>
        <div id="mdnsDevices" class="chips"></div>
      </div>

      <div class="card">
        <h3>Po wyjściu z aplikacji i bezczynność</h3>
        <div class="slider-wrap">
          <div class="slider-head"><span>Zachowanie taśmy przy zamknięciu programu</span></div>
          <select id="selShutdownBeh" onchange="updateShutdownVisibility(); saveWledSettings();">
            <option value="0">Wyłącz taśmę LED (czarny ekran)</option>
            <option value="1">Przywróć ostatni efekt WLED</option>
            <option value="2">Uruchom wybrany Preset / Playlistę WLED</option>
            <option value="3">Uruchom wybrany Efekt WLED</option>
          </select>
          <div class="hint">Decyduje, czy po wyłączeniu AmbilightEngine na PC taśma gaśnie, czy WLED przejmuje sterowanie.</div>
        </div>
        <div id="wrapShutdownPreset" class="slider-wrap">
          <div class="slider-head"><span>Preset WLED po wyjściu</span></div>
          <select id="selShutdownPreset" onchange="saveWledSettings()"></select>
        </div>
        <div id="wrapShutdownEffect" class="slider-wrap">
          <div class="slider-head"><span>Efekt WLED po wyjściu</span></div>
          <select id="selShutdownEffect" onchange="saveWledSettings()"></select>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Tryb bezczynności (wygaszacz)</span></div>
          <select id="selIdleMode" onchange="saveWledSettings()">
            <option value="0">Lounge Light</option>
            <option value="1">Ciepły Relaks</option>
            <option value="2">Kominek</option>
            <option value="3">Zorza Polarna</option>
            <option value="4">Fala</option>
            <option value="5">Wyłączony</option>
          </select>
          <div class="hint">Efekt uruchamiany automatycznie przy dłuższej nieaktywności przy komputerze.</div>
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Czas bezczynności</span><b id="valIdleMin">5 min</b></div>
          <input id="slIdleMin" type="range" min="1" max="60" step="1" oninput="valIdleMin.textContent=this.value+' min'" onchange="saveWledSettings()" />
        </div>
      </div>

      <div class="card">
        <h3>Home Assistant / MQTT <span id="mqttPill" class="pill">Rozłączony</span></h3>
        <label class="toggle">
          <span>Włącz integrację MQTT</span>
          <input id="chkMqttEnabled" type="checkbox" />
        </label>
        <div class="slider-wrap">
          <div class="slider-head"><span>Adres brokera MQTT</span></div>
          <input id="inpMqttHost" type="text" placeholder="127.0.0.1" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Port MQTT</span></div>
          <input id="inpMqttPort" type="number" min="1" max="65535" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Użytkownik MQTT</span></div>
          <input id="inpMqttUser" type="text" placeholder="(opcjonalnie)" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Hasło MQTT</span></div>
          <input id="inpMqttPass" type="password" placeholder="Pozostaw puste, aby nie zmieniać" />
        </div>
        <div class="slider-wrap">
          <div class="slider-head"><span>Prefiks tematu MQTT</span></div>
          <input id="inpMqttPrefix" type="text" placeholder="ambilight" />
        </div>
        <label class="toggle">
          <span>Home Assistant Auto-Discovery</span>
          <input id="chkMqttDisc" type="checkbox" />
        </label>
        <div class="slider-wrap">
          <div class="slider-head"><span>Prefiks Discovery</span></div>
          <input id="inpMqttDiscPrefix" type="text" placeholder="homeassistant" />
        </div>
        <button class="primary" onclick="saveMqttSettings()">Zapisz i połącz z brokerem MQTT</button>
      </div>

      <div class="card">
        <h3>Zachowanie aplikacji Windows</h3>
        <label class="toggle">
          <span>Uruchamiaj z systemem Windows</span>
          <input id="chkStartWin" type="checkbox" onchange="saveGeneralSettings()" />
        </label>
        <label class="toggle">
          <span>Startuj zminimalizowany do zasobnika (Tray)</span>
          <input id="chkStartTray" type="checkbox" onchange="saveGeneralSettings()" />
        </label>
        <label class="toggle">
          <span>Minimalizuj do zasobnika przy zamykaniu</span>
          <input id="chkCloseTray" type="checkbox" onchange="saveGeneralSettings()" />
        </label>
        <label class="toggle">
          <span>Powiadomienia ekranowe (OSD)</span>
          <input id="chkOsd" type="checkbox" onchange="saveGeneralSettings()" />
        </label>
        <label class="toggle">
          <span>Automatyczny start przechwytywania przy uruchomieniu</span>
          <input id="chkAutoAmb" type="checkbox" onchange="saveGeneralSettings()" />
        </label>
      </div>
    </div>
  </div>

  <div class="nav">
    <button class="active" onclick="openTab('pilot', this)"><span>🎛️</span>Pilot</button>
    <button onclick="openTab('image', this)"><span>🖼️</span>Obraz</button>
    <button onclick="openTab('audio', this)"><span>🎵</span>Audio</button>
    <button onclick="openTab('fx', this)"><span>🎨</span>Kolor / FX</button>
    <button onclick="openTab('system', this)"><span>⚙️</span>System</button>
  </div>

  <div id="toast" class="toast">Zastosowano</div>

  <script>
    if ('serviceWorker' in navigator) {
      navigator.serviceWorker.register('/sw.js').catch(() => {});
    }

    let state = null;
    const audioModes = [
      '0: VU Meter', '1: Spectrum Bar', '2: Beat Pulse', '3: Energy',
      '4: Wave', '5: Bass Strobe', '6: MultiColor Spectrum', '7: Bar',
      '8: Scroll', '9: Fade', '10: Blocks', '11: Wavelength'
    ];
    selAudioMode.innerHTML = audioModes.map((m, i) => `<option value="${i}">${m}</option>`).join('');

    function openTab(id, btn) {
      document.querySelectorAll('.tab').forEach(t => t.classList.remove('active'));
      document.querySelectorAll('.nav button').forEach(b => b.classList.remove('active'));
      document.getElementById('tab-' + id).classList.add('active');
      btn.classList.add('active');
    }

    function showToast(msg) {
      const t = document.getElementById('toast');
      t.textContent = msg;
      t.classList.add('show');
      setTimeout(() => t.classList.remove('show'), 1400);
    }

    async function act(payload, silent = false) {
      try {
        const res = await fetch('/api/action', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        state = await res.json();
        render(state);
        if (!silent) showToast('Zastosowano');
      } catch (e) {
        showToast('Błąd połączenia z PC');
      }
    }

    function setImg(patch) {
      act({ type: 'setImageSettings', ...patch });
    }

    function setNight() {
      act({
        type: 'setNightSchedule',
        enabled: chkNight.checked,
        startHour: +slNightStart.value,
        endHour: +slNightEnd.value,
        brightness: +slNightBright.value
      });
    }

    function sendAudioMacro() {
      act({
        type: 'setAudioMacro',
        reaction: +slMacroReact.value,
        punch: +slMacroPunch.value,
        bassFocus: +slMacroBass.value
      });
    }

    function sendAudioParams() {
      act({
        type: 'setAudioParams',
        sensitivity: +slAudioSens.value,
        decay: +slAudioDecay.value,
        beatThreshold: +slAudioBeat.value,
        bassGain: +slBassGain.value,
        midGain: +slMidGain.value,
        trebleGain: +slTrebleGain.value
      });
    }

    function sendWledParams() {
      act({
        type: 'setWledParams',
        speed: +slWledSpeed.value,
        intensity: +slWledInt.value,
        brightness: +slWledBri.value
      });
    }

    function saveNewScene() {
      const name = inpSceneName.value.trim();
      if (!name) { showToast('Podaj nazwę sceny'); return; }
      inpSceneName.value = '';
      act({ type: 'saveScene', name });
    }

    function updateShutdownVisibility() {
      const v = +selShutdownBeh.value;
      wrapShutdownPreset.style.display = v === 2 ? 'flex' : 'none';
      wrapShutdownEffect.style.display = v === 3 ? 'flex' : 'none';
    }

    function saveWledSettings() {
      act({
        type: 'setWledSettings',
        ip: inpWledIp.value.trim(),
        shutdownBehavior: +selShutdownBeh.value,
        shutdownPresetId: +(selShutdownPreset.value || 1),
        shutdownEffectId: +(selShutdownEffect.value || 0),
        idleMode: +selIdleMode.value,
        idleTimeoutMinutes: +slIdleMin.value
      });
    }

    function saveMqttSettings() {
      act({
        type: 'setMqttSettings',
        enabled: chkMqttEnabled.checked,
        host: inpMqttHost.value.trim(),
        port: +(inpMqttPort.value || 1883),
        username: inpMqttUser.value.trim(),
        password: inpMqttPass.value,
        topicPrefix: inpMqttPrefix.value.trim(),
        discoveryEnabled: chkMqttDisc.checked,
        discoveryPrefix: inpMqttDiscPrefix.value.trim()
      });
      inpMqttPass.value = '';
    }

    function saveGeneralSettings() {
      act({
        type: 'setGeneralSettings',
        startWithWindows: chkStartWin.checked,
        startMinimizedToTray: chkStartTray.checked,
        closeToTray: chkCloseTray.checked,
        osdEnabled: chkOsd.checked,
        autoStartAmbilight: chkAutoAmb.checked
      });
    }

    function renderLeds(leds) {
      if (!leds || !leds.length) { ledStrip.innerHTML = ''; return; }
      if (ledStrip.childElementCount !== leds.length) {
        ledStrip.innerHTML = leds.map(c => `<div class="led-seg" style="background:${c}"></div>`).join('');
      } else {
        const ch = ledStrip.children;
        for (let i = 0; i < leds.length; i++) ch[i].style.background = leds[i];
      }
    }

    function render(s) {
      if (!s) return;
      statusPill.textContent = s.isRunning ? (s.isBlackout ? 'Blackout' : 'Działa') : 'Zatrzymany';
      statusPill.className = 'pill ' + (s.isRunning ? 'on' : 'off');
      fpsPill.textContent = Math.round(s.fps || 0) + ' FPS';
      btnPower.textContent = s.isRunning ? 'Stop' : 'Start';
      btnPower.className = s.isRunning ? 'danger' : 'primary';
      btnBlackout.className = s.isBlackout ? 'active' : '';
      renderLeds(s.leds);

      document.querySelectorAll('#modeButtons button').forEach(b => {
        b.classList.toggle('active', b.dataset.mode === s.activeMode);
      });

      slMasterBright.value = s.masterBrightness;
      valMasterBright.textContent = s.masterBrightness + '%';
      colorPicker.value = s.staticColorHex || '#ffffff';

      scenesPanel.innerHTML = (s.scenes || []).map(sc =>
        `<button class="chip" onclick="act({type:'applyScene', id:'${sc.id}'})">${sc.name}</button>`
      ).join('');

      scenesManagePanel.innerHTML = (s.scenes || []).map(sc =>
        `<div class="scene-row">
          <span class="name">${sc.name}</span>
          <button onclick="act({type:'saveScene', id:'${sc.id}', name:'${sc.name.replace(/'/g, "\\'")}'})" style="min-height:36px;padding:6px 10px;font-size:12px;">Nadpisz</button>
          ${(s.scenes.length > 1) ? `<button class="danger" onclick="if(confirm('Usunąć scenę?')) act({type:'deleteScene', id:'${sc.id}'})" style="min-height:36px;padding:6px 10px;font-size:12px;">Usuń</button>` : ''}
        </div>`
      ).join('');

      if (s.monitors && selMonitor.options.length !== s.monitors.length) {
        selMonitor.innerHTML = s.monitors.map(m => `<option value="${m.id}">${m.label}</option>`).join('');
      }
      if (s.image) {
        const im = s.image;
        selMonitor.value = im.selectedMonitorDeviceId || '';
        selHdrMode.value = im.hdrToneMappingMode;
        selHdrAlgo.value = im.hdrToneMappingAlgorithm;
        slHdrExp.value = im.hdrExposure; valHdrExp.textContent = Number(im.hdrExposure).toFixed(2);
        chkBlackBars.checked = !!im.enableBlackBarDetection;
        slBbThr.value = im.blackBarThreshold; valBbThr.textContent = im.blackBarThreshold;
        slBbRatio.value = Math.round((im.blackBarMinRatio || 0.92) * 100); valBbRatio.textContent = slBbRatio.value + '%';
        selMaxFps.value = im.captureMaxFps;
        selGpuQuality.value = im.gpuDownscaleQuality;
        slDepth.value = im.samplingDepth; valDepth.textContent = im.samplingDepth + ' px';
        slEdgeFeather.value = im.edgeFeatherPixels; valEdgeFeather.textContent = im.edgeFeatherPixels + ' px';
        slSkip.value = im.pixelSkipStep; valSkip.textContent = im.pixelSkipStep + ' px';
        slSat.value = im.saturationBoost; valSat.textContent = Number(im.saturationBoost).toFixed(2) + '×';
        slGamma.value = im.gammaValue; valGamma.textContent = Number(im.gammaValue).toFixed(2);
        slTempK.value = im.colorTemperatureKelvin; valTempK.textContent = im.colorTemperatureKelvin + ' K';
        slGainR.value = Math.round((im.channelGainR || 1) * 100); valGainR.textContent = slGainR.value + '%';
        slGainG.value = Math.round((im.channelGainG || 1) * 100); valGainG.textContent = slGainG.value + '%';
        slGainB.value = Math.round((im.channelGainB || 1) * 100); valGainB.textContent = slGainB.value + '%';
        slPeakW.value = im.zonePeakWeight; valPeakW.textContent = Number(im.zonePeakWeight).toFixed(2);
        slShadow.value = im.shadowBoostStrength; valShadow.textContent = Number(im.shadowBoostStrength).toFixed(1) + '×';
        slBlackCut.value = im.blackCutoffThreshold; valBlackCut.textContent = im.blackCutoffThreshold;
        slNoise.value = im.noiseFloor; valNoise.textContent = im.noiseFloor;
        selSmoothAlgo.value = im.smoothingAlgorithm;
        selBlackBeh.value = im.blackBehavior;
        inpBlackGlowCol.value = im.blackGlowHex || '#0b0e14';
        slBlackGlowBr.value = im.blackGlowBrightnessPercent; valBlackGlowBr.textContent = im.blackGlowBrightnessPercent + '%';
        slSmoothMs.value = im.smoothingSpeedMs; valSmoothMs.textContent = im.smoothingSpeedMs + ' ms';
        slSmooth.value = im.smoothingFactor; valSmooth.textContent = Number(im.smoothingFactor).toFixed(2);
        slPhaseSmooth.value = Math.round((im.phaseSmoothingStrength || 0) * 100); valPhaseSmooth.textContent = slPhaseSmooth.value + '%';
        slAttack.value = im.motionAttackSpeed; valAttack.textContent = Number(im.motionAttackSpeed).toFixed(2);
        slDecay.value = im.motionDecaySpeed; valDecay.textContent = Number(im.motionDecaySpeed).toFixed(2);
        slColorSens.value = im.colorSensitivity; valColorSens.textContent = Number(im.colorSensitivity).toFixed(2);
        slMinFloor.value = im.minimumBrightnessFloor; valMinFloor.textContent = im.minimumBrightnessFloor;
        chkWallEnabled.checked = !!im.wallColorEnabled;
        inpWallColor.value = im.wallColorHex || '#ffffff';
        slWallStr.value = Math.round((im.wallColorStrength || 0) * 100); valWallStr.textContent = slWallStr.value + '%';
        slWallDist.value = Math.round((im.wallDistanceBlend || 0) * 100); valWallDist.textContent = slWallDist.value + '%';
        chkWatchdog.checked = !!im.enableLowFpsWatchdog;
        selWatchdogAction.value = im.lowFpsWatchdogAction;
        slWatchdogMs.value = im.lowFpsWatchdogThresholdMs; valWatchdogMs.textContent = im.lowFpsWatchdogThresholdMs + ' ms';
      }

      if (s.night) {
        chkNight.checked = !!s.night.enabled;
        slNightStart.value = s.night.startHour; valNightStart.textContent = String(s.night.startHour).padStart(2, '0') + ':00';
        slNightEnd.value = s.night.endHour; valNightEnd.textContent = String(s.night.endHour).padStart(2, '0') + ':00';
        slNightBright.value = s.night.brightness; valNightBright.textContent = s.night.brightness + '%';
      }

      if (s.audio) {
        selAudioMode.value = s.audio.mode;
        selAudioDir.value = s.audio.direction;
        slAudioOff.value = s.audio.offset; valAudioOff.textContent = s.audio.offset + '%';
        slMacroReact.value = s.audio.macroReaction; valMacroReact.textContent = s.audio.macroReaction + '%';
        slMacroPunch.value = s.audio.macroPunch; valMacroPunch.textContent = s.audio.macroPunch + '%';
        slMacroBass.value = s.audio.macroBass; valMacroBass.textContent = s.audio.macroBass + '%';
        slAudioSens.value = s.audio.sensitivity; valAudioSens.textContent = Number(s.audio.sensitivity).toFixed(2) + '×';
        slAudioDecay.value = s.audio.decay; valAudioDecay.textContent = Number(s.audio.decay).toFixed(2);
        slAudioBeat.value = s.audio.beatThreshold; valAudioBeat.textContent = Number(s.audio.beatThreshold).toFixed(2);
        slBassGain.value = s.audio.bassGain; valBassGain.textContent = Number(s.audio.bassGain).toFixed(2) + '×';
        slMidGain.value = s.audio.midGain; valMidGain.textContent = Number(s.audio.midGain).toFixed(2) + '×';
        slTrebleGain.value = s.audio.trebleGain; valTrebleGain.textContent = Number(s.audio.trebleGain).toFixed(2) + '×';
      }

      if (s.audioScenarios && audioScenarios.childElementCount === 0) {
        audioScenarios.innerHTML = s.audioScenarios.map(sc =>
          `<button class="chip" onclick="act({type:'applyAudioScenario', id:'${sc.id}'})">${sc.title}</button>`
        ).join('');
      }

      if (s.diyPresets) {
        diyPresets.innerHTML = s.diyPresets.map(p =>
          `<button class="chip" onclick="act({type:'setDiyPreset', name:'${p.replace(/'/g, "\\'")}'})">${p}</button>`
        ).join('');
      }

      if (s.wledEffects && (selWledEffect.options.length !== s.wledEffects.length || selShutdownEffect.options.length !== s.wledEffects.length)) {
        const effHtml = s.wledEffects.map((e, i) => `<option value="${i}">${i}: ${e}</option>`).join('');
        selWledEffect.innerHTML = effHtml;
        selShutdownEffect.innerHTML = effHtml;
      }
      selWledEffect.value = s.wledEffectId || 0;

      if (s.wledParams) {
        slWledSpeed.value = s.wledParams.speed; valWledSpeed.textContent = s.wledParams.speed;
        slWledInt.value = s.wledParams.intensity; valWledInt.textContent = s.wledParams.intensity;
        slWledBri.value = s.wledParams.brightness; valWledBri.textContent = s.wledParams.brightness;
      }

      if (s.wledPresets) {
        const prHtml = '<option value="">— Wybierz preset WLED —</option>' + s.wledPresets.map(p => `<option value="${p.id}">${p.name}</option>`).join('');
        if (selWledPreset.innerHTML !== prHtml) selWledPreset.innerHTML = prHtml;
        if (s.wledParams && s.wledParams.activePresetId) selWledPreset.value = s.wledParams.activePresetId;
        const sdPrHtml = s.wledPresets.map(p => `<option value="${p.id}">${p.name}</option>`).join('') || '<option value="1">Preset 1</option>';
        if (selShutdownPreset.innerHTML !== sdPrHtml) selShutdownPreset.innerHTML = sdPrHtml;
      }

      if (s.wled) {
        if (document.activeElement !== inpWledIp) inpWledIp.value = s.wled.ip || '';
        selShutdownBeh.value = s.wled.shutdownBehavior;
        if (s.wled.shutdownPresetId) selShutdownPreset.value = s.wled.shutdownPresetId;
        selShutdownEffect.value = s.wled.shutdownEffectId;
        selIdleMode.value = s.wled.idleMode;
        slIdleMin.value = s.wled.idleTimeoutMinutes; valIdleMin.textContent = s.wled.idleTimeoutMinutes + ' min';
        updateShutdownVisibility();
      }

      mdnsDevices.innerHTML = (s.wledDevices || []).map(d =>
        `<button class="chip" onclick="inpWledIp.value='${d.ip}';saveWledSettings();">${d.name} (${d.ip})</button>`
      ).join('');

      if (s.mqtt) {
        chkMqttEnabled.checked = !!s.mqtt.enabled;
        if (document.activeElement !== inpMqttHost) inpMqttHost.value = s.mqtt.host || '';
        if (document.activeElement !== inpMqttPort) inpMqttPort.value = s.mqtt.port || 1883;
        if (document.activeElement !== inpMqttUser) inpMqttUser.value = s.mqtt.username || '';
        if (document.activeElement !== inpMqttPrefix) inpMqttPrefix.value = s.mqtt.topicPrefix || 'ambilight';
        chkMqttDisc.checked = !!s.mqtt.discoveryEnabled;
        if (document.activeElement !== inpMqttDiscPrefix) inpMqttDiscPrefix.value = s.mqtt.discoveryPrefix || 'homeassistant';
        mqttPill.textContent = s.mqtt.isConnected ? 'Połączony' : 'Rozłączony';
        mqttPill.className = 'pill ' + (s.mqtt.isConnected ? 'on' : 'off');
      }

      if (s.general) {
        chkStartWin.checked = !!s.general.startWithWindows;
        chkStartTray.checked = !!s.general.startMinimizedToTray;
        chkCloseTray.checked = !!s.general.closeToTray;
        chkOsd.checked = !!s.general.osdEnabled;
        chkAutoAmb.checked = !!s.general.autoStartAmbilight;
      }
    }

    async function loadState() {
      try {
        const res = await fetch('/api/state');
        state = await res.json();
        render(state);
      } catch {}
    }

    setInterval(async () => {
      try {
        const res = await fetch('/api/live');
        const live = await res.json();
        statusPill.textContent = live.isRunning ? (live.isBlackout ? 'Blackout' : 'Działa') : 'Zatrzymany';
        statusPill.className = 'pill ' + (live.isRunning ? 'on' : 'off');
        fpsPill.textContent = Math.round(live.fps || 0) + ' FPS';
        renderLeds(live.leds);
      } catch {}
    }, 500);

    document.querySelectorAll('input[type="range"]').forEach(sl => {
      let startX = 0, startY = 0, startVal = sl.value, verticalScroll = false;

      sl.addEventListener('touchstart', e => {
        if (e.touches.length !== 1) return;
        startX = e.touches[0].clientX;
        startY = e.touches[0].clientY;
        startVal = sl.value;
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
                raw[rowStart] = 0; // filter None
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
