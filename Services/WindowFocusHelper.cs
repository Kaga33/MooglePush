using System;
using System.Runtime.InteropServices;

namespace MooglePush.Services;

/// <summary>
/// 通过安全 Win32 API 判断游戏窗口是否处于后台（非当前焦点窗口）。
/// </summary>
public static class WindowFocusHelper
{
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    /// <summary>
    /// 如果当前前台焦点窗口不属于本游戏进程，则返回 true。
    /// </summary>
    public static bool IsGameInBackground()
    {
        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == nint.Zero)
        {
            return true;
        }

        _ = GetWindowThreadProcessId(foregroundWindow, out var foregroundPid);
        return foregroundPid != (uint)Environment.ProcessId;
    }
}
