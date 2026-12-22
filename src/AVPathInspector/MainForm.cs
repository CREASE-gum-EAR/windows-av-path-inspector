using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using AVPathInspector.Collectors;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AVPathInspector;

/// <summary>
/// Hosts the diagram page in WebView2 and streams data to it:
///   snapshot  - everything, on start and when the page asks for a refresh
///   audio     - endpoints + sessions + camera activity, every 2 s (follows plug/unplug, spatial toggles, new apps)
///   meters    - per-channel peaks for every endpoint and app session, 20x per second
/// The page sends back {type:"refresh"} and {type:"pause", value:bool}.
/// </summary>
internal sealed class MainForm : Form
{
    const int MeterIntervalMs = 50;
    const int AudioIntervalMs = 2000;

    static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    readonly System.Windows.Forms.Timer _meterTimer = new() { Interval = MeterIntervalMs };
    readonly System.Windows.Forms.Timer _audioTimer = new() { Interval = AudioIntervalMs };
    AudioCollector? _audio;
    CameraCollector? _camera;
    bool _pageReady, _paused, _snapshotBusy;
    string? _audioError;

    public MainForm()
    {
        Text = "Windows A/V Path Inspector";
        Width = 1640;
        Height = 1020;
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
        Load += async (_, _) => await InitAsync();
        FormClosed += (_, _) => { _meterTimer.Stop(); _audioTimer.Stop(); _audio?.Dispose(); _camera?.Dispose(); };
        _meterTimer.Tick += (_, _) => PushMeters();
        _audioTimer.Tick += (_, _) => PushAudio();
    }

    async Task InitAsync()
    {
        try
        {
            var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AVPathInspector", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "WebView2 couldn't start. Install the Microsoft Edge WebView2 Runtime and try again.\n\n" + ex.Message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }

        var core = _web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.AreDevToolsEnabled = true;            // F12 is handy when diagnosing the page itself
        core.WebMessageReceived += OnWebMessage;
        core.NavigationStarting += (_, e) =>
        {
            if (IsExternal(e.Uri)) { e.Cancel = true; OpenExternal(e.Uri); }
        };
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenExternal(e.Uri); };
        core.NavigationCompleted += async (_, _) =>
        {
            if (_pageReady) return;
            _pageReady = true;
            await SendSnapshotAsync(fullRefresh: false);
            _meterTimer.Start();
            _audioTimer.Start();
        };

        try { _audio = new AudioCollector(); }
        catch (Exception ex) { _audioError = "Core Audio unavailable: " + ex.Message; }
        _camera = new CameraCollector();                        // never throws; see its Error

        core.NavigateToString(LoadPage());
    }

    static string LoadPage()
    {
        using var s = typeof(MainForm).Assembly.GetManifestResourceStream("index.html")
                      ?? throw new InvalidOperationException("index.html resource missing");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    static bool IsExternal(string uri) =>
        uri.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) ||
        uri.StartsWith("http:", StringComparison.OrdinalIgnoreCase) ||
        uri.StartsWith("https:", StringComparison.OrdinalIgnoreCase);

    static void OpenExternal(string uri)
    {
        if (!IsExternal(uri)) return;
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
    }

    void Post(object message)
    {
        if (!_pageReady || _web.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json)); }
        catch (Exception ex) { Debug.WriteLine("Post failed: " + ex.Message); }
    }

    async Task SendSnapshotAsync(bool fullRefresh)
    {
        if (_snapshotBusy) return;
        _snapshotBusy = true;
        try
        {
            var warnings = new List<string>();
            var sysWarnings = new List<string>();               // filled on a worker thread; merged below
            if (_audioError != null) warnings.Add(_audioError);
            if (_camera?.Error != null) warnings.Add(_camera.Error);
            var sysTask = Task.Run(() => SystemCollector.Collect(sysWarnings));

            if (fullRefresh) _audio?.ClearProbeCache();
            var endpoints = ReadEndpoints(warnings);            // UI (STA) thread
            var displays = DisplayCollector.Collect(warnings);
            var sys = await sysTask;
            warnings.AddRange(sysWarnings);

            if (sys["meta"] is Dictionary<string, object?> meta) meta["nativeOk"] = _audio != null;
            var data = new Dictionary<string, object?>(sys)
            {
                ["endpoints"] = endpoints,
                ["displays"] = displays,
                ["cameraActivity"] = _camera?.Snapshot() ?? new(),
                ["warnings"] = warnings,
            };
            Post(new { type = "snapshot", data });
        }
        finally { _snapshotBusy = false; }
    }

    List<Dictionary<string, object?>> ReadEndpoints(List<string>? warnings)
    {
        if (_audio == null) return new();
        try { return _audio.Snapshot(warnings); }
        catch (Exception ex) { warnings?.Add("Endpoint enumeration failed: " + ex.Message); return new(); }
    }

    void PushAudio()
    {
        if (_paused || _snapshotBusy || _audio == null) return;
        Post(new { type = "audio", endpoints = ReadEndpoints(null), processes = SystemCollector.Processes(), cameraActivity = _camera?.Snapshot() });
    }

    void PushMeters()
    {
        if (_paused || _snapshotBusy || _audio == null) return;
        Dictionary<string, double[]> m;
        try { m = _audio.ReadMeters(); } catch { return; }
        Post(new { type = "meters", m });
    }

    async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            switch (root.GetProperty("type").GetString())
            {
                case "refresh":
                    await SendSnapshotAsync(fullRefresh: true);
                    break;
                case "pause":
                    _paused = root.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.True;
                    break;
            }
        }
        catch (Exception ex) { Debug.WriteLine("Bad web message: " + ex.Message); }
    }
}
