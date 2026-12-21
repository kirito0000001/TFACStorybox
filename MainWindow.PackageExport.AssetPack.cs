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
/// 「导出项目」整页的「素材增量包」模式（日常更新）：按素材清单差异打包。
/// </summary>
public sealed partial class MainWindow
{

    private StackPanel BuildAssetPackPanel()
    {
        var panel = new StackPanel { Spacing = 16, Margin = new Thickness(0, 10, 0, 0) };

        // ---- 导出 ----
        panel.Children.Add(new TextBlock
        {
            Text = "导出素材增量包",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
            Text = "只装「和上次导出相比新增/变化的素材」。素材本体不进 git，这个包就是传输层；"
                + "导入成功后包会被删掉，避免越堆越多。"
        });

        var planText = new TextBlock { Opacity = 0.8, TextWrapping = TextWrapping.Wrap, Text = "正在分析…" };
        _assetPackPlanText = planText;
        panel.Children.Add(planText);

        var analyzeButton = new Button { Content = "重新分析待发内容" };
        analyzeButton.Click += async (_, _) => await RefreshAssetPackPlanAsync();
        panel.Children.Add(analyzeButton);

        var chunkCombo = new ComboBox
        {
            Header = "分卷大小",
            MinWidth = 220,
            SelectedIndex = 0
        };
        foreach (var (label, bytes) in AssetPackService.ChunkOptions)
        {
            chunkCombo.Items.Add(new ComboBoxItem { Content = label, Tag = bytes });
        }

        _assetPackChunkCombo = chunkCombo;
        panel.Children.Add(chunkCombo);

        var encryptCheck = new CheckBox { Content = "用口令加密（走 QQ 时建议开）" };
        _assetPackEncryptCheck = encryptCheck;
        panel.Children.Add(encryptCheck);

        var passphraseBox = new PasswordBox
        {
            Header = $"口令（至少 {ExportEncryptionService.MinPassphraseLength} 个字符）",
            Visibility = Visibility.Collapsed
        };
        _assetPackPassphraseBox = passphraseBox;
        encryptCheck.Checked += (_, _) => passphraseBox.Visibility = Visibility.Visible;
        encryptCheck.Unchecked += (_, _) => passphraseBox.Visibility = Visibility.Collapsed;
        panel.Children.Add(passphraseBox);

        var exportButton = new Button
        {
            Content = "选择保存位置并导出",
            Height = 40,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = false
        };
        _assetPackExportButton = exportButton;
        exportButton.Click += async (_, _) => await ExportAssetPackAsync();
        panel.Children.Add(exportButton);

        var statusText = new TextBlock { Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
        _assetPackStatusText = statusText;
        panel.Children.Add(statusText);

        panel.Children.Add(new Border
        {
            Height = 1,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Gray),
            Opacity = 0.3
        });

        // ---- 导入 ----
        panel.Children.Add(new TextBlock
        {
            Text = "导入素材增量包",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
            Text = "可以一次选多卷（p1、p2…）。逐个校验 sha256，成功后删除包；"
                + "有任何文件失败就保留包并指出是哪个。"
        });

        var importButton = new Button
        {
            Content = "选择包并导入…",
            Height = 40,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        importButton.Click += async (_, _) => await ImportAssetPacksAsync();
        panel.Children.Add(importButton);

        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.65,
            Text = "加密包会先问口令或恢复码；口令模式和项目包共用一套 TFACPKG1 容器。"
        });

        return panel;
    }

    private async Task RefreshAssetPackPlanAsync()
    {
        if (_assetPackPlanText is null || _currentProject is not { } project)
        {
            return;
        }

        _assetPackPlanText.Text = "正在分析…";
        try
        {
            var plan = await Task.Run(() => _assetPackService.BuildPlan(project));
            _assetPackPlan = plan;
            _assetPackPlanText.Text = plan.IsEmpty
                ? "没有待发内容：清单和上次导出相比没有变化。"
                : $"待发 {plan.Items.Count} 个文件 / {PackageSizeFormatter.FormatBytes(plan.TotalBytes)}"
                    + $"（基准：{(string.IsNullOrEmpty(plan.BaselineCommit) ? "首次导出，包含清单里的全部文件" : plan.BaselineCommit[..Math.Min(7, plan.BaselineCommit.Length)])}）";
            if (_assetPackExportButton is not null)
            {
                _assetPackExportButton.IsEnabled = !plan.IsEmpty;
            }
        }
        catch (Exception error)
        {
            _assetPackPlan = null;
            _assetPackPlanText.Text = error.Message;
            if (_assetPackExportButton is not null)
            {
                _assetPackExportButton.IsEnabled = false;
            }
        }
    }

    private async Task ExportAssetPackAsync()
    {
        if (_currentProject is not { } project || _assetPackPlan is not { } plan)
        {
            return;
        }

        if (plan.IsEmpty)
        {
            await _dialogService.ShowAsync(new DialogRequest(
                "没有要发的素材",
                "清单和上次导出相比没有变化。",
                "好",
                "关闭"));
            return;
        }

        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null || string.IsNullOrWhiteSpace(folder.Path))
        {
            return;
        }

        var passphrase = string.Empty;
        if (_assetPackEncryptCheck?.IsChecked == true)
        {
            passphrase = _assetPackPassphraseBox?.Password ?? string.Empty;
            if (passphrase.Length < ExportEncryptionService.MinPassphraseLength)
            {
                await _dialogService.ShowAsync(new DialogRequest(
                    "口令太短",
                    $"至少 {ExportEncryptionService.MinPassphraseLength} 个字符。",
                    "好",
                    "关闭"));
                return;
            }
        }

        var chunkBytes = ReadSelectedChunkBytes();
        SetAssetPackBusy(true, "正在打包…");
        try
        {
            var progress = new Progress<string>(message =>
            {
                if (_assetPackStatusText is not null)
                {
                    _assetPackStatusText.Text = message;
                }
            });

            var result = await Task.Run(() => _assetPackService.Export(
                project,
                plan,
                folder.Path,
                chunkBytes,
                string.IsNullOrWhiteSpace(passphrase) ? null : passphrase,
                progress,
                CancellationToken.None));

            if (_assetPackStatusText is not null)
            {
                _assetPackStatusText.Text =
                    $"已导出 {result.ItemCount} 个文件 / {PackageSizeFormatter.FormatBytes(result.TotalBytes)}，"
                    + $"{result.Files.Count} 个包：{string.Join("、", result.Files.Select(file => Path.GetFileName(file)))}";
            }

            AppendLog(
                LogKind.User,
                $"已导出素材增量包：{result.ItemCount} 个文件，{result.Files.Count} 卷。");
            await RefreshAssetPackPlanAsync();
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Error, "导出素材增量包失败。", error);
            if (_assetPackStatusText is not null)
            {
                _assetPackStatusText.Text = "导出失败：" + error.Message;
            }

            await _dialogService.ShowAsync(new DialogRequest(
                "导出失败",
                error.Message,
                "好",
                "关闭"));
        }
        finally
        {
            SetAssetPackBusy(false, null);
        }
    }

    private async Task ImportAssetPacksAsync()
    {
        if (_currentProject is not { } project)
        {
            return;
        }

        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".zip");
        picker.FileTypeFilter.Add(".tfacasset");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0)
        {
            return;
        }

        var totalAdded = 0;
        var totalOverwritten = 0;
        var totalSkipped = 0;
        var deletedCount = 0;

        foreach (var file in files)
        {
            if (string.IsNullOrWhiteSpace(file.Path))
            {
                continue;
            }

            var packPath = file.Path;
            var key = await ResolveAssetPackKeyAsync(packPath);
            if (key is null && new ExportEncryptionService().IsEncryptedPackage(packPath))
            {
                continue;
            }

            AssetPackPreview preview;
            try
            {
                preview = await Task.Run(() => _assetPackService.Inspect(project, packPath, key));
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Error, $"读取素材包失败：{Path.GetFileName(packPath)}", error);
                await _dialogService.ShowAsync(new DialogRequest(
                    "读取素材包失败",
                    error.Message,
                    "好",
                    "关闭"));
                continue;
            }

            var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                "导入素材包",
                $"{Path.GetFileName(packPath)}（第 {preview.Part}/{preview.Parts} 卷）\n"
                    + $"新增 {preview.AddedCount}、覆盖 {preview.OverwrittenCount}、跳过 {preview.SkippedCount}。\n"
                    + "导入成功后这个包会被删除。",
                "导入",
                "取消"));
            if (!confirmed)
            {
                continue;
            }

            try
            {
                SetAssetPackBusy(true, "正在导入…");
                var progress = new Progress<string>(message =>
                {
                    if (_assetPackStatusText is not null)
                    {
                        _assetPackStatusText.Text = message;
                    }
                });

                var result = await Task.Run(() => _assetPackService.Import(
                    project,
                    packPath,
                    key,
                    deletePackAfterSuccess: true,
                    progress,
                    CancellationToken.None));

                totalAdded += result.Added;
                totalOverwritten += result.Overwritten;
                totalSkipped += result.Skipped;
                if (result.DeletedPack)
                {
                    deletedCount++;
                }

                AppendLog(
                    LogKind.User,
                    $"导入素材包：新增 {result.Added}、覆盖 {result.Overwritten}、跳过 {result.Skipped}"
                        + (result.DeletedPack ? "（已删除包）。" : "。"));
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Error, $"导入素材包失败：{Path.GetFileName(packPath)}", error);
                await _dialogService.ShowAsync(new DialogRequest(
                    "导入失败",
                    error.Message,
                    "好",
                    "关闭"));
            }
            finally
            {
                SetAssetPackBusy(false, null);
            }
        }

        if (_assetPackStatusText is not null)
        {
            _assetPackStatusText.Text =
                $"导入完成：新增 {totalAdded}、覆盖 {totalOverwritten}、跳过 {totalSkipped}，删除 {deletedCount} 个包。";
        }
    }

    private async Task<byte[]?> ResolveAssetPackKeyAsync(string packPath)
    {
        var encryption = new ExportEncryptionService();
        var header = encryption.TryReadHeader(packPath);
        if (header is null)
        {
            return null;
        }

        return await PromptForExportKeyAsync(header, Path.GetFileName(packPath));
    }

    private long ReadSelectedChunkBytes()
    {
        if (_assetPackChunkCombo?.SelectedItem is ComboBoxItem { Tag: long bytes })
        {
            return bytes;
        }

        return 0;
    }

    private void SetAssetPackBusy(bool busy, string? status)
    {
        if (_assetPackExportButton is not null)
        {
            _assetPackExportButton.IsEnabled = !busy && _assetPackPlan is { IsEmpty: false };
        }

        if (_assetPackStatusText is not null && status is not null)
        {
            _assetPackStatusText.Text = status;
        }
    }

}
