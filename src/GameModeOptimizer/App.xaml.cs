using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;
using GameModeOptimizer.Services.Optimization;
using GameModeOptimizer.ViewModels;
using GameModeOptimizer.Views;
using Forms = System.Windows.Forms;

namespace GameModeOptimizer;

public partial class App : System.Windows.Application
{
    private SingleInstanceManager? _singleInstance;
    private Forms.NotifyIcon? _notifyIcon;
    private System.Threading.Timer? _pauseResumeTimer;
    private ConfigStore? _configStore;
    private SessionOrchestrator? _orchestrator;
    private MainViewModel? _mainViewModel;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new SingleInstanceManager();
        if (!_singleInstance.IsFirstInstance)
        {
            _singleInstance.SignalFirstInstance();
            Shutdown();
            return;
        }

        _singleInstance.ActivateRequested += () => Dispatcher.Invoke(ShowMainWindow);
        _singleInstance.StartListening();

        _configStore = new ConfigStore();
        var config = _configStore.LoadConfig();
        var lastLog = _configStore.LoadSessionLog();

        _orchestrator = new SessionOrchestrator(_configStore);
        _mainViewModel = new MainViewModel(
            _configStore,
            config,
            _orchestrator,
            lastLog,
            action => Dispatcher.Invoke(action));
        _mainWindow = new MainWindow { DataContext = _mainViewModel };

        // Crash / queda de luz recovery check
        if (lastLog is { IsActive: true, IsDryRun: false })
        {
            if (config.AutoRestoreOnCrashRecovery)
            {
                _ = _orchestrator.RecoverIfNeededAsync();
            }
            else
            {
                _mainViewModel.AddLog("AVISO: Sessão anterior não foi finalizada. Clique em 'Restaurar Tudo Agora' na aba Logs.");
            }
        }

        SetupSystemTray();

        var startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
            && config.StartMinimizedToTray;

        if (!startMinimized)
        {
            ShowMainWindow();
        }
    }

    private void SetupSystemTray()
    {
        var menu = new Forms.ContextMenuStrip();

        var openItem = new Forms.ToolStripMenuItem("Abrir Painel");
        openItem.Click += (_, _) => Dispatcher.Invoke(ShowMainWindow);

        var toggleItem = new Forms.ToolStripMenuItem("Ativar / Desativar Modo Game");
        toggleItem.Click += (_, _) => Dispatcher.Invoke(() => _mainViewModel?.ToggleGameModeCommand.Execute(null));

        var pauseMenu = new Forms.ToolStripMenuItem("Pausar detecção automática");
        var pause1Hour = new Forms.ToolStripMenuItem("Por 1 hora");
        pause1Hour.Click += (_, _) => Dispatcher.Invoke(() => PauseAutoDetection(TimeSpan.FromHours(1), "Detecção pausada por 1 hora"));

        var pauseReboot = new Forms.ToolStripMenuItem("Até reiniciar o app");
        pauseReboot.Click += (_, _) => Dispatcher.Invoke(() => PauseAutoDetection(null, "Detecção pausada até reiniciar"));

        var resumeItem = new Forms.ToolStripMenuItem("Retomar agora");
        resumeItem.Click += (_, _) => Dispatcher.Invoke(ResumeAutoDetection);

        pauseMenu.DropDownItems.Add(pause1Hour);
        pauseMenu.DropDownItems.Add(pauseReboot);
        pauseMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
        pauseMenu.DropDownItems.Add(resumeItem);

        var restoreItem = new Forms.ToolStripMenuItem("Restaurar Tudo Agora");
        restoreItem.Click += (_, _) => Dispatcher.Invoke(() => _mainViewModel?.RestoreAllNowCommand.Execute(null));

        var exitItem = new Forms.ToolStripMenuItem("Sair");
        exitItem.Click += (_, _) => Dispatcher.Invoke(ExitApplication);

        menu.Items.Add(openItem);
        menu.Items.Add(toggleItem);
        menu.Items.Add(pauseMenu);
        menu.Items.Add(restoreItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Text = "GameMode Optimizer",
            Icon = SystemIcons.Shield,
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowMainWindow);
    }

    private void PauseAutoDetection(TimeSpan? duration, string message)
    {
        _pauseResumeTimer?.Dispose();
        _pauseResumeTimer = null;

        _mainViewModel?.SetAutoDetectionPause(true, message);

        if (duration.HasValue)
        {
            _pauseResumeTimer = new System.Threading.Timer(
                _ => Dispatcher.Invoke(ResumeAutoDetection),
                null,
                duration.Value,
                Timeout.InfiniteTimeSpan);
        }
    }

    private void ResumeAutoDetection()
    {
        _pauseResumeTimer?.Dispose();
        _pauseResumeTimer = null;
        _mainViewModel?.SetAutoDetectionPause(false, "Detecção automática ativa");
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null)
            return;

        if (!_mainWindow.IsVisible)
            _mainWindow.Show();

        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;

        _mainWindow.Activate();
    }

    private void ExitApplication()
    {
        _pauseResumeTimer?.Dispose();
        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }

        if (_mainWindow is not null)
        {
            _mainWindow.AllowExit = true;
            _mainWindow.Close();
        }

        _singleInstance?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pauseResumeTimer?.Dispose();
        _notifyIcon?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
