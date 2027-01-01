using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace GameModeOptimizer.Views;

public partial class MainWindow : Window
{
    public bool AllowExit { get; set; }

    public MainWindow()
    {
        InitializeComponent();
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (MainTabs is null)
            return;

        if (sender is System.Windows.Controls.RadioButton rb && int.TryParse(rb.Tag?.ToString(), out var index))
        {
            MainTabs.SelectedIndex = index;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowExit)
        {
            // Minimiza para a bandeja do sistema em vez de encerrar o app
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }
}
