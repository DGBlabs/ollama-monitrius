using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;

namespace OllamaMonitor;

public partial class App : Application
{
    private Mutex? _instance;
    private bool _ownsInstance;
    private WebApplication? _proxy;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _instance = new Mutex(false, @"Local\OllamaMonitor.Unified.v1");
            try { _ownsInstance = _instance.WaitOne(0); }
            catch (AbandonedMutexException) { _ownsInstance = true; }
            if (!_ownsInstance)
            {
                MessageBox.Show("Ollama Monitrius is already running. Check the system tray.", "Ollama Monitrius");
                Shutdown();
                return;
            }
            Task.Run(async () =>
            {
                _proxy = global::ProxyHost.Create(Array.Empty<string>());
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await _proxy.StartAsync(timeout.Token);
            }).GetAwaiter().GetResult();
            MainWindow = new MainWindow();
            MainWindow.Show();
            DesktopShortcut.OfferOnce(MainWindow);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Unable to start Ollama Monitrius. Ensure the old proxy is stopped and port 11435 is free.\n\n" + ex.Message,
                "Ollama Monitrius", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_proxy != null)
            {
                var proxy = _proxy;
                Task.Run(async () =>
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try { await proxy.StopAsync(timeout.Token); }
                    finally { await proxy.DisposeAsync(); }
                }).GetAwaiter().GetResult();
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        finally
        {
            if (_ownsInstance) _instance?.ReleaseMutex();
            _instance?.Dispose();
            base.OnExit(e);
        }
    }
}

