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
        private int _bgmReferencesRequest;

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
            var displayName = AudioAssetService.GetDisplayName(kind);
            var fileName = Path.GetFileName(path);
            var request = ++_bgmReferencesRequest;
            AppendLog(LogKind.User, $"查找{displayName}引用：{fileName}");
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

                AppendLog(LogKind.Warning, $"查找{displayName}引用失败：{fileName}", error);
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
            AppendLog(LogKind.Info, $"查找{displayName}引用：{fileName} 共 {references.Count} 处");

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
    }
}
