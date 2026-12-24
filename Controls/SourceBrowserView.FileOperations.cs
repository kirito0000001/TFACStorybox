using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

public sealed partial class SourceBrowserView : UserControl
{
    // ---------------- 写操作（新建 / 重命名 / 删除） ----------------

    /// <summary>显示单行文本输入对话框，返回去除首尾空白的名称；取消或空输入返回 null。</summary>
    private async Task<string?> PromptAsync(string title, string message, string initial)
    {
        var box = new TextBox
        {
            Text = initial,
            MinWidth = 320
        };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = message,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(box);

        var result = await ToolboxDialog.ShowWithResultAsync(
            XamlRoot,
            title,
            panel,
            "确定",
            "取消",
            _ => { });

        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        var text = box.Text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private async Task NewFolderAsync(string? parentDirectory = null)
    {
        // 右键文件夹卡片时在卡片所在目录创建，否则在当前目录创建。
        var targetParent = parentDirectory ?? CurrentPath;
        var parentRelative = GetRelativePath(targetParent);
        if (IsInsideArchive(parentRelative))
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "这里不能新建文件夹",
                "「规整前原件」是只读的。要整理就在它外面建自己的文件夹。",
                owner: this);
            return;
        }

        var parentDepth = string.IsNullOrEmpty(parentRelative) ? 1 : parentRelative.Split('/').Length + 1;
        if (parentDepth >= SourceFileRules.MaxDepth)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "目录太深了",
                $"最多 {SourceFileRules.MaxDepth} 层（含「源文件」这一层）。再深的目录找东西反而更慢。",
                owner: this);
            return;
        }

        var name = await PromptAsync("新建文件夹", "名字不能带路径分隔符。", string.Empty);
        if (name is null)
        {
            return;
        }

        if (!IsValidName(name))
        {
            ShowInvalidNameTip();
            return;
        }

        try
        {
            var target = Path.Combine(targetParent, name);
            if (Directory.Exists(target) || File.Exists(target))
            {
                TipToast.Show(TipToastSeverity.Warning, "同名文件夹已存在", name, owner: this);
                return;
            }

            Directory.CreateDirectory(target);
            InvalidateFolderSummaries();
            Fill();
            LogUserAction($"[新建] 源文件夹：{GetRelativePath(target)}");
            TipToast.Show(TipToastSeverity.Success, "文件夹已创建", name, owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"新建源文件夹失败：{name}", error);
            TipToast.Show(TipToastSeverity.Error, "新建文件夹失败", error.Message, owner: this);
        }
    }

    private async Task RenameFolderAsync(string name, string relativePath, string directoryPath)
    {
        var input = await PromptAsync("重命名文件夹", $"当前名称：{name}", name);
        if (input is null || string.Equals(input, name, StringComparison.Ordinal))
        {
            return;
        }

        if (!IsValidName(input))
        {
            ShowInvalidNameTip();
            return;
        }

        try
        {
            var parent = Path.GetDirectoryName(directoryPath)!;
            var target = Path.Combine(parent, input);
            if (Directory.Exists(target) || File.Exists(target))
            {
                TipToast.Show(TipToastSeverity.Warning, "同名文件夹已存在", input, owner: this);
                return;
            }

            Directory.Move(directoryPath, target);
            InvalidateFolderSummaries();
            Fill();
            LogUserAction($"[重命名] 源文件夹：{name} → {input}");
            TipToast.Show(TipToastSeverity.Success, "已重命名", input, owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"重命名源文件夹失败：{directoryPath} → {input}", error);
            TipToast.Show(TipToastSeverity.Error, "重命名失败", error.Message, owner: this);
        }
    }

    private async Task DeleteFolderAsync(string name, string directoryPath)
    {
        var itemCount = 0;
        try
        {
            itemCount = await Task.Run(() => Directory
                .EnumerateFileSystemEntries(
                    directoryPath,
                    "*",
                    new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        AttributesToSkip = 0
                    })
                .Count());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"统计待删除文件夹项数失败：{directoryPath}", error);
        }

        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "删除文件夹",
            $"确定删除「{name}」吗？\n\n"
            + $"这里面有 {itemCount} 个文件/子目录，会**一起移到回收站**。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        try
        {
            RecycleBinUtility.DeleteDirectory(directoryPath);
            InvalidateFolderSummaries();
            Fill();
            LogUserAction($"[删除] 源文件夹：{name}（{itemCount} 项）");
            TipToast.Show(TipToastSeverity.Success, "文件夹已删除", name, owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"删除源文件夹失败：{directoryPath}", error);
            TipToast.Show(TipToastSeverity.Error, "删除失败", error.Message, owner: this);
        }
    }

    /// <summary>Windows 不允许的字符 + 结尾的点和空格。</summary>
    private static bool IsValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        return name.Trim().Length > 0 && name[^1] is not '.' and not ' ';
    }

    /// <summary>输入的名字不合法时给一句原因；不然弹窗关掉后什么都没发生。</summary>
    private void ShowInvalidNameTip()
    {
        TipToast.Show(
            TipToastSeverity.Warning,
            "名字不合法",
            "不能包含 \\ / : * ? \" < > |，也不能以点或空格结尾。",
            owner: this);
    }

    /// <summary>是否是固定的第一/二层（不可改名、移动或删除）。</summary>
    private static bool IsLockedFolder(string relativePath) => SourceFileRules.IsLockedFolder(relativePath);

    private static bool IsInsideArchive(string relativePath) => SourceFileRules.IsInsideArchive(relativePath);

    /// <summary>重命名文件，保留原扩展名。</summary>
    private async Task RenameFileAsync(string path)
    {
        var currentName = Path.GetFileNameWithoutExtension(path);
        var input = await PromptAsync(
            "重命名源文件",
            $"当前名称：{Path.GetFileName(path)}（扩展名不变）",
            currentName);
        if (input is null || string.Equals(input, currentName, StringComparison.Ordinal))
        {
            return;
        }

        if (!IsValidName(input))
        {
            ShowInvalidNameTip();
            return;
        }

        try
        {
            var target = Path.Combine(Path.GetDirectoryName(path)!, input + Path.GetExtension(path));
            if (File.Exists(target) || Directory.Exists(target))
            {
                TipToast.Show(TipToastSeverity.Warning, "同名文件已存在", Path.GetFileName(target), owner: this);
                return;
            }

            File.Move(path, target);
            InvalidateFolderSummaries();
            Fill();
            LogUserAction($"[重命名] 源文件：{Path.GetFileName(path)} → {Path.GetFileName(target)}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"重命名源文件失败：{path}", error);
            TipToast.Show(TipToastSeverity.Error, "重命名失败", error.Message, owner: this);
        }
    }

    /// <summary>删除文件到回收站。</summary>
    private async Task DeleteFileAsync(string path)
    {
        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "删除源文件",
            $"确定删除 {Path.GetFileName(path)} 吗？\n\n会移到回收站，需要的话还能捞回来。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        try
        {
            RecycleBinUtility.DeleteFile(path);
            InvalidateFolderSummaries();
            Fill();
            LogUserAction($"[删除] 源文件：{Path.GetFileName(path)}");
            TipToast.Show(TipToastSeverity.Success, "源文件已删除", Path.GetFileName(path), owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"删除源文件失败：{path}", error);
            TipToast.Show(TipToastSeverity.Error, "删除失败", error.Message, owner: this);
        }
    }
}
