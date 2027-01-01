using System;
using System.Collections.Generic;
using System.Linq;
using GameModeOptimizer.Models;

namespace GameModeOptimizer.ViewModels;

public sealed record DownloadPolicyOption(DownloadPolicy Policy, string Label)
{
    public override string ToString() => Label;
}

public sealed class GameEntryRowViewModel : ObservableObject
{
    public static readonly IReadOnlyList<ProfileOption> ProfileOptions = new List<ProfileOption>
    {
        new(GameProfileType.Competitive, "Competitivo (Rede)"),
        new(GameProfileType.AaaImmersion, "AAA / Imersão (Hardware)"),
        new(GameProfileType.Extreme, "Extremo (Híbrido)")
    };

    public static readonly IReadOnlyList<DownloadPolicyOption> PolicyOptions = new List<DownloadPolicyOption>
    {
        new(DownloadPolicy.AskOnScreen, "Perguntar na hora (Banner 10s)"),
        new(DownloadPolicy.PrioritizeGame, "Prioridade Total ao Jogo"),
        new(DownloadPolicy.ProtectDownloads, "Proteger Downloads Automaticamente")
    };

    private readonly Action _onChanged;
    private ProfileOption _selectedProfile;
    private DownloadPolicyOption _selectedPolicy;
    private bool _closeDiscord;

    public GameEntryRowViewModel(GameEntry model, Action onChanged, Action<GameEntryRowViewModel> onRemove)
    {
        Model = model;
        _onChanged = onChanged;
        _selectedProfile = ProfileOptions.First(o => o.Profile == model.Profile);
        _selectedPolicy = PolicyOptions.First(o => o.Policy == model.DownloadPolicy);
        _closeDiscord = model.CloseDiscord;
        RemoveCommand = new RelayCommand(() => onRemove(this));
    }

    public GameEntry Model { get; }
    public RelayCommand RemoveCommand { get; }

    public string Name => Model.Name;
    public string ExecutableSubtitle => $"{Model.ProcessName}.exe  •  {Model.ExecutablePath}";

    public IReadOnlyList<ProfileOption> AvailableProfiles => ProfileOptions;
    public IReadOnlyList<DownloadPolicyOption> AvailablePolicies => PolicyOptions;

    public ProfileOption SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (SetProperty(ref _selectedProfile, value))
            {
                Model.Profile = value.Profile;
                _onChanged();
            }
        }
    }

    public DownloadPolicyOption SelectedPolicy
    {
        get => _selectedPolicy;
        set
        {
            if (SetProperty(ref _selectedPolicy, value))
            {
                Model.DownloadPolicy = value.Policy;
                _onChanged();
            }
        }
    }

    public bool CloseDiscord
    {
        get => _closeDiscord;
        set
        {
            if (SetProperty(ref _closeDiscord, value))
            {
                Model.CloseDiscord = value;
                _onChanged();
            }
        }
    }
}
