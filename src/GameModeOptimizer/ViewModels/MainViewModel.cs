using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;
using GameModeOptimizer.Services.Optimization;

namespace GameModeOptimizer.ViewModels;

public sealed record ProfileOption(GameProfileType Profile, string Label);

public sealed class MainViewModel : ObservableObject
{
    private readonly ConfigStore _configStore;
    private readonly SessionOrchestrator _orchestrator;
    private readonly Action<Action> _dispatchToUi;
    private AppConfig _config;
    private bool _isGameModeActive;
    private bool _isBusy;
    private bool _isAutoDetectionPaused;
    private string _autoDetectionStatusText = "Detecção automática ativa";
    private int _selectedTabIndex;
    private string _storageModeText;
    private string _lastSessionSummary = "Nenhuma sessão registrada ainda.";
    private string _ramFreedText = "0 MB";
    private string _ramBeforeAfterText = "Aguardando primeira sessão";
    private string _processesClosedText = "0";
    private string _servicesPausedText = "0";
    private bool _startWithWindows;
    private ProfileOption _selectedManualProfile;

    public MainViewModel(
        ConfigStore configStore,
        AppConfig config,
        SessionOrchestrator orchestrator,
        SessionLog? lastLog,
        Action<Action> dispatchToUi)
    {
        _configStore = configStore;
        _config = config;
        _orchestrator = orchestrator;
        _dispatchToUi = dispatchToUi;

        _startWithWindows = StartupTaskManager.IsEnabled();
        _storageModeText = configStore.IsPortableStorage
            ? $"Modo portátil ({configStore.DataDirectory})"
            : $"Fallback AppData ({configStore.DataDirectory})";

        ProtectedCountText = $"{Safelist.GetAllProtectedNames().Count} processos protegidos";
        LogEntries = new ObservableCollection<string>();

        ManualProfiles = new List<ProfileOption>
        {
            new(GameProfileType.Competitive, "Competitivo (Foco em Rede)"),
            new(GameProfileType.AaaImmersion, "AAA / Imersão (Foco em Hardware)"),
            new(GameProfileType.Extreme, "Extremo (Híbrido)")
        };
        _selectedManualProfile = ManualProfiles[1];

        _orchestrator.LogEmitted += msg => _dispatchToUi(() => LogEntries.Insert(0, msg));
        _orchestrator.SessionUpdated += session => _dispatchToUi(() => ApplySessionLog(session, replaceEvents: false));

        if (lastLog is not null)
        {
            ApplySessionLog(lastLog, replaceEvents: true);
        }
        else
        {
            AddLog("Engine de Otimização carregada — Safelist ativa e pronta.");
        }

        ToggleGameModeCommand = new RelayCommand(() => _ = ToggleGameModeAsync(), () => !IsBusy);
        RunDryRunCommand = new RelayCommand(() => _ = RunDryRunAsync(), () => !IsBusy);
        RestoreAllNowCommand = new RelayCommand(() => _ = RestoreAllNowAsync(), () => !IsBusy);
    }

    public ObservableCollection<string> LogEntries { get; }
    public IReadOnlyList<ProfileOption> ManualProfiles { get; }

    public RelayCommand ToggleGameModeCommand { get; }
    public RelayCommand RunDryRunCommand { get; }
    public RelayCommand RestoreAllNowCommand { get; }

    public string ProtectedCountText { get; }

    public string StorageModeText
    {
        get => _storageModeText;
        private set => SetProperty(ref _storageModeText, value);
    }

    public ProfileOption SelectedManualProfile
    {
        get => _selectedManualProfile;
        set => SetProperty(ref _selectedManualProfile, value);
    }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                ToggleGameModeCommand.RaiseCanExecuteChanged();
                RunDryRunCommand.RaiseCanExecuteChanged();
                RestoreAllNowCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsGameModeActive
    {
        get => _isGameModeActive;
        set
        {
            if (SetProperty(ref _isGameModeActive, value))
            {
                OnPropertyChanged(nameof(ModeStatusText));
                OnPropertyChanged(nameof(ToggleButtonText));
            }
        }
    }

    public string ModeStatusText => IsGameModeActive ? "Modo Game Ativo" : "Modo Normal";
    public string ToggleButtonText => IsGameModeActive ? "Desativar Modo Game" : "Ativar Modo Game";

    public bool IsAutoDetectionPaused
    {
        get => _isAutoDetectionPaused;
        set => SetProperty(ref _isAutoDetectionPaused, value);
    }

    public string AutoDetectionStatusText
    {
        get => _autoDetectionStatusText;
        set => SetProperty(ref _autoDetectionStatusText, value);
    }

    public string LastSessionSummary
    {
        get => _lastSessionSummary;
        private set => SetProperty(ref _lastSessionSummary, value);
    }

    public string RamFreedText
    {
        get => _ramFreedText;
        private set => SetProperty(ref _ramFreedText, value);
    }

    public string RamBeforeAfterText
    {
        get => _ramBeforeAfterText;
        private set => SetProperty(ref _ramBeforeAfterText, value);
    }

    public string ProcessesClosedText
    {
        get => _processesClosedText;
        private set => SetProperty(ref _processesClosedText, value);
    }

    public string ServicesPausedText
    {
        get => _servicesPausedText;
        private set => SetProperty(ref _servicesPausedText, value);
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (SetProperty(ref _startWithWindows, value))
            {
                var ok = StartupTaskManager.SetEnabled(value);
                _config.StartWithWindows = value && ok;
                _configStore.SaveConfig(_config);
                AddLog(ok
                    ? (value ? "Auto-start elevado ativado no Agendador de Tarefas." : "Auto-start removido do Agendador de Tarefas.")
                    : "Não foi possível alterar a tarefa de inicialização.");
            }
        }
    }

    public void SetAutoDetectionPause(bool paused, string label)
    {
        IsAutoDetectionPaused = paused;
        AutoDetectionStatusText = label;
        AddLog(label);
    }

    public void AddLog(string message)
    {
        LogEntries.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
    }

    public void ApplySessionLog(SessionLog log, bool replaceEvents = true)
    {
        IsGameModeActive = log.IsActive && !log.IsDryRun;
        RamFreedText = log.Telemetry.RamFreedMb >= 1024
            ? $"{log.Telemetry.RamFreedMb / 1024.0:F2} GB"
            : $"{log.Telemetry.RamFreedMb:F0} MB";

        if (log.Telemetry.RamBeforeAvailableMb > 0)
        {
            RamBeforeAfterText = log.IsDryRun
                ? $"Simulação — RAM livre atual: {log.Telemetry.RamBeforeAvailableMb / 1024.0:F1} GB"
                : $"RAM livre: {log.Telemetry.RamBeforeAvailableMb / 1024.0:F1} GB → {log.Telemetry.RamAfterAvailableMb / 1024.0:F1} GB";
        }

        ProcessesClosedText = log.Telemetry.ProcessesClosedCount.ToString();
        ServicesPausedText = log.Telemetry.ServicesPausedCount.ToString();

        LastSessionSummary = log.IsActive && !log.IsDryRun
            ? $"Sessão ativa ({log.TriggerGameName ?? "Manual"}) iniciada às {log.StartedAtUtc.ToLocalTime():HH:mm:ss}."
            : $"Última sessão em {log.StartedAtUtc.ToLocalTime():dd/MM HH:mm} — {(log.IsDryRun ? "Simulação (Dry-Run)" : "Restaurada")}.";

        if (replaceEvents)
        {
            LogEntries.Clear();
            foreach (var ev in log.Events.Reverse<string>())
            {
                LogEntries.Add(ev);
            }
        }
    }

    public async Task ToggleGameModeAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            if (_orchestrator.IsActive)
            {
                await _orchestrator.RestoreAsync();
            }
            else
            {
                _config = _configStore.LoadConfig();
                await _orchestrator.ActivateAsync(_config, SelectedManualProfile.Profile, isDryRun: false);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RunDryRunAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            _config = _configStore.LoadConfig();
            await _orchestrator.ActivateAsync(_config, SelectedManualProfile.Profile, isDryRun: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RestoreAllNowAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            var restored = await _orchestrator.RestoreAsync();
            if (restored is null)
            {
                AddLog("Nenhuma sessão registrada para restaurar.");
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}
