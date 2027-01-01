using System.Diagnostics;
using System.Numerics;
using Markt.App.Controls;
using Markt.Core;
using Markt.PotPlayer;
using Markt.Trakt;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Markt.App;

/// <summary>
/// The Markt window: two floating glass panels over acrylic (navigation on the left, the page on the right), in the style of
/// the Windows 11 Settings app. It only displays what the engine in Markt.Core reports and edits the saved settings.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly string[] KnownExtensions = { ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".mpg", ".mpeg", ".ts", ".webm" };

    private readonly DispatcherQueue _ui;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<string> _log = new();
    private readonly List<string> _folders = new();
    private readonly JsonSettingsStore _store = new();
    private readonly MinSizeHook _minSize;
    private MarktSettings _settings;
    private MarktHost? _host;
    private readonly bool _startedInTray;   // started by the launcher: hidden until the person opens it
    private bool _loading = true;   // true while controls are being filled in, so that does not count as the user changing them
    private TrayIcon? _tray;
    private readonly Updater _updater = new();
    private enum UpdateStep { Check, Install, Releases }
    private UpdateStep _updateStep = UpdateStep.Check;
    private bool _updateBusy;
    private IdentifyCoordinator? _identify;
    private OfflineConfirmCoordinator? _offlineConfirm;
    private ToastWindow? _toast;
    private TrayState _trayState = TrayState.Gray;
    private string? _trayMedia;
    private bool _exiting;                  // really quitting (otherwise closing the window only hides it)
    private bool _hintedTray;               // the "still running in the tray" hint is shown once per run
    private string? _avatarFile;            // the saved profile picture, for the big pop-up
    private bool _guideActive;              // the first-run guide is pointing at something
    private TraktSettings? _trakt;          // the saved Trakt settings (null until the Client ID has been entered)
    private CancellationTokenSource? _hostCts;
    private Task? _hostTask;
    private bool _connecting;               // a (re)connect is in progress
    private bool _openedConnectionOnce;     // the first failed start takes the person to the Connection page
    private bool _loadingConnection;
    private bool _loadingIntegration;
    private CancellationTokenSource? _artCts;
    private MediaIdentity? _artFor; // whose artwork is shown (or being loaded) right now

    public MainWindow(bool startHidden = false)
    {
        _startedInTray = startHidden;
        InitializeComponent();
        _ui = DispatcherQueue.GetForCurrentThread();
        Title = "Markt";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTheme.Register(this);
        ApplyAppIcon();
        SetStartSize();
        _minSize = new MinSizeHook(WinRT.Interop.WindowNative.GetWindowHandle(this), 760, 560);   // below this the pages stop being readable

        _settings = _store.Load() with { ShowArtwork = true };   // posters and the profile picture are always on
        AppTheme.Set(_settings.Theme);
        VersionText.Text = "Version " + AppInfo.Version;
        ShowUpdateIdle();
        _ = AutoCheckForUpdatesAsync();
        BuildDonationList();
        GitHubButton.IsEnabled = AppInfo.RepositoryUrl.Length > 0;
        ToolTipService.SetToolTip(GitHubButton, AppInfo.RepositoryUrl.Length > 0 ? AppInfo.RepositoryUrl : "Available once the project is published");
        ApplySettingsToUi();
        ApplyWindowLock(resizeToLockedSize: true);
        SyncOpenWith();     // keeps the Open with entries (and PotPlayer's icons) matching the start mode and this machine
        FirstRunStartMode();   // the default (the helper) is switched on silently, once, unless the person already chose
        EnsureHelper();        // opened Markt while the helper is not running: start it again
        LoadConnectionUi();
        Nav.SelectedItem = NavDashboard;
        PageDashboard.SizeChanged += (_, e) => DashboardRoot.MinHeight = e.NewSize.Height;   // the dashboard card grows with the window

        try
        {
            _tray = new TrayIcon(() => _trayMedia, () => _host is { SyncEnabled: false }, () => _identify?.HasPending == true);
            _tray.OpenRequested += ShowFromTray;
            _tray.ToggleSyncRequested += () => SyncToggle.IsOn = !SyncToggle.IsOn;
            _tray.ExitRequested += ExitApp;
            _tray.IdentifyRequested += () => _identify?.OpenPending();
            RefreshTray();
        }
        catch (Exception)
        {
            _tray = null;   // without a tray icon the window simply behaves as before (closing it quits)
        }

        // Closing the window only hides it (Markt keeps syncing from the tray) unless that is switched off or we are quitting.
        AppWindow.Closing += (_, e) =>
        {
            if (_exiting || _tray is null) return;
            // Only Always-on needs the tray. Opened by hand with nothing playing (launcher / Open with / helper modes), closing quits.
            if (!TrayRules.HideOnClose(_settings.CloseToTray, _settings.StartMode, PotPlayerLocator.IsRunning()))
            {
                _exiting = true;
                SingleInstance.Release();
                return;
            }
            e.Cancel = true;
            AppWindow.Hide();
            if (_hintedTray) return;
            _hintedTray = true;
            ShowToast(new UserNotification(NotificationKind.Info, "Markt is still running", null,
                new[] { "Click the tray icon to open it again." }) with { DisplaySeconds = 4 }, force: true);
        };

        _ui.TryEnqueue(async () => await ConnectHostAsync());      // start the engine right away, shown or hidden
        // Always-on has no launcher helper, so it re-checks the way to Trakt itself (about every 3 hours; nothing runs per video).
        _ = Task.Run(() => RouteService.RunPeriodicAsync(
            () => StartModes.Normalize(_settings.StartMode) == StartModes.Always ? TraktSettings.Load() : null, TimeSpan.FromHours(3), _cts.Token));
        if (_startedInTray) AddLog("Started in the notification area.");
        Closed += (_, _) =>
        {
            _cts.Cancel();
            _hostCts?.Cancel();
            _artCts?.Cancel();
            _minSize.Dispose();
            _tray?.Dispose();
            _identify?.Shutdown();
            _offlineConfirm?.Shutdown();
            _toast?.Close();
            Application.Current.Exit();
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);

    /// <summary>
    /// The first size of the window: a little taller and a little narrower than the very first size (1160 x 800), but never more than 90% x 88% of the screen.
    /// The navigation pane keeps its width (290), so all of the narrowing comes out of the page. Sized in device-independent pixels (so it
    /// looks the same at any display scale), never larger than the screen's work area, and centred on it.
    /// </summary>
    private void SetStartSize()
    {
        const double widthDip = 915, heightDip = 696;   // the owner's chosen look: 1140 x 870 px at 125% scaling; the width is just above the point (900) where the navigation pane shortens
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0) scale = 1;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = (int)Math.Min(widthDip * scale, work.Width * 0.9);
        var height = (int)Math.Min(heightDip * scale, work.Height * 0.88);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        AppWindow.Move(new Windows.Graphics.PointInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2));
    }

    /// <summary>"Lock window size": while on, the window cannot be resized or maximised; at start it opens at the locked size.</summary>
    private void ApplyWindowLock(bool resizeToLockedSize = false)
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var locked = _settings.LockWindowSize && _settings.LockedWindowWidth > 0 && _settings.LockedWindowHeight > 0;
        if (locked && resizeToLockedSize)
        {
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var width = Math.Min(_settings.LockedWindowWidth, work.Width);
            var height = Math.Min(_settings.LockedWindowHeight, work.Height);
            AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
            AppWindow.Move(new Windows.Graphics.PointInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2));
        }
        presenter.IsResizable = !locked;
        presenter.IsMaximizable = !locked;
    }

    // ------------------------------------------------------------------ start and lifecycle
    /// <summary>(Re)creates the engine from the saved Trakt settings. Used at start, after signing in, and after the network settings change.</summary>
    private async Task ConnectHostAsync()
    {
        if (_connecting) return;
        _connecting = true;
        try
        {
            await StopHostAsync();

            var identify = new IdentifyCoordinator(_ui, () => _settings.IdentifyMode,
                (type, id, ct) => _host?.GetThumbPosterAsync(type, id, ct) ?? Task.FromResult<string?>(null),
                (query, ct) => _host?.SearchCandidatesAsync(query, ct) ?? Task.FromResult<IReadOnlyList<PromptCandidate>>(Array.Empty<PromptCandidate>()));
            _identify = identify;
            _offlineConfirm?.Shutdown();
            var offlineConfirm = new OfflineConfirmCoordinator(_ui,
                (id, ct) => _host?.GetListPosterAsync(id, ct) ?? Task.FromResult<string?>(null),
                (type, id, ct) => _host?.GetThumbPosterAsync(type, id, ct) ?? Task.FromResult<string?>(null),
                (query, ct) => _host?.SearchCandidatesAsync(query, ct) ?? Task.FromResult<IReadOnlyList<PromptCandidate>>(Array.Empty<PromptCandidate>()));
            _offlineConfirm = offlineConfirm;
            var start = await MarktHost.StartAsync(_settings, identify, _cts.Token, offlineConfirm);
            if (start.Host is null)
            {
                ShowNotConnected(start.Problem ?? "Markt could not start.");
                return;
            }

            var host = start.Host;
            _host = host;
            identify.OpenChanged += host.Presenter.SetConfirmationPending;            // yellow tray icon while a video waits for you
            identify.PendingChanged += () => _ui.TryEnqueue(UpdateIdentifyButton);
            identify.NeedsAttention += request => _ui.TryEnqueue(() => ShowAttentionToast(request));
            host.Log += AddLog;
            host.ArtworkProblem += m => _ui.TryEnqueue(() => ArtworkStatusText.Text = "Problem with pictures: " + m);
            host.History.Changed += () => QueueHistoryRefresh();
            host.Presenter.DashboardChanged += d => _ui.TryEnqueue(() => ShowDashboard(d));
            host.Presenter.TrayChanged += t => _ui.TryEnqueue(() => ShowTray(t));
            host.Presenter.NotificationRaised += n =>
            {
                AddLog("NOTIFICATION: " + n.ToPlainText().Replace(Environment.NewLine, "  |  "));
                _ui.TryEnqueue(() => ShowToast(n));
            };

            _guideActive = false;
            GuideTip.IsOpen = false;
            AccountRow.Description = "Connected.";
            ConnectButton.Visibility = Visibility.Collapsed;
            DisconnectButton.Visibility = Visibility.Visible;
            ShowDashboard(host.Presenter.Dashboard);
            ShowTray(host.Presenter.Tray);
            RefreshHistory();
            AddLog("Markt is running. Waiting for PotPlayer.");
            _ = ShowAccountAsync(host);

            _hostCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            _hostTask = RunHostAsync(host, _hostCts.Token);
        }
        finally
        {
            _connecting = false;
        }
    }

    /// <summary>Runs on a pool thread so polling PotPlayer and talking to Trakt never touch the UI thread.</summary>
    private async Task RunHostAsync(MarktHost host, CancellationToken ct)
    {
        var alwaysOn = StartModes.Normalize(_settings.StartMode) == StartModes.Always;
        try { await Task.Run(() => host.RunAsync(alwaysOn ? TimeSpan.FromDays(3650) : TimeSpan.FromMinutes(10), ct)); }
        catch (Exception ex)
        {
            AddLog("Markt stopped: " + ex.Message);
            return;
        }
        if (ct.IsCancellationRequested) return;   // reconnecting or closing the window, not PotPlayer closing

        if (StartModes.Normalize(_settings.StartMode) == StartModes.Always)
        {
            // Always on: stay in the notification area and wait for the next PotPlayer with a fresh engine. This task ends first
            // (the new start waits for it), so the restart is queued rather than awaited here.
            AddLog("PotPlayer closed. Markt stays in the notification area and waits for the next one.");
            await Task.Delay(1500);
            _ui.TryEnqueue(async () => await ConnectHostAsync());
            return;
        }

        // PotPlayer closed. Markt waits a moment before quitting; if PotPlayer is opened again in that moment (closing one movie and
        // immediately opening the next), it is NOT quitting: it starts over for the new one. Checked again right before leaving.
        AddLog("PotPlayer closed. Markt exits unless PotPlayer is opened again.");
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(500);
            if (!PotPlayerLocator.IsRunning()) continue;
            AddLog("PotPlayer was opened again. Markt stays.");
            _ui.TryEnqueue(async () => await ConnectHostAsync());
            return;
        }
        ExitApp();
    }

    private async Task StopHostAsync()
    {
        var cts = _hostCts;
        var task = _hostTask;
        _hostCts = null;
        _hostTask = null;
        _host = null;
        cts?.Cancel();
        if (task is not null)
        {
            try { await task; } catch (Exception) { /* already logged */ }
        }
        cts?.Dispose();
        _artCts?.Cancel();
        _artFor = null;
        ClearArtwork();
    }

    private void ShowNotConnected(string problem)
    {
        _host = null;
        AccountName.Text = "Markt";
        AccountState.Text = "Not connected";
        AvatarText.Text = "M";
        AvatarPicture.Opacity = 0;
        AvatarBrush.ImageSource = null;
        AccountRow.SetPicture(null);
        IdentificationText.Text = problem;
        AccountRow.Description = problem;
        ConnectButton.Visibility = Visibility.Visible;
        DisconnectButton.Visibility = Visibility.Collapsed;
        HeroStatus.Text = "Not connected";
        AddLog(problem);

        if (!_openedConnectionOnce)
        {
            _openedConnectionOnce = true;
            Nav.SelectedItem = NavConnection;   // first run: go straight to where the person can fix it
            if (!AppWindow.IsVisible) ShowFromTray();   // started hidden by the launcher, but setup needs the person
            Info(problem, InfoBarSeverity.Warning);
            _guideActive = true;
            _ = StartGuideSoonAsync();
        }
    }

    /// <summary>
    /// Shows the name and picture: at once from what was saved last time, then from Trakt. A slow or filtered network can need
    /// several tries, so it keeps trying (3, 6, 12, 24, 48 seconds apart) instead of giving up after one timeout.
    /// </summary>
    private async Task ShowAccountAsync(MarktHost host)
    {
        var cached = host.CachedProfile();
        if (cached is not null) ApplyProfile(cached, connecting: true);
        else
        {
            AccountName.Text = "Markt";
            AccountState.Text = "Connecting to Trakt...";
        }

        try
        {
            foreach (var wait in new[] { 0, 3, 6, 12, 24, 48 })
            {
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait), _cts.Token);
                if (!ReferenceEquals(_host, host)) return;                   // reconnected in the meantime
                if (await host.TryGetProfileAsync(_cts.Token) is { } profile)
                {
                    if (ReferenceEquals(_host, host)) ApplyProfile(profile, connecting: false);
                    return;
                }
            }
        }
        catch (OperationCanceledException) { return; }

        if (ReferenceEquals(_host, host))
            AccountState.Text = cached is null ? "Connected" : "Connected (profile from last time)";
    }

    private void ApplyProfile(HostProfile profile, bool connecting)
    {
        AccountName.Text = profile.Name ?? "Trakt";
        AvatarText.Text = string.IsNullOrEmpty(profile.Name) ? "T" : profile.Name[..1].ToUpperInvariant();
        AccountState.Text = connecting ? "Connecting to Trakt..." : "Connected to Trakt";
        AccountRow.Description = connecting ? "Connected." : $"Connected as {profile.Name}.";
        if (profile.AvatarFile is { } file)
        {
            _avatarFile = file;
            var picture = new BitmapImage(new Uri(file));
            picture.ImageFailed += (_, args) => AddLog("The profile picture could not be shown: " + args.ErrorMessage);
            AvatarBrush.ImageSource = picture;
            AvatarPicture.Opacity = 1;   // fades in over the initial letter
            AccountRow.SetPicture(new BitmapImage(new Uri(file)));   // and takes the place of the icon on the Connection page
        }
    }

    // ------------------------------------------------------------------ connection page
    private void LoadConnectionUi()
    {
        _loadingConnection = true;
        _trakt = TraktSettings.Load();
        if (_trakt is not null)
        {
            var c = ConnectionRules.From(_trakt);
            ClientIdBox.Text = AppInfo.IsBuiltIn(c.ClientId) ? "" : c.ClientId;
            NetworkModeBox.SelectedIndex = (int)c.Mode;
            // Everything typed before is kept, whichever mode is chosen now.
            ProxyTypeBox.SelectedIndex = (int)c.ProxyKind;
            ProxyHostBox.Text = c.ProxyHost;
            ProxyPortBox.Text = c.ProxyPort.ToString();
            RelayUrlBox.Text = c.RelayUrl ?? "";
            RelayKeyBox.Text = SecretStore.Load("relay-key") ?? "";
        }
        else
        {
            NetworkModeBox.SelectedIndex = (int)NetworkMode.Automatic;   // the best default for a new setup
            ProxyTypeBox.SelectedIndex = (int)ProxyKind.Socks5;
            ProxyHostBox.Text = ProxyEndpoint.DefaultHost;
            ProxyPortBox.Text = ProxyEndpoint.DefaultPort.ToString();
        }
        UpdateConnectionRows();
        _loadingConnection = false;
    }

    private ProxyKind SelectedProxyKind => (ProxyKind)Math.Max(0, ProxyTypeBox.SelectedIndex);

    /// <summary>Shows the rows that belong to the chosen method; Auto-detect fills the address boxes itself and locks them.</summary>
    private void UpdateConnectionRows()
    {
        var mode = (NetworkMode)Math.Max(0, NetworkModeBox.SelectedIndex);
        ProxyRow.Visibility = Show(mode == NetworkMode.Proxy);
        RelayRow.Visibility = Show(mode == NetworkMode.Relay);
        var auto = SelectedProxyKind == ProxyKind.Auto;
        ProxyHostBox.IsEnabled = !auto;
        ProxyPortBox.IsEnabled = !auto;
    }

    private ConnectionSettings ReadConnection(string? proxyUrl = null)
    {
        var kind = SelectedProxyKind;
        var host = ProxyHostBox.Text.Trim();
        var port = int.TryParse(ProxyPortBox.Text.Trim(), out var p) ? p : ProxyEndpoint.DefaultPort;
        return new(AppInfo.EffectiveClientId(ClientIdBox.Text), (NetworkMode)Math.Max(0, NetworkModeBox.SelectedIndex), proxyUrl ?? ProxyEndpoint.Build(kind, host, port))
        {
            ProxyKind = kind,
            ProxyHost = host.Length == 0 ? ProxyEndpoint.DefaultHost : host,
            ProxyPort = port,
            RelayUrl = RelayUrlBox.Text.Trim(),
            RelayKey = RelayKeyBox.Text.Trim(),
        };
    }

    private async void NetworkMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ProxyRow is null || _loadingConnection) return;
        UpdateConnectionRows();
        if (NetworkModeBox.SelectedIndex == (int)NetworkMode.Proxy && SelectedProxyKind == ProxyKind.Auto) await DetectProxyIntoBoxesAsync(quiet: true);
    }

    private async void ProxyType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ProxyRow is null || _loadingConnection) return;
        UpdateConnectionRows();
        if (SelectedProxyKind == ProxyKind.Auto) await DetectProxyIntoBoxesAsync(quiet: false);
    }

    /// <summary>Looks for the proxy that is active on this computer and shows it in the boxes. Returns it, or null when none was found.</summary>
    private async Task<DetectedProxy?> DetectProxyIntoBoxesAsync(bool quiet)
    {
        try
        {
            if (!quiet) Info("Looking for an active proxy on this computer...");
            var found = await Task.Run(() => ProxyDetector.DetectAsync(ct: _cts.Token));
            if (found is null)
            {
                if (!quiet) Info("No active proxy was found. Pick a type and enter the address and port yourself.", InfoBarSeverity.Warning);
                return null;
            }
            _loadingConnection = true;
            ProxyHostBox.Text = found.Host;
            ProxyPortBox.Text = found.Port.ToString();
            _loadingConnection = false;
            if (!quiet) Info($"Found {ProxyEndpoint.Name(found.Kind).ToUpperInvariant()} proxy {found.Host}:{found.Port} ({found.Source}).", InfoBarSeverity.Success);
            return found;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            Info($"{ex.GetType().Name}: {ex.Message}", InfoBarSeverity.Error);
            return null;
        }
        finally { _loadingConnection = false; }
    }

    private void GenerateRelayKey_Click(object sender, RoutedEventArgs e)
    {
        RelayKeyBox.Text = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        Info("A new key was made. Put the same key in your Cloudflare relay as the secret RELAY_KEY (the tutorial shows where), then press Test.");
    }

    private void RelayTutorial_Click(object sender, RoutedEventArgs e) => OpenUrl(AppInfo.RepositoryUrl + "/blob/main/docs/RELAY.md");

    /// <summary>The result of whatever was just pressed: right under the page title, and also written to the Activity page.</summary>
    private void Info(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        ShowBar(ConnectionInfo, message, severity);
        AddLog("Connection: " + message);
    }

    private static void ShowBar(InfoBar bar, string message, InfoBarSeverity severity)
    {
        bar.Severity = severity;
        bar.Message = message;
        bar.IsOpen = true;
    }

    private void IntegrationNote(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        ShowBar(IntegrationInfo, message, severity);
        AddLog("Integration: " + message);
    }

    /// <summary>Validates what is on the page (finding the proxy first when Auto-detect is chosen); says what is wrong when it is not usable.</summary>
    private async Task<ConnectionSettings?> ReadValidAsync()
    {
        string? proxyUrl = null;
        if ((NetworkMode)Math.Max(0, NetworkModeBox.SelectedIndex) == NetworkMode.Proxy)
        {
            if (SelectedProxyKind == ProxyKind.Auto)
            {
                var found = await DetectProxyIntoBoxesAsync(quiet: true);
                if (found is null)
                {
                    Info("No active proxy was found on this computer. Pick a type (HTTP, HTTPS, SOCKS5 or SOCKS4) and enter the address and port.", InfoBarSeverity.Warning);
                    return null;
                }
                proxyUrl = found.Url;
            }
            else if (ProxyEndpoint.Validate(SelectedProxyKind, ProxyHostBox.Text, ProxyPortBox.Text) is { } bad)
            {
                Info(bad, InfoBarSeverity.Warning);
                return null;
            }
        }
        var settings = ReadConnection(proxyUrl);
        if (ConnectionRules.Validate(settings) is { } problem)
        {
            Info(problem, InfoBarSeverity.Warning);
            return null;
        }
        return settings;
    }

    /// <summary>Remembers the relay key (encrypted for this Windows user) when one is typed; an emptied box removes it.</summary>
    private static void SaveRelayKey(ConnectionSettings c)
    {
        if (string.IsNullOrEmpty(c.RelayKey)) SecretStore.Delete("relay-key");
        else SecretStore.Save("relay-key", c.RelayKey);
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await ReadValidAsync() is not { } c) return;
            Info("Testing the connection...");
            var result = await ConnectionService.TestAsync(ConnectionRules.ApplyTo(_trakt, c), _cts.Token, relayKey: c.RelayKey);
            Info(result.Message, result.Ok ? InfoBarSeverity.Success : InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            Info($"{ex.GetType().Name}: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void ApplyConnection_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await ReadValidAsync() is not { } c) return;
            SaveRelayKey(c);
            _trakt = ConnectionRules.ApplyTo(_trakt, c);
            _trakt.Save();
            Info("Saved. Reconnecting...");
            await ConnectHostAsync();
            if (_host is null) Info("Saved. Not connected yet: press Connect to sign in.", InfoBarSeverity.Warning);
            else Info("Saved and reconnected.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            Info($"{ex.GetType().Name}: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await ReadValidAsync() is not { } c) return;
            SaveRelayKey(c);
            _trakt = ConnectionRules.ApplyTo(_trakt, c);
            _trakt.Save();

            GuideTip.IsOpen = false;
            Info("Asking Trakt for a sign-in code...");
            var signedIn = await SignInWithDialogAsync(_trakt);
            if (!signedIn) return;

            Info("Signed in.", InfoBarSeverity.Success);
            await ConnectHostAsync();
            Nav.SelectedItem = NavDashboard;
        }
        catch (Exception ex)
        {
            Info($"{ex.GetType().Name}: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    /// <summary>Shows the code to enter at trakt.tv/activate, and waits until it is approved, cancelled or expired.</summary>
    private async Task<bool> SignInWithDialogAsync(TraktSettings settings)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);

        string? url = null;
        string? code = null;
        var codeText = new TextBlock { Text = "Asking Trakt for a code...", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, IsTextSelectionEnabled = true };
        var steps = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var openButton = new Button { Content = "Open the Trakt page", Visibility = Visibility.Collapsed };
        var copyButton = new Button { Content = "Copy code", Visibility = Visibility.Collapsed };
        var qrHost = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        openButton.Click += (_, _) => OpenUrl(url);
        copyButton.Click += (_, _) =>
        {
            if (code is null) return;
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(code);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        };

        var dialog = new ContentDialog
        {
            XamlRoot = ((FrameworkElement)Content).XamlRoot,
            Title = "Connect to Trakt",
            CloseButtonText = "Cancel",
            Content = new StackPanel
            {
                Spacing = 12,
                Width = 460,
                Children =
                {
                    steps,
                    codeText,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { openButton, copyButton } },
                    qrHost,
                    new ProgressBar { IsIndeterminate = true },
                },
            },
        };

        var signIn = Task.Run(() => ConnectionService.SignInAsync(settings, info =>
        {
            _ui.TryEnqueue(() =>
            {
                url = info.VerificationUrl;
                code = info.UserCode;
                codeText.Text = info.UserCode;
                steps.Text = $"1. Open {info.VerificationUrl} (on this PC, or scan the code below with your phone)\n2. Sign in to Trakt\n3. Enter this code (valid for {info.ExpiresIn.TotalMinutes:0} minutes):";
                try
                {
                    qrHost.Children.Clear();
                    qrHost.Children.Add(QrImage.Create(info.VerificationUrl, 170));
                    qrHost.Children.Add(new TextBlock { Text = "Scan with your phone, then type the code above.", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.8 });
                    qrHost.Visibility = Visibility.Visible;
                }
                catch (ArgumentException) { /* an unusually long address: no QR, the written steps still work */ }
                steps.Visibility = Visibility.Visible;
                openButton.Visibility = Visibility.Visible;
                copyButton.Visibility = Visibility.Visible;
            });
            return Task.CompletedTask;
        }, cts.Token));

        Task<ContentDialogResult> dialogTask;
        try { dialogTask = dialog.ShowAsync().AsTask(); }
        catch (InvalidOperationException)
        {
            cts.Cancel();
            Info("Close the other open window first, then press Connect again.", InfoBarSeverity.Warning);
            return false;
        }

        var first = await Task.WhenAny(signIn, dialogTask);
        if (first == dialogTask)
        {
            cts.Cancel();                                  // the person pressed Cancel
            try { await signIn; } catch (Exception) { }
            Info("Sign-in cancelled.");
            return false;
        }

        dialog.Hide();
        try
        {
            await signIn;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (TraktAuthException ex)
        {
            Info(ex.Status switch
            {
                DevicePollStatus.Expired => "The code expired. Press Connect to get a new one.",
                DevicePollStatus.Denied => "Trakt sign-in was denied.",
                _ => ex.Message,
            }, InfoBarSeverity.Warning);
        }
        catch (Exception ex) when (ex is HttpRequestException or TraktApiException or ArgumentException)
        {
            Info("Could not sign in: " + (ex.InnerException?.Message ?? ex.Message) + " Try Test, or another connection method.", InfoBarSeverity.Error);
        }
        return false;
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await StopHostAsync();
            await ConnectionService.SignOutAsync(_trakt, _cts.Token);
            ShowNotConnected("Disconnected from Trakt. Press Connect to sign in again.");
            Info("Disconnected. Your history and settings on this PC were not touched.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            Info($"{ex.GetType().Name}: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private static void OpenUrl(string? url)
    {
        if (url is null || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    // ------------------------------------------------------------------ navigation
    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (PageAbout is null) return;   // fires once while the window is still being built
        var tag = args.SelectedItemContainer?.Tag as string ?? "dashboard";
        PageDashboard.Visibility = Show(tag == "dashboard");
        PageHistory.Visibility = Show(tag == "history");
        PageActivity.Visibility = Show(tag == "activity");
        PageTracking.Visibility = Show(tag == "tracking");
        PageConnection.Visibility = Show(tag == "connection");
        PageNotifications.Visibility = Show(tag == "notifications");
        PageIntegration.Visibility = Show(tag == "integration");
        if (tag == "integration") RefreshIntegration();
        if (tag == "connection") { if (_guideActive) _ = StartGuideSoonAsync(); }
        else GuideTip.IsOpen = false;
        PagePrivacy.Visibility = Show(tag == "privacy");
        PageAbout.Visibility = Show(tag == "about");
    }

    /// <summary>
    /// When the pane shrinks to icons, the profile picture glides to the middle of the icon column and gets a little smaller,
    /// and the name fades out; the reverse when the window grows again. (The animation is built into the XAML transitions.)
    /// </summary>
    private void Nav_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
    {
        var compact = args.DisplayMode != NavigationViewDisplayMode.Expanded;
        ProfileNameBox.Opacity = compact ? 0 : 1;
        ProfileNameBox.IsHitTestVisible = !compact;     // the (invisible) name must not block clicks on the page behind it
        // In the icon column the items must sit centred: the pane centres the icon for the full pane width, so no side margin there.
        foreach (var item in Nav.MenuItems.OfType<NavigationViewItem>())
            item.Margin = compact ? new Thickness(0, 2, 0, 2) : new Thickness(8, 2, 8, 2);
        AvatarHost.Scale = compact ? new Vector3(0.77f, 0.77f, 1f) : Vector3.One;       // 52 px -> 40 px
        AvatarHost.Translation = compact ? new Vector3(-16f, 0f, 0f) : Vector3.Zero;    // centre of the 64 px icon column
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    // ------------------------------------------------------------------ dashboard
    private void SyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_host is not null) _host.SyncEnabled = SyncToggle.IsOn;
    }

    private void AddLog(string message) => _ui.TryEnqueue(() =>
    {
        _log.Add($"[{DateTime.Now:T}] {message}");
        if (_log.Count > 300) _log.RemoveAt(0);
        LogText.Text = string.Join(Environment.NewLine, _log);
    });

    private void ShowDashboard(DashboardState d)
    {
        TitleText.Text = d.Title ?? "Nothing is playing";
        SubtitleText.Text = d.Subtitle ?? "";
        SubtitleText.Visibility = Show(d.Subtitle is not null);
        IdentificationText.Text = d.Identification;

        PlaybackBar.Value = d.Duration > TimeSpan.Zero ? Math.Clamp(d.Position / d.Duration * 100, 0, 100) : 0;
        PositionText.Text = Format(d.Position);
        DurationText.Text = Format(d.Duration);

        SyncStateText.Text = d.Sync switch
        {
            SyncState.Active => "Active",
            SyncState.Paused => "Paused with the video",
            SyncState.Unavailable => "Trakt unavailable",
            SyncState.NeedsSignIn => "Sign-in required",
            _ => "Idle",
        };
        LastSyncText.Text = d.LastSuccessfulSync is { } t ? t.ToLocalTime().ToString("T") : "None yet";

        _trayMedia = d.Title is null ? null : d.Title + (d.Subtitle is null ? "" : "  " + d.Subtitle);
        RefreshTray();

        UpdateArtwork(d.Identity);
    }

    private void ShowTray(TrayState t)
    {
        var (color, text) = t switch
        {
            TrayState.Green => (ColorHelper.FromArgb(255, 46, 204, 113), "Syncing"),
            TrayState.Yellow => (ColorHelper.FromArgb(255, 241, 196, 15), "Needs your confirmation"),
            TrayState.Red => (ColorHelper.FromArgb(255, 231, 76, 60), "Trakt problem"),
            _ => (ColorHelper.FromArgb(255, 149, 165, 166), "Idle"),
        };
        HeroDot.Fill = new SolidColorBrush(color);
        HeroStatus.Text = text;
        _trayState = t;
        RefreshTray();
    }

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    // ------------------------------------------------------------------ the picture behind the dashboard card
    /// <summary>Loads the picture for what is playing: a soft version at once, then the large one fades in over it.</summary>
    private void UpdateArtwork(MediaIdentity? id)
    {
        if (id == _artFor) return;
        _artFor = id;
        _artCts?.Cancel();
        ClearArtwork();
        if (id is null || _host?.Artwork is not { } artwork) return;

        var kind = _settings.HeroPicture == "backdrop" ? ArtworkKind.Backdrop : ArtworkKind.Poster;
        _artCts = new CancellationTokenSource();
        var ct = _artCts.Token;
        _ = Task.Run(() => artwork.LoadHeroAsync(id, kind, update => _ui.TryEnqueue(() => ShowArtwork(update, id)), ct), ct);
    }

    private void ShowArtwork(ArtworkUpdate update, MediaIdentity forWhom)
    {
        if (!Equals(_artFor, forWhom)) return;   // something else is playing by now
        var picture = new BitmapImage(new Uri(update.FilePath));
        picture.ImageFailed += (_, args) => AddLog("A picture could not be shown: " + args.ErrorMessage +
            " (Windows needs WebP support; if it is missing, install \"WebP Image Extensions\" from the Microsoft Store.)");

        if (update.Stage == ArtworkStage.Tiny)
        {
            HeroBrushSoft.ImageSource = picture;
            HeroPictureSoft.Opacity = 1;
            SetPictureLook(true);
        }
        else
        {
            HeroBrushSharp.ImageSource = picture;
            HeroPictureSharp.Opacity = 1;        // fades in over the soft one, so there is never a gap
        }
    }

    private void ClearArtwork()
    {
        HeroPictureSoft.Opacity = 0;
        HeroPictureSharp.Opacity = 0;
        HeroBrushSoft.ImageSource = null;
        HeroBrushSharp.ImageSource = null;
        SetPictureLook(false);
    }

    /// <summary>With a picture: darkening layers for readable text and frosted cards. Without one: plain light glass, nothing dark.</summary>
    private void SetPictureLook(bool hasPicture)
    {
        HeroScrimSide.Opacity = hasPicture ? 1 : 0;
        HeroScrimBottom.Opacity = hasPicture ? 1 : 0;
        SyncRow.Frosted = StatusRow.Frosted = hasPicture;     // see-through glass over the picture (GlassCards.cs)
    }

    private void ReloadArtwork()
    {
        _artFor = null;
        UpdateArtwork(_host?.Presenter.Dashboard.Identity);
    }

    private void HeroPicture_Checked(object sender, RoutedEventArgs e)
    {
        SaveFromUi();
        if (!_loading) ReloadArtwork();
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        _host?.ClearImageCache();
        ArtworkStatusText.Text = "Saved pictures deleted. They download again when needed.";
    }

    // ------------------------------------------------------------------ history
    private bool _historyRefreshQueued;

    /// <summary>
    /// Asks for the list to be rebuilt. Many asks close together (every item Trakt answers about) become one rebuild, so the page never
    /// rebuilds its hundred rows (and reloads their pictures) more often than it needs to.
    /// </summary>
    private void QueueHistoryRefresh(bool check = true)
    {
        if (_historyRefreshQueued) return;
        _historyRefreshQueued = true;
        _ui.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _historyRefreshQueued = false;
            if (!_cts.IsCancellationRequested) RefreshHistory(check);
        });
    }

    private void RefreshHistory() => RefreshHistory(check: true);

    private void RefreshHistory(bool check)
    {
        HistoryHost.Children.Clear();
        var items = _host is null ? new List<HistoryItem>()
            : HistoryStore.Items(_host.History.Entries, _settings.UniqueHistory).Take(100).ToList();
        var entries = items.Select(i => i.Entry).ToList();
        HistoryEmptyText.Visibility = Show(items.Count == 0);
        foreach (var item in items) HistoryHost.Children.Add(BuildHistoryRow(item.Entry, item.Plays));
        if (check && _host is not null && entries.Any(e => !_host.IsWatchChecked(e))) _ = CheckWatchedOnTraktAsync();
    }

    private bool _checkingWatched;

    /// <summary>
    /// The History buttons must tell the truth about Trakt: an item watched on any device is "Watched". Until Trakt has answered for an
    /// item its button shows "Checking Trakt..."; this usually takes a second or two for the whole list. It makes a few passes at most and
    /// then stops for good: the list is rebuilt afterwards WITHOUT starting another check, so nothing here can ever go round in a circle.
    /// </summary>
    private async Task CheckWatchedOnTraktAsync()
    {
        if (_checkingWatched || _host is not { } host) return;
        _checkingWatched = true;
        try
        {
            await host.RefreshWatchedFromTraktAsync(() => QueueHistoryRefresh(check: false), _cts.Token,
                () => HistoryStore.Items(host.History.Entries, _settings.UniqueHistory).Take(100).Select(i => i.Entry).ToList());
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AddLog("Checking watched items on Trakt: " + ex.Message); }
        finally
        {
            _checkingWatched = false;
            if (!_cts.IsCancellationRequested) QueueHistoryRefresh(check: false);
        }
    }

    private HistoryRow BuildHistoryRow(HistoryEntry e, int plays = 1)
    {
        var row = new HistoryRow();
        var subtitle = e.Kind == "episode"
            ? $"S{e.Season:00}E{e.Episode:00}" + (string.IsNullOrEmpty(e.EpisodeTitle) ? "" : " – " + e.EpisodeTitle)
            : e.Year?.ToString();
        var how = e.Source switch
        {
            "auto" => "identified automatically",
            "memory" => "remembered",
            "confirmed" => "confirmed by you",
            "sequence" => "next-episode guess, confirmed by you",
            _ => e.Source,
        };
        var detail = $"{e.At.ToLocalTime():g}  ·  {how}" + (plays > 1 ? $"  ·  played {plays} times" : "");
        var watched = _host?.History.IsWatched(e) ?? HistoryStatus.IsWatched(e.Status);
        row.Fill(e.Title, subtitle, detail, watched ? HistoryStatus.Watched : e.Status);
        row.SetPlayable(_host?.PlayLocationFor(e) is not null);
        row.PlayClicked += () => PlayFromHistory(e);
        if (!watched && _host is { } checkedHost && !checkedHost.IsWatchChecked(e)) row.SetWatched(false, busy: true, busyText: "Checking Trakt...");
        else row.SetWatched(watched);
        row.MarkWatchedClicked += () => _ = ToggleWatchedAsync(row, e);
        row.PosterClicked += () => _ = ShowBigPosterAsync(e);
        _ = LoadRowPosterAsync(row, e);
        return row;
    }

    /// <summary>The History page's Play button: opens the item in PotPlayer again, and says so in a popup when it cannot.</summary>
    private void PlayFromHistory(HistoryEntry entry)
    {
        if (_host is not { } host) return;
        string? problem = host.Play(entry) switch
        {
            PlayStart.Started => null,
            PlayStart.FileMissing => "The file is not there any more. It may have been moved or renamed, or its drive is not connected.",
            PlayStart.PotPlayerNotFound => "PotPlayer was not found. Choose it on the Integration page.",
            PlayStart.NotPlayable => "Markt has no saved address for this one yet. Play it once from PotPlayer.",
            _ => "PotPlayer could not be started.",
        };
        if (problem is not null)
            ShowToast(new UserNotification(NotificationKind.Info, entry.Title, null, new[] { problem }) with { Identity = entry.ToIdentity() }, force: true);
    }

    /// <summary>
    /// The History page's button: "Mark as watched" records the item on Trakt; once it shows "Watched", pressing it again takes the latest
    /// watch off Trakt. Either way the answer is a popup, and every entry of the same item in the list follows.
    /// </summary>
    private async Task ToggleWatchedAsync(HistoryRow row, HistoryEntry entry)
    {
        if (_host is not { } host) return;
        var wasWatched = host.History.IsWatched(entry);
        row.SetWatched(wasWatched, busy: true);
        try
        {
            ManualWatchOutcome outcome;
            var stillWatched = false;
            if (wasWatched)
            {
                var undone = await host.MarkNotWatchedAsync(entry, _cts.Token);
                outcome = undone.Outcome;
                stillWatched = undone.StillWatched;
            }
            else outcome = await host.MarkWatchedAsync(entry, _cts.Token);

            if (outcome == ManualWatchOutcome.Recorded)
            {
                // success updates History, which rebuilds the list
                var line = !wasWatched ? "✓ Marked as watched on Trakt"
                    : stillWatched ? "Latest watch taken off Trakt. Older watches remain, so it stays watched."
                    : "Marked as not watched on Trakt";
                ShowToast(new UserNotification(NotificationKind.Watched, entry.Title, null, new[] { line }) with { Identity = entry.ToIdentity() }, force: true);
                return;
            }
            row.SetWatched(wasWatched);
            var (kind, text) = outcome switch
            {
                ManualWatchOutcome.SignInNeeded => (NotificationKind.SignInRequired, "Trakt sign-in required. Open Connection and press Connect."),
                ManualWatchOutcome.Rejected => (NotificationKind.Rejected, "Trakt did not accept this item."),
                _ => (NotificationKind.SyncProblem, "Trakt could not be reached. Try again in a moment."),
            };
            ShowToast(new UserNotification(kind, entry.Title, null, new[] { wasWatched ? "Not changed." : "Not marked as watched.", text }), force: true);
        }
        catch (Exception ex)
        {
            row.SetWatched(wasWatched);
            AddLog("Watched button: " + ex.Message);
        }
    }

    private async Task LoadRowPosterAsync(HistoryRow row, HistoryEntry e)
    {
        if (_host?.Artwork is not { } artwork) return;
        var file = await Task.Run(() => artwork.GetListPosterAsync(e.ToIdentity(), _cts.Token));
        if (file is not null) row.SetPoster(new BitmapImage(new Uri(file)));
    }

    /// <summary>The poster, big, in a light pop-up (not a window): small version at once, large one fades in over it.</summary>
    private async Task ShowBigPosterAsync(HistoryEntry entry)
    {
        if (_host?.Artwork is not { } artwork || Content?.XamlRoot is not { } root) return;
        var height = Math.Min(root.Size.Height * 0.86, root.Size.Width * 0.86 * 1.5);   // posters are 2:3
        var identity = entry.ToIdentity();
        await ShowPicturePopupAsync(height / 1.5, height, new CornerRadius(14),
            () => artwork.GetListPosterAsync(identity, _cts.Token), () => artwork.GetLargePosterAsync(identity, _cts.Token));
    }

    /// <summary>The profile picture, big, in the same kind of pop-up.</summary>
    private async void Avatar_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        try
        {
            if (_avatarFile is not { } file || Content?.XamlRoot is not { } root) return;
            var size = Math.Min(320, Math.Min(root.Size.Width, root.Size.Height) * 0.7);
            await ShowPicturePopupAsync(size, size, new CornerRadius(size / 2),
                () => Task.FromResult<string?>(file), () => Task.FromResult<string?>(file));
        }
        catch (Exception ex) { AddLog("Profile picture: " + ex.Message); }
    }

    // hover feedback, like the account block in Windows Settings: a soft box around the name, a thin ring around the picture
    private void ProfileName_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        ProfileNameBox.Background = new SolidColorBrush(Nav.ActualTheme == ElementTheme.Dark
            ? ColorHelper.FromArgb(0x24, 255, 255, 255) : ColorHelper.FromArgb(0x16, 0, 0, 0));

    private void ProfileName_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        ProfileNameBox.Background = new SolidColorBrush(Colors.Transparent);

    private void Avatar_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => AvatarRing.Opacity = 1;
    private void Avatar_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => AvatarRing.Opacity = 0;

    /// <summary>The name (or "Not connected") opens the Connection page.</summary>
    private void ProfileName_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => Nav.SelectedItem = NavConnection;

    /// <summary>
    /// A light-dismiss pop-up in the middle of the window: a click anywhere, or Esc, closes it. The window behind is dimmed. Not a
    /// window of its own. It fades and grows in a little.
    /// </summary>
    private async Task ShowPicturePopupAsync(double width, double height, CornerRadius radius,
        Func<Task<string?>> loadSmall, Func<Task<string?>> loadLarge)
    {
        if (Content?.XamlRoot is not { } root) return;

        var soft = new Image { Stretch = Stretch.UniformToFill };
        var sharp = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(500) } };
        var frame = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = radius,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Grid { Children = { soft, sharp } },
            Opacity = 0,
            Scale = new Vector3(0.92f, 0.92f, 1f),
            CenterPoint = new Vector3((float)width / 2, (float)height / 2, 0),
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) },
            ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(260) },
        };
        var overlay = new Grid
        {
            Width = root.Size.Width,
            Height = root.Size.Height,
            Background = new SolidColorBrush(Colors.Transparent),   // so a click on the empty area is received
            Children = { frame },
        };
        var popup = new Popup
        {
            XamlRoot = root,
            Child = overlay,
            IsLightDismissEnabled = true,                            // clicking outside, or Esc, closes it
            LightDismissOverlayMode = LightDismissOverlayMode.On,    // dims the window behind
        };
        overlay.Tapped += (_, _) => popup.IsOpen = false;            // a click on the picture closes it too

        popup.IsOpen = true;
        await Task.Yield();
        frame.Opacity = 1;
        frame.Scale = Vector3.One;

        if (await loadSmall() is { } small && popup.IsOpen) soft.Source = new BitmapImage(new Uri(small));
        if (await loadLarge() is { } large && popup.IsOpen)
        {
            sharp.Source = new BitmapImage(new Uri(large));
            sharp.Opacity = 1;
        }
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e) => _host?.ClearHistory();

    // ------------------------------------------------------------------ tracking settings
    private void ApplySettingsToUi()
    {
        _loading = true;
        MinMinutesBox.Value = _settings.MinimumMinutes;
        StreamsToggle.IsOn = _settings.TrackStreams;
        PlayedPercentBox.Value = Math.Round(_settings.MinPlayedFraction * 100);
        ShortLookToggle.IsOn = _settings.IgnoreShortLooks;
        ShortLookBox.Value = Math.Max(1, _settings.ShortLookMinutes);
        ShortLookBox.IsEnabled = _settings.IgnoreShortLooks;
        OfflineToggle.IsOn = _settings.TrackOffline;
        LockSizeToggle.IsOn = _settings.LockWindowSize;
        UpdateCheckToggle.IsOn = _settings.CheckForUpdates;
        ThemeBox.SelectedIndex = AppTheme.ToIndex(_settings.Theme);
        NotificationsToggle.IsOn = _settings.ShowNotifications;
        CloseToTrayToggle.IsOn = _settings.CloseToTray;
        UniqueHistoryToggle.IsOn = _settings.UniqueHistory;
        var notifyOnly = IdentifyModes.Normalize(_settings.IdentifyMode) == IdentifyModes.Notify;
        IdentifyNotifyRadio.IsChecked = notifyOnly;
        IdentifyPopupRadio.IsChecked = !notifyOnly;
        HeroBackdropRadio.IsChecked = _settings.HeroPicture == "backdrop";
        HeroPosterRadio.IsChecked = _settings.HeroPicture != "backdrop";

        ExtensionsList.Items.Clear();
        foreach (var ext in KnownExtensions)
        {
            var box = new CheckBox
            {
                Content = ext,
                MinWidth = 100,
                IsChecked = _settings.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase),
            };
            box.Checked += (_, _) => SaveFromUi();
            box.Unchecked += (_, _) => SaveFromUi();
            ExtensionsList.Items.Add(box);
        }

        _folders.Clear();
        _folders.AddRange(_settings.WatchedFolders);
        RefreshFolders();
        _loading = false;
    }

    private void SaveFromUi()
    {
        if (_loading) return;
        var extensions = ExtensionsList.Items.OfType<CheckBox>()
            .Where(c => c.IsChecked == true)
            .Select(c => (string)c.Content)
            .ToList();

        var extensionsChanged = !_settings.Extensions.SequenceEqual(extensions);
        var historyViewChanged = _settings.UniqueHistory != UniqueHistoryToggle.IsOn;
        var locking = LockSizeToggle.IsOn;
        var lockWidth = _settings.LockedWindowWidth;
        var lockHeight = _settings.LockedWindowHeight;
        if (locking && !_settings.LockWindowSize)
        {
            // just switched on: the size the window has right now is the size to keep
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized } maximized) maximized.Restore();
            lockWidth = AppWindow.Size.Width;
            lockHeight = AppWindow.Size.Height;
        }
        _settings = _settings with
        {
            LockWindowSize = locking,
            CheckForUpdates = UpdateCheckToggle.IsOn,
            Theme = AppTheme.ToSetting(ThemeBox.SelectedIndex),
            LockedWindowWidth = lockWidth,
            LockedWindowHeight = lockHeight,
            MinimumMinutes = Number(MinMinutesBox, 15),
            TrackStreams = StreamsToggle.IsOn,
            MinPlayedFraction = Math.Clamp(Number(PlayedPercentBox, 80), 0, 100) / 100,
            Extensions = extensions,
            WatchedFolders = _folders.ToList(),
            ShowArtwork = true,
            IgnoreShortLooks = ShortLookToggle.IsOn,
            ShortLookMinutes = Math.Clamp(Number(ShortLookBox, 5), 1, 60),
            TrackOffline = OfflineToggle.IsOn,
            ShowNotifications = NotificationsToggle.IsOn,
            CloseToTray = CloseToTrayToggle.IsOn,
            UniqueHistory = UniqueHistoryToggle.IsOn,
            IdentifyMode = IdentifyNotifyRadio.IsChecked == true ? IdentifyModes.Notify : IdentifyModes.Popup,
            HeroPicture = HeroBackdropRadio.IsChecked == true ? "backdrop" : "poster",
        };
        ShortLookBox.IsEnabled = ShortLookToggle.IsOn;
        AppTheme.Set(_settings.Theme);
        ApplyWindowLock();
        _store.Save(_settings);
        _host?.UpdateSettings(_settings);   // takes effect immediately
        if (historyViewChanged) QueueHistoryRefresh();
        if (extensionsChanged) SyncOpenWith();
    }

    private static double Number(NumberBox box, double fallback) => double.IsNaN(box.Value) ? fallback : box.Value;

    private void Number_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) => SaveFromUi();
    private void Toggle_Changed(object sender, RoutedEventArgs e) => SaveFromUi();

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        if (!_folders.Contains(folder.Path, StringComparer.OrdinalIgnoreCase)) _folders.Add(folder.Path);
        RefreshFolders();
        SaveFromUi();
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        foreach (var selected in FoldersList.SelectedItems.OfType<string>().ToList()) _folders.Remove(selected);
        RefreshFolders();
        SaveFromUi();
    }

    private void FoldersList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RemoveFolderButton.IsEnabled = FoldersList.SelectedItems.Count > 0;

    private void RefreshFolders()
    {
        FoldersList.Items.Clear();
        foreach (var f in _folders) FoldersList.Items.Add(f);
        FoldersEmptyText.Visibility = Show(_folders.Count == 0);
        RemoveFolderButton.IsEnabled = false;
    }

    // ------------------------------------------------------------------ tray icon and popup
    private void RefreshTray()
    {
        var state = _trayState switch
        {
            TrayState.Green => "syncing",
            TrayState.Yellow => "needs your answer",
            TrayState.Red => "Trakt problem",
            _ => "idle",
        };
        _tray?.Update(_trayState, "Markt - " + state + (_trayMedia is null ? "" : "\n" + _trayMedia));
    }

    public void ShowFromTray()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
    }

    /// <summary>Quits for real: stops the engine, removes the tray icon, closes the window.</summary>
    private void ExitApp()
    {
        _exiting = true;
        SingleInstance.Release();     // from now on a launcher sees "Markt is not running" and starts a new one for the next video
        Close();
    }

    private void ShowToast(UserNotification n, bool force = false) => _ = ShowToastAsync(n, force);

    /// <summary>
    /// Shows the popup. If it is about something with a poster, the poster is used when it is ready within 4 seconds (usually
    /// it is already saved); otherwise the popup appears at once with its status icon and no empty poster frame.
    /// </summary>
    /// <summary>How long a popup waits for its poster. It shows the moment the poster is ready, so this only matters when the download is slow.</summary>
    private static readonly TimeSpan PosterWait = TimeSpan.FromSeconds(4);

    private async Task ShowToastAsync(UserNotification n, bool force)
    {
        if (!force && !_settings.ShowNotifications) return;
        try
        {
            string? poster = null;
            if (n.Identity is { } identity && _settings.ShowArtwork && _host?.Artwork is { } artwork)
            {
                var load = artwork.GetListPosterAsync(identity, _cts.Token);
                if (await Task.WhenAny(load, Task.Delay(PosterWait)) == load) poster = await load;
            }
            (_toast ??= new ToastWindow()).Show(n, poster);
        }
        catch (Exception ex) { AddLog("Popup could not be shown: " + ex.Message); }
    }

    /// <summary>"Notify" mode: say that a video needs help, and where to answer.</summary>
    private void ShowAttentionToast(ConfirmationRequest request) =>
        ShowToast(new UserNotification(NotificationKind.NotIdentified, "A video needs your help", request.FileName,
            new[] { "Right-click the Markt tray icon > Identify this video,", "or press the button on the Dashboard." }) with { DisplaySeconds = 7 });

    private void UpdateIdentifyButton() => IdentifyNowButton.Visibility = Show(_identify?.HasPending == true);

    private void IdentifyNow_Click(object sender, RoutedEventArgs e) => _identify?.OpenPending();

    private void IdentifyMode_Checked(object sender, RoutedEventArgs e) => SaveFromUi();

    private void GitHub_Click(object sender, RoutedEventArgs e) => OpenUrl(AppInfo.RepositoryUrl);

    // ------------------------------------------------------------------ about: star and support
    private static readonly (string Coin, string Network, string Address)[] DonationAddresses =
    {
        ("evm", "EVM: Ethereum, Base, Polygon, BNB Chain, Arbitrum, Optimism", "0x9B54527D4939B8Efe72EE9cF876bbba553C493D1"),
        ("btc", "Bitcoin", "bc1qu98mx4952dgy8m0qzul8g3had4ae7hnyshyrnc"),
        ("sol", "Solana", "6NQa9aGx16AMBR3ztYAYNYkQ9nq8kTbv8DF3E4hUJbAU"),
        ("trx", "Tron", "TQ8WkbxeMzFSXEzEDjvgDGcArnX2MhGCkc"),
        ("ton", "TON", "UQAxHDMXAkKUjZFqtQK0VffFTBDbH_2bMv5RlEYgZVvD-Tty"),
        ("near", "NEAR", "x1boy.near"),
        ("xlm", "Stellar (XLM)", "GDRPF66EREXKHMXVWTTRWRY6RIXTMWCMBZVDNIEKFBKJ5BMAJKWHW2XJ"),
    };

    /// <summary>
    /// The Markt icon for the window and taskbar (Assets\\Markt.ico), the small Markt symbol in the title bar and the GitHub mark in the
    /// About page. The symbol and the GitHub mark come in a white and a black version, chosen by the theme.
    /// </summary>
    private void ApplyAppIcon()
    {
        try
        {
            var ico = Path.Combine(AppContext.BaseDirectory, "Assets", "Markt.ico");
            if (File.Exists(ico)) AppWindow.SetIcon(ico);
        }
        catch (Exception) { /* the icon is cosmetic */ }
        ApplyThemedPictures();
        if (Content is FrameworkElement root)
        {
            root.ActualThemeChanged += (_, _) => { ApplyThemedPictures(); ApplyCaptionColors(); };
            root.Loaded += (_, _) => { ApplyThemedPictures(); ApplyCaptionColors(); };
        }
    }

    /// <summary>
    /// The minimise / maximise / close buttons are drawn by Windows and follow Windows' theme, not Markt's. When the person picks the
    /// other theme they would be white on a light window (or black on a dark one), so their colours are set to match.
    /// </summary>
    private void ApplyCaptionColors()
    {
        try
        {
            if (!Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported()) return;
            var dark = (Content as FrameworkElement)?.ActualTheme != ElementTheme.Light;
            var bar = AppWindow.TitleBar;
            var text = dark ? Colors.White : Colors.Black;
            var hover = dark ? Windows.UI.Color.FromArgb(0x33, 255, 255, 255) : Windows.UI.Color.FromArgb(0x1A, 0, 0, 0);
            var pressed = dark ? Windows.UI.Color.FromArgb(0x22, 255, 255, 255) : Windows.UI.Color.FromArgb(0x10, 0, 0, 0);
            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
            bar.ButtonForegroundColor = text;
            bar.ButtonInactiveForegroundColor = dark ? Windows.UI.Color.FromArgb(0xFF, 0x9A, 0x9A, 0x9A) : Windows.UI.Color.FromArgb(0xFF, 0x66, 0x66, 0x66);
            bar.ButtonHoverBackgroundColor = hover;
            bar.ButtonHoverForegroundColor = text;
            bar.ButtonPressedBackgroundColor = pressed;
            bar.ButtonPressedForegroundColor = text;
        }
        catch (Exception) { /* cosmetic */ }
    }

    private void ApplyThemedPictures()
    {
        try
        {
            var dark = (Content as FrameworkElement)?.ActualTheme != ElementTheme.Light;
            var tone = dark ? "white" : "black";
            var symbol = Path.Combine(AppContext.BaseDirectory, "Assets", $"markt-symbol-{tone}.png");
            if (File.Exists(symbol))
            {
                TitleImage.Source = new BitmapImage(new Uri(symbol));
                TitleImage.Visibility = Visibility.Visible;
                TitleGlyph.Visibility = Visibility.Collapsed;
            }
            var github = Path.Combine(AppContext.BaseDirectory, "Assets", $"github-{tone}.png");
            if (File.Exists(github)) ProjectRow.SetIconImage(new BitmapImage(new Uri(github)));
        }
        catch (Exception) { /* cosmetic */ }
    }

    private void TraktProfile_Click(object sender, RoutedEventArgs e) => OpenUrl(AppInfo.TraktProfileUrl);

    private void BuildDonationList()
    {
        foreach (var (coin, network, address) in DonationAddresses)
        {
            var copy = new Button { Content = "Copy", VerticalAlignment = VerticalAlignment.Top, MinWidth = 72 };
            var addr = address;
            copy.Click += async (_, _) =>
            {
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(addr);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                copy.Content = "Copied";
                await Task.Delay(1500);
                copy.Content = "Copy";
            };
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = network, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var addressText = new TextBlock
            {
                Text = address, FontFamily = new FontFamily("Consolas"), FontSize = 12, TextWrapping = TextWrapping.NoWrap,
                Opacity = 0.85,
            };
            ToolTipService.SetToolTip(addressText, address);
            text.Children.Add(addressText);
            text.SizeChanged += (_, args) => FitMiddle(addressText, address, args.NewSize.Width);
            var qrHolder = new ContentControl { Margin = new Thickness(0, 6, 0, 0) };
            text.Children.Add(qrHolder);
            var qr = new Button { Content = "QR", VerticalAlignment = VerticalAlignment.Center, MinWidth = 56 };
            qr.Click += (_, _) => qrHolder.Content = qrHolder.Content is null ? QrImage.Create(addr, 160) : null;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
            buttons.Children.Add(qr);
            buttons.Children.Add(copy);
            var icon = CoinIcon.For(coin);
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 2, 0, 0);
            var row = new Grid { ColumnSpacing = 14, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(8), MinHeight = 68 };
            row.Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"];
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(icon);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            Grid.SetColumn(buttons, 2);
            row.Children.Add(buttons);
            DonateHost.Children.Add(row);
        }
    }

    /// <summary>Shows the whole address when it fits, otherwise its start and its end with "..." between (UQAxHDMXA...DbH_2bMv5RlEYgZVvD-Tty).</summary>
    private static void FitMiddle(TextBlock block, string address, double width)
    {
        if (width <= 1) return;
        bool Fits(string value)
        {
            block.Text = value;
            block.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return block.DesiredSize.Width <= width;
        }
        if (Fits(address)) return;
        int low = 6, high = address.Length - 1, best = low;       // number of address characters kept
        while (low <= high)
        {
            var mid = (low + high) / 2;
            var head = (mid + 1) / 2;
            if (Fits(address[..head] + "..." + address[^(mid - head)..])) { best = mid; low = mid + 1; }
            else high = mid - 1;
        }
        var h = (best + 1) / 2;
        block.Text = address[..h] + "..." + address[^(best - h)..];
    }

    private StarField? _stars;

    private Windows.Foundation.Point StarOrigin() =>
        StarButton.TransformToVisual(StarLayer).TransformPoint(new Windows.Foundation.Point(StarButton.ActualWidth / 2, StarButton.ActualHeight / 2));

    private void Star_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _stars ??= new StarField(StarLayer, _ui);
        _stars.Dance(StarOrigin());
    }

    private void Star_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => _stars?.Calm();

    private async void Star_Click(object sender, RoutedEventArgs e)
    {
        _stars ??= new StarField(StarLayer, _ui);
        _stars.Explode(StarOrigin());
        await Task.Delay(900);                       // let the burst be seen before the browser takes over
        OpenUrl(AppInfo.RepositoryUrl);
    }


    private void Notifications_Toggled(object sender, RoutedEventArgs e) => SaveFromUi();

    private void Theme_Changed(object sender, SelectionChangedEventArgs e) => SaveFromUi();

    // ------------------------------------------------------------------ first-run guide
    private async Task StartGuideSoonAsync()
    {
        await Task.Delay(700);                  // let the page appear first
        UpdateGuide();
    }

    /// <summary>Step 1 points at the Client ID box; once an ID is there, step 2 points at Connect.</summary>
    private void UpdateGuide()
    {
        if (!_guideActive || _host is not null || PageConnection.Visibility != Visibility.Visible) { GuideTip.IsOpen = false; return; }

        const bool hasId = true;               // Markt's own Trakt app is built in: the first step is always "press Connect"
        var target = (FrameworkElement)ConnectButton;
        if (GuideTip.IsOpen && ReferenceEquals(GuideTip.Target, target)) return;

        GuideTip.IsOpen = false;
        GuideTip.Target = target;
        GuideTip.Title = hasId ? "Step 2: sign in" : "Step 1: your Trakt app";
        GuideTip.Subtitle = hasId
            ? "Press Connect, then enter the code shown at trakt.tv/activate."
            : "Create a free Trakt app (about two minutes) and paste its Client ID here.";
        GuideTip.ActionButtonContent = hasId ? null : "Create the Trakt app";
        GuideTip.IsOpen = true;
    }

    private void ClientIdBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingConnection || !_guideActive) return;
        UpdateGuide();
    }

    private void GuideTip_ActionButtonClick(TeachingTip sender, object args) => OpenUrl("https://trakt.tv/oauth/applications");
    private void GuideTip_CloseButtonClick(TeachingTip sender, object args) => _guideActive = false;

    // ------------------------------------------------------------------ integration (start mode, launcher, shortcut, Open with)
    private void RefreshIntegration()
    {
        var chosenPath = string.IsNullOrWhiteSpace(_settings.PotPlayerPath) ? null : _settings.PotPlayerPath;
        var found = PotPlayerLocator.Find(chosenPath);
        PotPlayerPathBox.Text = chosenPath ?? "";
        PotPlayerPathBox.PlaceholderText = found is null ? "Not found" : "Automatic";
        PotPlayerRow.Description = found is null
            ? "PotPlayer was not found. Press Browse and choose PotPlayerMini64.exe."
            : "Found: " + found;

        var launcher = LauncherLocator.Find();
        LauncherRow.Description = launcher is null
            ? "MarktLauncher.exe was not found next to Markt. Build the whole solution once (it is a separate small program)."
            : "Found: " + launcher;

        var mode = StartModes.Normalize(_settings.StartMode);
        _loadingIntegration = true;
        StartWatchRadio.IsChecked = mode == StartModes.Watch;
        StartLauncherRadio.IsChecked = mode == StartModes.Launcher;
        StartAlwaysRadio.IsChecked = mode == StartModes.Always;
        _loadingIntegration = false;

        SetupSection.Visibility = Show(mode == StartModes.Launcher);           // not needed when Markt starts by itself: not shown at all

        var helperRunning = Mutex.TryOpenExisting(InstanceNames.Watcher, out var helper) && CloseHandle(helper);
        HelperRow.Visibility = Show(mode == StartModes.Watch);
        HelperRow.Description = helperRunning
            ? "The helper is running. It looks every few seconds whether PotPlayer is running and starts Markt if needed."
            : "The helper is not running right now. It starts with Windows; to start it now, choose this mode again.";
    }

    private static bool CloseHandle(IDisposable? handle)
    {
        handle?.Dispose();
        return true;
    }

    private void StartMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loadingIntegration || sender is not FrameworkElement { Tag: string mode }) return;
        ApplyStartMode(mode);
    }

    /// <summary>
    /// Saves the mode and makes Windows match it: the "start with Windows" entry is added for the helper or for Markt itself, or removed;
    /// the helper is started or stopped right away; "Open with" is added (own icons) in the shortcut mode and removed in the others.
    /// </summary>
    private void ApplyStartMode(string mode, bool silent = false)
    {
        try
        {
            var launcher = LauncherLocator.Find();
            var command = StartupEntry.CommandFor(mode, launcher, Environment.ProcessPath);
            if (mode != StartModes.Launcher && command is null)
            {
                var why = mode == StartModes.Watch
                    ? "The launcher (it contains the helper) was not found. Build the whole solution once, then try again."
                    : "Markt could not tell where its own program file is.";
                if (silent) AddLog("Start mode: " + why);
                else IntegrationNote(why, InfoBarSeverity.Warning);
                RefreshIntegration();                                        // puts the buttons back to the saved mode
                return;
            }

            // If the person had made "PotPlayer (with Markt)" the default for videos, leaving the shortcut mode takes that away.
            var wasDefault = mode != StartModes.Launcher && IsOurProgramTheDefault();

            StartupEntry.Apply(command);                                      // null removes the entry
            if (mode == StartModes.Watch) StartHelper(launcher!);
            else StopHelper();

            _settings = _settings with { StartMode = mode, StartModeChosen = true };
            _store.Save(_settings);
            SyncOpenWith();
            RefreshIntegration();

            var done = mode switch
            {
                StartModes.Watch => "Done. A tiny helper now starts with Windows and starts Markt when PotPlayer starts. You can switch it off in Windows Settings > Apps > Startup, or here.",
                StartModes.Always => "Done. Markt now starts with Windows and stays in the notification area. You can switch it off in Windows Settings > Apps > Startup, or here.",
                _ => "Done. Nothing starts by itself any more. “PotPlayer (with Markt)” is in the Open with list; use it or the shortcut.",
            };
            if (wasDefault) done += " Windows will ask which app to use for videos again: choose PotPlayer.";
            if (silent) AddLog("Start mode set to the default (the helper).");
            else IntegrationNote(done, InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            if (silent) AddLog($"Start mode: {ex.GetType().Name}: {ex.Message}");
            else IntegrationNote($"{ex.GetType().Name}: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    /// <summary>
    /// The first time Markt runs (nobody has chosen a start mode), the default is switched on without asking: the helper that starts Markt
    /// when PotPlayer starts. The other modes need the person to set something up, so they stay a choice on the Integration page.
    /// If it cannot be done now (the launcher is not found) nothing is marked as chosen and it is tried again next start.
    /// </summary>
    private void FirstRunStartMode()
    {
        if (_settings.StartModeChosen) return;
        ApplyStartMode(StartModes.Watch, silent: true);
    }

    /// <summary>
    /// Markt was opened while the helper is not running (it was ended in Task Manager, or Windows has not started it yet): start it. Does
    /// nothing in the other modes, or when it is already running.
    /// </summary>
    private void EnsureHelper()
    {
        try
        {
            if (StartModes.Normalize(_settings.StartMode) != StartModes.Watch) return;
            if (LauncherLocator.Find() is { } launcher) StartHelper(launcher);
        }
        catch (Exception ex) { AddLog("Helper: " + ex.Message); }
    }

    private bool IsOurProgramTheDefault()
    {
        var registry = new SystemFileTypeRegistry();
        return LauncherRegistration.NormalizeExtensions(_settings.Extensions)
            .Any(ext => registry.UserChoiceProgId(ext)?.StartsWith(LauncherRegistration.ProgIdPrefix, StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>
    /// Makes the "Open with" entries match the mode: in the shortcut mode they exist (one per video type, each with the icon PotPlayer
    /// itself uses for that type, read from the registry now so a new PotPlayer version's icons are picked up); in the other modes they
    /// are removed. Safe to call any time: it only writes what differs, and tells Explorer only when something changed.
    /// </summary>
    private void SyncOpenWith()
    {
        try
        {
            var mode = StartModes.Normalize(_settings.StartMode);
            var changed = false;
            if (mode == StartModes.Launcher)
            {
                if (LauncherLocator.Find() is not { } launcher) return;
                var registry = new SystemFileTypeRegistry();
                var potPlayer = PotPlayerLocator.Find(string.IsNullOrWhiteSpace(_settings.PotPlayerPath) ? null : _settings.PotPlayerPath);
                changed |= LauncherRegistration.Apply(LauncherRegistration.Plan(launcher, _settings.Extensions, ext => PotPlayerIcons.Find(ext, potPlayer, registry)));
                changed |= LauncherRegistration.Remove(LauncherRegistration.RemovalOfUnwanted(_settings.Extensions));
            }
            else
            {
                changed |= LauncherRegistration.Remove(LauncherRegistration.Removal(LauncherRegistration.KnownExtensions.Concat(_settings.Extensions)));
            }
            if (changed) ShellNotify.AssociationsChanged();
        }
        catch (Exception ex) { AddLog("Open with: " + ex.Message); }
    }

    // ---- updates (About page) ----

    private const string UpdateDefaultText = "Markt looks for a new version on GitHub and installs it when you press the button.";

    /// <summary>The Updates row has one line of explanation; what is happening now replaces it (empty brings the default back).</summary>
    private void SetUpdateText(string text) => UpdateRow.Description = string.IsNullOrEmpty(text) ? UpdateDefaultText : text;

    private void ShowUpdateIdle()
    {
        if (_updater.CanUpdate)
        {
            _updateStep = UpdateStep.Check;
            UpdateButton.Content = "Check for updates";
            SetUpdateText("");
        }
        else
        {
            _updateStep = UpdateStep.Releases;
            UpdateButton.Content = "Open the releases page";
            SetUpdateText("This copy was not set up by the installer, so it cannot update itself.");
        }
    }

    /// <summary>Looks once a little after start, then about every 12 hours, while Markt runs and the setting is on.</summary>
    private async Task AutoCheckForUpdatesAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(45), _cts.Token);
            while (!_cts.IsCancellationRequested)
            {
                if (_settings.CheckForUpdates && _updater.CanUpdate && _updateStep == UpdateStep.Check) await CheckForUpdateAsync(manual: false);
                await Task.Delay(TimeSpan.FromHours(12), _cts.Token);
            }
        }
        catch (OperationCanceledException) { /* closing */ }
    }

    private async Task CheckForUpdateAsync(bool manual)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        UpdateButton.IsEnabled = false;
        try
        {
            if (manual) SetUpdateText("Looking...");
            var version = await _updater.CheckAsync();
            if (version is null)
            {
                _updateStep = UpdateStep.Check;
                UpdateButton.Content = "Check for updates";
                if (manual) SetUpdateText("You have the newest version.");
                return;
            }
            _updateStep = UpdateStep.Install;
            UpdateButton.Content = "Update and restart";
            SetUpdateText($"Version {version} is available.");
            AddLog($"A new version of Markt is available: {version}.");
            if (!manual)
                ShowToast(new UserNotification(NotificationKind.Info, "A new version of Markt is available", $"Version {version}",
                    new[] { "Open About and press Update and restart." }, DisplaySeconds: 8), force: true);
        }
        catch (Exception ex)
        {
            if (manual) SetUpdateText("Could not look for updates: " + ex.Message);
            AddLog("Update check failed: " + ex.Message);
        }
        finally
        {
            _updateBusy = false;
            UpdateButton.IsEnabled = true;
        }
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        switch (_updateStep)
        {
            case UpdateStep.Releases: OpenUrl(AppInfo.RepositoryUrl + "/releases"); break;
            case UpdateStep.Install: await InstallUpdateAsync(); break;
            default: await CheckForUpdateAsync(manual: true); break;
        }
    }

    private async Task InstallUpdateAsync()
    {
        if (_updateBusy) return;
        _updateBusy = true;
        UpdateButton.IsEnabled = false;
        try
        {
            SetUpdateText("Downloading... 0%");
            await _updater.DownloadAsync(percent => _ui.TryEnqueue(() => SetUpdateText($"Downloading... {percent}%")));
            SetUpdateText("Restarting...");
            StopHelper();                              // the background helper runs from the folder that is about to be replaced
            await Task.Delay(1500);
            _exiting = true;
            SingleInstance.Release();                  // the new copy must be able to become the first one
            try { _tray?.Dispose(); } catch (Exception) { /* quitting anyway */ }
            _updater.ApplyAndRestart();                // does not return
        }
        catch (Exception ex)
        {
            _exiting = false;
            SetUpdateText("The update failed: " + ex.Message);
            AddLog("Update failed: " + ex.Message);
            UpdateButton.IsEnabled = true;
        }
        finally { _updateBusy = false; }
    }

    private static void StartHelper(string launcher)
    {
        if (Mutex.TryOpenExisting(InstanceNames.Watcher, out var running)) { running.Dispose(); return; }   // already running
        Process.Start(new ProcessStartInfo(launcher, "--watch") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
    }

    private static void StopHelper()
    {
        try
        {
            using var stop = EventWaitHandle.OpenExisting(InstanceNames.WatcherStop);
            stop.Set();                                                       // the helper sees this on its next look and quits
        }
        catch (Exception) { /* it was not running */ }
    }

    private async void BrowsePotPlayer_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add(".exe");
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            _settings = _settings with { PotPlayerPath = file.Path };
            _store.Save(_settings);
            SyncOpenWith();                                                  // the icons follow the PotPlayer that was chosen
            RefreshIntegration();
            IntegrationNote("PotPlayer location saved.", InfoBarSeverity.Success);
        }
        catch (Exception ex) { IntegrationNote($"{ex.GetType().Name}: {ex.Message}", InfoBarSeverity.Error); }
    }

    private void AutoPotPlayer_Click(object sender, RoutedEventArgs e)
    {
        _settings = _settings with { PotPlayerPath = "" };
        _store.Save(_settings);
        SyncOpenWith();
        RefreshIntegration();
        IntegrationNote("Markt will look for PotPlayer by itself.");
    }

    private void CreateShortcuts_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var launcher = LauncherLocator.Find();
            if (launcher is null) { IntegrationNote("The launcher was not found. Build the whole solution once, then try again.", InfoBarSeverity.Warning); return; }

            var chosen = string.IsNullOrWhiteSpace(_settings.PotPlayerPath) ? null : _settings.PotPlayerPath;
            var icon = PotPlayerLocator.Find(chosen) ?? launcher;                       // the shortcut looks like PotPlayer
            var fileName = LauncherRegistration.FriendlyName + ".lnk";
            foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
                ShortcutMaker.Create(Path.Combine(Environment.GetFolderPath(folder), fileName), launcher, icon);

            IntegrationNote("Created “" + LauncherRegistration.FriendlyName + "” on the desktop and in the Start menu.", InfoBarSeverity.Success);
        }
        catch (Exception ex) { IntegrationNote($"{ex.GetType().Name}: {ex.Message}", InfoBarSeverity.Error); }
    }

    private void DefaultApps_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });

    // ------------------------------------------------------------------ privacy
    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(MarktPaths.AppDataDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{MarktPaths.AppDataDir}\"") { UseShellExecute = true });
    }
}
