// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Serilog;
using Ft8Client.App.Services;
using Ft8Client.App.Services.Notifications;
using Ft8Client.App.ViewModels;
using Ft8Client.App.Views;

namespace Ft8Client.App;

/// <summary>The Avalonia application.</summary>
public sealed class App : Application
{
    private AppearanceService? _appearance;

    /// <summary>The host, set by Program before start.</summary>
    public static AppHost? Host { get; set; }

    /// <inheritdoc />
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        _appearance = new AppearanceService(this);
    }

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Host is { } host)
        {
            // Ctrl+Plus, Ctrl+Minus and Ctrl+0 save the zoom; the settings change then applies it to every window.
            WindowZoom.Save = percent => host.Settings.Update(s => s.Appearance.Zoom = percent);
            ApplyTheme(host);
            // A theme chosen in Settings takes effect at once, not at the next start.
            host.Settings.Changed += _ => Dispatcher.UIThread.Post(() => ApplyTheme(host));
            MainViewModel.Dispatch = a => Dispatcher.UIThread.Post(a);
            MainViewModel.Shutdown = () => Dispatcher.UIThread.Post(() => desktop.Shutdown());
            // Before the first window: on Windows this settles the AppUserModelID the taskbar and toasts use.
            host.Notifications.UseBackend(DesktopNotifications.PlatformBackend(AppContext.BaseDirectory));
            var vm = new MainViewModel(host);
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            MainViewModel.ShowUpdateSplash = version => UpdateSplashLauncher.ShowAsync(AppContext.BaseDirectory, host.Updates.DownloadFolder,
                UpdateSplashLook.For(window, version), UpdateSplashLauncher.ShownWait);
            // After an update, the splash that covered it closes once this window has drawn (Background runs after render).
            window.Opened += (_, _) => Dispatcher.UIThread.Post(UpdateSplashLauncher.SignalReady, DispatcherPriority.Background);
            WatchForUnexpectedErrors(host, vm);
            // Starting Costas again while it runs brings this window forward instead of a second copy.
            if (host.Instance is { } instance)
                instance.ShowRequested += () => Dispatcher.UIThread.Post(() =>
                {
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                });
            // Exit, not ShutdownRequested: a shutdown for an update is forced and never raises ShutdownRequested, which
            // skipped the final saves (neighbour history, logs) and the services' clean stop.
            desktop.Exit += (_, _) => host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            CloseOnStopSignals(desktop, host);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void ApplyTheme(AppHost host)
    {
        _appearance?.Apply(host.Settings.Current.Appearance);
    }

    // An error nothing caught (a command failing on a driver or system error) used to close the app without a word.
    // Now transmit is stopped, the error is logged and shown on the status line, and the app carries on, unless errors
    // keep coming, which ends it as before (Program.Main still releases PTT on the way out).
    private static void WatchForUnexpectedErrors(AppHost host, MainViewModel vm)
    {
        var policy = new UnexpectedErrorPolicy();
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Error(e.Exception, "Unexpected error on the UI thread");
            Ft8Client.Integrations.Crash.CrashReporter.Capture(e.Exception);
            _ = HaltAsync(host);
            if (!policy.Survive(DateTime.UtcNow)) return;
            e.Handled = true;
            vm.StatusText = UnexpectedErrorPolicy.Describe(e.Exception);
            vm.StatusKind = TextKind.Critical;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "Unobserved task error");
            e.SetObserved();
        };
    }

    // Kept for the life of the app: a registration that is collected stops handling its signal.
    private static readonly List<PosixSignalRegistration> StopSignals = [];

    // Linux: SIGTERM (logout, shutdown, kill), SIGINT (Ctrl+C in the terminal that started Costas) and SIGHUP (that
    // terminal closed) ended Costas at once, and the rigctld and jt9 it started kept running without it, rigctld still
    // holding the radio's port. Now they close Costas the way its close button does: transmit stopped, the log and
    // settings saved, and the child processes stopped. If the window cannot get to it, the children are stopped anyway.
    private static void CloseOnStopSignals(IClassicDesktopStyleApplicationLifetime desktop, AppHost host)
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP })
        {
            StopSignals.Add(PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                Log.Information("{Signal} received; closing", context.Signal);
                Dispatcher.UIThread.Post(() => desktop.Shutdown());
                _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ =>
                {
                    Log.Warning("Closing did not finish; stopping rigctld and jt9 and exiting");
                    host.Guard.Dispose();
                    Log.CloseAndFlush();
                    Environment.Exit(1);
                }, TaskScheduler.Default);
            }));
        }
    }

    private static async Task HaltAsync(AppHost host)
    {
        try
        {
            await host.Session.HaltAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "PTT release after an unexpected error failed");
        }
    }
}
