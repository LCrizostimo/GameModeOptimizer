using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GameModeOptimizer.Views;

public partial class MainWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public bool AllowExit { get; set; }

    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        EnableDarkTitleBar();
    }

    private void EnableDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
                return;

            int useImmersiveDarkMode = 1;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useImmersiveDarkMode, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useImmersiveDarkMode, sizeof(int));
            }
        }
        catch
        {
            // Ignora em builds antigas sem suporte ao DWM dark mode
        }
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
