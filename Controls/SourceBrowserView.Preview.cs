using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GalExcleTools.Controls;

public sealed partial class SourceBrowserView : UserControl
{
    /// <summary>在资源管理器中定位文件或目录。</summary>
    private void RevealInExplorer(string path)
    {
        if (ShellRevealService.TryRevealFile(path, out var error))
        {
            LogUserAction($"[定位] 在资源管理器中显示：{path}");
            return;
        }

        ToolboxLog.Warn($"在资源管理器中定位失败：{path}", error);
        TipToast.Show(TipToastSeverity.Error, "定位失败", "详情已写入 Log。", owner: this);
    }

    /// <summary>图片走内置预览，其余交给系统关联程序。</summary>
    private void OpenEntry(string path)
    {
        if (IsImage(path))
        {
            LogUserAction($"[预览] 源文件：{Path.GetFileName(path)}");
            OpenPreview(path);
            return;
        }

        LogUserAction($"[打开] 源文件：{Path.GetFileName(path)}");
        OpenFile(path);
    }

    /// <summary>是否是 PSD 文档。</summary>
    private static bool IsPhotoshopDocument(string path) =>
        string.Equals(Path.GetExtension(path), ".psd", StringComparison.OrdinalIgnoreCase);

    /// <summary>用指定画图程序打开文件；未配置或未找到程序时提示选择。</summary>
    private async Task OpenWithPaintingAppAsync(PaintingApp app, string path)
    {
        var result = await PaintingAppLauncher.OpenAsync(HostWindow, app, path);
        if (result == PaintingAppOpenResult.Opened)
        {
            LogUserAction($"[打开] {PaintingAppLauncher.DisplayName(app)}：{Path.GetFileName(path)}");
            return;
        }

        var name = PaintingAppLauncher.DisplayName(app);
        if (result != PaintingAppOpenResult.Cancelled)
        {
            ToolboxLog.Warn($"用 {name} 打开失败：{path}");
        }

        TipToast.Show(
            result == PaintingAppOpenResult.Cancelled ? TipToastSeverity.Info : TipToastSeverity.Warning,
            result == PaintingAppOpenResult.Cancelled ? $"还没有指定 {name}" : $"打开失败：{name}",
            result == PaintingAppOpenResult.Cancelled
                ? $"再点一次「用 {name} 打开」，选它的 exe 即可，之后会记住。"
                : "详情已写入 Log。",
            owner: this);
    }

    private void OpenFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("打开源文件失败。", error);
            TipToast.Show(
                TipToastSeverity.Warning,
                "打不开这个文件",
                "系统里没有关联的程序，或文件正被占用。",
                owner: this);
        }
    }

    // ---------------- 内置图片预览 ----------------

    private static readonly string[] ImageExtensions =
    [
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tif", ".tiff"
    ];

    private readonly List<string> _previewImages = new();
    private int _previewIndex = -1;

    private static bool IsImage(string path) =>
        ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>打开当前目录的图片预览，收集同目录图片作为左右切换序列。</summary>
    private void OpenPreview(string path)
    {
        _previewImages.Clear();
        try
        {
            _previewImages.AddRange(Directory
                .EnumerateFiles(CurrentPath)
                .Where(IsImage)
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"枚举预览图片失败：{CurrentPath}", error);
        }

        _previewIndex = _previewImages.FindIndex(
            file => string.Equals(file, path, StringComparison.OrdinalIgnoreCase));
        if (_previewIndex < 0)
        {
            _previewImages.Add(path);
            _previewIndex = _previewImages.Count - 1;
        }

        ShowPreviewAt(_previewIndex);
        PreviewOverlay.Visibility = Visibility.Visible;
    }

    private void ShowPreviewAt(int index)
    {
        if (_previewImages.Count == 0)
        {
            return;
        }

        _previewIndex = ((index % _previewImages.Count) + _previewImages.Count) % _previewImages.Count;
        var path = _previewImages[_previewIndex];

        try
        {
            PreviewImage.Source = new BitmapImage(new Uri(Path.GetFullPath(path)));
        }
        catch (UriFormatException error)
        {
            ToolboxLog.Warn($"预览地址无效：{path}", error);
            PreviewImage.Source = null;
        }

        PreviewTitle.Text = $"{Path.GetFileName(path)}　（{_previewIndex + 1}/{_previewImages.Count}）";
        PreviewPrevButton.IsEnabled = _previewImages.Count > 1;
        PreviewNextButton.IsEnabled = _previewImages.Count > 1;
    }

    private bool ClosePreview()
    {
        if (PreviewOverlay.Visibility != Visibility.Visible)
        {
            return false;
        }

        PreviewOverlay.Visibility = Visibility.Collapsed;
        PreviewImage.Source = null;
        return true;
    }

    private bool ClosePreviewByUser()
    {
        if (!ClosePreview())
        {
            return false;
        }

        var name = _previewIndex >= 0 && _previewIndex < _previewImages.Count
            ? Path.GetFileName(_previewImages[_previewIndex])
            : string.Empty;
        LogUserAction($"[预览] 关闭：{name}");
        return true;
    }
}
