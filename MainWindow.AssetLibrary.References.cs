using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 素材的「查找引用」：只在用户点按钮时扫剧情，不再打开详情就自动跑。
/// 背景图沿用原有引用卡；BGM/环境音/特殊音效在操作区点按钮后展开引用卡。
/// </summary>
public sealed partial class MainWindow
{
    private int _bgmReferencesRequest;
    private int _videoReferencesRequest;
    private int _backgroundImageViewerReferencesRequest;
    private int _characterLayerReferencesRequest;

    // ---------------- BGM / 环境音 / 特殊音效 ----------------

    private void ResetBgmReferencesUi()
    {
        _bgmReferencesRequest++;
        BgmReferencesCard.Visibility = Visibility.Collapsed;
        BgmReferencesPanel.Children.Clear();
        BgmReferencesSummaryRow.Value = "—";
        BgmFindReferencesButton.Value = "点击扫描";
        BgmFindReferencesButton.IsReadOnly = false;
    }

    private async void BgmFindReferencesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentAssetLibrary is null || _playingMusicPath is null)
        {
            return;
        }

        var assetLibrary = _currentAssetLibrary;
        var path = _playingMusicPath;
        var kind = _playingAudioKind;
        var request = ++_bgmReferencesRequest;
        BgmReferencesCard.Visibility = Visibility.Visible;
        BgmReferencesPanel.Children.Clear();
        BgmReferencesSummaryRow.Value = "扫描中…";
        BgmFindReferencesButton.Value = "扫描中…";
        BgmFindReferencesButton.IsReadOnly = true;

        List<StoryAssetReference> references;
        try
        {
            references = await Task.Run(() => CollectAudioReferences(assetLibrary, kind, path));
        }
        catch (Exception error)
        {
            if (request == _bgmReferencesRequest)
            {
                BgmReferencesSummaryRow.Value = "扫描失败";
                BgmFindReferencesButton.Value = "扫描失败";
                BgmFindReferencesButton.IsReadOnly = false;
            }

            AppendLog(LogKind.Warning, $"查找音频引用失败：{Path.GetFileName(path)}", error);
            return;
        }

        if (request != _bgmReferencesRequest ||
            _playingMusicPath is null ||
            !PathsEqual(_playingMusicPath, path) ||
            _playingAudioKind != kind)
        {
            return;
        }

        BgmReferencesSummaryRow.Value = references.Count == 0
            ? "没有章节使用"
            : $"{references.Count} 处";
        BgmFindReferencesButton.Value = references.Count == 0
            ? "没有引用"
            : $"{references.Count} 处";
        BgmFindReferencesButton.IsReadOnly = false;

        const int maxReferenceButtons = 50;
        foreach (var reference in references.Take(maxReferenceButtons))
        {
            BgmReferencesPanel.Children.Add(CreateAssetReferenceButton(reference));
        }

        if (references.Count > maxReferenceButtons)
        {
            BgmReferencesPanel.Children.Add(new TextBlock
            {
                Text = $"还有 {references.Count - maxReferenceButtons} 处未列出…",
                FontSize = 12,
                Opacity = 0.7
            });
        }
    }

    private List<StoryAssetReference> CollectAudioReferences(
        AssetLibraryInfo assetLibrary,
        AudioAssetKind kind,
        string audioPath)
    {
        var folderPath = GetAudioFolderPath(assetLibrary, kind);
        var orderedPaths = AudioAssetService.GetFilePaths(folderPath);
        var index = orderedPaths.FindIndex(path => PathsEqual(path, audioPath));
        if (index < 0)
        {
            return [];
        }

        switch (kind)
        {
            case AudioAssetKind.Music:
                return _storyAssetIndexSyncService.CollectAssetReferences(assetLibrary, "BGM", index);

            case AudioAssetKind.Ambient:
                return _storyAssetIndexSyncService.CollectAssetReferences(assetLibrary, "Scene", index);

            case AudioAssetKind.SoundEffect:
                var indicator = StoryFunctionService.ResolveSoundEffectIndicator(
                    StoryFunctionService.ReadFunctions(assetLibrary, _jsonOptions));
                return _storyAssetIndexSyncService.CollectSoundEffectReferences(
                    assetLibrary,
                    indicator,
                    index);

            default:
                return [];
        }
    }

    // ---------------- 视频 ----------------

    private void ResetVideoReferencesUi()
    {
        _videoReferencesRequest++;
        VideoReferencesCard.Visibility = Visibility.Collapsed;
        VideoReferencesPanel.Children.Clear();
        VideoReferencesSummaryRow.Value = "—";
        VideoFindReferencesButton.Value = "点击扫描";
        VideoFindReferencesButton.IsReadOnly = false;
    }

    private async void VideoFindReferencesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentAssetLibrary is null || _playingVideoPath is null)
        {
            return;
        }

        var assetLibrary = _currentAssetLibrary;
        var path = _playingVideoPath;
        var request = ++_videoReferencesRequest;
        VideoReferencesCard.Visibility = Visibility.Visible;
        VideoReferencesPanel.Children.Clear();
        VideoReferencesSummaryRow.Value = "扫描中…";
        VideoFindReferencesButton.Value = "扫描中…";
        VideoFindReferencesButton.IsReadOnly = true;

        List<StoryAssetReference> references;
        try
        {
            references = await Task.Run(() => CollectVideoReferences(assetLibrary, path));
        }
        catch (Exception error)
        {
            if (request == _videoReferencesRequest)
            {
                VideoReferencesSummaryRow.Value = "扫描失败";
                VideoFindReferencesButton.Value = "扫描失败";
                VideoFindReferencesButton.IsReadOnly = false;
            }

            AppendLog(LogKind.Warning, $"查找视频引用失败：{Path.GetFileName(path)}", error);
            return;
        }

        if (request != _videoReferencesRequest ||
            _playingVideoPath is null ||
            !PathsEqual(_playingVideoPath, path))
        {
            return;
        }

        VideoReferencesSummaryRow.Value = references.Count == 0
            ? "没有章节使用"
            : $"{references.Count} 处";
        VideoFindReferencesButton.Value = references.Count == 0
            ? "没有引用"
            : $"{references.Count} 处";
        VideoFindReferencesButton.IsReadOnly = false;

        const int maxReferenceButtons = 50;
        foreach (var reference in references.Take(maxReferenceButtons))
        {
            VideoReferencesPanel.Children.Add(CreateAssetReferenceButton(reference));
        }

        if (references.Count > maxReferenceButtons)
        {
            VideoReferencesPanel.Children.Add(new TextBlock
            {
                Text = $"还有 {references.Count - maxReferenceButtons} 处未列出…",
                FontSize = 12,
                Opacity = 0.7
            });
        }
    }

    private List<StoryAssetReference> CollectVideoReferences(
        AssetLibraryInfo assetLibrary,
        string videoPath)
    {
        var orderedPaths = VideoAssetService.GetFilePaths(GetVideoFolderPath(assetLibrary));
        var index = orderedPaths.FindIndex(path => PathsEqual(path, videoPath));
        if (index < 0)
        {
            return [];
        }

        var indicator = StoryFunctionService.ResolveVideoIndicator(
            StoryFunctionService.ReadFunctions(assetLibrary, _jsonOptions));
        return _storyAssetIndexSyncService.CollectVideoReferences(assetLibrary, indicator, index);
    }

    // ---------------- 背景图 ----------------

    private List<StoryAssetReference> CollectBackgroundReferences(
        AssetLibraryInfo assetLibrary,
        string imagePath)
    {
        var orderedPaths = ImageSetService.GetFilePaths(GetBackgroundFolderPath(assetLibrary));
        var assetIndex = FindPathIndex(orderedPaths, imagePath);
        return assetIndex < 0
            ? []
            : _storyAssetIndexSyncService.CollectAssetReferences(assetLibrary, "BGindex", assetIndex);
    }

    /// <summary>
    /// 删除确认框里的影响面：多少句、几个章节、举两行。
    /// 删除本身不可撤销，先让人看到会动到谁，而不是只问“确定吗”。
    /// </summary>
    private static string BuildAssetReferenceImpactText(
        IReadOnlyList<StoryAssetReference> references,
        string consequence)
    {
        if (references.Count == 0)
        {
            return "\n\n没有剧情引用；删除不会改动章节索引。";
        }

        var chapters = references
            .GroupBy(reference => (reference.ProjectName, reference.ChapterCode, reference.ChapterName))
            .OrderBy(group => group.Key.ProjectName)
            .ThenBy(group => group.Key.ChapterCode)
            .ToList();
        var chapterPreview = string.Join(
            "、",
            chapters.Take(3).Select(group => $"{group.Key.ChapterName} {group.Count()} 处"));
        if (chapters.Count > 3)
        {
            chapterPreview += " 等";
        }

        var examples = references
            .Take(2)
            .Select(reference =>
            {
                var rowName = string.IsNullOrWhiteSpace(reference.RowName) ? "未命名" : reference.RowName;
                return $"第 {reference.RowIndex + 1} 句「{rowName}」";
            });
        return $"\n\n有 {references.Count} 处剧情引用，分布在 {chapters.Count} 个章节（{chapterPreview}）。" +
               $"{consequence}\n例如：{string.Join("；", examples)}";
    }

    private void ResetBackgroundReferencesUi(bool showFindButton)
    {
        _backgroundImageViewerReferencesRequest++;
        _characterLayerReferencesRequest++;
        BackgroundImageViewerReferencesCard.Visibility = Visibility.Collapsed;
        BackgroundImageViewerReferencesPanel.Children.Clear();
        BackgroundImageViewerReferencesSummaryRow.Value = "—";
        BackgroundImageViewerFindReferencesButton.Visibility =
            showFindButton ? Visibility.Visible : Visibility.Collapsed;
        BackgroundImageViewerFindReferencesButton.Value = "点击扫描";
        BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
    }

    private async void BackgroundImageViewerFindReferencesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewingCharacterLayer is not null)
        {
            await RefreshCharacterLayerReferencesAsync();
            return;
        }

        await RefreshBackgroundImageViewerReferencesAsync();
    }

    /// <summary>
    /// 立绘图层的引用：按当前角色的六个位（说话人 + 1~5 号位）扫对应图层列。
    /// 只读、只点按钮才跑；和 BGM/视频的「查找引用」同一套交互。
    /// </summary>
    private async Task RefreshCharacterLayerReferencesAsync()
    {
        var request = ++_characterLayerReferencesRequest;
        BackgroundImageViewerReferencesCard.Visibility = Visibility.Visible;
        BackgroundImageViewerReferencesPanel.Children.Clear();
        BackgroundImageViewerReferencesSummaryRow.Value = "扫描中…";
        BackgroundImageViewerFindReferencesButton.Value = "扫描中…";
        BackgroundImageViewerFindReferencesButton.IsReadOnly = true;

        var library = _currentAssetLibrary;
        var character = _currentCharacter;
        var viewingLayer = _viewingCharacterLayer;
        if (library is null ||
            character is null ||
            viewingLayer is null ||
            !IsCharacterLayerAssetEditable(viewingLayer.Kind))
        {
            BackgroundImageViewerReferencesCard.Visibility = Visibility.Collapsed;
            BackgroundImageViewerFindReferencesButton.Value = "不可用";
            BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
            return;
        }

        var orderedPaths = CharacterLayerAssetService.GetLayerPaths(character, viewingLayer.Kind);
        var assetIndex = FindPathIndex(orderedPaths, viewingLayer.Path);
        if (assetIndex < 0)
        {
            BackgroundImageViewerReferencesSummaryRow.Value = "—";
            BackgroundImageViewerFindReferencesButton.Value = "—";
            BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
            return;
        }

        List<StoryAssetReference> references;
        try
        {
            references = await Task.Run(() =>
                _storyAssetIndexSyncService.CollectCharacterLayerReferences(
                    library,
                    character,
                    viewingLayer.Kind,
                    assetIndex));
        }
        catch (Exception error)
        {
            if (request == _characterLayerReferencesRequest)
            {
                BackgroundImageViewerReferencesSummaryRow.Value = "扫描失败";
                BackgroundImageViewerFindReferencesButton.Value = "扫描失败";
                BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
            }

            AppendLog(LogKind.Warning, $"查找{GetCharacterLayerDisplayName(viewingLayer.Kind)}引用失败：{Path.GetFileName(viewingLayer.Path)}", error);
            return;
        }

        if (request != _characterLayerReferencesRequest ||
            _currentCharacter is null ||
            !PathsEqual(_currentCharacter.Path, character.Path) ||
            _viewingCharacterLayer is not { } currentLayer ||
            currentLayer.Kind != viewingLayer.Kind ||
            !PathsEqual(currentLayer.Path, viewingLayer.Path))
        {
            return;
        }

        BackgroundImageViewerReferencesSummaryRow.Value = references.Count == 0
            ? "没有章节使用"
            : $"{references.Count} 处";
        BackgroundImageViewerFindReferencesButton.Value = references.Count == 0
            ? "没有引用"
            : $"{references.Count} 处";
        BackgroundImageViewerFindReferencesButton.IsReadOnly = false;

        const int maxReferenceButtons = 50;
        foreach (var reference in references.Take(maxReferenceButtons))
        {
            BackgroundImageViewerReferencesPanel.Children.Add(CreateAssetReferenceButton(reference));
        }

        if (references.Count > maxReferenceButtons)
        {
            BackgroundImageViewerReferencesPanel.Children.Add(new TextBlock
            {
                Text = $"还有 {references.Count - maxReferenceButtons} 处未列出…",
                FontSize = 12,
                Opacity = 0.7
            });
        }
    }

    /// <summary>
    /// 右栏「引用」：这一号背景图被哪些句子用到。
    /// 只对**背景图分类**统计（道具图片不进剧情；立绘图层走的是另一套列）。
    /// 跨章节扫描可能慢，放后台线程；翻图后旧结果直接丢弃。
    /// </summary>
    private async Task RefreshBackgroundImageViewerReferencesAsync()
    {
        var request = ++_backgroundImageViewerReferencesRequest;
        BackgroundImageViewerReferencesPanel.Children.Clear();
        BackgroundImageViewerFindReferencesButton.Value = "扫描中…";
        BackgroundImageViewerFindReferencesButton.IsReadOnly = true;

        if (_currentAssetLibrary is null ||
            _viewingBackgroundImagePath is null ||
            !IsViewingBackgroundImageFromBackgroundCategory())
        {
            BackgroundImageViewerReferencesCard.Visibility = Visibility.Collapsed;
            BackgroundImageViewerFindReferencesButton.Value = "不可用";
            BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
            return;
        }

        BackgroundImageViewerReferencesCard.Visibility = Visibility.Visible;

        // ⚠️ 引用统计要的是**整个背景图目录里的 BGindex**，不是折叠组内的 1/N。
        // 折叠后组内下标会从 0 重新数；拿它去查章节会把引用指到别的图上。
        var imagePath = _viewingBackgroundImagePath!;
        var imagePaths = ImageSetService.GetFilePaths(GetImageSetFolderOf(imagePath));
        var assetIndex = FindPathIndex(imagePaths, imagePath);
        if (assetIndex < 0)
        {
            BackgroundImageViewerReferencesSummaryRow.Value = "—";
            BackgroundImageViewerFindReferencesButton.Value = "—";
            BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
            return;
        }

        BackgroundImageViewerReferencesSummaryRow.Value = "统计中…";
        var assetLibrary = _currentAssetLibrary;
        List<StoryAssetReference> references;
        try
        {
            references = await Task.Run(() => _storyAssetIndexSyncService.CollectAssetReferences(assetLibrary, "BGindex", assetIndex));
        }
        catch (Exception ex)
        {
            if (request == _backgroundImageViewerReferencesRequest)
            {
                BackgroundImageViewerReferencesSummaryRow.Value = "统计失败";
                BackgroundImageViewerFindReferencesButton.Value = "统计失败";
                BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
            }

            AppendLog(LogKind.Warning, $"统计背景图引用失败：{Path.GetFileName(_viewingBackgroundImagePath)}", ex);
            return;
        }

        if (request != _backgroundImageViewerReferencesRequest)
        {
            return;
        }

        BackgroundImageViewerReferencesSummaryRow.Value = references.Count == 0
            ? "没有章节使用"
            : $"{references.Count} 处";
        BackgroundImageViewerFindReferencesButton.Value = references.Count == 0
            ? "没有引用"
            : $"{references.Count} 处";
        BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
        AppendLog(LogKind.User, $"查找背景图引用：{Path.GetFileName(imagePath)}，{references.Count} 处");
        // 引用太多不铺满整页：只列前 50 条，剩下的给一句提示。
        const int maxReferenceButtons = 50;
        foreach (var reference in references.Take(maxReferenceButtons))
        {
            BackgroundImageViewerReferencesPanel.Children.Add(CreateAssetReferenceButton(reference));
        }

        if (references.Count > maxReferenceButtons)
        {
            BackgroundImageViewerReferencesPanel.Children.Add(new TextBlock
            {
                Text = $"还有 {references.Count - maxReferenceButtons} 处未列出…",
                FontSize = 12,
                Opacity = 0.7
            });
        }
    }

    private Button CreateAssetReferenceButton(StoryAssetReference reference)
    {
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(new TextBlock
        {
            Text = $"{reference.ProjectName} / {reference.ChapterName}（{reference.ChapterCode}）· 第 {reference.RowIndex + 1} 句",
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(reference.Snippet))
        {
            content.Children.Add(new TextBlock
            {
                Text = reference.Snippet,
                FontSize = 12,
                Opacity = 0.7,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(6)
        };
        button.Click += async (_, _) => await JumpToBackgroundImageReferenceAsync(reference);
        return button;
    }

    /// <summary>点引用条目 → 打开那一章并定位到那一句（跨项目时先切项目）。</summary>
    private async Task JumpToBackgroundImageReferenceAsync(StoryAssetReference reference)
    {
        try
        {
            if (_currentProject is null || !PathsEqual(_currentProject.Path, reference.Project.Path))
            {
                _currentProject = reference.Project;
            }

            await ShowStoryEditorPageAsync(reference.Chapter);
            var targetIndex = Math.Clamp(reference.RowIndex, 0, Math.Max(0, _storyRows.Count - 1));
            NavigateToStoryRow(targetIndex, rebuildPersistentState: true);
            AppendLog(LogKind.User, $"从背景图引用跳转：{reference.ChapterCode} 第 {reference.RowIndex + 1} 句");
        }
        catch (Exception ex)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "跳转失败",
                "错误详情已复制到剪贴板，并写入 Log。",
                ex,
                "从背景图引用跳转到剧情编辑器失败");
        }
    }
}
