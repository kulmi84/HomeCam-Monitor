#if BETA
namespace HomeCamMonitor;

internal sealed partial class MonitorForm
{
    private readonly System.Windows.Forms.Timer manualRestoreTimer = new();
    private bool ManualForegroundActive => manualRestoreTimer.Enabled && settings.ManualRestoreKeepForeground;

    private void ArmManualRestoreTimer()
    {
        var wasForeground = ManualForegroundActive;
        if (!motionRestoreTimer.Enabled && (!settings.ManualRestoreKeepForeground || !settings.DismissMotionForegroundOnOutsideClick || settings.AlwaysOnTop))
            ReleaseMotionMouseHook();
        manualRestoreTimer.Stop();
        if ((!settings.MinimizeAfterManualRestore && !settings.ManualRestoreKeepForeground) || settings.AlwaysOnTop ||
            WindowState == FormWindowState.Minimized || motionRestoreTimer.Enabled)
        {
            if (wasForeground) TopMost = PinWhileVisible || motionRestoreTimer.Enabled;
            return;
        }
        manualRestoreTimer.Interval = Math.Clamp(settings.ManualRestoreSeconds, 3, 300) * 1000;
        manualRestoreTimer.Start();
        TopMost = PinWhileVisible || (ManualForegroundActive && !sentToBackground);
        if (TopMost) WatchOutsideClicks();
        PositionOverlays();
    }

    private void CheckManualRestoreTimeout() => CheckManualRestoreTimeout(Bounds.Contains(Cursor.Position));

    internal void CheckManualRestoreTimeout(bool pointerInside)
    {
        if (fullscreen) return;
        manualRestoreTimer.Stop();
        if (settings.AlwaysOnTop || closing || WindowState == FormWindowState.Minimized || motionRestoreTimer.Enabled)
        {
            if (WindowState != FormWindowState.Minimized) TopMost = PinWhileVisible || motionRestoreTimer.Enabled;
            return;
        }
        if ((settings.MinimizeAfterManualRestore || settings.ManualRestoreKeepForeground) &&
            (activeSettingsDialog is { IsDisposed: false, Visible: true } || (!sentToBackground && pointerInside)))
        {
            ArmManualRestoreTimer();
            return;
        }
        ReleaseMotionMouseHook();
        TopMost = PinWhileVisible;
        PositionOverlays();
        if (settings.MinimizeAfterManualRestore)
        {
            MinimizeWindow();
        }
    }
}
#endif
