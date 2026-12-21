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

        private void ShowCharacterDetailPage(CharacterInfo character, bool replaceCurrentLayer = false)
        {
            _currentCharacter = character;
            EnsureCharacterPreviewRangeMenu();
            var cancellationToken = ResetCharacterDetailLoadCancellation();
            RefreshCharacterSettingButtons(character.Name, character.Code, character.ColorHex);
            // 别名（同一人物两个名字）：名字/代号/代表色可改，其余只读。
            ApplyCharacterLinkedState(character);
            RunCharacterDetailLoad(LoadCharacterDetailLayersAsync(character, cancellationToken));

            // 不再切页面：详情作为子面板盖在卡片区上，外层（元数据条 / 路径栏 / 状态栏）不动。
            // 这样从分类 → 立绘 → 角色 一路点下去是连续的，不会像换了个软件。
            AssetBrowserHost?.SetCardsVisible(false);
            // 路径栏指向真实角色目录（不是“名字（代号）”的展示串），
            // 否则「在资源管理器打开」会指向一个不存在的路径。
            SetAssetLibraryPath(character.Path);
            // 压栈（回放上一层时不压）。
            PushAssetLayerEntry(new AssetLibraryLayerEntry(
                AssetLibraryLayerKind.CharacterDetail,
                Character: character),
                replaceSameKind: replaceCurrentLayer);

            CharacterDetailPage.Visibility = Visibility.Visible;
            PortraitNormalizePage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
            _viewingCharacterLayer = null;
            _viewingBackgroundImagePath = null;
            _isViewingCharacterComposite = false;
            UpdateAssetLibraryImportAvailability();
            if (!_suppressAssetLayerPush)
            {
                PlayCharacterDetailEntrance();
            }
            AppendLog(LogKind.User, $"打开角色详情：{character.Name}");
        }

        private async Task LoadCharacterDetailLayersAsync(CharacterInfo character, CancellationToken cancellationToken)
        {
            var watch = Stopwatch.StartNew();
            cancellationToken.ThrowIfCancellationRequested();
            // ⚠️ 别名不建自己的图层子目录：它的素材全在被绑定角色那边，
            // 在这儿建 DN_Cloth 之类的空目录会让它看着像独立角色，
            // 也容易让后续按目录判断的逻辑走岔。
            if (!character.IsLinked)
            {
                _characterWorkspaceService.EnsureCharacterSubfolders(character.Path);
            }

            var clothFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Cloth);
            var faceFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Face);
            var adornFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Adorn);
            var vfxFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Vfx);

            var beforeClothPaths = CharacterLayerAssetService.GetLayerPaths(clothFolderPath, CharacterLayerKind.Cloth);
            var beforeFacePaths = CharacterLayerAssetService.GetLayerPaths(faceFolderPath, CharacterLayerKind.Face);
            var beforeAdornPaths = CharacterLayerAssetService.GetLayerPaths(adornFolderPath, CharacterLayerKind.Adorn);
            var beforeVfxPaths = CharacterLayerAssetService.GetLayerPaths(vfxFolderPath, CharacterLayerKind.Vfx);
            _characterLayerAssetService.EnsureAssetMap(character);
            _characterLayerAssetService.NormalizeFiles(clothFolderPath, CharacterLayerKind.Cloth, CharacterLayerAssetService.GetDefaultScope(0), character.Code);
            var clothPaths = CharacterLayerAssetService.GetLayerPaths(clothFolderPath, CharacterLayerKind.Cloth);
            var costumeCount = clothPaths.Count;
            var defaultCostumeScope = CharacterLayerAssetService.GetDefaultScope(costumeCount);
            _characterLayerAssetService.NormalizeFiles(faceFolderPath, CharacterLayerKind.Face, defaultCostumeScope);
            _characterLayerAssetService.NormalizeFiles(adornFolderPath, CharacterLayerKind.Adorn, defaultCostumeScope);
            _characterLayerAssetService.NormalizeFiles(vfxFolderPath, CharacterLayerKind.Vfx, "ALL");

            var facePaths = CharacterLayerAssetService.GetLayerPaths(faceFolderPath, CharacterLayerKind.Face);
            var adornPaths = CharacterLayerAssetService.GetLayerPaths(adornFolderPath, CharacterLayerKind.Adorn);
            var vfxPaths = CharacterLayerAssetService.GetLayerPaths(vfxFolderPath, CharacterLayerKind.Vfx);

            MigrateCharacterLayerOriginalsByPosition(CharacterLayerKind.Cloth, beforeClothPaths, clothPaths);
            MigrateCharacterLayerOriginalsByPosition(CharacterLayerKind.Face, beforeFacePaths, facePaths);
            MigrateCharacterLayerOriginalsByPosition(CharacterLayerKind.Adorn, beforeAdornPaths, adornPaths);
            MigrateAssetTagPaths(beforeClothPaths, clothPaths);
            MigrateAssetTagPaths(beforeFacePaths, facePaths);
            MigrateAssetTagPaths(beforeAdornPaths, adornPaths);
            MigrateAssetTagPaths(beforeVfxPaths, vfxPaths);
            RenameCharacterAssetsByPosition(character, CharacterLayerKind.Cloth, beforeClothPaths, clothPaths);
            RenameCharacterAssetsByPosition(character, CharacterLayerKind.Face, beforeFacePaths, facePaths);
            RenameCharacterAssetsByPosition(character, CharacterLayerKind.Adorn, beforeAdornPaths, adornPaths);
            _characterWorkspaceService.MigratePortraitCheckpoints(character, beforeClothPaths, clothPaths);
            _characterWorkspaceService.MigratePortraitCheckpoints(character, beforeFacePaths, facePaths);
            _characterWorkspaceService.MigratePortraitCheckpoints(character, beforeAdornPaths, adornPaths);
            cancellationToken.ThrowIfCancellationRequested();
            var prepareMilliseconds = watch.ElapsedMilliseconds;

            _selectedCharacterClothPath = ResolveSelectedCharacterLayerPath(_selectedCharacterClothPath, clothPaths);
            _selectedCharacterFacePath = ResolveSelectedCharacterLayerPath(_selectedCharacterFacePath, facePaths);
            _selectedCharacterAdornPath = ResolveSelectedCharacterLayerPath(_selectedCharacterAdornPath, adornPaths);
            _selectedCharacterVfxPath = ResolveSelectedCharacterLayerPath(_selectedCharacterVfxPath, vfxPaths);

            await LoadCharacterDetailLayerAsync(character, CharacterLayerKind.Cloth, cancellationToken, knownPaths: clothPaths);
            await LoadCharacterDetailLayerAsync(character, CharacterLayerKind.Face, cancellationToken, knownPaths: facePaths);
            await LoadCharacterDetailLayerAsync(character, CharacterLayerKind.Adorn, cancellationToken, knownPaths: adornPaths);
            await LoadCharacterDetailLayerAsync(character, CharacterLayerKind.Vfx, cancellationToken, knownPaths: vfxPaths);
            cancellationToken.ThrowIfCancellationRequested();
            var layersMilliseconds = watch.ElapsedMilliseconds - prepareMilliseconds;
            await UpdateCharacterLayerPreviewAsync();
            var previewMilliseconds = watch.ElapsedMilliseconds - prepareMilliseconds - layersMilliseconds;
            _ = UpdateCharacterPortraitComplianceAsync(character);
            AppendLog(
                LogKind.Info,
                $"[性能] 角色详情加载：{character.Name} {watch.ElapsedMilliseconds} ms（准备 {prepareMilliseconds} / 图层 {layersMilliseconds} / 预览 {previewMilliseconds}；服装 {clothPaths.Count} / 表情 {facePaths.Count} / 装饰 {adornPaths.Count} / 滤镜 {vfxPaths.Count}）");
        }

        private void RenameCharacterAssetsByPosition(
            CharacterInfo character,
            CharacterLayerKind layerKind,
            IReadOnlyList<string> beforePaths,
            IReadOnlyList<string> afterPaths)
        {
            var fileNameRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < Math.Min(beforePaths.Count, afterPaths.Count); index++)
            {
                var oldFileName = Path.GetFileName(beforePaths[index]);
                var newFileName = Path.GetFileName(afterPaths[index]);
                if (!string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
                {
                    fileNameRenames[oldFileName] = newFileName;
                }
            }

            _characterLayerAssetService.RenameAssets(character, layerKind, fileNameRenames);
            _characterLayerAssetService.SyncAssetOrder(character, layerKind);
        }

        private int _characterPortraitComplianceRequest;
        private int _characterPreviewRequest;

        /// <summary>
        /// 统计：当前角色的服装/表情/装饰是否都已输出为统一画布，
        /// 同时数出有多少张带初始文件 —— 有初版才让「合规状态」这一行可点。
        /// 合规判据与「规整图片」按钮一致：像素尺寸等于 5282×4500。
        ///
        /// 【可点条件】用户 2026-12-03 先要这一行可点、点了整角色还原原件，
        /// 随后补一句「如果没有可还原的话就不让点，补一下吧」。
        /// 所以：restorable == 0 时保持只读（压暗、点不动），
        /// 免得点下去只弹一句"没有初始文件可还原"。
        /// </summary>
        private async Task UpdateCharacterPortraitComplianceAsync(CharacterInfo character)
        {
            if (CharacterPortraitComplianceRow is null)
            {
                return;
            }

            // 旧角色的合规检查不能先改界面再退出，也不能顶掉当前角色的请求号。
            if (_currentCharacter is null || !PathsEqual(_currentCharacter.Path, character.Path))
            {
                return;
            }

            var request = ++_characterPortraitComplianceRequest;
            CharacterPortraitComplianceRow.Value = "检查中…";
            // 还没数清楚之前先别让人点：否则可能在统计途中点到上一次的结论。
            CharacterPortraitComplianceRow.IsReadOnly = true;

            var paths = new List<string>();
            var restorable = 0;
            foreach (var kind in new[] { CharacterLayerKind.Cloth, CharacterLayerKind.Face, CharacterLayerKind.Adorn })
            {
                foreach (var path in CharacterLayerAssetService.GetLayerPaths(character, kind))
                {
                    paths.Add(path);
                    if (HasCharacterLayerOriginal(kind, path))
                    {
                        restorable++;
                    }
                }
            }

            if (request != _characterPortraitComplianceRequest ||
                _currentCharacter is null ||
                !PathsEqual(_currentCharacter.Path, character.Path))
            {
                return;
            }

            var total = paths.Count;
            var compliant = 0;
            var unreadable = 0;
            foreach (var path in paths)
            {
                var size = await AssetImageNormalizationService.TryReadSizeAsync(path);
                if (request != _characterPortraitComplianceRequest ||
                    _currentCharacter is null ||
                    !PathsEqual(_currentCharacter.Path, character.Path))
                {
                    return;
                }

                if (size is null)
                {
                    unreadable++;
                }
                else if (size.Value.Width == PortraitCanvasSpec.Width &&
                         size.Value.Height == PortraitCanvasSpec.Height)
                {
                    compliant++;
                }
            }

            if (total == 0)
            {
                CharacterPortraitComplianceRow.Value = "没有图片";
                CharacterPortraitComplianceRow.IsReadOnly = true;
                ToolTipService.SetToolTip(
                    CharacterPortraitComplianceRow,
                    "当前角色还没有服装、表情或装饰图片。");
                return;
            }

            var needNormalize = total - compliant;
            CharacterPortraitComplianceRow.Value = needNormalize == 0
                ? "已全部合规"
                : $"{needNormalize} 张未合规";

            // 没有初版就没得还原：压暗且点不动，别让人点了才看到"没有可还原的"。
            CharacterPortraitComplianceRow.IsReadOnly = restorable == 0;

            var sizeNote = unreadable == 0
                ? $"共 {total} 张，已合规 {compliant} 张"
                : $"共 {total} 张，已合规 {compliant} 张，{unreadable} 张尺寸读取失败";
            var criteria = $"判据为 {PortraitCanvasSpec.Width}×{PortraitCanvasSpec.Height}。";
            ToolTipService.SetToolTip(
                CharacterPortraitComplianceRow,
                restorable == 0
                    ? $"{sizeNote}；{criteria}当前没有带初始文件的图层，没有可还原的内容。"
                    : $"{sizeNote}；{criteria}点这一行可把 {restorable} 张还原成规整前的初版。");
        }

        private void LoadCharacterDetailLayers(CharacterInfo character)
        {
            RunCharacterDetailLoad(LoadCharacterDetailLayersAsync(character, GetCharacterDetailLoadToken()));
        }

        private static string? ResolveSelectedCharacterLayerPath(string? selectedPath, IReadOnlyList<string> paths)
        {
            if (paths.Count == 0)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(selectedPath))
            {
                var exactMatch = paths.FirstOrDefault(path => PathsEqual(path, selectedPath));
                if (exactMatch is not null)
                {
                    return exactMatch;
                }

                var selectedName = Path.GetFileName(selectedPath);
                var nameMatch = paths.FirstOrDefault(path => string.Equals(Path.GetFileName(path), selectedName, StringComparison.OrdinalIgnoreCase));
                if (nameMatch is not null)
                {
                    return nameMatch;
                }
            }

            return paths[0];
        }

        private void ReloadCharacterDetailLayersPreservingScroll()
        {
            if (_currentCharacter is null)
            {
                return;
            }

            ReloadCharacterDetailLayersPreservingScroll(
                CharacterDetailScrollViewer.HorizontalOffset,
                CharacterDetailScrollViewer.VerticalOffset);
        }

        private void ReloadCharacterDetailLayersPreservingScroll(double horizontalOffset, double verticalOffset)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            RunCharacterDetailLoad(LoadCharacterDetailLayersAsync(_currentCharacter, GetCharacterDetailLoadToken()));
            _ = RestoreCharacterDetailScrollAsync(horizontalOffset, verticalOffset);
        }

        private async Task RestoreCharacterDetailScrollAsync(double horizontalOffset, double verticalOffset)
        {
            CharacterDetailScrollViewer.ChangeView(horizontalOffset, verticalOffset, null, true);
            DispatcherQueue.TryEnqueue(() =>
            {
                CharacterDetailScrollViewer.ChangeView(horizontalOffset, verticalOffset, null, true);
                DispatcherQueue.TryEnqueue(() =>
                {
                    CharacterDetailScrollViewer.ChangeView(horizontalOffset, verticalOffset, null, true);
                });
            });
            await Task.Delay(60);
            CharacterDetailScrollViewer.ChangeView(horizontalOffset, verticalOffset, null, true);
            await Task.Delay(160);
            CharacterDetailScrollViewer.ChangeView(horizontalOffset, verticalOffset, null, true);
        }

        private async Task LoadCharacterDetailLayerAsync(
            CharacterInfo character,
            CharacterLayerKind layerKind,
            CancellationToken cancellationToken,
            bool forcePopulateCards = false,
            IReadOnlyList<string>? knownPaths = null)
        {
            var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, layerKind);
            if (layerKind == CharacterLayerKind.Vfx)
            {
                await LoadCharacterVfxLayerAsync(folderPath, cancellationToken, forcePopulateCards, knownPaths);
            }
            else
            {
                await LoadCharacterImageLayerAsync(
                    GetCharacterLayerGridView(layerKind),
                    folderPath,
                    layerKind,
                    cancellationToken,
                    forcePopulateCards,
                    knownPaths);
            }
        }

        private async Task LoadCharacterImageLayerAsync(
            GridView gridView,
            string folderPath,
            CharacterLayerKind layerKind,
            CancellationToken cancellationToken,
            bool forcePopulateCards = false,
            IReadOnlyList<string>? knownPaths = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folderPath);
            gridView.Items.Clear();

            IReadOnlyList<string> imagePaths = knownPaths ?? CharacterLayerAssetService.GetImagePaths(folderPath);
            cancellationToken.ThrowIfCancellationRequested();
            if (forcePopulateCards || IsCharacterLayerExpanderExpanded(layerKind))
            {
                await AddGridViewItemsInBatchesAsync(
                    gridView,
                    imagePaths,
                    imagePath => CreateCharacterImageLayerCard(imagePath, layerKind),
                    cancellationToken,
                    batchSize: 8);
            }

            cancellationToken.ThrowIfCancellationRequested();
            UpdateCharacterLayerExpanderHeader(layerKind, imagePaths.Count);
        }

        private void LoadCharacterImageLayer(GridView gridView, string folderPath, CharacterLayerKind layerKind)
        {
            RunCharacterDetailLoad(LoadCharacterImageLayerAsync(gridView, folderPath, layerKind, GetCharacterDetailLoadToken()));
        }

        private void UpdateCharacterLayerExpanderHeader(CharacterLayerKind layerKind, int count)
        {
            // 展开器已折叠（下一轮删），这里同步更新的是**按钮**上的文字。
            switch (layerKind)
            {
                case CharacterLayerKind.Cloth:
                    CharacterClothButton.Label = "服装 DN_Cloth";
                    break;
                case CharacterLayerKind.Face:
                    CharacterFaceButton.Label = "表情 FC_Face";
                    break;
                case CharacterLayerKind.Adorn:
                    CharacterAdornButton.Label = "装饰 AD_Adorn";
                    break;
                case CharacterLayerKind.Vfx:
                    CharacterVfxButton.Label = "VFX 滤镜";
                    break;
            }

            UpdateCharacterLayerButtonValue(layerKind);
        }

        /// <summary>
        /// 四个图层行都显示“当前选中的值”，不是目录数量 —— 用户看的是现在穿着哪套、哪个表情。
        /// </summary>
        private void UpdateCharacterLayerButtonValue(CharacterLayerKind layerKind)
        {
            var button = layerKind switch
            {
                CharacterLayerKind.Cloth => CharacterClothButton,
                CharacterLayerKind.Face => CharacterFaceButton,
                CharacterLayerKind.Adorn => CharacterAdornButton,
                CharacterLayerKind.Vfx => CharacterVfxButton,
                _ => null
            };
            if (button is null)
            {
                return;
            }

            var path = GetSelectedCharacterLayerPath(layerKind);
            if (string.IsNullOrWhiteSpace(path))
            {
                button.Value = "未选择";
                ToolTipService.SetToolTip(button, "当前没有选中的图层。");
                return;
            }

            var fileName = CharacterLayerAssetService.GetDisplayFileName(path, layerKind);
            button.Value = fileName;
            ToolTipService.SetToolTip(button, fileName);
        }

        private void UpdateCharacterLayerButtonValues()
        {
            UpdateCharacterLayerButtonValue(CharacterLayerKind.Cloth);
            UpdateCharacterLayerButtonValue(CharacterLayerKind.Face);
            UpdateCharacterLayerButtonValue(CharacterLayerKind.Adorn);
            UpdateCharacterLayerButtonValue(CharacterLayerKind.Vfx);
        }

        private GridView GetCharacterLayerGridView(CharacterLayerKind layerKind)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => CharacterClothGridView,
                CharacterLayerKind.Face => CharacterFaceGridView,
                CharacterLayerKind.Adorn => CharacterAdornGridView,
                CharacterLayerKind.Vfx => CharacterVfxGridView,
                _ => CharacterClothGridView
            };
        }

        private bool IsCharacterLayerExpanderExpanded(CharacterLayerKind layerKind)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => CharacterClothExpander.IsExpanded,
                CharacterLayerKind.Face => CharacterFaceExpander.IsExpanded,
                CharacterLayerKind.Adorn => CharacterAdornExpander.IsExpanded,
                CharacterLayerKind.Vfx => CharacterVfxExpander.IsExpanded,
                _ => false
            };
        }

        private void CharacterClothButton_Click(object sender, RoutedEventArgs e) => OpenCharacterLayerBrowse(CharacterLayerKind.Cloth);

        private void CharacterFaceButton_Click(object sender, RoutedEventArgs e) => OpenCharacterLayerBrowse(CharacterLayerKind.Face);

        private void CharacterAdornButton_Click(object sender, RoutedEventArgs e) => OpenCharacterLayerBrowse(CharacterLayerKind.Adorn);

        private void CharacterVfxButton_Click(object sender, RoutedEventArgs e) => OpenCharacterLayerBrowse(CharacterLayerKind.Vfx);

        /// <summary>
        /// 进入某个图层的浏览层：坐标、缩略图与差分折叠都复用背景图那套。
        /// 折叠时按备注里的 - 生成组卡；右上角设置切到「逐张」后才恢复单张右键。
        /// </summary>
        private void OpenCharacterLayerBrowse(CharacterLayerKind layerKind)
        {
            ShowCharacterLayerBrowse(layerKind, pushLayer: true);
        }

        /// <summary>
        /// 图层浏览层：进入时压栈，编辑完只重铺。
        /// 重铺走 <paramref name="pushLayer"/> = false，不能借 Open 再压一层。
        /// </summary>
        private void ShowCharacterLayerBrowse(CharacterLayerKind layerKind, bool pushLayer)
        {
            if (_currentCharacter is null || AssetBrowserHost is null)
            {
                return;
            }

            var character = _currentCharacter;
            var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, layerKind);
            Directory.CreateDirectory(folderPath);
            CharacterLayerAssetService.CleanupTemporaryFiles(folderPath);
            var imagePaths = CharacterLayerAssetService.GetImagePaths(folderPath);
            if (pushLayer)
            {
                CancelMoveAsset();
                PushAssetLayerEntry(new AssetLibraryLayerEntry(
                    AssetLibraryLayerKind.LayerBrowse,
                    Character: character,
                    LayerKind: layerKind));
            }

            CharacterDetailPage.Visibility = Visibility.Collapsed;
            PortraitNormalizePage.Visibility = Visibility.Collapsed;
            var cardWidth = ComputeBackgroundCardWidth(AssetBrowserHost);
            var usePortraitCard = IsCharacterLayerAssetEditable(layerKind);
            var groups = usePortraitCard
                ? (IsVariantsExpanded(PortraitLayerVariantCategoryKey)
                    ? imagePaths.Select(AssetVariantGroup.Single).ToList()
                    : AssetVariantGroupingService.BuildGroups(
                        imagePaths,
                        path => CharacterLayerAssetService.ParseFileName(path, layerKind, string.Empty).Remark))
                : imagePaths.Select(AssetVariantGroup.Single).ToList();
            var cards = groups
                .Select(group => (object)(usePortraitCard
                    ? CreateCharacterPortraitLayerCard(cardWidth, group, layerKind)
                    : CreateCharacterImageLayerCard(group.CoverPath, layerKind)))
                .ToList();
            if (usePortraitCard)
            {
                ConfigureMoveAsset(
                    () => CharacterLayerAssetService.GetLayerPaths(character, layerKind).Cast<object>().ToList(),
                    items => ApplyCharacterLayerOrderAsync(layerKind, items.Cast<string>().ToList()));
            }

            AssetBrowserHost.SetCards(cards, preserveScroll: !pushLayer);
            AssetBrowserHost.SetCardsVisible(true);
            SetAssetLibraryPath(folderPath);
            UpdateAssetLibraryImportAvailability();
            if (pushLayer)
            {
                if (!_suppressAssetLayerPush)
                {
                    PlayLayerSlide(AssetBrowserHost, forward: true);
                }

                AppendLog(LogKind.User, $"查看图层：{layerKind}（{imagePaths.Count} 项）");
            }
        }

        /// <summary>当前正开着的图层浏览层；不是 LayerBrowse 或已切角色时返回 null。</summary>
        private CharacterLayerKind? GetCurrentCharacterLayerBrowseKind()
        {
            if (_currentAssetLayerStackTop is not { Kind: AssetLibraryLayerKind.LayerBrowse, LayerKind: { } layerKind } ||
                _currentCharacter is null ||
                CharacterDetailPage.Visibility == Visibility.Visible)
            {
                return null;
            }

            return IsCharacterLayerAssetEditable(layerKind) ? layerKind : null;
        }

        /// <summary>编辑完只在“还停在这一层”时重铺，别把别的页面盖掉。</summary>
        private void RefreshCharacterLayerBrowseIfActive(CharacterLayerKind layerKind)
        {
            if (BackgroundImageViewerPage.Visibility == Visibility.Visible ||
                CharacterDetailPage.Visibility == Visibility.Visible)
            {
                return;
            }

            if (_currentAssetLayerStackTop is { Kind: AssetLibraryLayerKind.LayerBrowse, LayerKind: { } currentKind } &&
                currentKind == layerKind &&
                _currentCharacter is not null)
            {
                ShowCharacterLayerBrowse(layerKind, pushLayer: false);
            }
        }

        /// <summary>
        /// 这个图层类型在当前角色下能不能改。
        ///
        /// 两个条件：类型本身可编辑（服装/表情/装饰）+ 当前角色**不是别名**。
        /// 用户 2026-12-03 的规矩：别名角色只读，「无法改变里面的任何数据，
        /// 除了代表色和名字，英文名字/中文名字」。
        ///
        /// 【为什么把别名判断并进这个方法、而不是每个调用点各加一次】
        /// 导入、替换、删除、排序、规整、范围适配、合成预览……十几个入口都调它。
        /// 只改这里，全部入口的只读约束一起生效；散开写必然漏一处，
        /// 而漏掉的那处就是绕过只读的后门。
        /// </summary>
        private bool IsCharacterLayerAssetEditable(CharacterLayerKind layerKind)
        {
            if (_currentCharacter is { IsLinked: true })
            {
                return false;
            }

            return layerKind is CharacterLayerKind.Cloth or CharacterLayerKind.Face or CharacterLayerKind.Adorn;
        }

        /// <summary>立绘分类的“新建角色”卡（旧入口随旧网格删除后补回）。</summary>
        private Button CreateAddCharacterCard()
        {
            var content = new FontIcon
            {
                FontSize = 20,
                Glyph = "\uE710",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var card = CardShell.CreateFlatCard(null, content);
            card.HorizontalContentAlignment = HorizontalAlignment.Center;
            ToolTipService.SetToolTip(card, "新建角色");
            card.Click += async (_, _) => await CreateCharacterAsync();
            return card;
        }

        /// <summary>
        /// 立绘图层卡：和背景图卡同一套外壳与标题带。
        /// 卡片仍用 1:2 竖卡把人物放大看清；5282×4500 只是素材输出画布，
        /// 不要求卡片把整张宽画布完整展示。
        /// </summary>
        private Button CreateCharacterPortraitLayerCard(
            double cardWidth,
            AssetVariantGroup group,
            CharacterLayerKind layerKind)
        {
            var imagePath = group.CoverPath;
            var isFace = layerKind == CharacterLayerKind.Face;
            var cardHeight = Math.Round(isFace ? cardWidth : cardWidth * 2);
            var contentWidth = Math.Max(1, cardWidth - 16);
            var contentHeight = Math.Max(1, cardHeight - 16);
            var titleFontSize = cardWidth < 230 ? 13 : 14;

            // 卡片只是浏览缩略图，按卡片尺寸和解码倍率取宽度；详情/合成预览仍走原分辨率。
            // 走文件流而不是 UriSource：还原/替换后路径不变，URI 缓存会残留旧图。
            var previewDecodeWidth = ResolveCharacterCardDecodeWidth(cardWidth);

            UIElement previewHost;
            if (isFace)
            {
                // 表情素材整张画布只有中间一小块，按 alpha 实际范围裁切，
                // 只影响显示，不改文件本身。
                previewHost = CreateFaceCropHost(imagePath, contentWidth, contentHeight, previewDecodeWidth);
            }
            else
            {
                var previewBitmap = new BitmapImage();
                // Image 的 UniformToFill 在 WinUI 里实际按左上角锚点裁，宽画布的立绘会只剩右边一条。
                // 用 ImageBrush 才能显式把 AlignmentX/Y 都设成 Center。
                var border = new Border
                {
                    Width = contentWidth,
                    Height = contentHeight,
                    Background = new ImageBrush
                    {
                        ImageSource = previewBitmap,
                        Stretch = Stretch.UniformToFill,
                        AlignmentX = AlignmentX.Center,
                        AlignmentY = AlignmentY.Center
                    }
                };
                previewHost = border;
                ThumbnailFactory.LoadBitmapWhenLoaded(previewBitmap, border, imagePath, previewDecodeWidth);
            }

            var content = new Grid
            {
                Width = contentWidth,
                Height = contentHeight,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Clip = new RectangleGeometry
                {
                    Rect = new Windows.Foundation.Rect(0, 0, contentWidth, contentHeight)
                }
            };
            content.Children.Add(previewHost);
            content.Children.Add(CreateBackgroundCardTitleBand(
                group,
                titleFontSize,
                CharacterLayerAssetService.GetDisplayFileName(imagePath, layerKind)));

            var warningMessage = GetCharacterLayerPortraitPreviewWarningMessage(imagePath, layerKind);
            var cardContent = warningMessage is null
                ? (UIElement)content
                : CreateWarningBadgeOverlay(content, warningMessage, topRight: true);
            var card = CardShell.CreateBackgroundCard(cardWidth, cardHeight, group, cardContent);
            card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            card.VerticalContentAlignment = VerticalAlignment.Stretch;

            if (group.IsVariantGroup && !IsVariantsExpanded(PortraitLayerVariantCategoryKey))
            {
                // 组卡只做入口：右键只有「查看差分 / 展开所有差分」，
                // 不在组卡上暴露移动/删除/替换 —— 展开后再逐张操作。
                AttachVariantCardInteractions(
                    card,
                    group,
                    path => ShowCharacterLayerViewerPage(path, layerKind),
                    PortraitLayerVariantCategoryKey);
            }
            else
            {
                AttachCharacterLayerCardInteractions(card, imagePath, layerKind);
            }

            return card;
        }

        /// <summary>
        /// 表情按不透明范围裁切后再显示：卡片、底部缩略图和查看器共用同一套范围规则，
        /// 避免 5282×4500 画布上的表情缩成一小点。
        /// </summary>
        private Canvas CreateFaceCropHost(
            string imagePath,
            double contentWidth,
            double contentHeight,
            int decodePixelWidth)
        {
            var bitmap = new BitmapImage();
            var image = new Image
            {
                Source = bitmap,
                Width = contentWidth,
                Height = contentHeight,
                Stretch = Stretch.UniformToFill
            };
            var host = new Canvas
            {
                Width = contentWidth,
                Height = contentHeight,
                Clip = new RectangleGeometry
                {
                    Rect = new Windows.Foundation.Rect(0, 0, contentWidth, contentHeight)
                }
            };
            Canvas.SetLeft(image, 0);
            Canvas.SetTop(image, 0);
            host.Children.Add(image);
            ThumbnailFactory.LoadBitmapWhenLoaded(bitmap, image, imagePath, decodePixelWidth);
            var cropApplied = false;
            image.Loaded += (_, _) =>
            {
                if (cropApplied)
                {
                    return;
                }

                cropApplied = true;
                _ = ApplyFaceCropAsync(image, imagePath, contentWidth, contentHeight);
            };
            return host;
        }

        private int ResolveCharacterCardDecodeWidth(double cardWidth)
        {
            var scale = AssetBrowserHost?.XamlRoot?.RasterizationScale ?? 2.0;
            return Math.Clamp((int)Math.Ceiling(cardWidth * 2.4 * scale), 256, 1080);
        }

        private async Task ApplyFaceCropAsync(
            Image targetImage,
            string imagePath,
            double contentWidth,
            double contentHeight)
        {
            var bounds = await ReadOpaqueBoundsAsync(imagePath);
            if (bounds is not { } value ||
                value.Right <= value.Left ||
                value.Bottom <= value.Top)
            {
                return;
            }

            var (left, top, right, bottom) = ExpandFaceCropBounds(
                value.Left,
                value.Top,
                value.Right,
                value.Bottom);
            var cropWidth = Math.Max(0.001, right - left);
            var cropHeight = Math.Max(0.001, bottom - top);
            var sourceWidth = value.SourceWidth;
            var sourceHeight = value.SourceHeight;
            // 完整放下表情，不能按 max 填满，否则会把外眼角/嘴裁掉。
            var scale = Math.Min(
                contentWidth / (cropWidth * sourceWidth),
                contentHeight / (cropHeight * sourceHeight)) * 0.94;
            var cropDisplayWidth = cropWidth * sourceWidth * scale;
            var cropDisplayHeight = cropHeight * sourceHeight * scale;

            targetImage.Stretch = Stretch.Fill;
            targetImage.Width = sourceWidth * scale;
            targetImage.Height = sourceHeight * scale;
            Canvas.SetLeft(targetImage, (contentWidth - cropDisplayWidth) / 2 - left * sourceWidth * scale);
            Canvas.SetTop(targetImage, (contentHeight - cropDisplayHeight) / 2 - top * sourceHeight * scale);
        }

        private static (double Left, double Top, double Right, double Bottom) ExpandFaceCropBounds(
            double left,
            double top,
            double right,
            double bottom)
        {
            var boundsWidth = right - left;
            var boundsHeight = bottom - top;
            var padX = boundsWidth * 0.08;
            var padY = boundsHeight * 0.08;
            return (
                Math.Max(0, left - padX),
                Math.Max(0, top - padY),
                Math.Min(1, right + padX),
                Math.Min(1, bottom + padY));
        }

        private static async Task<(int SourceWidth, int SourceHeight, double Left, double Top, double Right, double Bottom)?>
            ReadOpaqueBoundsAsync(string imagePath)
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(imagePath);
                using var stream = await file.OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(stream);
                var sourceWidth = (int)decoder.PixelWidth;
                var sourceHeight = (int)decoder.PixelHeight;
                var sampleWidth = Math.Min(512, sourceWidth);
                var sampleHeight = Math.Max(1, (int)Math.Round(sourceHeight * (double)sampleWidth / sourceWidth));
                var transform = new BitmapTransform
                {
                    ScaledWidth = (uint)sampleWidth,
                    ScaledHeight = (uint)sampleHeight
                };
                var data = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.ColorManageToSRgb);
                var pixels = data.DetachPixelData();
                var stride = sampleWidth * 4;
                var minX = sampleWidth;
                var minY = sampleHeight;
                var maxX = -1;
                var maxY = -1;
                for (var y = 0; y < sampleHeight; y++)
                {
                    for (var x = 0; x < sampleWidth; x++)
                    {
                        if (pixels[y * stride + x * 4 + 3] <= 8)
                        {
                            continue;
                        }

                        minX = Math.Min(minX, x);
                        minY = Math.Min(minY, y);
                        maxX = Math.Max(maxX, x);
                        maxY = Math.Max(maxY, y);
                    }
                }

                if (maxX < minX || maxY < minY)
                {
                    return null;
                }

                return (
                    sourceWidth,
                    sourceHeight,
                    minX / (double)sampleWidth,
                    minY / (double)sampleHeight,
                    (maxX + 1) / (double)sampleWidth,
                    (maxY + 1) / (double)sampleHeight);
            }
            catch
            {
                return null;
            }
        }

        private void AttachCharacterLayerCardInteractions(
            Button card,
            string imagePath,
            CharacterLayerKind layerKind)
        {
            card.Click += async (_, _) =>
            {
                if (await TryCompleteMoveAssetAsync(imagePath))
                {
                    return;
                }

                PlaySelectionSound();
                ShowCharacterLayerViewerPage(imagePath, layerKind);
            };
            card.PointerMoved += Card_PointerMoved;
            card.ContextRequested += Card_ContextRequested;
            card.RightTapped += Card_RightTapped;
            AttachCharacterLayerContextMenu(card, imagePath, layerKind);
            ToolTipService.SetToolTip(
                card,
                CharacterLayerAssetService.GetDisplayFileName(imagePath, layerKind));
        }

        private void AttachCharacterLayerContextMenu(
            FrameworkElement card,
            string imagePath,
            CharacterLayerKind layerKind)
        {
            void EnsureContextMenu()
            {
                if (IsMovingAsset || card.ContextFlyout is not null)
                {
                    return;
                }

                card.ContextFlyout = CreateCharacterLayerMenu(imagePath, layerKind, () => card);
            }

            card.PointerEntered += (_, _) => EnsureContextMenu();
            card.GotFocus += (_, _) => EnsureContextMenu();
            card.ContextRequested += (_, args) =>
            {
                if (!args.Handled)
                {
                    EnsureContextMenu();
                }
            };
        }

        private GridViewItem CreateCharacterImageLayerCard(string imagePath, CharacterLayerKind layerKind)
        {
            TappedEventHandler? tappedHandler = async (_, args) =>
            {
                PlaySelectionSound();
                if (await TryCompleteMoveAssetAsync(imagePath))
                {
                    args.Handled = true;
                    return;
                }

                ShowCharacterLayerViewerPage(imagePath, layerKind);
                args.Handled = true;
            };
            if (!IsCharacterLayerAssetEditable(layerKind))
            {
                tappedHandler = async (_, args) =>
                {
                    PlaySelectionSound();
                    SetSelectedCharacterLayer(layerKind, imagePath);
                    await UpdateCharacterLayerPreviewAsync();
                    args.Handled = true;
                };
            }

            var content = AssetCardContentFactory.CreateImageAssetCardContent(imagePath, 178, 152, tagWithPath: true);
            var warningMessage = GetCharacterLayerPortraitPreviewWarningMessage(imagePath, layerKind);
            var cardContent = warningMessage is null
                ? content
                : CreateWarningBadgeOverlay(content, warningMessage);

            var card = AssetCardFactory.CreateCard(
                190,
                190,
                cardContent,
                imagePath,
                tappedHandler,
                 null,
                marginRight: 16,
                marginBottom: 16);
            if (IsCharacterLayerAssetEditable(layerKind))
            {
                card.PointerMoved += Card_PointerMoved;
                card.ContextRequested += Card_ContextRequested;
                card.RightTapped += Card_RightTapped;
                AttachCharacterLayerContextMenu(card, imagePath, layerKind);
            }

            return card;
        }

        private MenuFlyout CreateCharacterLayerMenu(
            string imagePath,
            CharacterLayerKind layerKind,
            Func<FrameworkElement?> getSourceCard)
        {
            var menuItems = new List<MenuFlyoutItem>
            {
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) =>
                    await RenameCharacterLayerWithDialogAsync(layerKind, imagePath)),
                GridViewItemFactory.CreateMenuItem("设置预览", async (_, _) =>
                    await SetCharacterPortraitPreviewAsync(layerKind, imagePath))
            };

            menuItems.Add(GridViewItemFactory.CreateMenuItem("移动素材", (_, _) =>
                BeginMoveAsset(imagePath, getSourceCard())));
            menuItems.Add(GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) =>
                await ReplaceCharacterLayerAsync(layerKind, imagePath)));

            // 范围适配只在表情/装饰上有意义（服装没有"适用哪些服装"这回事）。
            // 放右键里是为了不必先进查看器再点右栏 —— 用户 2026-12-03 要求。
            //
            // ⚠️ 标签就写「范围适配」四个字，不带当前配了几套 ——
            // 之前试过 `范围适配（1 套服装）`，菜单按最宽那一项撑开，整列全变宽了。
            // 想知道现状点开看即可，菜单不该为了一个按钮变形。
            if (layerKind is CharacterLayerKind.Face or CharacterLayerKind.Adorn)
            {
                menuItems.Add(GridViewItemFactory.CreateMenuItem(
                    "范围适配",
                    async (_, _) => await ShowCharacterRangeMappingDialogAsync(layerKind, imagePath)));
            }

            if (HasCharacterLayerOriginal(layerKind, imagePath))
            {
                menuItems.Add(GridViewItemFactory.CreateMenuItem("还原初始文件", async (_, _) =>
                    await RestoreCharacterLayerAsync(layerKind, imagePath)));
            }
            menuItems.Add(GridViewItemFactory.CreateMenuItem("查找引用", async (_, _) =>
            {
                ShowCharacterLayerViewerPage(imagePath, layerKind);
                await RefreshCharacterLayerReferencesAsync();
            }));
            menuItems.Add(GridViewItemFactory.CreateMenuItem("删除", async (_, _) =>
                await DeleteCharacterLayerAsync(layerKind, imagePath)));
            return GridViewItemFactory.CreateMenu(menuItems.ToArray());
        }

        private async Task LoadCharacterVfxLayerAsync(
            string folderPath,
            CancellationToken cancellationToken,
            bool forcePopulateCards = false,
            IReadOnlyList<string>? knownPaths = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folderPath);
            CharacterVfxGridView.Items.Clear();

            IReadOnlyList<string> vfxPaths = knownPaths ?? CharacterLayerAssetService.GetLayerPaths(folderPath, CharacterLayerKind.Vfx);
            cancellationToken.ThrowIfCancellationRequested();

            if (forcePopulateCards || CharacterVfxExpander.IsExpanded)
            {
                await AddGridViewItemsInBatchesAsync(
                    CharacterVfxGridView,
                    vfxPaths,
                    CreateCharacterVfxIndexCard,
                    cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            UpdateCharacterLayerExpanderHeader(CharacterLayerKind.Vfx, vfxPaths.Count);
        }

        private void LoadCharacterVfxLayer(string folderPath)
        {
            RunCharacterDetailLoad(LoadCharacterVfxLayerAsync(folderPath, GetCharacterDetailLoadToken()));
        }

        private GridViewItem CreateCharacterVfxIndexCard(string vfxPath)
        {
            return AssetCardFactory.CreateCard(
                220,
                92,
                AssetCardContentFactory.CreateIconAssetCardContent(
                    Symbol.Filter,
                    CharacterLayerAssetService.GetDisplayFileName(vfxPath, CharacterLayerKind.Vfx)),
                vfxPath,
                async (_, _) =>
                {
                    _selectedCharacterVfxPath = vfxPath;
                    UpdateCharacterLayerButtonValue(CharacterLayerKind.Vfx);
                    await UpdateCharacterLayerPreviewAsync();
                });
        }

        private void SetSelectedCharacterLayer(CharacterLayerKind layerKind, string imagePath)
        {
            switch (layerKind)
            {
                case CharacterLayerKind.Cloth:
                    _selectedCharacterClothPath = imagePath;
                    break;
                case CharacterLayerKind.Face:
                    _selectedCharacterFacePath = imagePath;
                    break;
                case CharacterLayerKind.Adorn:
                    _selectedCharacterAdornPath = imagePath;
                    break;
                case CharacterLayerKind.Vfx:
                    _selectedCharacterVfxPath = imagePath;
                    break;
            }

            UpdateCharacterLayerButtonValue(layerKind);
            if (layerKind == CharacterLayerKind.Cloth && _currentCharacter is not null)
            {
                _selectedCharacterFacePath = ResolveSelectedCharacterLayerPath(_selectedCharacterFacePath, GetCharacterDetailLayerPaths(CharacterLayerKind.Face));
                _selectedCharacterAdornPath = ResolveSelectedCharacterLayerPath(_selectedCharacterAdornPath, GetCharacterDetailLayerPaths(CharacterLayerKind.Adorn));
                _selectedCharacterVfxPath = ResolveSelectedCharacterLayerPath(_selectedCharacterVfxPath, GetCharacterDetailLayerPaths(CharacterLayerKind.Vfx));
                UpdateCharacterLayerButtonValue(CharacterLayerKind.Face);
                UpdateCharacterLayerButtonValue(CharacterLayerKind.Adorn);
                UpdateCharacterLayerButtonValue(CharacterLayerKind.Vfx);
            }
        }

        private async Task UpdateCharacterLayerPreviewAsync()
        {
            var characterPath = _currentCharacter?.Path;
            var request = ++_characterPreviewRequest;
            bool IsCurrent() =>
                request == _characterPreviewRequest &&
                string.Equals(_currentCharacter?.Path, characterPath, StringComparison.OrdinalIgnoreCase);

            var clothTask = SetCharacterPreviewImageAsync(
                CharacterPreviewClothImage,
                _selectedCharacterClothPath,
                CharacterLayerKind.Cloth,
                IsCurrent);
            var faceTask = SetCharacterPreviewImageAsync(
                CharacterPreviewFaceImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterFacePath) ? _selectedCharacterFacePath : null,
                CharacterLayerKind.Face,
                IsCurrent);
            var adornTask = SetCharacterPreviewImageAsync(
                CharacterPreviewAdornImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterAdornPath) ? _selectedCharacterAdornPath : null,
                CharacterLayerKind.Adorn,
                IsCurrent);
            var vfxTask = SetCharacterPreviewImageAsync(
                CharacterPreviewVfxImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterVfxPath) ? _selectedCharacterVfxPath : null,
                CharacterLayerKind.Vfx,
                IsCurrent);
            var results = await Task.WhenAll(clothTask, faceTask, adornTask, vfxTask);
            if (!IsCurrent())
            {
                return;
            }

            var hasAnyLayer = results.Any(result => result);

            CharacterPreviewEmptyText.Visibility = hasAnyLayer ? Visibility.Collapsed : Visibility.Visible;
        }

        private void CharacterPreviewSurface_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("服装", async (_, _) => await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Cloth)),
                GridViewItemFactory.CreateMenuItem("表情", async (_, _) => await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Face)),
                GridViewItemFactory.CreateMenuItem("装饰", async (_, _) => await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Adorn)))
                .ShowAt(CharacterPreviewSurface);
            e.Handled = true;
        }

        // ---------- 预览区：滚轮缩放 / 左键拖动 / 双击复原 ----------

        private bool _previewDragging;
        private Windows.Foundation.Point _previewDragOrigin;
        private double _previewTranslateOriginX;
        private double _previewTranslateOriginY;
        private CharacterPreviewRange _characterPreviewRange = CharacterPreviewRange.Full;

        private enum CharacterPreviewRange
        {
            Full,
            Body,
            Upper,
            Head
        }

        private const double PreviewMinScale = 0.3;
        private const double PreviewMaxScale = 16.0;

        private void EnsureCharacterPreviewRangeMenu()
        {
            if (CharacterPreviewRangeRow.Flyout is not null)
            {
                return;
            }

            var menu = new MenuFlyout();
            var choices = new[]
            {
                (CharacterPreviewRange.Full, "默认"),
                (CharacterPreviewRange.Body, "全身框"),
                (CharacterPreviewRange.Upper, "上半身框"),
                (CharacterPreviewRange.Head, "头部框")
            };
            foreach (var (range, label) in choices)
            {
                var item = new MenuFlyoutItem
                {
                    Text = label,
                    Tag = range
                };
                item.Click += CharacterPreviewRangeMenuItem_Click;
                menu.Items.Add(item);
            }

            CharacterPreviewRangeRow.Flyout = menu;
            CharacterPreviewRangeRow.Value = "默认";
        }

        private void CharacterPreviewRangeMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuFlyoutItem { Tag: CharacterPreviewRange range })
            {
                SetCharacterPreviewRange(range);
            }
        }

        private void SetCharacterPreviewRange(CharacterPreviewRange range)
        {
            _characterPreviewRange = range;
            CharacterPreviewRangeRow.Value = range switch
            {
                CharacterPreviewRange.Body => "全身框",
                CharacterPreviewRange.Upper => "上半身框",
                CharacterPreviewRange.Head => "头部框",
                _ => "默认"
            };
            ApplyCharacterPreviewRange();
        }

        private void CharacterPreviewSurface_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ApplyCharacterPreviewRange();
        }

        private void ApplyCharacterPreviewRange()
        {
            var surfaceWidth = CharacterPreviewSurface.ActualWidth;
            var surfaceHeight = CharacterPreviewSurface.ActualHeight;
            if (surfaceWidth < 1 || surfaceHeight < 1)
            {
                return;
            }

            if (_characterPreviewRange == CharacterPreviewRange.Full)
            {
                CharacterPreviewScale.ScaleX = 1;
                CharacterPreviewScale.ScaleY = 1;
                CharacterPreviewTranslate.X = 0;
                CharacterPreviewTranslate.Y = 0;
                return;
            }

            var profile = _currentCharacter is null
                ? null
                : _characterWorkspaceService.GetPortraitCanvasProfile(_currentCharacter);
            var preset = PortraitCanvasGuidePresets.Find(profile?.ReferencePreset);
            var bodyHeight = preset.FootBottom - preset.HeadTop;
            var headHeight = bodyHeight / preset.HeadCount;
            var headWidth = headHeight * 0.78;
            var torsoBottom = preset.HeadTop + bodyHeight * 0.46;
            var torsoHalf = bodyHeight * 0.16;

            var (left, top, width, height) = _characterPreviewRange switch
            {
                CharacterPreviewRange.Head => (
                    PortraitCanvasSpec.CenterX - headWidth / 2,
                    preset.HeadTop,
                    headWidth,
                    headHeight),
                CharacterPreviewRange.Upper => (
                    PortraitCanvasSpec.CenterX - torsoHalf,
                    preset.HeadTop,
                    torsoHalf * 2,
                    torsoBottom - preset.HeadTop),
                _ => (
                    PortraitCanvasSpec.CenterX - torsoHalf,
                    preset.HeadTop,
                    torsoHalf * 2,
                    preset.FootBottom - preset.HeadTop)
            };

            var targetScale = Math.Min(surfaceWidth / width, surfaceHeight / height) * 0.9;
            var baseScale = Math.Min(
                surfaceWidth / PortraitCanvasSpec.Width,
                surfaceHeight / PortraitCanvasSpec.Height);
            var relativeScale = Math.Clamp(targetScale / baseScale, PreviewMinScale, PreviewMaxScale);
            CharacterPreviewScale.ScaleX = relativeScale;
            CharacterPreviewScale.ScaleY = relativeScale;
            CharacterPreviewTranslate.X = -(left + width / 2 - PortraitCanvasSpec.CenterX) * targetScale;
            CharacterPreviewTranslate.Y = -(top + height / 2 - PortraitCanvasSpec.Height / 2d) * targetScale;
        }

        private void CharacterPreviewSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(CharacterPreviewSurface);
            if (!point.Properties.IsLeftButtonPressed)
            {
                return;
            }

            // 按住即拖动：这个区域不再有"点一下打开大图"的语义（左栏本身就是大图）。
            _previewDragging = true;
            _previewDragOrigin = point.Position;
            _previewTranslateOriginX = CharacterPreviewTranslate.X;
            _previewTranslateOriginY = CharacterPreviewTranslate.Y;

            CharacterPreviewSurface.CapturePointer(e.Pointer);
            CharacterPreviewSurface.Focus(FocusState.Programmatic);
            e.Handled = true;
        }

        private void CharacterPreviewSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!_previewDragging)
            {
                return;
            }

            var position = e.GetCurrentPoint(CharacterPreviewSurface).Position;
            CharacterPreviewTranslate.X = _previewTranslateOriginX + (position.X - _previewDragOrigin.X);
            CharacterPreviewTranslate.Y = _previewTranslateOriginY + (position.Y - _previewDragOrigin.Y);
            e.Handled = true;
        }

        private void CharacterPreviewSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_previewDragging)
            {
                return;
            }

            _previewDragging = false;
            CharacterPreviewSurface.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }

        private void CharacterPreviewSurface_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            // 拖到窗口外松手时收不到 Released，靠这个兜底，否则会一直"粘"在鼠标上。
            _previewDragging = false;
        }

        private void CharacterPreviewSurface_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(CharacterPreviewSurface);
            var delta = point.Properties.MouseWheelDelta;
            if (delta == 0)
            {
                return;
            }

            // 每格 10%：一次滚动一格滚轮，手感比"每格 1.2 倍"细腻。
            var factor = delta > 0 ? 1.1 : 1 / 1.1;
            ZoomCharacterPreviewAt(point.Position, factor);
            e.Handled = true;
        }

        /// <summary>
        /// 角色详情左栏预览的鼠标锚点缩放。内容 Grid 的变换原点是 0.5,0.5，
        /// 和背景图查看器用同一套位移反推公式。
        /// </summary>
        private void ZoomCharacterPreviewAt(Windows.Foundation.Point anchor, double factor)
        {
            var previousScale = CharacterPreviewScale.ScaleX;
            var nextScale = Math.Clamp(previousScale * factor, PreviewMinScale, PreviewMaxScale);
            if (Math.Abs(nextScale - previousScale) < 0.0001)
            {
                return;
            }

            var ratio = nextScale / previousScale;
            var centerX = CharacterPreviewSurface.ActualWidth / 2;
            var centerY = CharacterPreviewSurface.ActualHeight / 2;
            var translateX = CharacterPreviewTranslate.X;
            var translateY = CharacterPreviewTranslate.Y;
            var nextTranslateX = anchor.X - centerX - (anchor.X - centerX - translateX) * ratio;
            var nextTranslateY = anchor.Y - centerY - (anchor.Y - centerY - translateY) * ratio;

            CharacterPreviewScale.ScaleX = nextScale;
            CharacterPreviewScale.ScaleY = nextScale;
            CharacterPreviewTranslate.X = nextTranslateX;
            CharacterPreviewTranslate.Y = nextTranslateY;
        }

        private void CharacterPreviewSurface_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            ApplyCharacterPreviewRange();
            e.Handled = true;
        }

        private async void CharacterPreviewSurface_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Q:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Adorn, -1);
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.E:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Adorn, 1);
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.A:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Face, -1);
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.D:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Face, 1);
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.Z:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Cloth, -1);
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.C:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Cloth, 1);
                    e.Handled = true;
                    break;
            }
        }

        private async void CharacterPreviewChooseCloth_Click(object sender, RoutedEventArgs e)
        {
            await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Cloth);
        }

        private async void CharacterPreviewChooseFace_Click(object sender, RoutedEventArgs e)
        {
            await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Face);
        }

        private async void CharacterPreviewChooseAdorn_Click(object sender, RoutedEventArgs e)
        {
            await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Adorn);
        }

        private async Task ChooseCharacterDetailLayerAsync(CharacterLayerKind layerKind)
        {
            var paths = GetCharacterDetailLayerPaths(layerKind);
            if (paths.Count == 0)
            {
                AppendLog(LogKind.Warning, $"当前角色没有可选择的{GetCharacterLayerDisplayName(layerKind)}。");
                return;
            }

            var selected = await _storyDialogService.SelectPreviewChoiceAsync(
                $"选择{GetCharacterLayerDisplayName(layerKind)}",
                paths.Select((path, index) => new StoryObjectChoice(
                    index.ToString(),
                    $"{index}: {Path.GetFileNameWithoutExtension(path)}",
                    path,
                    BuildCharacterDetailLayerPreviewPaths(layerKind, path))).ToList());
            if (selected is not string selectedPath || !File.Exists(selectedPath))
            {
                return;
            }

            SetSelectedCharacterLayer(layerKind, selectedPath);
            await UpdateCharacterLayerPreviewAsync();
            var selectedIndex = paths.FindIndex(path => PathsEqual(path, selectedPath));
            ShowCharacterDetailLayerChangedStatus(layerKind, selectedIndex, selectedPath);
            CharacterPreviewSurface.Focus(FocusState.Programmatic);
        }

        private async Task CycleCharacterDetailLayerAsync(CharacterLayerKind layerKind, int direction)
        {
            var paths = GetCharacterDetailLayerPaths(layerKind);
            if (paths.Count == 0)
            {
                return;
            }

            var currentPath = GetSelectedCharacterLayerPath(layerKind);
            var currentIndex = string.IsNullOrWhiteSpace(currentPath)
                ? -1
                : paths.FindIndex(path => PathsEqual(path, currentPath));
            var nextIndex = currentIndex < 0
                ? 0
                : (currentIndex + direction + paths.Count) % paths.Count;

            SetSelectedCharacterLayer(layerKind, paths[nextIndex]);
            await UpdateCharacterLayerPreviewAsync();
            ShowCharacterDetailLayerChangedStatus(layerKind, nextIndex, paths[nextIndex]);
        }

        private IReadOnlyList<string> BuildCharacterDetailLayerPreviewPaths(CharacterLayerKind layerKind, string candidatePath)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => BuildStoryChoicePreviewPaths(
                    candidatePath,
                    _currentCharacter is not null && _characterLayerAssetService.IsCompatibleWithCloth(_currentCharacter, candidatePath, _selectedCharacterFacePath) ? _selectedCharacterFacePath : null,
                    _currentCharacter is not null && _characterLayerAssetService.IsCompatibleWithCloth(_currentCharacter, candidatePath, _selectedCharacterAdornPath) ? _selectedCharacterAdornPath : null),
                CharacterLayerKind.Face => BuildStoryChoicePreviewPaths(_selectedCharacterClothPath, candidatePath, _selectedCharacterAdornPath),
                CharacterLayerKind.Adorn => BuildStoryChoicePreviewPaths(_selectedCharacterClothPath, _selectedCharacterFacePath, candidatePath),
                CharacterLayerKind.Vfx => BuildStoryChoicePreviewPaths(_selectedCharacterClothPath, _selectedCharacterFacePath, _selectedCharacterAdornPath, candidatePath),
                _ => BuildStoryChoicePreviewPaths(candidatePath)
            };
        }

        private void ShowCharacterDetailLayerChangedStatus(CharacterLayerKind layerKind, int index, string path)
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"已更换{GetCharacterLayerDisplayName(layerKind)}",
                $"{Path.GetFileNameWithoutExtension(path)}（索引 {Math.Max(0, index)}）");
        }

        private void CycleCharacterDetailCharacter(int direction)
        {
            if (_currentAssetLibrary is null || _currentCharacter is null)
            {
                return;
            }

            var characters = GetCharactersForAssetLibrary(_currentAssetLibrary)
                .OrderBy(character => character.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (characters.Count == 0)
            {
                return;
            }

            var currentIndex = characters.FindIndex(character => PathsEqual(character.Path, _currentCharacter.Path));
            var nextIndex = currentIndex < 0
                ? 0
                : (currentIndex + direction + characters.Count) % characters.Count;
            ShowCharacterDetailPage(characters[nextIndex], replaceCurrentLayer: true);
        }

        private void ClearCharacterDetailPreview()
        {
            _selectedCharacterClothPath = null;
            _selectedCharacterFacePath = null;
            _selectedCharacterAdornPath = null;
            _selectedCharacterVfxPath = null;
            UpdateCharacterLayerButtonValues();
            _ = UpdateCharacterLayerPreviewAsync();
        }

        private List<string> GetCharacterDetailLayerPaths(CharacterLayerKind layerKind)
        {
            if (_currentCharacter is null)
            {
                return [];
            }

            var paths = CharacterLayerAssetService.GetLayerPaths(_currentCharacter, layerKind);
            if (layerKind is CharacterLayerKind.Face or CharacterLayerKind.Adorn or CharacterLayerKind.Vfx)
            {
                paths = paths
                    .Where(path => _characterLayerAssetService.IsCompatibleWithCloth(_currentCharacter, _selectedCharacterClothPath, path))
                    .ToList();
            }

            return paths;
        }

        private string? GetSelectedCharacterLayerPath(CharacterLayerKind layerKind)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => _selectedCharacterClothPath,
                CharacterLayerKind.Face => _selectedCharacterFacePath,
                CharacterLayerKind.Adorn => _selectedCharacterAdornPath,
                CharacterLayerKind.Vfx => _selectedCharacterVfxPath,
                _ => null
            };
        }

        private static string GetCharacterLayerDisplayName(CharacterLayerKind layerKind)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => "服装",
                CharacterLayerKind.Face => "表情",
                CharacterLayerKind.Adorn => "装饰",
                CharacterLayerKind.Vfx => "滤镜",
                _ => "图层"
            };
        }

        private bool IsCharacterLayerCompatibleWithSelectedCloth(string? layerPath)
        {
            return _currentCharacter is null
                ? false
                : _characterLayerAssetService.IsCompatibleWithCloth(_currentCharacter, _selectedCharacterClothPath, layerPath);
        }

        private readonly string?[] _characterPreviewLoadedPaths = new string?[4];
        private readonly long[] _characterPreviewLoadedLengths = new long[4];
        private readonly DateTime[] _characterPreviewLoadedWriteTimesUtc = new DateTime[4];

        private async Task<bool> SetCharacterPreviewImageAsync(
            Image image,
            string? imagePath,
            CharacterLayerKind layerKind,
            Func<bool>? shouldApply = null)
        {
            if (shouldApply is not null && !shouldApply())
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(imagePath) ||
                !File.Exists(imagePath) ||
                !ImageSetService.Extensions.Contains(Path.GetExtension(imagePath), StringComparer.OrdinalIgnoreCase))
            {
                image.Source = null;
                image.Visibility = Visibility.Collapsed;
                _characterPreviewLoadedPaths[(int)layerKind] = null;
                _characterPreviewLoadedLengths[(int)layerKind] = 0;
                _characterPreviewLoadedWriteTimesUtc[(int)layerKind] = DateTime.MinValue;
                return false;
            }

            var fileInfo = new FileInfo(imagePath);
            var length = fileInfo.Exists ? fileInfo.Length : 0;
            var writeTimeUtc = fileInfo.Exists ? fileInfo.LastWriteTimeUtc : DateTime.MinValue;
            var index = (int)layerKind;
            if (image.Source is not null &&
                string.Equals(_characterPreviewLoadedPaths[index], imagePath, StringComparison.OrdinalIgnoreCase) &&
                _characterPreviewLoadedLengths[index] == length &&
                _characterPreviewLoadedWriteTimesUtc[index] == writeTimeUtc)
            {
                image.Visibility = Visibility.Visible;
                return true;
            }

            image.Visibility = Visibility.Visible;
            await ThumbnailFactory.LoadThumbnailFromFileAsync(image, imagePath, shouldApply: shouldApply);
            if (shouldApply is not null && !shouldApply())
            {
                return false;
            }

            _characterPreviewLoadedPaths[index] = imagePath;
            _characterPreviewLoadedLengths[index] = length;
            _characterPreviewLoadedWriteTimesUtc[index] = writeTimeUtc;
            return true;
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

        private async Task ReloadBgmPlayerSourceAsync(string musicPath)
        {
            if (!File.Exists(musicPath))
            {
                return;
            }

            var file = await StorageFile.GetFileFromPathAsync(musicPath);
            BgmPlayerElement.Source = MediaSource.CreateFromStorageFile(file);
            BgmPlayPauseButton.Content = "播放";
        }


    }
}
