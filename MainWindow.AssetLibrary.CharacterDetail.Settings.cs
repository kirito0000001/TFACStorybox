using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private async Task CreateCharacterAsync()
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            // 绑定目标：只列**独立角色**（别名不能再被绑定，否则链式解析要递归，
            // 而且"改一处同步两处"的坑又回来了）。
            var linkTargets = _characterWorkspaceService
                .GetCharactersByName(_currentAssetLibrary)
                .Where(character => !character.IsLinked)
                .ToList();

            var (input, linkedCode) = await ShowCharacterEditorDialogAsync(
                "创建角色",
                null,
                linkTargets);
            if (input is null)
            {
                return;
            }

            try
            {
                if (string.IsNullOrWhiteSpace(linkedCode))
                {
                    _characterWorkspaceService.CreateCharacter(_currentAssetLibrary, input);
                }
                else
                {
                    _characterWorkspaceService.CreateLinkedCharacter(_currentAssetLibrary, input, linkedCode);
                }
            }
            catch (IOException ex)
            {
                AppendLog(LogKind.Warning, $"无法创建角色：{ex.Message}");
                return;
            }
            catch (InvalidOperationException ex)
            {
                AppendLog(LogKind.Warning, $"无法创建角色：{ex.Message}");
                return;
            }

            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            AppendLog(
                LogKind.User,
                string.IsNullOrWhiteSpace(linkedCode)
                    ? $"创建角色：{input.Name}（{input.Code}）"
                    : $"创建别名角色：{input.Name}（{input.Code}），绑定 {linkedCode}");
        }

        private async Task RenameCharacterAsync(CharacterInfo character)
        {
            // 重命名不传 linkTargets：绑定关系建好之后不该在这里改。
            var (input, _) = await ShowCharacterEditorDialogAsync("重命名角色", character);
            if (input is null)
            {
                return;
            }

            var codeChanged = !string.Equals(input.Code, character.Code, StringComparison.Ordinal);
            if (codeChanged)
            {
                var validationError = ValidateCharacterCodeForChange(character, input.Code);
                if (validationError is not null)
                {
                    ShowFloatingTip(InfoBarSeverity.Warning, "无法修改角色英文代号", validationError);
                    return;
                }

                if (!await ConfirmIdentityChangeAsync(
                        "确认修改角色英文代号",
                        "英文代号",
                        character.Code,
                        input.Code,
                        GetCharacterCodeChangeImpactText(character),
                        "再次输入新的角色英文代号以确认"))
                {
                    return;
                }

                if (_currentAssetLibrary is null || !Directory.Exists(character.Path))
                {
                    return;
                }
            }

            await RenameCharacterAsync(character, input);
        }

        private async Task RenameCharacterAsync(CharacterInfo character, CharacterEditorInput input)
        {
            if (_currentAssetLibrary is null || !Directory.Exists(character.Path))
            {
                return;
            }

            var library = _currentAssetLibrary;
            var oldLayerPaths = new Dictionary<CharacterLayerKind, List<string>>
            {
                [CharacterLayerKind.Cloth] = CharacterLayerAssetService.GetLayerPaths(character, CharacterLayerKind.Cloth),
                [CharacterLayerKind.Face] = CharacterLayerAssetService.GetLayerPaths(character, CharacterLayerKind.Face),
                [CharacterLayerKind.Adorn] = CharacterLayerAssetService.GetLayerPaths(character, CharacterLayerKind.Adorn),
                [CharacterLayerKind.Vfx] = CharacterLayerAssetService.GetLayerPaths(character, CharacterLayerKind.Vfx)
            };

            CharacterInfo updatedCharacter;
            try
            {
                updatedCharacter = _characterWorkspaceService.RenameCharacter(library, character, input);
            }
            catch (IOException ex)
            {
                AppendLog(LogKind.Warning, $"无法重命名角色：{ex.Message}");
                ShowFloatingTip(InfoBarSeverity.Warning, "无法重命名角色", ex.Message);
                return;
            }

            var codeChanged = !string.Equals(character.Code, input.Code, StringComparison.Ordinal);
            var nameChanged = !string.Equals(character.Name, input.Name, StringComparison.Ordinal);
            var folderChanged = !PathsEqual(character.Path, updatedCharacter.Path);
            if (codeChanged)
            {
                try
                {
                    _characterLayerAssetService.RenamePortraitPreviewFiles(updatedCharacter, character.Code, input.Code);
                }
                catch (Exception error)
                {
                    AppendLog(
                        LogKind.Warning,
                        $"迁移角色小预览文件名失败：{character.Name}（{character.Code}）",
                        error);
                }
            }

            if (folderChanged)
            {
                MigrateCharacterOriginalsFolder(library, character, updatedCharacter);
                foreach (var layerKind in new[]
                {
                    CharacterLayerKind.Cloth,
                    CharacterLayerKind.Face,
                    CharacterLayerKind.Adorn,
                    CharacterLayerKind.Vfx
                })
                {
                    var newPaths = CharacterLayerAssetService.GetLayerPaths(updatedCharacter, layerKind);
                    MigrateAssetTagPaths(oldLayerPaths[layerKind], newPaths);
                }
            }

            if (codeChanged || nameChanged)
            {
                try
                {
                    await _storySaveCoordinator.FlushAsync();
                    var oldCharacter = character;
                    var newCode = updatedCharacter.Code;
                    var syncResult = await Task.Run(() =>
                        _storyAssetIndexSyncService.SyncCharacterCodeRename(
                            library,
                            oldCharacter,
                            newCode));
                    RefreshOpenStoryRowsAfterIndexSync(syncResult.ChangedCsvPaths);
                    if (syncResult.ChangedCsvCount > 0)
                    {
                        AppendLog(
                            LogKind.Info,
                            $"角色代号同步：已更新 {syncResult.ChangedCsvCount} 个章节的剧情角色列。");
                    }

                    if (syncResult.ChangedCsvPaths.Count > 0)
                    {
                        try
                        {
                            await Task.Run(() =>
                            {
                                foreach (var documentPath in syncResult.ChangedCsvPaths)
                                {
                                    var chapterPath = Path.GetDirectoryName(documentPath);
                                    if (string.IsNullOrWhiteSpace(chapterPath))
                                    {
                                        continue;
                                    }

                                    var chapter = _projectWorkspaceService.ReadChapterInfo(chapterPath);
                                    _storyCsvExporter.ExportChapter(chapter);
                                }
                            });
                        }
                        catch (Exception exportError)
                        {
                            AppendLog(
                                LogKind.Warning,
                                $"同步角色代号后导出章节 CSV 失败：{character.Name}（{character.Code}）",
                                exportError);
                            ShowFloatingTip(
                                InfoBarSeverity.Warning,
                                "角色代号已更新，但章节 CSV 导出失败",
                                "详情见 Log；请重新导出章节后再同步 Unreal。");
                        }
                    }
                }
                catch (Exception error)
                {
                    AppendLog(
                        LogKind.Warning,
                        $"同步角色剧情代号失败：{character.Name}（{character.Code}）",
                        error);
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "角色已重命名，但剧情代号未完全同步",
                        "详情见 Log；请检查章节 CSV 后重试导出。");
                }
            }

            if (codeChanged || nameChanged)
            {
                try
                {
                    RemapCharacterReferencesInProjectSettings(library, character, updatedCharacter);
                }
                catch (Exception error)
                {
                    AppendLog(
                        LogKind.Warning,
                        $"迁移角色项目记忆失败：{character.Name}（{character.Code}）",
                        error);
                }
            }

            TouchAssetLibraryLastEditedAt(library);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            if (_currentCharacter is not null && PathsEqual(_currentCharacter.Path, character.Path))
            {
                // 改名不是“再进一次详情”：替换栈顶，否则返回会回放旧名字/旧路径。
                ShowCharacterDetailPage(updatedCharacter, replaceCurrentLayer: true);
            }

            if (codeChanged)
            {
                AppendLog(
                    LogKind.User,
                    $"重命名角色：{character.Name}（{character.Code}） → {input.Name}（{input.Code}）");
            }
            else if (nameChanged)
            {
                AppendLog(LogKind.User, $"重命名角色：{character.Name} → {input.Name}");
            }
            else
            {
                AppendLog(LogKind.User, $"修改角色设置：{input.Name}（{input.Code}）");
            }
        }

        private void RemapCharacterReferencesInProjectSettings(
            AssetLibraryInfo library,
            CharacterInfo oldCharacter,
            CharacterInfo newCharacter)
        {
            foreach (var project in GetProjects())
            {
                var projectLibrary = ResolveProjectAssetLibrary(project);
                if (projectLibrary is null || !PathsEqual(projectLibrary.Path, library.Path))
                {
                    continue;
                }

                RemapProjectViewStateCharacter(project, oldCharacter, newCharacter);
                RemapVoiceSpeakerSettings(project, oldCharacter, newCharacter);
            }
        }

        private void RemapProjectViewStateCharacter(
            ProjectInfo project,
            CharacterInfo oldCharacter,
            CharacterInfo newCharacter)
        {
            var state = _projectViewStateService.Read(project);
            var oldRelative = ToProjectRelativePath(project, oldCharacter.Path);
            var newRelative = ToProjectRelativePath(project, newCharacter.Path);
            var changed = false;
            var sourceLayers = state.AssetLayers ?? new List<AssetLayerState>();
            var layers = new List<AssetLayerState>(sourceLayers.Count);
            foreach (var layer in sourceLayers)
            {
                var updated = layer;
                if (!string.IsNullOrWhiteSpace(updated.CharacterCode) &&
                    string.Equals(updated.CharacterCode, oldCharacter.Code, StringComparison.OrdinalIgnoreCase))
                {
                    updated = updated with { CharacterCode = newCharacter.Code };
                }

                if (!string.IsNullOrWhiteSpace(updated.RelativePath) &&
                    oldRelative is not null &&
                    newRelative is not null &&
                    !string.Equals(oldRelative, newRelative, StringComparison.Ordinal) &&
                    (string.Equals(updated.RelativePath, oldRelative, StringComparison.OrdinalIgnoreCase) ||
                     updated.RelativePath.StartsWith(oldRelative + "/", StringComparison.OrdinalIgnoreCase)))
                {
                    updated = updated with
                    {
                        RelativePath = newRelative + updated.RelativePath[oldRelative.Length..]
                    };
                }

                if (!Equals(updated, layer))
                {
                    changed = true;
                }

                layers.Add(updated);
            }

            if (changed)
            {
                state.AssetLayers = layers;
                _projectViewStateService.Write(project, state);
            }
        }

        private void RemapVoiceSpeakerSettings(
            ProjectInfo project,
            CharacterInfo oldCharacter,
            CharacterInfo newCharacter)
        {
            var settings = _voiceTrackSettingsStore.Read(project);
            if (settings.ChapterSpeakers is null || settings.ChapterSpeakers.Count == 0)
            {
                return;
            }

            var oldCodeKey = StorySpeakerService.NormalizeKey(oldCharacter.Code);
            var oldNameKey = StorySpeakerService.NormalizeKey(oldCharacter.Name);
            var newCodeKey = StorySpeakerService.NormalizeKey(newCharacter.Code);
            var changed = false;
            foreach (var chapterCode in settings.ChapterSpeakers.Keys.ToList())
            {
                var speakers = settings.ChapterSpeakers[chapterCode];
                if (speakers is null || speakers.Count == 0)
                {
                    continue;
                }

                var updated = speakers
                    .Select(speaker =>
                        string.Equals(speaker, oldCharacter.Code, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(speaker, oldCharacter.Name, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(speaker, oldCodeKey, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(speaker, oldNameKey, StringComparison.OrdinalIgnoreCase)
                            ? newCodeKey
                            : speaker)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (!updated.SequenceEqual(speakers, StringComparer.OrdinalIgnoreCase))
                {
                    settings.ChapterSpeakers[chapterCode] = updated;
                    changed = true;
                }
            }

            if (changed)
            {
                _voiceTrackSettingsStore.Write(project, settings);
            }
        }

        private static string? ToProjectRelativePath(ProjectInfo project, string path)
        {
            var relative = Path.GetRelativePath(project.Path, path);
            return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
                ? null
                : relative.Replace('\\', '/');
        }

        /// <summary>
        /// 角色编辑弹窗。<paramref name="linkTargets"/> 非 null = 创建（带绑定下拉）；
        /// null = 重命名（不显示绑定下拉，绑定关系建好之后不在这里改）。
        ///
        /// 返回 (输入, 绑定代号)；取消时输入为 null。
        /// </summary>
        private async Task<(CharacterEditorInput? Input, string? LinkedCode)> ShowCharacterEditorDialogAsync(
            string title,
            CharacterInfo? character,
            IReadOnlyList<CharacterInfo>? linkTargets = null)
        {
            var editorContent = EditorDialogContentFactory.CreateCharacterEditorContent(character, linkTargets);

            var result = await _dialogService.ShowContentAsync(new ContentDialogRequest(
                title,
                editorContent.Content,
                "确定",
                "取消"));
            if (result != DialogResultKind.Primary)
            {
                return (null, null);
            }

            var input = editorContent.ReadInput();
            if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Code))
            {
                AppendLog(LogKind.Warning, "角色名字和英文代号不能为空。");
                return (null, null);
            }

            return (input, editorContent.ReadLinkedCode());
        }

        /// <summary>详情入场：和"分类 → 素材"那一层共用同一套滑入（28px / 220ms）。</summary>
        private void PlayCharacterDetailEntrance()
        {
            PlayLayerSlide(CharacterDetailPage, forward: true);
        }

        private async void CharacterDetailRenameButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCharacter is not null)
            {
                await RenameCharacterAsync(_currentCharacter);
            }
        }

        /// <summary>把三项当前值刷到右侧的只读按钮上。</summary>
        private void RefreshCharacterSettingButtons(string name, string code, string colorHex)
        {
            CharacterNameButton.Label = "名称";
                CharacterNameButton.Value = name;
            CharacterCodeButton.Label = "英文代号";
                CharacterCodeButton.Value = code;
            CharacterCodeButton.IsReadOnly = false;
            ToolTipService.SetToolTip(CharacterCodeButton, "英文代号被剧情、Unreal 路径和图层文件名引用，修改时会同步迁移本地引用。");
            CharacterColorButton.Label = "代表色";
                CharacterColorButton.Value = colorHex;
            CharacterColorButton.ValueSwatch = new SolidColorBrush(
                ParseColor(colorHex, Windows.UI.Color.FromArgb(255, 0, 0x8F, 0x8D)));
            ToolTipService.SetToolTip(CharacterColorButton, $"代表色 {colorHex}，点击修改");
        }

        /// <summary>
        /// 别名角色的只读表现：图层那四个按钮压暗、点不动，并说明原因。
        ///
        /// 用户 2026-12-03：「绑定新建的角色只能只读，无法改变里面的任何数据，
        /// 除了代表色和名字，英文名字/中文名字。」
        /// 名字/代号/代表色三个按钮照旧可点（那是别名唯一能改的），只收图层的入口。
        ///
        /// 【为什么连 Vfx 也收】VFX 目录同样属于"被绑定角色的素材"，改了会影响本体。
        /// </summary>
        private void ApplyCharacterLinkedState(CharacterInfo character)
        {
            var linked = character.IsLinked;
            var layerButtons = new[]
            {
                CharacterClothButton,
                CharacterFaceButton,
                CharacterAdornButton,
                CharacterVfxButton
            };

            foreach (var button in layerButtons)
            {
                if (button is null)
                {
                    continue;
                }

                button.IsReadOnly = linked;
            }

            if (linked)
            {
                ToolTipService.SetToolTip(
                    CharacterClothButton,
                    $"别名角色：素材共用 {character.LinkedToCode}，只读。");
            }

            // 合规状态那一行点下去是"整角色还原原件" —— 对别名来说就是在改本体的素材，
            // 所以别名一律收起它（不是压暗：这个动作本来就不属于别名）。
            CharacterPortraitComplianceRow.IsReadOnly = linked || CharacterPortraitComplianceRow.IsReadOnly;
        }

        /// <summary>
        /// 一行"标签 + 值"的只读按钮内容：标签常驻左侧（次要色），值靠右。
        /// 不用 TextBox —— 编辑要走弹窗，避免误触改坏和"改了忘保存"。
        /// </summary>
                private async void EditCharacterNameButton_Click(object sender, RoutedEventArgs e)
        {
            await EditCharacterFieldAsync("修改名称", "名称", _currentCharacter?.Name, value => (value, null, null));
        }

        private async void EditCharacterCodeButton_Click(object sender, RoutedEventArgs e)
        {
            await EditCharacterCodeAsync();
        }

        private async Task EditCharacterCodeAsync()
        {
            if (_currentCharacter is null || _currentAssetLibrary is null)
            {
                return;
            }

            var character = _currentCharacter;
            var library = _currentAssetLibrary;
            var newCode = await PromptIdentityValueAsync(
                "修改角色英文代号",
                "角色英文代号",
                character.Code,
                value => ValidateCharacterCodeTarget(character, value));
            if (newCode is null ||
                _currentCharacter is null ||
                _currentAssetLibrary is null ||
                !PathsEqual(_currentCharacter.Path, character.Path) ||
                !PathsEqual(_currentAssetLibrary.Path, library.Path))
            {
                return;
            }

            if (!await ConfirmIdentityChangeAsync(
                    "确认修改角色英文代号",
                    "英文代号",
                    character.Code,
                    newCode,
                    GetCharacterCodeChangeImpactText(character),
                    "再次输入新的角色英文代号以确认"))
            {
                return;
            }

            if (_currentCharacter is null ||
                _currentAssetLibrary is null ||
                !PathsEqual(_currentCharacter.Path, character.Path) ||
                !string.Equals(_currentCharacter.Code, character.Code, StringComparison.Ordinal))
            {
                return;
            }

            await SaveCharacterSettingsAsync(null, newCode, null);
        }

        private static string GetCharacterCodeChangeImpactText(CharacterInfo character)
        {
            return $"角色：{character.Name}（{character.Code}）\n"
                + "将迁移角色目录、绑定到它的别名、小预览文件名、初始文件归档目录和标签路径。\n"
                + "剧情表的 TalkChar / Chara1~5 与受影响章节 CSV 会同步更新。\n"
                + "Unreal 侧需要下一次同步刷新立绘信息表与资产路径。";
        }

        private string? ValidateCharacterCodeForChange(CharacterInfo character, string code)
        {
            if (code.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return "不能包含文件名非法字符（\\ / : * ? \" < > |）。";
            }

            if (code is "." or "..")
            {
                return "名称不能是 . 或 ..。";
            }

            return ValidateCharacterCodeTarget(character, code);
        }

        private string? ValidateCharacterCodeTarget(CharacterInfo character, string code)
        {
            if (_currentAssetLibrary is null)
            {
                return null;
            }

            var targetPath = Path.Combine(
                WorkspacePathUtility.GetCharacterFolderPath(_currentAssetLibrary),
                TextUtility.SanitizeCharacterFolderName(code));
            return !PathsEqual(character.Path, targetPath) &&
                   (Directory.Exists(targetPath) || File.Exists(targetPath))
                ? "同名英文代号已存在。"
                : null;
        }

        private async void EditCharacterColorButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            // WinUI 自带的 ColorPicker：色环 + 明度/饱和度滑块 + HEX 输入，
            // 正好是"标准 HSV 那种"，不用自己画色轮。
            var picker = new ColorPicker
            {
                Color = ParseColor(_currentCharacter.ColorHex, Windows.UI.Color.FromArgb(255, 0, 0x8F, 0x8D)),
                IsAlphaEnabled = false,
                IsAlphaSliderVisible = false,
                IsAlphaTextInputVisible = false,
                IsMoreButtonVisible = false,
                IsColorChannelTextInputVisible = true,
                IsHexInputVisible = true,
                MinWidth = 340
            };

            var form = ToolboxDialog.BuildForm(
                ToolboxDialog.BuildField("代表色", picker, "拖色环取色，或直接输入十六进制。"));

            if (!await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "修改代表色", form, "保存", "取消"))
            {
                return;
            }

            var picked = picker.Color;
            var hex = $"#{picked.R:X2}{picked.G:X2}{picked.B:X2}";
            await SaveCharacterSettingsAsync(null, null, NormalizeColorHex(hex));
        }

        /// <summary>弹一个小输入框，确认后立即保存（不再有"保存设置"这一步）。</summary>
        private async Task EditCharacterFieldAsync(
            string title,
            string label,
            string? current,
            Func<string, (string? Name, string? Code, string? Color)> pick)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            var box = new TextBox
            {
                Text = current ?? string.Empty,
                MinWidth = 280
            };

            var form = ToolboxDialog.BuildForm(
                ToolboxDialog.BuildField(label, box, "改完点「保存」，立即生效。"));

            if (!await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, title, form, "保存", "取消"))
            {
                return;
            }

            var (name, code, color) = pick(box.Text);
            await SaveCharacterSettingsAsync(name, code, color);
        }

        /// <summary>把三项合并成一次重命名（只传改动的那个，其余取当前值）。</summary>
        private async Task SaveCharacterSettingsAsync(string? name, string? code, string? color)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            var input = new CharacterEditorInput(
                (name ?? _currentCharacter.Name).Trim(),
                (code ?? _currentCharacter.Code).Trim(),
                color ?? _currentCharacter.ColorHex);

            if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Code))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "不能为空", "角色名称和英文代号都必须有值。");
                return;
            }

            PlayPositiveSound();
            await RenameCharacterAsync(_currentCharacter, input);
        }

    }
}
