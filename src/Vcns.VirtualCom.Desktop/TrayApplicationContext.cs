using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;
using Vcns.VirtualCom.Bridge;
using Vcns.VirtualCom.Bridge.Configuration;
using Vcns.VirtualCom.Bridge.Diagnostics;
using Vcns.VirtualCom.Bridge.Server;
using Vcns.VirtualCom.Bridge.Transport;
using Vcns.VirtualCom.Bridge.VirtualPorts;

namespace Vcns.VirtualCom.Desktop;

/// <summary>The notification-area icon, its menu, and the connection status shown to the user.</summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly BridgeEdition _edition;
    private readonly ServerLocations _server;
    private readonly ConfigStore _store;
    private readonly SessionManager _sessions;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu = new() { ShowItemToolTips = true };
    private readonly Control _ui = new();
    private readonly Dictionary<TrayStatus, Icon> _trayIcons = [];
    private readonly Dictionary<TrayStatus, Bitmap> _dots = [];
    private readonly HashSet<ProxySession> _announcedConnected = [];
    private readonly HashSet<ProxySession> _announcedEnded = [];
    private readonly Icon _windowIcon;
    private readonly Updater? _updater;
    private Font? _boldMenuFont;
    private AppConfig _config;
    private SettingsForm? _settings;
    private bool _lastAttemptFailed;
    private bool _exiting;

    public TrayApplicationContext(ConfigStore store, BridgeEdition edition)
    {
        // A window-less control on the UI thread, used to marshal session events from the thread pool.
        _ = _ui.Handle;
        _edition = edition;
        _server = new ServerLocations(edition);
        _store = store;
        _config = store.Load(out var loadWarning);
        _sessions = new SessionManager(() => _config.Options, edition);
        _sessions.SessionChanged += session => Post(() => OnSessionChanged(session));

        var iconSize = SystemInformation.SmallIconSize.Width;
        var dotSize = _menu.LogicalToDeviceUnits(16);
        foreach (var status in Enum.GetValues<TrayStatus>())
        {
            _trayIcons[status] = StatusIcons.CreateIcon(status, iconSize);
            _dots[status] = StatusIcons.CreateDot(status, dotSize);
        }
        _windowIcon = StatusIcons.CreateIcon(null, 32);

        _menu.Opening += (_, e) =>
        {
            BuildMenu();
            e.Cancel = false;
        };
        BuildMenu();

        _tray = new NotifyIcon { ContextMenuStrip = _menu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowSettings();
        UpdateTrayStatus();

        SystemEvents.SessionEnding += OnWindowsSessionEnding;

        if (loadWarning is not null)
            Post(() => Dialogs.Error("Configuration problem", loadWarning));

        if (edition.Updates is { } updates)
        {
            _updater = new Updater(edition, updates, () => _config.Options.CheckForUpdates,
                (title, text) => _tray.ShowBalloonTip(10000, title, text, ToolTipIcon.Info));
            _updater.Start();
        }
    }

    /// <summary>Opens the settings window from any thread (used when the program is launched a second time).</summary>
    public void PostShowSettings() => Post(ShowSettings);

    /// <summary>Exits cleanly from any thread (used when another build of the program takes over).</summary>
    public void PostExit() => Post(Exit);

    public void ShowSettings() => ShowSettings(serverPage: false);

    private void ShowSettings(bool serverPage)
    {
        if (_exiting)
            return;
        if (_settings is { IsDisposed: false })
        {
            if (_settings.WindowState == FormWindowState.Minimized)
                _settings.WindowState = FormWindowState.Normal;
            if (serverPage)
                _settings.ShowServerPage();
            _settings.Activate();
            return;
        }

        var form = new SettingsForm(_config.Clone(), _store, _sessions, OnConfigSaved, _windowIcon, _edition);
        form.FormClosed += (_, _) =>
        {
            if (_settings == form)
                _settings = null;
        };
        _settings = form;
        if (serverPage)
            form.ShowServerPage();
        form.Show();
        form.Activate();
    }

    private void OnConfigSaved(AppConfig config)
    {
        _config = config;
        UpdateTrayStatus();
    }

    private void BuildMenu()
    {
        var items = new List<ToolStripItem>();

        if (_updater is { MenuText: { } updateText } updater)
        {
            items.Add(new ToolStripMenuItem(updateText, null, async (_, _) => await updater.OfferAsync())
            {
                Enabled = !_exiting && !updater.Busy,
                Font = _boldMenuFont ??= new Font(_menu.Font, FontStyle.Bold),
            });
            items.Add(new ToolStripSeparator());
        }

        var settings = new ToolStripMenuItem("Settings");
        settings.DropDownItems.Add(new ToolStripMenuItem("GUI…", null, (_, _) => ShowSettings()) { Enabled = !_exiting });
        settings.DropDownItems.Add(new ToolStripSeparator());
        settings.DropDownItems.Add(new ToolStripMenuItem("Open log file", null, (_, _) => OpenLogFile()));
        settings.DropDownItems.Add(new ToolStripMenuItem("Open log folder", null, (_, _) => OpenFolder(Log.Directory)));
        settings.DropDownItems.Add(new ToolStripMenuItem("Open configuration folder", null,
            (_, _) => OpenFolder(Path.GetDirectoryName(_store.FilePath)!)));
        if (_updater is { } checker)
        {
            settings.DropDownItems.Add(new ToolStripSeparator());
            settings.DropDownItems.Add(new ToolStripMenuItem("Check for updates", null, async (_, _) => await checker.CheckNowAsync())
                { Enabled = !_exiting && !checker.Busy });
        }
        items.Add(settings);

        var start = new ToolStripMenuItem("Start");
        var profiles = _config.Profiles.Where(p => p.Enabled).OrderBy(p => ComOrder(p.LocalComPort)).ToList();
        if (profiles.Count == 0)
            start.DropDownItems.Add(new ToolStripMenuItem("No enabled profiles - add one in Settings → GUI") { Enabled = false });

        // With many customers, each gets its own submenu; profiles without one stay at the top level, after them.
        foreach (var group in profiles.Where(p => p.Customer is not null)
                     .GroupBy(p => p.Customer!, StringComparer.CurrentCultureIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            var entries = group.Select(StartItem).ToList();
            var status = entries.Select(e => e.Status).DefaultIfEmpty(TrayStatus.Idle).Max();
            var submenu = new ToolStripMenuItem(group.Key) { Image = _dots[status] };
            submenu.DropDownItems.AddRange(entries.Select(e => (ToolStripItem)e.Item).ToArray());
            start.DropDownItems.Add(submenu);
        }
        foreach (var profile in profiles.Where(p => p.Customer is null))
            start.DropDownItems.Add(StartItem(profile).Item);
        items.Add(start);

        var active = _sessions.ActiveSessions.OrderBy(s => ComOrder(s.Profile.LocalComPort)).ToList();
        if (active.Count > 0)
        {
            items.Add(new ToolStripSeparator());
            foreach (var session in active)
            {
                var id = session.Profile.Id;
                // Labels come from the saved settings, so one edited while connected shows straight away.
                var profile = _config.Profiles.FirstOrDefault(p => p.Id == id) ?? session.Profile;
                var item = new ToolStripMenuItem($"{profile.Title} - {StateLabel(session)}") { Image = _dots[StatusOf(session)] };
                item.DropDownItems.Add(new ToolStripMenuItem(session.WasConnected ? "Disconnect" : "Cancel", null, (_, _) => _sessions.Stop(id))
                {
                    Enabled = session.State is SessionState.Starting or SessionState.Connected,
                });
                item.DropDownItems.Add(new ToolStripSeparator());
                foreach (var about in Describe(profile))
                    item.DropDownItems.Add(InfoItem(about));
                item.DropDownItems.Add(InfoItem($"Target: {session.Profile.Endpoint} via {session.PortDescription}"));
                item.DropDownItems.Add(InfoItem(session.StatusText));
                if (session.DescribePeer() is { } peer)
                    item.DropDownItems.Add(InfoItem(peer));
                if (session.ConnectedAt is { } since)
                {
                    item.DropDownItems.Add(InfoItem($"Connected since {since:HH:mm:ss} ({FormatDuration(DateTimeOffset.Now - since)})"));
                    item.DropDownItems.Add(InfoItem(
                        $"Sent to {_edition.DeviceNoun} {FormatBytes(session.BytesToRemote)} · Received {FormatBytes(session.BytesFromRemote)}"));
                }
                items.Add(item);
            }
        }

        if (BuildServerMenu() is { } server)
        {
            items.Add(new ToolStripSeparator());
            items.Add(server);
        }

        items.Add(new ToolStripSeparator());
        items.Add(new ToolStripMenuItem("Exit", null, (_, _) => Exit()) { Enabled = !_exiting });

        _menu.SuspendLayout();
        _menu.Items.Clear();
        _menu.Items.AddRange(items.ToArray());
        _menu.ResumeLayout();
    }

    /// <summary>A Start menu entry for a profile, with its status for the dot and for its customer's submenu.</summary>
    private (ToolStripMenuItem Item, TrayStatus Status) StartItem(ConnectionProfile profile)
    {
        var session = _sessions.Find(profile.Id);
        var last = session is null ? _sessions.GetLastOutcome(profile.Id) : null;
        var failed = last is not null && last.Outcome != SessionOutcome.StoppedByUser;
        var label = session is not null ? StateLabel(session) : last is not null ? OutcomeLabel(last.Outcome) : "Stopped";
        var status = session is not null ? StatusOf(session) : failed ? TrayStatus.Error : TrayStatus.Idle;
        var tip = string.Join("\n", (failed ? [last!.Message] : Array.Empty<string>()).Concat(Describe(profile)));
        var id = profile.Id;
        return (new ToolStripMenuItem($"{profile.Title} → {profile.Endpoint}    ({label})", null, (_, _) => StartProfile(id))
        {
            Enabled = session is null && !_exiting,
            Image = _dots[status],
            ToolTipText = tip.Length > 0 ? tip : null,
        }, status);
    }

    /// <summary>A profile's customer, device and notes, one line each, for menus and tool tips.</summary>
    private static IEnumerable<string> Describe(ConnectionProfile profile)
    {
        if (profile.Customer is { } customer)
            yield return $"Customer: {customer}";
        if (profile.Device is { } device)
            yield return $"Device: {device}";
        if (profile.Notes is { } notes)
            yield return $"Notes: {(notes.Length > 120 ? notes[..117] + "…" : notes)}";
    }

    /// <summary>Server mode's live state, read from the service and its status file. Null when server mode isn't used.</summary>
    private ToolStripMenuItem? BuildServerMenu()
    {
        ServerSnapshot snapshot;
        try
        {
            snapshot = ServerSnapshot.Read(_server);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return null;
        }
        if (!snapshot.IsConfigured)
            return null;

        var shared = snapshot.Config.Enabled ? snapshot.Config.Ports.Where(p => p.Enabled).ToList() : [];
        var live = shared.Select(p => snapshot.StatusOf(p.ComPort)).ToList();
        var clients = live.Count(s => s?.State == nameof(PortServerState.Connected));
        var problems = live.Count(s => s?.State == nameof(PortServerState.NotListening)) + (snapshot.IsRunning ? 0 : shared.Count);
        var status = problems > 0 ? TrayStatus.Error : clients > 0 ? TrayStatus.Connected : TrayStatus.Idle;

        var label = !snapshot.Config.Enabled ? "Server: off"
            : !snapshot.IsRunning ? $"Server: service {snapshot.ServiceText}"
            : $"Server: {shared.Count} port(s) shared, {clients} client(s)";
        var menu = new ToolStripMenuItem(label) { Image = _dots[status] };
        menu.DropDownItems.Add(InfoItem($"Service: {snapshot.ServiceText}"));
        foreach (var port in shared)
        {
            var portStatus = snapshot.StatusOf(port.ComPort);
            menu.DropDownItems.Add(InfoItem($"{port.Title} on TCP {port.TcpPort} - {portStatus?.Describe() ?? "not shared"}"));
            if (portStatus?.LastEvent is { } lastEvent)
                menu.DropDownItems.Add(InfoItem($"      {lastEvent}"));
        }
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(new ToolStripMenuItem("Server settings…", null, (_, _) => ShowSettings(serverPage: true)) { Enabled = !_exiting });
        menu.DropDownItems.Add(new ToolStripMenuItem("Open server log folder", null, (_, _) => OpenServerLogs()));
        return menu;
    }

    // Only the service and administrators can create folders under %ProgramData%, so don't try.
    private void OpenServerLogs()
    {
        if (Directory.Exists(_server.LogDirectory))
            Process.Start("explorer.exe", $"\"{_server.LogDirectory}\"");
        else
            Dialogs.Info("No server log yet", $"The service hasn't written a log yet. It will appear in {_server.LogDirectory}.");
    }

    private void StartProfile(Guid profileId)
    {
        var profile = _config.Profiles.FirstOrDefault(p => p.Id == profileId && p.Enabled);
        if (profile is null || _exiting)
            return;

        var errors = ConfigValidator.ValidateProfile(profile);
        if (errors.Count > 0)
        {
            Dialogs.Error($"Can't start {profile.Title}", string.Join("\n", errors) + "\n\nFix the profile in Settings → GUI.");
            return;
        }

        if (!PortTarget.TryResolve(profile, PortInventory.Capture(includeDeviceScan: false), out var target, out var problem))
        {
            Dialogs.Error($"Can't start {profile.Title}", problem);
            return;
        }

        if (_edition.ConnectReminder is { } reminder && _config.Options.ShowConnectReminder)
        {
            var (proceed, dontRemind) = Dialogs.ConnectReminder(reminder, profile);
            if (dontRemind)
                SaveReminderPreference();
            if (!proceed)
                return;
        }

        try
        {
            _lastAttemptFailed = false;
            _sessions.Start(profile, target);
        }
        catch (StartRejectedException ex)
        {
            Dialogs.Error($"Can't start {profile.Title}", ex.Message);
        }
        UpdateTrayStatus();
    }

    private void SaveReminderPreference()
    {
        _config.Options.ShowConnectReminder = false;
        try
        {
            _store.Save(_config.Clone());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ConfigValidationException)
        {
            Log.Error("Could not save the reminder preference", ex);
        }
    }

    private void OnSessionChanged(ProxySession session)
    {
        var port = session.Profile.LocalComPort;
        var title = BalloonTitle((_config.Profiles.FirstOrDefault(p => p.Id == session.Profile.Id) ?? session.Profile).Title);
        if (!_exiting && session.State == SessionState.Connected && _announcedConnected.Add(session))
        {
            _tray.ShowBalloonTip(4000, $"{title} connected",
                $"{port} is connected to {session.Profile.Endpoint}. {_edition.SerialApplicationAtStart} can use {port} now.", ToolTipIcon.Info);
        }

        if (session.IsEnded && _announcedEnded.Add(session) && !_exiting)
        {
            var resume = _edition.ConnectReminder?.AfterDisconnect ?? "";
            if (session.Outcome == SessionOutcome.StoppedByUser)
            {
                if (session.WasConnected)
                    _tray.ShowBalloonTip(4000, $"{title} disconnected", $"The connection to {session.Profile.Endpoint} is closed. {resume}".TrimEnd(), ToolTipIcon.Info);
            }
            else if (!session.WasConnected)
            {
                _lastAttemptFailed = true;
                UpdateTrayStatus();
                Dialogs.Error($"{title} could not connect", session.OutcomeMessage ?? "The connection failed.");
            }
            else
            {
                _lastAttemptFailed = true;
                _tray.ShowBalloonTip(8000, $"{title} disconnected", $"{session.OutcomeMessage} {resume}".TrimEnd(), ToolTipIcon.Warning);
            }
        }
        UpdateTrayStatus();
    }

    private void UpdateTrayStatus()
    {
        if (_tray is null)
            return;
        var active = _sessions.ActiveSessions;
        var connected = active.Count(s => s.State == SessionState.Connected);
        var status = connected > 0 ? TrayStatus.Connected
            : active.Count > 0 ? TrayStatus.Starting
            : _lastAttemptFailed ? TrayStatus.Error
            : TrayStatus.Idle;

        var text = active.Count switch
        {
            0 when _lastAttemptFailed => $"{_edition.ProductName}\nLast connection attempt failed",
            0 => $"{_edition.ProductName}\nNo active connections",
            1 => $"{_edition.ProductName}\n{active[0].Profile.LocalComPort} {StateLabel(active[0]).ToLowerInvariant()}: {active[0].Profile.Endpoint}",
            _ => $"{_edition.ProductName}\n{connected} connected, {active.Count - connected} starting or closing",
        };
        _tray.Icon = _trayIcons[status];
        _tray.Text = text.Length > 127 ? text[..127] : text;
    }

    private async void Exit()
    {
        try
        {
            if (_exiting)
                return;
            if (_settings is { IsDisposed: false } settings)
            {
                settings.Close();
                if (!settings.IsDisposed)
                    return;
            }

            _exiting = true;
            var count = _sessions.ActiveSessions.Count;
            Log.Info(count == 0 ? "Exit requested." : $"Exit requested; closing {count} active session(s).");
            _tray.Text = $"{_edition.ProductName}\nClosing…";
            await _sessions.StopAllAsync(TimeSpan.FromSeconds(5));
            _tray.Visible = false;
            ExitThread();
        }
        catch (Exception ex)
        {
            Log.Error("Error while exiting", ex);
            ExitThread();
        }
    }

    private void OnWindowsSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        Log.Info($"Windows session ending ({e.Reason}); closing active sessions.");
        // Run on the thread pool: this handler is on the UI thread, which the awaits must not need.
        Task.Run(() => _sessions.StopAllAsync(TimeSpan.FromSeconds(3))).Wait();
    }

    private void Post(Action action)
    {
        if (_ui.IsDisposed || !_ui.IsHandleCreated)
            return;
        try
        {
            _ui.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // The UI is shutting down.
        }
    }

    private static void OpenLogFile()
    {
        var file = Log.CurrentFile;
        if (!File.Exists(file))
            Log.Info("Log file opened from the tray menu.");
        try
        {
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            Process.Start("notepad.exe", $"\"{file}\"");
        }
    }

    private static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start("explorer.exe", $"\"{path}\"");
    }

    private static ToolStripMenuItem InfoItem(string text) => new(text) { Enabled = false };

    private static TrayStatus StatusOf(ProxySession session) => session.State switch
    {
        SessionState.Connected => TrayStatus.Connected,
        SessionState.Failed => TrayStatus.Error,
        SessionState.Stopped => TrayStatus.Idle,
        _ => TrayStatus.Starting,
    };

    private static string StateLabel(ProxySession session) => session.State switch
    {
        SessionState.Starting => "Starting…",
        SessionState.Connected => "Connected",
        SessionState.Stopping => session.WasConnected ? "Disconnecting…" : "Cancelling…",
        SessionState.Stopped => "Stopped",
        _ => "Failed",
    };

    private string OutcomeLabel(SessionOutcome outcome) => outcome switch
    {
        SessionOutcome.StoppedByUser => "Stopped",
        SessionOutcome.InUse => "Last attempt: in use",
        SessionOutcome.Refused => "Last attempt: refused",
        SessionOutcome.TimedOut => "Last attempt: timed out",
        SessionOutcome.HostNotFound => "Last attempt: host not found",
        SessionOutcome.Unreachable => "Last attempt: unreachable",
        SessionOutcome.VirtualPortError => "Last attempt: virtual port error",
        SessionOutcome.ClosedByRemote => $"Closed by {_edition.DeviceNoun}",
        SessionOutcome.ConnectionLost => "Connection lost",
        _ => "Last attempt failed",
    };

    private static int ComOrder(string port) => ConfigValidator.TryParseComNumber(port, out var n) ? n : int.MaxValue;

    // Notification titles are cut off at 63 characters; leave room for " disconnected".
    private static string BalloonTitle(string title) => title.Length > 48 ? title[..47] + "…" : title;

    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes / (1024.0 * 1024):0.0} MB",
    };

    private static string FormatDuration(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes:00}m" : $"{span.Minutes}m {span.Seconds:00}s";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnding -= OnWindowsSessionEnding;
            _updater?.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _menu.Dispose();
            _boldMenuFont?.Dispose();
            foreach (var icon in _trayIcons.Values)
                icon.Dispose();
            foreach (var dot in _dots.Values)
                dot.Dispose();
            _windowIcon.Dispose();
            _ui.Dispose();
        }
        base.Dispose(disposing);
    }
}
