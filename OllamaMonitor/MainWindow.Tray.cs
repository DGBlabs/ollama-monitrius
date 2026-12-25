using System;
using System.ComponentModel;
using System.Windows;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace OllamaMonitor;

public partial class MainWindow
{
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ContextMenuStrip? _trayMenu;
    private bool _trayExit;
    private bool _sessionEnding;
    private WindowState _trayRestoreState = WindowState.Normal;

    private void InitializeTray()
    {
        _trayMenu = new Forms.ContextMenuStrip();
        var open = _trayMenu.Items.Add("Open Monitor");
        open.Click += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        var shortcut = _trayMenu.Items.Add("Create desktop shortcut");
        shortcut.Click += (_, _) => Dispatcher.Invoke(() => DesktopShortcut.CreateWithFeedback(this));
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        var exit = _trayMenu.Items.Add("Exit");
        exit.Click += (_, _) => Dispatcher.Invoke(() =>
        {
            _trayExit = true;
            Close();
        });
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? Drawing.SystemIcons.Application,
            Text = "Ollama Monitrius",
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        Closing += OnTrayClosing;
        System.Windows.Application.Current.SessionEnding += OnTraySessionEnding;
        Closed += (_, _) =>
        {
            System.Windows.Application.Current.SessionEnding -= OnTraySessionEnding;
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _trayMenu?.Dispose();
            _trayMenu = null;
        };
    }

    private void OnTraySessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _sessionEnding = true;
    }

    private void OnTrayClosing(object? sender, CancelEventArgs e)
    {
        if (_trayExit || _sessionEnding || _trayIcon == null)
            return;
        e.Cancel = true;
        if (WindowState != WindowState.Minimized)
            _trayRestoreState = WindowState;
        Hide();
    }

    private void RestoreFromTray()
    {
        if (_closing || _trayExit) return;
        if (!IsVisible)
        {
            WindowState = _trayRestoreState;
            Show();
        }
        else if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }
}


