// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ft8Client.App.Services;
using Ft8Client.Core;
using Ft8Client.Integrations.Updates;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>The bar that offers a newer build: install (download, verify, run the installer and close), release notes, or skip.</summary>
public sealed partial class UpdateBarViewModel : ObservableObject
{
    private readonly UpdateService _updates;
    private readonly Func<bool> _busyOnAir;
    private readonly Action _shutdown;
    private readonly Func<string, Task<Process?>>? _showSplash;
    private readonly Action<string, IReadOnlyDictionary<string, object>?>? _track;

    /// <summary>
    /// Creates the bar. <paramref name="busyOnAir"/> is true while transmitting or in a contact. <paramref name="showSplash"/>
    /// puts up the window that stays on screen while Costas closes, updates and reopens (given the version).
    /// </summary>
    /// <paramref name="track"/> records usage events (update started or failed).
    public UpdateBarViewModel(UpdateService updates, Func<bool> busyOnAir, Action shutdown, Func<string, Task<Process?>>? showSplash = null,
                              Action<string, IReadOnlyDictionary<string, object>?>? track = null)
    {
        _track = track;
        _updates = updates;
        _busyOnAir = busyOnAir;
        _shutdown = shutdown;
        _showSplash = showSplash;
        updates.Changed += () => MainViewModel.Dispatch(Refresh);
        Refresh();
    }

    /// <summary>Shown when a newer build is available.</summary>
    [ObservableProperty]
    public partial bool Visible { get; set; }

    /// <summary>"Costas 0.1.0.42 is available (you have 0.1.0.40)."</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>Downloading or about to start the installer.</summary>
    [ObservableProperty]
    public partial bool Busy { get; set; }

    /// <summary>Progress or a problem.</summary>
    [ObservableProperty]
    public partial string Detail { get; set; } = string.Empty;

    /// <summary>Shown while an old all-users classic install is still there beside this one.</summary>
    [ObservableProperty]
    public partial bool OldCopyVisible { get; set; }

    /// <summary>What the old copy is and why it matters.</summary>
    [ObservableProperty]
    public partial string OldCopyText { get; set; } = string.Empty;

    /// <summary>The old copy's removal is running, or why it failed.</summary>
    [ObservableProperty]
    public partial string OldCopyDetail { get; set; } = string.Empty;

    /// <summary>Removing the old copy (waiting for the administrator prompt and the uninstaller).</summary>
    [ObservableProperty]
    public partial bool OldCopyBusy { get; set; }

    private bool _oldCopyDismissed;

    /// <summary>The old copy notice: where it is, and that its shortcuts reinstall Costas the slow way.</summary>
    internal static string OldCopyMessage(OldClassicInstall old) =>
        (old.Version.Length > 0
            ? Loc.F("An old copy of Costas ({0}) is still installed in {1}. ", old.Version, old.Folder)
            : Loc.F("An old copy of Costas is still installed in {0}. ", old.Folder))
        + Loc.T("Its shortcuts open that old version, which reinstalls Costas in full each time, without the update screen.");

    private void Refresh()
    {
        var old = _updates.OldCopy;
        OldCopyVisible = old is not null && !_oldCopyDismissed;
        if (old is not null) OldCopyText = OldCopyMessage(old);
        var r = _updates.Available;
        Visible = r is not null;
        if (r is not null) Text = BarText(r, AppInfo.Version, DownloadSize(r.InstallerSize));
        // The last update did not install: said beside the offer to try again, until something newer replaces it.
        if (!Busy && Detail.Length == 0 && _updates.FailedUpdate is { } failed) Detail = failed;
    }

    /// <summary>The bar's sentence: a release, a development build, or the way back to the latest release.</summary>
    internal static string BarText(ReleaseInfo r, string running, string size) =>
        r.IsDowngrade ? Loc.F("Development builds are off: go back to release {0} (you have development build {1}; {2} download).", r.Version, running, size)
        : r.IsDevelopment ? Loc.F("Development build {0} is available (you have {1}; {2} download).", r.Version, running, size)
        : Loc.F("{0} {1} is available (you have {2}; {3} download).", AppInfo.ProductName, r.Version, running, size);

    /// <summary>"2.4 MB" or "95 MB": a delta update is a few MB, a full one about a hundred.</summary>
    internal static string DownloadSize(long bytes) =>
        bytes <= 0 ? "full" : bytes < 10 * 1_048_576
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / 1_048_576.0:0.0} MB")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / 1_048_576.0:0} MB");

    /// <summary>
    /// Downloads and verifies the installer, starts the unattended upgrade (a progress window, nothing to click) and
    /// closes the app so it can be upgraded; Costas reopens when the installer has finished. On Linux the AppImage updates
    /// the same way (Velopack); the .deb and the tarball have no installer, so it opens the release page instead.
    /// </summary>
    [RelayCommand]
    private async Task Install()
    {
        if (Busy) return;
        if (!OperatingSystem.IsWindows() && !_updates.DeltaUpdates)
        {
            if (_updates.Available is { PageUrl: { Length: > 0 } page }) Browser.Open(page);
            Track("update_started", "page");
            Detail = AppContext.BaseDirectory.StartsWith("/opt/costas", StringComparison.Ordinal)
                ? Loc.T("Download the .deb from the release page and open it; it installs over this version and keeps your log and settings. The AppImage updates itself.")
                : Loc.T("Download the Linux build from the release page and unpack it; it makes a new folder, so run Costas from there. The AppImage updates itself.");
            return;
        }
        if (_busyOnAir())
        {
            Detail = Loc.T("Finish the contact (or halt) first; Costas closes to update.");
            return;
        }
        Busy = true;
        var stage = "download";
        try
        {
            var progress = new Progress<double>(p => Detail = Loc.F("Downloading… {0:P0}", p));
            var path = await _updates.DownloadAsync(progress, CancellationToken.None);
            if (_busyOnAir())
            {
                Detail = Loc.T("Downloaded. Finish the contact, then press Update again.");
                return;
            }
            Detail = Loc.T("Updating; Costas will reopen when the update has installed…");
            stage = "apply";
            // The splash stays up from here until the new Costas is on screen, so the app does not just vanish.
            var splash = _updates.ShowsSplash && _showSplash is not null && _updates.Available is { } target
                ? await _showSplash(target.Version.ToString())
                : null;
            try
            {
                _updates.ApplyAndReopen(path);
            }
            catch
            {
                CloseSplash(splash);
                throw;
            }
            splash?.Dispose();
            Track("update_started", _updates.DeltaUpdates ? "delta" : "full");
            _shutdown();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException
                                       or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Detail = Loc.F("Update failed: {0}", ex.Message);
            _track?.Invoke("update_failed", new Dictionary<string, object> { ["stage"] = stage, ["install"] = _updates.InstallKind, ["channel"] = _updates.ChannelName });
        }
        finally
        {
            Busy = false;
        }
    }

    private void Track(string name, string kind) =>
        _track?.Invoke(name, new Dictionary<string, object> { ["kind"] = kind, ["install"] = _updates.InstallKind, ["channel"] = _updates.ChannelName });

    // The update did not start, so Costas stays open and the splash must not sit over it.
    private static void CloseSplash(Process? splash)
    {
        if (splash is null) return;
        try
        {
            if (!splash.HasExited) splash.Kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
        splash.Dispose();
    }

    /// <summary>Removes the old all-users copy; Windows asks for an administrator's OK first.</summary>
    [RelayCommand]
    private async Task RemoveOldCopy()
    {
        if (OldCopyBusy) return;
        OldCopyBusy = true;
        OldCopyDetail = Loc.T("Removing; Windows asks for an administrator's OK…");
        try
        {
            OldCopyDetail = await _updates.RemoveOldCopyAsync() ?? string.Empty;
        }
        finally
        {
            OldCopyBusy = false;
        }
    }

    /// <summary>Hides the old copy notice until Costas next starts.</summary>
    [RelayCommand]
    private void DismissOldCopy()
    {
        _oldCopyDismissed = true;
        OldCopyVisible = false;
    }

    /// <summary>Opens the release page.</summary>
    [RelayCommand]
    private void ReleaseNotes()
    {
        if (_updates.Available is { PageUrl: { Length: > 0 } url } && url.StartsWith("https://", StringComparison.Ordinal))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>Does not offer this build again.</summary>
    [RelayCommand]
    private void Skip() => _updates.Skip();
}
