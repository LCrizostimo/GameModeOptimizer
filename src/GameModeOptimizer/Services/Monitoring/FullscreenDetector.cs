using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace GameModeOptimizer.Services.Monitoring;

public sealed record BannerPlacementInfo(
    bool IsExclusiveFullscreen,
    bool HasSecondaryMonitor,
    Rectangle TargetWorkingAreaPixels);

/// <summary>
/// Detecta Tela Cheia Exclusiva via SHQueryUserNotificationState e verifica a existência
/// de um segundo monitor para posicionar o mini-banner de downloads sem interferir no jogo.
/// </summary>
public sealed class FullscreenDetector
{
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    public BannerPlacementInfo GetPlacementInfo()
    {
        var isExclusiveFullscreen = false;
        try
        {
            if (SHQueryUserNotificationState(out var state) == 0)
            {
                isExclusiveFullscreen = state == QUNS_RUNNING_D3D_FULL_SCREEN;
            }
        }
        catch
        {
            isExclusiveFullscreen = false;
        }

        var screens = Forms.Screen.AllScreens;
        var secondary = screens.FirstOrDefault(s => !s.Primary);
        var hasSecondary = secondary is not null;
        var targetScreen = secondary ?? Forms.Screen.PrimaryScreen ?? screens.FirstOrDefault();
        var workingArea = targetScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);

        return new BannerPlacementInfo(isExclusiveFullscreen, hasSecondary, workingArea);
    }
}
