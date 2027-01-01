using System;
using System.Collections.ObjectModel;
using System.Linq;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;

namespace GameModeOptimizer.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly ConfigStore _configStore;
    private AppConfig _config;
    private bool _isGameModeActive;
    private bool _isAutoDetectionPaused;
    private string _autoDetectionStatusText = "Detecção automática ativa";
    private int _selectedTabIndex;
    private string _storageModeText;
    private string _lastSessionSummary = "Nenhuma sessão registrada ainda.";
    private string _ramFreedText = "0 MB";
    private string _processesClosedText = "0";
    private string _servicesPausedText = "0";
    private bool _startWithWindows;

    public MainViewModel(ConfigStore configStore, AppConfig config, SessionLog? lastLog)
    {
        _configStore = configStore;
        _config = config;
        _startWithWindows = StartupTaskManager.IsEnabled();
        _storageModeText = configStore.IsPortableStorage
            ? $"Modo portátil ({configStore.DataDirectory})"
            : $"Fallback AppData ({configStore.DataDirectory})";

        ProtectedCountText = $"{Safelist.GetAllProtectedNames().Count} processos protegidos";
        LogEntries = new ObservableCollection<string>();

        if (lastLog is not null)
        {
            ApplySessionLog(lastLog);
        }
        else
        {
            LogEntries.Add($"[{DateTime.Now:HH:mm:ss}] Etapa 1 carregada — Safelist ativa e pronta.");
        }

        ToggleGameModeCommand = new RelayCommand(ToggleGameModePlaceholder);
        RunDryRunCommand = new RelayCommand(RunDryRunPlaceholder);
        RestoreAllNowCommand = new RelayCommand(RestoreAllPlaceholder);
    }

    public ObservableCollection<string> LogEntries { get; }

    public RelayCommand ToggleGameModeCommand { get; }
    public RelayCommand RunDryRunCommand { get; }
    public RelayCommand RestoreAllNowCommand { get; }

    public string ProtectedCountText { get; }

    public string StorageModeText
    {
        get => _storageModeText;
        private set => SetProperty(ref _storageModeText, value);
    }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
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

    public void ApplySessionLog(SessionLog log)
    {
        RamFreedText = $"{log.Telemetry.RamFreedMb:F0} MB";
        ProcessesClosedText = log.Telemetry.ProcessesClosedCount.ToString();
        ServicesPausedText = log.Telemetry.ServicesPausedCount.ToString();
        LastSessionSummary = log.IsActive
            ? $"Sessão anterior aberta às {log.StartedAtUtc.ToLocalTime():HH:mm:ss} (pendente de restauração)."
            : $"Última sessão em {log.StartedAtUtc.ToLocalTime():dd/MM HH:mm} — {(log.IsDryRun ? "Simulação" : "Normal")}.";

        LogEntries.Clear();
        foreach (var ev in log.Events.Reverse<string>())
        {
            LogEntries.Add(ev);
        }
    }

    private void ToggleGameModePlaceholder()
    {
        AddLog("Ativação real do Modo Game será conectada na Etapa 2 (Motor de Otimização).");
    }

    private void RunDryRunPlaceholder()
    {
        AddLog("Modo Simulação (Dry-Run) será conectado na Etapa 2.");
    }

    private void RestoreAllPlaceholder()
    {
        AddLog("Restauração de emergência será conectada na Etapa 2.");
    }
}
