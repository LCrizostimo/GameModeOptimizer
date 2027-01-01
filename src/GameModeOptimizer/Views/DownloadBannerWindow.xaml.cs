using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using GameModeOptimizer.ViewModels;

namespace GameModeOptimizer.Views;

public sealed class ActiveDownloadItemViewModel : ObservableObject
{
    private bool _keepOpen = true;

    public string DisplayName { get; init; } = string.Empty;
    public string ProcessName { get; init; } = string.Empty;
    public double SpeedKbps { get; init; }

    public string SpeedDisplay => SpeedKbps >= 1024
        ? $"{SpeedKbps / 1024.0:F2} MB/s"
        : $"{SpeedKbps:F0} KB/s";

    public bool KeepOpen
    {
        get => _keepOpen;
        set => SetProperty(ref _keepOpen, value);
    }
}

/// <summary>
/// Mini-banner discreto no canto superior direito configurado com WS_EX_NOACTIVATE,
/// ShowActivated="False" e WM_MOUSEACTIVATE=MA_NOACTIVATE para nunca roubar o foco do jogo.
/// </summary>
public partial class DownloadBannerWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;

    private readonly List<ActiveDownloadItemViewModel> _items;
    private readonly Rectangle _targetWorkingAreaPixels;
    private readonly TaskCompletionSource<HashSet<string>> _completion = new();
    private readonly DispatcherTimer _timer;
    private int _remainingSeconds;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    public DownloadBannerWindow(
        List<ActiveDownloadItemViewModel> items,
        Rectangle targetWorkingAreaPixels,
        int timeoutSeconds = 10)
    {
        InitializeComponent();

        _items = items;
        _targetWorkingAreaPixels = targetWorkingAreaPixels;
        _remainingSeconds = Math.Clamp(timeoutSeconds, 3, 30);

        DownloadsList.ItemsSource = _items;
        CountdownText.Text = $"{_remainingSeconds}s";

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTimerTick;

        Loaded += (_, _) =>
        {
            PositionTopRight();
            _timer.Start();
        };
    }

    public Task<HashSet<string>> ShowAndWaitAsync()
    {
        Show();
        return _completion.Task;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));

        if (HwndSource.FromHwnd(hwnd) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }

        return IntPtr.Zero;
    }

    private void PositionTopRight()
    {
        var dpiX = 1.0;
        var dpiY = 1.0;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            dpiX = source.CompositionTarget.TransformFromDevice.M11;
            dpiY = source.CompositionTarget.TransformFromDevice.M22;
        }

        var rightDip = _targetWorkingAreaPixels.Right * dpiX;
        var topDip = _targetWorkingAreaPixels.Top * dpiY;

        Left = rightDip - ActualWidth - 16;
        Top = topDip + 16;
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        _remainingSeconds--;
        CountdownText.Text = $"{Math.Max(0, _remainingSeconds)}s";

        if (_remainingSeconds <= 0)
        {
            FinishAndClose();
        }
    }

    private void OnApplyNowClick(object sender, RoutedEventArgs e)
    {
        FinishAndClose();
    }

    private void FinishAndClose()
    {
        _timer.Stop();
        var keepSet = _items
            .Where(i => i.KeepOpen)
            .Select(i => i.ProcessName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        _completion.TrySetResult(keepSet);
        Close();
    }
}
