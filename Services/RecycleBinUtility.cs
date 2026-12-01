using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GalExcleTools.Services;

/// <summary>
/// 删除 = 丢进 Windows 回收站，删错了还能捞回来。
///
/// 【为什么】用户 2026-12-01：「删除就移到回收站吧，保险一点」。
/// 素材、源文件、章节这些都是手工整理出来的，误删一次就是重来一遍。
///
/// 【为什么用 SHFileOperation 而不是 IFileOperation】
/// 后者要注册 COM 类工厂、写一堆接口定义，代码翻三倍；
/// 前者一次 P/Invoke 就够，而且"重名怎么处理、权限不够怎么办、回收站满了"
/// 全交给系统 —— 行为跟用户在资源管理器里按 Delete 完全一致。
///
/// 【临时文件不要走这里】回收站是给"用户看得见、删错了要找回"的东西用的。
/// 事务回滚、缓存、日志轮转这些仍然直接 <c>File.Delete</c> ——
/// 它们进回收站只会撑爆回收站、还把速度拖慢。
///
/// 【失败就抛】不做"回收站失败就直删"的兜底 —— 那样恰好会在最需要保险的时候
/// 把文件真删掉，违背这个改动的全部意义。
/// </summary>
internal static class RecycleBinUtility
{
    private const uint FoDelete = 0x0003;

    /// <summary>不弹确认、不弹错误框、不放声音 —— 弹窗由调用方自己负责。</summary>
    private const ushort FofSilent = 0x0004;

    /// <summary>关键：允许撤销，也就是进回收站。少了这个就变成永久删除。</summary>
    private const ushort FofAllowUndo = 0x0040;

    private const ushort FofNoConfirmation = 0x0010;

    private const ushort FofNoErrorUi = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        public IntPtr pFrom;
        public IntPtr pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public IntPtr lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct fileOp);

    /// <summary>删一个文件。文件本来就不在就当成功（和 <c>File.Delete</c> 的语义一致）。</summary>
    public static void DeleteFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!File.Exists(path))
        {
            return;
        }

        DeletePaths([path]);
    }

    /// <summary>删一个目录（连同里面所有东西）。目录本来就不在就当成功。</summary>
    public static void DeleteDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!Directory.Exists(path))
        {
            return;
        }

        DeletePaths([path]);
    }

    /// <summary>
    /// 一次送一批进去 —— <c>pFrom</c> 本来就是双 null 结尾的列表，
    /// 批量删比一个个调用快得多，回收站也只闪一次。
    /// </summary>
    public static void DeleteAll(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var list = new List<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (File.Exists(path) || Directory.Exists(path))
            {
                list.Add(path);
            }
        }

        if (list.Count == 0)
        {
            return;
        }

        DeletePaths(list);
    }

    private static void DeletePaths(IReadOnlyList<string> paths)
    {
        // SHFileOperation 要的是"双 null 结尾"，中间用单个 null 分隔。
        var payload = string.Join('\0', paths) + "\0\0";
        var bytes = Encoding.Unicode.GetBytes(payload);
        var buffer = Marshal.AllocHGlobal(bytes.Length);

        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);

            var op = new ShFileOpStruct
            {
                hwnd = IntPtr.Zero,
                wFunc = FoDelete,
                pFrom = buffer,
                pTo = IntPtr.Zero,
                fFlags = FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi,
                fAnyOperationsAborted = false,
                hNameMappings = IntPtr.Zero,
                lpszProgressTitle = IntPtr.Zero
            };

            var code = SHFileOperation(ref op);
            if (code != 0)
            {
                throw new IOException(
                    $"移到回收站失败（错误码 0x{code:X}）：{string.Join("、", paths)}");
            }

            if (op.fAnyOperationsAborted)
            {
                throw new IOException($"移到回收站被中断：{string.Join("、", paths)}");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
