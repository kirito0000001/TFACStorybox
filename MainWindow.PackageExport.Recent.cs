using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AxTools.UpdateKit;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools;

/// <summary>
/// 「导出项目」整页的「本次修改」模式（短期合作）：按文件修改时间筛选范围。
/// </summary>
public sealed partial class MainWindow
{

    private StackPanel BuildRecentChangesPanel()
    {
        var panel = new StackPanel { Spacing = 14, Margin = new Thickness(0, 10, 0, 0) };

        panel.Children.Add(new TextBlock
        {
            Text = "导出本次修改",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
            Text = "只打包「这段时间里改过的文件」，包含剧情、配置、素材索引和素材本体。"
                + "适合短期合作：不用 git、不用建分支，发个包对方导入即可。"
        });

        var rangeCombo = new ComboBox
        {
            Header = "从什么时候起算",
            MinWidth = 240,
            SelectedIndex = 2
        };
        foreach (var (label, hours) in RecentRangeOptions)
        {
            rangeCombo.Items.Add(new ComboBoxItem { Content = label, Tag = hours });
        }

        _recentRangeCombo = rangeCombo;
        rangeCombo.SelectionChanged += (_, _) => _ = RefreshRecentChangesAsync();
        panel.Children.Add(rangeCombo);

        // 范围：整包口径（默认）还是「只按当前勾选树」
        var wholeRadio = new RadioButton
        {
            Content = "按整包范围找改动（推荐：素材 + 剧情 + 语音）",
            GroupName = "RecentRange",
            IsChecked = true
        };
        var checkedRadio = new RadioButton
        {
            Content = "只在当前勾选树里找改动（排除源文件等大件）",
            GroupName = "RecentRange"
        };
        _recentWholeRadio = wholeRadio;
        _recentCheckedRadio = checkedRadio;
        wholeRadio.Checked += (_, _) => _ = RefreshRecentChangesAsync();
        checkedRadio.Checked += (_, _) => _ = RefreshRecentChangesAsync();
        panel.Children.Add(wholeRadio);
        panel.Children.Add(checkedRadio);

        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
            Text = "「源文件」默认不进这个包：PSD 之类的工程件一天能改几个 G，"
                + "短期合作通常只在需要原件时才单独发。要带就选第二个选项并勾上源文件。"
        });

        var summary = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.85,
            Text = "正在统计…"
        };
        _recentSummaryText = summary;
        panel.Children.Add(summary);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        var refresh = new Button { Content = "重新统计" };
        refresh.Click += async (_, _) => await RefreshRecentChangesAsync();
        buttons.Children.Add(refresh);

        var export = new Button
        {
            Content = "选择保存位置并导出",
            Height = 36,
            IsEnabled = false
        };
        _recentExportButton = export;
        export.Click += async (_, _) => await ExportRecentChangesAsync();
        buttons.Children.Add(export);
        panel.Children.Add(buttons);

        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        };
        _recentStatusText = status;
        panel.Children.Add(status);

        return panel;
    }

    private DateTimeOffset? ReadRecentThreshold()
    {
        if (_recentRangeCombo?.SelectedItem is not ComboBoxItem { Tag: int hours })
        {
            return DateTimeOffset.Now.AddDays(-1);
        }

        return hours <= 0 ? null : DateTimeOffset.Now.AddHours(-hours);
    }

    private IReadOnlyList<PackagePathScope> ReadRecentScopes()
    {
        if (_recentCheckedRadio?.IsChecked == true && _packageSelection is { } selection)
        {
            return selection.ExpandScopes();
        }

        // 整包口径：项目数据 + 素材 + 语音（和默认勾选一致），不含源文件/派生/缓存/孤儿。
        return
        [
            new PackagePathScope("Chapters", Array.Empty<string>()),
            new PackagePathScope("Tools", Array.Empty<string>()),
            new PackagePathScope("Assets", Array.Empty<string>()),
            new PackagePathScope("Voice", Array.Empty<string>())
        ];
    }

    private async Task RefreshRecentChangesAsync()
    {
        if (_recentSummaryText is null || _currentProject is not { } project)
        {
            return;
        }

        var threshold = ReadRecentThreshold();
        var scopes = ReadRecentScopes();
        if (scopes.Count == 0)
        {
            _recentSummaryText.Text = "当前勾选树没有勾任何东西。";
            if (_recentExportButton is not null)
            {
                _recentExportButton.IsEnabled = false;
            }

            return;
        }

        _recentSummaryText.Text = "正在统计…";
        try
        {
            var service = _currentProjectPackageService ??= new PackageSelectionService();
            var (count, bytes) = await service.MeasureModifiedSinceAsync(
                project.Path,
                scopes,
                threshold,
                CancellationToken.None);

            var rangeText = threshold is null
                ? "不限时间"
                : $"{threshold.Value.ToLocalTime():yyyy-MM-dd HH:mm} 之后";
            _recentSummaryText.Text = count == 0
                ? $"这段时间没有改动（{rangeText}）。"
                : $"{rangeText}：{count} 个文件 / {PackageSizeFormatter.FormatBytes(bytes)}。";

            if (_recentExportButton is not null)
            {
                _recentExportButton.IsEnabled = count > 0;
            }
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Error, "统计本次修改失败。", error);
            _recentSummaryText.Text = "统计失败：" + error.Message;
            if (_recentExportButton is not null)
            {
                _recentExportButton.IsEnabled = false;
            }
        }
    }

    private async Task ExportRecentChangesAsync()
    {
        if (_currentProject is not { } project)
        {
            return;
        }

        var threshold = ReadRecentThreshold();
        var scopes = ReadRecentScopes();
        if (scopes.Count == 0)
        {
            await _dialogService.ShowAsync(new DialogRequest(
                "没有可导出的内容",
                "当前勾选树是空的。",
                "好",
                "关闭"));
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"{SanitizeBackupFileName(project.Name)}_本次修改_{DateTime.Now:yyyyMMdd_HHmm}"
        };
        picker.FileTypeChoices.Add("项目包", [".zip"]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSaveFileAsync();
        if (file is null || string.IsNullOrWhiteSpace(file.Path))
        {
            return;
        }

        if (_recentExportButton is not null)
        {
            _recentExportButton.IsEnabled = false;
        }

        if (_recentStatusText is not null)
        {
            _recentStatusText.Text = "正在打包…";
        }

        try
        {
            var service = _currentProjectPackageService ??= new PackageSelectionService();
            var manifest = new WorkspacePackageManifest
            {
                PackageType = WorkspacePackageManifest.ProjectPackageTypeValue,
                PackageId = Guid.NewGuid().ToString("N"),
                ExportedAt = DateTimeOffset.Now,
                ToolVersion = AppVersionService.GetDisplayVersion(),
                Name = project.Name,
                Code = project.Code,
                FolderName = project.FolderName,
                ChapterCount = _projectWorkspaceService.GetChapters(project).Count
            };

            var progress = new Progress<PackageSelectionProgress>(update =>
            {
                if (_recentStatusText is not null)
                {
                    _recentStatusText.Text = update.Message;
                }
            });

            var exported = await service.CreatePackageAsync(
                project.Path,
                scopes,
                file.Path,
                manifest,
                encryption: null,
                keyMaterial: null,
                progress,
                CancellationToken.None,
                threshold);

            AppendLog(LogKind.User, $"已导出本次修改：{Path.GetFileName(exported)}");
            if (_recentStatusText is not null)
            {
                _recentStatusText.Text = $"已导出：{Path.GetFileName(exported)}";
            }

            await RefreshRecentChangesAsync();
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Error, "导出本次修改失败。", error);
            if (_recentStatusText is not null)
            {
                _recentStatusText.Text = "导出失败：" + error.Message;
            }

            await _dialogService.ShowAsync(new DialogRequest(
                "导出失败",
                error.Message,
                "好",
                "关闭"));
        }
        finally
        {
            if (_recentExportButton is not null)
            {
                _recentExportButton.IsEnabled = true;
            }
        }
    }

}
