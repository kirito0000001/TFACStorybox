using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

public sealed partial class SourceBrowserView : UserControl
{
    // ---------------- 查重 ----------------

    private SourceDuplicateScanService? _duplicateService;

    /// <summary>一次查重还没跑完时不再开第二批（按钮可连点，两份扫描互相抢对话框）。</summary>
    private bool _isDuplicateScanning;

    /// <summary>扫描源文件区内部及与素材区的重复文件，展示结果并支持清除。</summary>
    public async Task RunDuplicateScanAsync()
    {
        if (string.IsNullOrEmpty(_projectRoot) || _isDuplicateScanning)
        {
            return;
        }

        if (_isImporting)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "导入进行中",
                "等导入完成或取消后再查重。",
                owner: this);
            return;
        }

        _isDuplicateScanning = true;
        _progressOperation = ProgressOperation.DuplicateScan;
        var runVersion = ++_progressRunVersion;
        var cancellation = new CancellationTokenSource();
        _progressCancellation = cancellation;
        _duplicateService ??= new SourceDuplicateScanService();
        LogUserAction("[查重] 开始");

        IReadOnlyList<DuplicateGroup> groups;
        try
        {
            OperationProgress.Start("正在查重", "正在列出文件…");
            var progress = new Progress<DuplicateScanProgress>(update =>
            {
                if (_isDuplicateScanning && runVersion == _progressRunVersion)
                {
                    OperationProgress.Update(update.Message, update.Percent);
                }
            });
            groups = await _duplicateService.ScanAsync(_projectRoot, progress, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "查重已取消",
                "没有改动任何文件。",
                owner: this);
            LogUserAction("[查重] 已取消");
            return;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("源文件查重失败。", error);
            TipToast.Show(TipToastSeverity.Error, "查重失败", error.Message, owner: this);
            return;
        }
        finally
        {
            OperationProgress.Hide();
            _isDuplicateScanning = false;
            if (ReferenceEquals(_progressCancellation, cancellation))
            {
                _progressCancellation = null;
                _progressOperation = ProgressOperation.None;
            }

            cancellation.Dispose();
        }

        LogUserAction($"[查重] 完成：{groups.Count} 组重复");
        if (groups.Count == 0)
        {
            TipToast.Show(
                TipToastSeverity.Success,
                "没有发现重复",
                "源文件区和素材区没有内容相同的文件，源文件区内部也没有重复。",
                owner: this);
            return;
        }

        await ShowDuplicateGroupsAsync(groups);
    }

    private async Task ShowDuplicateGroupsAsync(IReadOnlyList<DuplicateGroup> groups)
    {
        var panel = new StackPanel { Spacing = 18, MinWidth = 420 };

        foreach (var group in groups)
        {
            var block = new StackPanel { Spacing = 0 };

            block.Children.Add(new TextBlock
            {
                Text = $"{FileSystemUtility.FormatFileSize(group.Size)} · {group.Files.Count} 份 · "
                       + (group.Kind == DuplicateGroupKind.CrossRegion ? "跨区" : "源文件区内部"),
                FontSize = 12,
                Opacity = 0.6,
                Margin = new Thickness(0, 0, 0, 2)
            });

            for (var index = 0; index < group.Files.Count; index++)
            {
                block.Children.Add(CreateDuplicateFileRow(group.Files[index], index > 0));
            }

            panel.Children.Add(block);
        }

        var clearRequested = await ToolboxDialog.ShowAsync(
            XamlRoot,
            "查重结果",
            panel,
            "清除重复",
            "关闭");

        if (clearRequested)
        {
            await ClearDuplicatesAsync(groups);
        }
    }

    /// <summary>结果列表的一行：文件名、所在目录和删除按钮；素材区文件不提供删除。</summary>
    private Border CreateDuplicateFileRow(DuplicateFileEntry entry, bool withTopDivider)
    {
        var row = new Grid
        {
            Padding = new Thickness(0, 8, 0, 8),
            ColumnSpacing = 12
        };
        row.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star)
        });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 1 };
        text.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(entry.FullPath),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        });
        text.Children.Add(new TextBlock
        {
            Text = Path.GetDirectoryName(entry.RelativePath) ?? entry.RelativePath,
            FontSize = 11,
            Opacity = 0.55,
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(text, 0);
        row.Children.Add(text);

        if (entry.IsSourceSide)
        {
            var deleteButton = new Button
            {
                Content = "删除",
                FontSize = 12,
                Padding = new Thickness(12, 4, 12, 4),
                VerticalAlignment = VerticalAlignment.Center
            };
            deleteButton.Click += async (_, _) =>
            {
                var confirmed = await ToolboxDialog.ConfirmAsync(
                    XamlRoot,
                    "删除这一份",
                    $"确定删除吗？{Environment.NewLine}{Environment.NewLine}{entry.RelativePath}",
                    "删除",
                    "取消");
                if (!confirmed)
                {
                    return;
                }

                try
                {
                    RecycleBinUtility.DeleteFile(entry.FullPath);
                    deleteButton.IsEnabled = false;
                    deleteButton.Content = "已删除";
                    InvalidateFolderSummaries();
                    Fill();
                    LogUserAction($"[查重] 删除一份：{entry.RelativePath}");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    ToolboxLog.Warn($"删除源文件失败：{entry.FullPath}", error);
                    TipToast.Show(TipToastSeverity.Error, "删除失败", error.Message, owner: this);
                }
            };
            Grid.SetColumn(deleteButton, 1);
            row.Children.Add(deleteButton);
        }

        return new Border
        {
            Child = row,
            BorderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush,
            BorderThickness = withTopDivider ? new Thickness(0, 1, 0, 0) : new Thickness(0)
        };
    }

    /// <summary>
    /// 一键清除：跨区组删源文件区那份，内部组每组留一份（创建时间最早的），素材区一律不动。
    /// </summary>
    private async Task ClearDuplicatesAsync(IReadOnlyList<DuplicateGroup> groups)
    {
        var targets = SourceDuplicateScanService.SelectClearTargets(groups);
        if (targets.Count == 0)
        {
            TipToast.Show(
                TipToastSeverity.Info,
                "没有可清除的",
                "这次结果里没有还能删的源文件区副本。",
                owner: this);
            return;
        }

        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "清除重复",
            $"将把源文件区的 {targets.Count} 个文件移到回收站，素材区一律不动。\n\n"
            + "源文件区内部的每组只留一份（创建时间最早的），其余删掉。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        // 确认期间可能有文件被删除；按当前仍存在的文件重新计算保留项。
        targets = SourceDuplicateScanService.SelectClearTargets(groups);
        if (targets.Count == 0)
        {
            return;
        }

        var pathsToClear = targets.Select(target => target.FullPath).ToList();
        try
        {
            await Task.Run(() =>
            {
                RecycleBinUtility.DeleteAll(pathsToClear);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn("清除重复文件失败。", error);
        }

        var deleted = 0;
        var failed = 0;
        foreach (var path in pathsToClear)
        {
            if (File.Exists(path))
            {
                failed++;
            }
            else
            {
                deleted++;
            }
        }

        _selection.Clear();
        InvalidateFolderSummaries();
        Fill();
        LogUserAction($"[查重] 清除重复：删除 {deleted} 个，失败 {failed} 个");

        if (failed == 0)
        {
            TipToast.Show(
                TipToastSeverity.Success,
                "已清除重复",
                $"移到回收站 {deleted} 个源文件区文件。",
                owner: this);
        }
        else
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "有一部分没删掉",
                $"移到回收站 {deleted} 个，{failed} 个被占用或没权限。",
                owner: this);
        }
    }
}
