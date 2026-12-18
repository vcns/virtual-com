using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Vcns.VirtualCom.Bridge;
using Vcns.VirtualCom.Bridge.Diagnostics;
using Vcns.VirtualCom.Bridge.Updates;

namespace Vcns.VirtualCom.Desktop;

/// <summary>
/// Looks for a newer release a minute after start and then once a day, and when asked. The copy the installer put in
/// Program Files downloads, checks and runs the new installer, which closes this program and starts the new one.
/// Any other copy links to the release page.
/// </summary>
internal sealed class Updater : IDisposable
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);
    private static readonly string DownloadRoot = Path.Combine(Path.GetTempPath(), "VcnsVirtualCom");

    private readonly HttpClient _http;
    private readonly UpdateChecker _checker;
    private readonly Func<bool> _dailyChecks;
    private readonly Action<string, string> _notify;
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly Version _current;
    private Version? _announced;

    /// <param name="dailyChecks">Whether the daily check is turned on; asking always checks.</param>
    /// <param name="notify">Shows a notification: title, then text.</param>
    public Updater(BridgeEdition edition, UpdateSource source, Func<bool> dailyChecks, Action<string, string> notify)
    {
        _current = ReleaseInfo.ReleaseOf((Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly()).GetName().Version ?? new Version(0, 0, 0));
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(edition.DataFolderName, _current.ToString(3)));
        _checker = new UpdateChecker(_http, source);
        _dailyChecks = dailyChecks;
        _notify = notify;
        var folder = Installation.InstalledFolder(source);
        CanInstall = Environment.ProcessPath is { } self && Installation.IsIn(self, folder);
        _timer.Tick += OnTimer;
    }

    /// <summary>The newer release the last check found, or null.</summary>
    public ReleaseInfo? Available { get; private set; }

    /// <summary>Checking, or downloading and installing.</summary>
    public bool Busy { get; private set; }

    /// <summary>This is the copy the installer put in Program Files, so it can install updates.</summary>
    public bool CanInstall { get; }

    /// <summary>The tray menu entry for <see cref="Available"/>, or null when there's nothing newer.</summary>
    public string? MenuText => Available?.Version.ToString(3) is not { } version ? null
        : Busy ? $"Updating to version {version}…"
        : CanInstall ? $"Update to version {version}…"
        : $"Version {version} is available…";

    public void Start()
    {
        DeleteOldDownloads();
        _timer.Interval = (int)FirstCheck.TotalMilliseconds;
        _timer.Start();
    }

    /// <summary>Checks now, and says what it found.</summary>
    public Task CheckNowAsync() => CheckAsync(asked: true);

    /// <summary>Offers to install <see cref="Available"/>, or, for a copy that can't, to open its release page.</summary>
    public async Task OfferAsync()
    {
        if (Busy || Available is not { } release)
            return;
        var version = release.Version.ToString(3);
        if (!CanInstall)
        {
            if (Dialogs.Confirm($"Version {version} is available",
                    $"You have version {_current.ToString(3)}. This copy wasn't installed with the installer, so it can't update itself. Download version {version} from its release page?",
                    "Open release page"))
                OpenPage(release.Page);
            return;
        }
        if (Dialogs.Confirm($"Update to version {version}?",
                "The installer is downloaded from GitHub and checked, then run. Connections close while it updates, and the bridge starts again afterwards.",
                "Update", requiresAdmin: true))
            await InstallAsync(release);
    }

    private async void OnTimer(object? sender, EventArgs e)
    {
        _timer.Interval = (int)Interval.TotalMilliseconds;
        if (_dailyChecks())
            await CheckAsync(asked: false);
    }

    private async Task CheckAsync(bool asked)
    {
        if (Busy)
            return;
        ReleaseInfo? newer;
        Busy = true;
        try
        {
            using var timeout = new CancellationTokenSource(CheckTimeout);
            newer = await _checker.FindNewerAsync(_current, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UpdateException or JsonException)
        {
            var reason = ex is TaskCanceledException ? "GitHub didn't answer in time." : ex.Message;
            Log.Warn($"Checking for updates failed: {reason}");
            if (asked)
                Dialogs.Error("Couldn't check for updates", reason);
            return;
        }
        finally
        {
            Busy = false;
        }

        Available = newer;
        if (newer is null)
        {
            Log.Info($"Checked for updates: version {_current.ToString(3)} is the latest.");
            if (asked)
                Dialogs.Info("No update available", $"Version {_current.ToString(3)} is the latest.");
            return;
        }

        var version = newer.Version.ToString(3);
        Log.Info($"Checked for updates: version {version} is available.");
        if (asked)
        {
            await OfferAsync();
        }
        else if (_announced != newer.Version)
        {
            _announced = newer.Version;
            _notify($"Version {version} is available", $"Choose \"{MenuText}\" from this icon's menu.");
        }
    }

    private async Task InstallAsync(ReleaseInfo release)
    {
        var version = release.Version.ToString(3);
        using var signer = Environment.ProcessPath is { } self ? Signatures.SignerOf(self) : null;
        if (signer is null)
        {
            Dialogs.Error("This copy can't update itself",
                "It isn't signed, so there's no certificate to check the installer against. Download the update from its release page instead.");
            return;
        }

        Busy = true;
        var directory = Path.Combine(DownloadRoot, $"update-{Guid.NewGuid():N}");
        VerifiedInstaller? installer = null;
        try
        {
            installer = await _checker.DownloadAsync(release, directory, signer.Thumbprint, CancellationToken.None);
            var log = Path.Combine(Log.Directory, $"setup-{version}.log");
            Log.Info($"Downloaded and checked {installer.Path}; running it. Its log: {log}");
            var process = Process.Start(new ProcessStartInfo(installer.Path, $"/SILENT /SUPPRESSMSGBOXES /NORESTART \"/LOG={log}\"") { UseShellExecute = true })
                ?? throw new UpdateException("The installer didn't start.");
            // The installer asks this program to exit before it replaces it. Until then, keep the file held open.
            _ = WaitForInstallerAsync(process, installer, directory, version, log);
            installer = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UpdateException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            var reason = ex is TaskCanceledException ? "The download took too long." : ex.Message;
            Log.Warn($"Updating to version {version} failed: {reason}");
            Busy = false;
            if (Dialogs.Confirm("Couldn't update", $"{reason}\n\nDownload version {version} from its release page instead?", "Open release page"))
                OpenPage(release.Page);
        }
        finally
        {
            if (installer is not null)
            {
                installer.Dispose();
                TryDelete(directory);
            }
        }
    }

    private async Task WaitForInstallerAsync(Process process, VerifiedInstaller installer, string directory, string version, string log)
    {
        try
        {
            await process.WaitForExitAsync();
            // Still running, so the update didn't happen: administrator approval was refused, or the installer failed.
            Log.Info($"The installer for version {version} exited with code {process.ExitCode}.");
            if (process.ExitCode is not (0 or 1 or 2 or 5))
                Dialogs.Error("The update didn't install", $"The installer for version {version} stopped with code {process.ExitCode}. Its log is {log}.");
        }
        finally
        {
            process.Dispose();
            installer.Dispose();
            TryDelete(directory);
            Busy = false;
        }
    }

    // Downloads stay while their installer runs, which ends this program; the next start removes them.
    private static void DeleteOldDownloads()
    {
        try
        {
            if (Directory.Exists(DownloadRoot))
            {
                foreach (var directory in Directory.EnumerateDirectories(DownloadRoot, "update-*"))
                    TryDelete(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void OpenPage(Uri page) => Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });

    public void Dispose()
    {
        _timer.Dispose();
        _http.Dispose();
    }
}
