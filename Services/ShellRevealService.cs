using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GalExcleTools.Services;

/// <summary>
/// 「在资源管理器里定位 / 打开」的**唯一**实现。
///
/// 【为什么不用 <c>explorer.exe /select,</c>】那是命令行参数，Explorer 在几种情况下会忽略它
/// （路径里带逗号、同目录已经有窗口、被策略接管……），表现就是"只打开了文件夹、没有选中"。
/// 用户 2026-12-13：「能顺便选中素材吗，现在只是单纯打开文件夹，还得找素材」。
///
/// Windows 给这类需求的标准接口是 <see cref="SHOpenFolderAndSelectItems"/>：
/// 传文件的 PIDL、cidl = 0，Explorer 会打开父目录并选中这一项 ——
/// 各种"在资源管理器中显示"的程序走的都是它。
/// </summary>
internal static class ShellRevealService
{
    /// <summary>打开 <paramref name="filePath"/> 所在目录并选中它。失败返回 false，原因放 <paramref name="error"/>。</summary>
    public static bool TryRevealFile(string filePath, out Exception? error)
    {
        error = null;
        try
        {
            var pidl = ILCreateFromPath(filePath);
            if (pidl == IntPtr.Zero)
            {
                error = new InvalidOperationException($"无法解析路径：{filePath}");
                return false;
            }

            try
            {
                // cidl = 0：pidl 本身就是要选中的那一项，不再单列 apidl。
                var result = SHOpenFolderAndSelectItems(pidl, 0, null, 0);
                if (result < 0)
                {
                    error = Marshal.GetExceptionForHR(result) ??
                        new InvalidOperationException($"定位失败（0x{result:X8}）：{filePath}");
                    return false;
                }

                return true;
            }
            finally
            {
                ILFree(pidl);
            }
        }
        catch (Exception exception)
        {
            error = exception;
            return false;
        }
    }

    /// <summary>打开一个目录（不选中任何东西）。失败返回 false。</summary>
    public static bool TryOpenFolder(string folderPath, out Exception? error)
    {
        error = null;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = folderPath,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception exception)
        {
            error = exception;
            return false;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ILCreateFromPath(string pszPath);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr[]? apidl, uint dwFlags);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);
}
