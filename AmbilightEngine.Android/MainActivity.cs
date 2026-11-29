using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Webkit;
using Android.Widget;

namespace AmbilightEngine.Android;

[Activity(
    Label = "Ambilight Engine",
    Icon = "@drawable/appicon",
    MainLauncher = true,
    Theme = "@android:style/Theme.Material.NoActionBar",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize)]
public sealed class MainActivity : Activity
{
    private const string PrefsName = "ambilight_prefs";
    private const string PrefUrlKey = "server_url";
    private const string DefaultUrl = "http://192.168.1.24:8765";

    private WebView? webView;
    private LinearLayout? setupOverlay;
    private EditText? urlInput;
    private TextView? statusText;
    private bool pageLoaded;
    private int loadAttemptId;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
            Window?.SetStatusBarColor(Color.ParseColor("#0d1017"));
            Window?.SetNavigationBarColor(Color.ParseColor("#10141d"));
        }

        var root = new FrameLayout(this)
        {
            LayoutParameters = new ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent)
        };
        root.SetBackgroundColor(Color.ParseColor("#0d1017"));
        root.SetOnApplyWindowInsetsListener(new SystemBarsInsetsListener());

        webView = new WebView(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent)
        };
        webView.SetBackgroundColor(Color.ParseColor("#0d1017"));
        webView.Settings.JavaScriptEnabled = true;
        webView.Settings.DomStorageEnabled = true;
        webView.Settings.DatabaseEnabled = true;
        webView.Settings.CacheMode = CacheModes.NoCache;
        webView.Settings.MixedContentMode = MixedContentHandling.AlwaysAllow;
        webView.ClearCache(true);
        webView.SetWebChromeClient(new WebChromeClient());
        webView.SetWebViewClient(new AmbilightWebViewClient(
            onLoaded: () =>
            {
                pageLoaded = true;
                ShowSetupOverlay(false);
            },
            onError: msg =>
            {
                pageLoaded = false;
                ShowSetupOverlay(true, msg);
            }));

        // Dyskretny przycisk zmiany IP w prawym górnym rogu
        var changeIpBtn = new Button(this)
        {
            Text = "IP",
            TextSize = 11f,
            Alpha = 0.65f
        };
        changeIpBtn.SetTextColor(Color.White);
        changeIpBtn.SetBackgroundColor(Color.ParseColor("#1e293b"));
        var btnLp = new FrameLayout.LayoutParams(110, 76)
        {
            Gravity = GravityFlags.Bottom | GravityFlags.End,
            BottomMargin = 160,
            RightMargin = 16
        };
        changeIpBtn.Click += (_, _) => ShowSetupOverlay(true);

        setupOverlay = BuildSetupOverlay();

        root.AddView(webView);
        root.AddView(changeIpBtn, btnLp);
        root.AddView(setupOverlay);
        SetContentView(root);
        root.RequestApplyInsets();

        ISharedPreferences prefs = GetSharedPreferences(PrefsName, FileCreationMode.Private)!;
        string savedUrl = prefs.GetString(PrefUrlKey, DefaultUrl) ?? DefaultUrl;
        urlInput!.Text = savedUrl;

        ConnectToUrl(savedUrl);
    }

    private LinearLayout BuildSetupOverlay()
    {
        var layout = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent)
        };
        layout.SetGravity(GravityFlags.Center);
        layout.SetBackgroundColor(Color.ParseColor("#0d1017"));
        layout.SetPadding(60, 60, 60, 60);

        var title = new TextView(this)
        {
            Text = "Ambilight Engine",
            TextSize = 24f,
            Gravity = GravityFlags.Center
        };
        title.SetTextColor(Color.White);

        var sub = new TextView(this)
        {
            Text = "Wpisz adres serwera Web z komputera (np. http://192.168.1.24:8765):",
            TextSize = 14f,
            Gravity = GravityFlags.Center
        };
        sub.SetTextColor(Color.ParseColor("#94a3b8"));
        sub.SetPadding(0, 20, 0, 32);

        urlInput = new EditText(this)
        {
            Text = DefaultUrl,
            TextSize = 16f,
            InputType = global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationUri
        };
        urlInput.SetTextColor(Color.White);
        urlInput.SetBackgroundColor(Color.ParseColor("#161b26"));
        urlInput.SetPadding(28, 28, 28, 28);

        var connectBtn = new Button(this)
        {
            Text = "Połącz z Ambilight Engine",
            TextSize = 15f
        };
        connectBtn.SetTextColor(Color.White);
        connectBtn.SetBackgroundColor(Color.ParseColor("#3b82f6"));
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = 32
        };
        connectBtn.LayoutParameters = lp;
        connectBtn.Click += (_, _) => ConnectToUrl(urlInput.Text ?? DefaultUrl);

        statusText = new TextView(this)
        {
            Text = string.Empty,
            TextSize = 13f,
            Gravity = GravityFlags.Center
        };
        statusText.SetTextColor(Color.ParseColor("#f87171"));
        statusText.SetPadding(0, 24, 0, 0);

        layout.AddView(title);
        layout.AddView(sub);
        layout.AddView(urlInput);
        layout.AddView(connectBtn);
        layout.AddView(statusText);
        layout.Visibility = ViewStates.Gone;
        return layout;
    }

    private void ConnectToUrl(string rawUrl)
    {
        string url = rawUrl.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "http://" + url;
        }

        ISharedPreferences prefs = GetSharedPreferences(PrefsName, FileCreationMode.Private)!;
        prefs.Edit()!.PutString(PrefUrlKey, url)!.Apply();

        pageLoaded = false;
        int attempt = ++loadAttemptId;
        ShowSetupOverlay(false);
        webView?.LoadUrl(url);

        new Handler(Looper.MainLooper!).PostDelayed(() =>
        {
            if (attempt == loadAttemptId && !pageLoaded)
            {
                ShowSetupOverlay(true, $"Brak odpowiedzi z {url}. Upewnij się, że Ambilight Engine działa na PC.");
            }
        }, 4500);
    }

    private void ShowSetupOverlay(bool show, string? message = null)
    {
        if (setupOverlay is null) return;
        RunOnUiThread(() =>
        {
            if (statusText is not null && message is not null)
            {
                statusText.Text = message;
            }
            setupOverlay.Visibility = show ? ViewStates.Visible : ViewStates.Gone;
        });
    }

#pragma warning disable CS0809, CA1422
    [Obsolete("Deprecated in API 33")]
    public override void OnBackPressed()
    {
        if (setupOverlay?.Visibility == ViewStates.Visible)
        {
            ShowSetupOverlay(false);
            return;
        }
        if (webView is not null && webView.CanGoBack())
        {
            webView.GoBack();
            return;
        }
        base.OnBackPressed();
    }
#pragma warning restore CS0809, CA1422

    private sealed class SystemBarsInsetsListener : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View? v, WindowInsets? insets)
        {
            if (v is not null && insets is not null)
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(30))
                {
                    var sysBars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
                    v.SetPadding(sysBars.Left, sysBars.Top, sysBars.Right, sysBars.Bottom);
                }
                else
                {
#pragma warning disable CA1422
                    v.SetPadding(
                        insets.SystemWindowInsetLeft,
                        insets.SystemWindowInsetTop,
                        insets.SystemWindowInsetRight,
                        insets.SystemWindowInsetBottom);
#pragma warning restore CA1422
                }
            }
            return insets!;
        }
    }

    private sealed class AmbilightWebViewClient : WebViewClient
    {
        private readonly Action onLoaded;
        private readonly Action<string> onError;

        public AmbilightWebViewClient(Action onLoaded, Action<string> onError)
        {
            this.onLoaded = onLoaded;
            this.onError = onError;
        }

        public override void OnPageFinished(WebView? view, string? url)
        {
            base.OnPageFinished(view, url);
            if (!string.IsNullOrEmpty(url) && !url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase))
            {
                onLoaded();
            }
        }

        public override void OnReceivedError(WebView? view, IWebResourceRequest? request, WebResourceError? error)
        {
            if (request?.IsForMainFrame == true)
            {
                string desc = error?.Description ?? "Błąd połączenia";
                onError($"Nie można połączyć z serwerem ({desc}).");
            }
        }
    }
}
