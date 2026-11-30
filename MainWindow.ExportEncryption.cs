using System;
using System.IO;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using WinRT.Interop;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools
{
    /// <summary>
    /// 导出包加密的界面部分（2026-11-30）。
    ///
    /// 这里只管「把恢复码/口令交给用户」和「从用户手里拿回密钥」，
    /// 加解密本身在 <see cref="ExportEncryptionService"/>。
    /// </summary>
    public sealed partial class MainWindow
    {
        private ExportEncryptionService? _exportEncryptionService;

        private ExportEncryptionService ExportEncryption => _exportEncryptionService ??= new ExportEncryptionService();

        /// <summary>
        /// 加密导出完成后，把恢复码摆到用户面前。
        ///
        /// 【为什么必须显眼】这是**唯一一次**能拿到恢复码的机会 ——
        /// 丢了就再也打不开那个包，工具里没有任何找回手段。
        /// </summary>
        private async Task ShowExportRecoveryCodeAsync(
            ProjectInfo project,
            string packagePath,
            ExportKeyMaterial keyMaterial)
        {
            var panel = new StackPanel { Spacing = 10, MinWidth = 520 };

            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "这个包用随机密钥加密。把下面的恢复码（或密钥文件）单独交给对方 ——"
                       + "和包一起放在同一个地方就等于没加密。"
            });

            var codeBox = new TextBox
            {
                Text = keyMaterial.RecoveryCode,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 16,
                Margin = new Thickness(0, 4, 0, 0)
            };
            panel.Children.Add(codeBox);

            panel.Children.Add(new TextBlock
            {
                Opacity = 0.72,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Text = "丢了恢复码和密钥文件，这个包就再也打不开。工具里没有找回功能。"
            });

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Margin = new Thickness(0, 4, 0, 0)
            };

            var copyButton = new Button { Content = "复制恢复码" };
            copyButton.Click += (_, _) =>
            {
                var data = new DataPackage();
                data.SetText(keyMaterial.RecoveryCode);
                Clipboard.SetContent(data);
                PlayPositiveSound();
                ShowFloatingTip(InfoBarSeverity.Success, "已复制恢复码", "记得单独交给对方。");
            };
            buttons.Children.Add(copyButton);

            var saveButton = new Button { Content = "保存密钥文件 (.tfcakey)" };
            saveButton.Click += async (_, _) => await SaveExportKeyFileAsync(project, packagePath, keyMaterial);
            buttons.Children.Add(saveButton);

            panel.Children.Add(buttons);

            await ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                "导出成功 · 已加密",
                panel,
                "我已保存",
                string.Empty);
        }

        /// <summary>把密钥存成 <c>.tfcakey</c>（带项目名，方便以后认出是哪个项目的）。</summary>
        private async Task SaveExportKeyFileAsync(ProjectInfo project, string packagePath, ExportKeyMaterial keyMaterial)
        {
            try
            {
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = $"{SanitizeBackupFileName(project.Name)}_密钥"
                };
                picker.FileTypeChoices.Add("TFAC 密钥文件", [ExportKeyFile.FileExtension]);
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

                var file = await picker.PickSaveFileAsync();
                if (file is null || string.IsNullOrWhiteSpace(file.Path))
                {
                    return;
                }

                var keyFile = new ExportKeyFile
                {
                    ProjectName = project.Name,
                    ProjectCode = project.Code,
                    ExportedAt = DateTimeOffset.Now,
                    RecoveryCode = keyMaterial.RecoveryCode
                };

                await File.WriteAllTextAsync(file.Path, keyFile.ToJson());

                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "密钥文件已保存",
                    Path.GetFileName(file.Path),
                    logMessage: $"已保存导出密钥：{Path.GetFileName(file.Path)}（包：{Path.GetFileName(packagePath)}）");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ShowFloatingTip(InfoBarSeverity.Error, "保存密钥文件失败", "详情已写入 Log。", error, "保存导出密钥失败");
            }
        }

        /// <summary>
        /// 导入加密包时向用户要密钥。返回 32 字节密钥；取消返回 null。
        ///
        /// 依据头部里的 <c>KdfId</c> 决定问口令还是问恢复码 ——
        /// 问错东西比不问更让人困惑。
        /// </summary>
        private async Task<byte[]?> PromptForExportKeyAsync(ExportPackageHeader header, string packageName)
        {
            var isPassphrase = header.KdfId == ExportEncryptionService.KdfPbkdf2;

            var panel = new StackPanel { Spacing = 10, MinWidth = 520 };

            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = isPassphrase
                    ? $"「{packageName}」是用自定义口令加密的。输入导出时设的口令。"
                    : $"「{packageName}」是用随机密钥加密的。输入导出时得到的恢复码，或选 .tfcakey 密钥文件。"
            });

            var input = new TextBox
            {
                PlaceholderText = isPassphrase ? "口令" : "恢复码（ABCD-EFGH-…）",
                TextWrapping = TextWrapping.Wrap
            };
            panel.Children.Add(input);

            string? keyFromFile = null;
            if (!isPassphrase)
            {
                var loadButton = new Button
                {
                    Content = "选择 .tfcakey 密钥文件…",
                    Margin = new Thickness(0, 2, 0, 0)
                };
                loadButton.Click += async (_, _) =>
                {
                    var loaded = await PickExportKeyFileAsync();
                    if (loaded is null)
                    {
                        return;
                    }

                    keyFromFile = loaded;
                    // 从文件里读出来的恢复码直接填进去，用户能看到自己用了哪一把。
                    input.Text = ExportRecoveryCode.Normalize(loaded);
                };
                panel.Children.Add(loadButton);
            }

            var errorText = new TextBlock
            {
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            panel.Children.Add(errorText);

            // 循环直到解析成功或用户取消：恢复码抄错是常事，别一次性打发。
            while (true)
            {
                var confirmed = await ToolboxDialog.ShowAsync(
                    RootGrid.XamlRoot,
                    "输入密钥",
                    panel,
                    "解密并导入",
                    "取消");
                if (!confirmed)
                {
                    return null;
                }

                try
                {
                    if (isPassphrase)
                    {
                        var passphrase = input.Text;
                        if (string.IsNullOrWhiteSpace(passphrase))
                        {
                            errorText.Text = "口令不能为空。";
                            errorText.Visibility = Visibility.Visible;
                            continue;
                        }

                        return ExportEncryptionService.DeriveKeyFromPassphrase(
                            passphrase,
                            header.Salt,
                            header.KdfIterations);
                    }

                    // 恢复码优先用手输的（用户可能刚从消息里复制）；手输空则用文件里读的。
                    var code = string.IsNullOrWhiteSpace(input.Text) ? keyFromFile : input.Text;
                    if (string.IsNullOrWhiteSpace(code))
                    {
                        errorText.Text = "恢复码不能为空。";
                        errorText.Visibility = Visibility.Visible;
                        continue;
                    }

                    return ExportRecoveryCode.Decode(code);
                }
                catch (FormatException error)
                {
                    errorText.Text = error.Message;
                    errorText.Visibility = Visibility.Visible;
                }
            }
        }

        /// <summary>选一个 <c>.tfcakey</c> 并读出恢复码；失败返回 null。</summary>
        private async Task<string?> PickExportKeyFileAsync()
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add(ExportKeyFile.FileExtension);
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

                var file = await picker.PickSingleFileAsync();
                if (file is null || string.IsNullOrWhiteSpace(file.Path))
                {
                    return null;
                }

                var json = await File.ReadAllTextAsync(file.Path);
                var parsed = ExportKeyFile.TryParse(json);
                if (parsed is null)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "这不是密钥文件",
                        "请选择本工具导出的 .tfcakey 文件。");
                    return null;
                }

                ShowFloatingTip(
                    InfoBarSeverity.Informational,
                    "已读取密钥文件",
                    string.IsNullOrWhiteSpace(parsed.ProjectName)
                        ? Path.GetFileName(file.Path)
                        : $"{parsed.ProjectName}（{parsed.ExportedAt.LocalDateTime:yyyy-MM-dd HH:mm}）");

                return parsed.RecoveryCode;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ShowFloatingTip(InfoBarSeverity.Error, "读取密钥文件失败", "详情已写入 Log。", error, "读取密钥文件失败");
                return null;
            }
        }

        /// <summary>把加密包解密到临时目录，返回临时 zip 路径；调用方负责删。</summary>
        private async Task<string> DecryptPackageToTempAsync(string packagePath, byte[] key)
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "GalExcleTools", "ImportPlain");
            Directory.CreateDirectory(tempRoot);
            var tempPath = Path.Combine(tempRoot, Guid.NewGuid().ToString("N") + ".zip");

            ShowGlobalProgress("正在解密导入包", Path.GetFileName(packagePath));
            try
            {
                var progress = new Progress<EncryptionProgress>(update =>
                    UpdateGlobalProgress(update.Message, update.Percent));

                await ExportEncryption.DecryptAsync(
                    packagePath,
                    tempPath,
                    key,
                    progress,
                    GetGlobalProgressCancellationToken());

                await HideGlobalProgressAfterDelayAsync(500);
                return tempPath;
            }
            catch
            {
                // 解密失败不留半截文件。
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch (IOException)
                {
                    // 清理失败忽略。
                }

                throw;
            }
        }

        /// <summary>安全删除临时明文包（导入结束后必须调）。</summary>
        private static void TryDeletePlainTemp(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 临时明文删不掉时，至少别把程序搞崩。
            }
        }
    }
}
