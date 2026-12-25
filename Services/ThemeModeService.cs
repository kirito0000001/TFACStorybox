using System;
using Microsoft.Win32;

namespace GalExcleTools.Services;

/// <summary>
/// 界面主题的三种口径：跟随 Windows / 固定浅色 / 固定深色。
///
/// <para>老版本只有一个 bool <c>NightModeEnabled</c>；新版 <c>ThemeMode</c> 缺失时继续按它走，
/// 不把已有用户的主题偏好冲掉。</para>
/// </summary>
internal static class ThemeModeService
{
    public const string System = "System";
    public const string Light = "Light";
    public const string Dark = "Dark";

    /// <summary>设置页主题单选弹窗的下标顺序：跟随系统（0）/ 浅色（1）/ 深色（2）。</summary>
    public static string FromIndex(int index) => index switch
    {
        0 => System,
        2 => Dark,
        _ => Light
    };

    public static int ToIndex(string? mode, bool legacyNightMode)
    {
        var normalized = Normalize(mode, legacyNightMode);
        return normalized == System ? 0 : normalized == Dark ? 2 : 1;
    }

    public static string Normalize(string? mode, bool legacyNightMode)
    {
        if (string.Equals(mode, System, StringComparison.OrdinalIgnoreCase))
        {
            return System;
        }

        if (string.Equals(mode, Dark, StringComparison.OrdinalIgnoreCase))
        {
            return Dark;
        }

        if (string.Equals(mode, Light, StringComparison.OrdinalIgnoreCase))
        {
            return Light;
        }

        return legacyNightMode ? Dark : Light;
    }

    /// <summary>按当前设置（含“跟随系统”的实时解析）算出最终是不是深色。</summary>
    public static bool IsDark(string? mode, bool legacyNightMode)
    {
        var normalized = Normalize(mode, legacyNightMode);
        return normalized switch
        {
            Dark => true,
            Light => false,
            _ => SystemUsesDarkTheme()
        };
    }

    /// <summary>
    /// 读 Windows 的「应用使用浅色主题」开关。
    /// 注册表值：0 = 深色，1 = 浅色；读不到（组策略/旧系统）时保守按浅色。
    /// </summary>
    public static bool SystemUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }
}
