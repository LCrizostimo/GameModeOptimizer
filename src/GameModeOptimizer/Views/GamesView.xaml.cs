using System.Windows;
using GameModeOptimizer.Services.Monitoring;
using GameModeOptimizer.ViewModels;

namespace GameModeOptimizer.Views;

public partial class GamesView : System.Windows.Controls.UserControl
{
    public GamesView()
    {
        InitializeComponent();
    }

    private void OnCaptureCandidateClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn
            && btn.Tag is RunningWindowCandidate candidate
            && DataContext is MainViewModel vm)
        {
            vm.CaptureRunningWindow(candidate);
        }
    }
}
