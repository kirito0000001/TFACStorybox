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

    private void ResetBackgroundReferencesUi(bool showFindButton)
    {
        _backgroundImageViewerReferencesRequest++;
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
        await RefreshBackgroundImageViewerReferencesAsync();
    }
}
