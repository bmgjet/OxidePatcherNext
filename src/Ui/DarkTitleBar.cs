using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Oxide.Patcher.Ui;

internal static class DarkTitleBar
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmUseImmersiveDarkModeBefore20H1 = 19;

    public static void Apply(Window window)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        window.Opened += (_, _) =>
        {
            ApplyHandle(window);
            Dispatcher.UIThread.Post(() => ApplyHandle(window), DispatcherPriority.Loaded);
        };

        window.Activated += (_, _) => ApplyHandle(window);
        ApplyHandle(window);
    }

    private static void ApplyHandle(Window window)
    {
        IntPtr handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle != IntPtr.Zero)
        {
            SetDarkMode(handle);
        }
    }

    private static void SetDarkMode(IntPtr handle)
    {
        int enabled = 1;
        int result = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref enabled, sizeof(int));
        if (result != 0)
        {
            DwmSetWindowAttribute(handle, DwmUseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);
}
