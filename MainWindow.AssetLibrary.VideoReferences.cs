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

/// <summary>视频的「查找引用」：详情页点按钮后扫描剧情里的 MedPlay 引用。</summary>
public sealed partial class MainWindow
{
    private int _videoReferencesRequest;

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
        AppendLog(LogKind.User, $"开始查找视频引用：{Path.GetFileName(path)}");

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

        AppendLog(LogKind.User, $"查找视频引用：{Path.GetFileName(path)}，共 {references.Count} 处");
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
}
