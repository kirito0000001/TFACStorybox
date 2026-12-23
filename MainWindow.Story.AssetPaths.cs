using System;
using System.Collections.Generic;
using System.IO;
using GalExcleTools.Services;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// 剧情编辑器热路径的素材目录快照。
        /// 同一个目录在目录 mtime 不变时复用上次结果，避免切一句把背景 / BGM /
        /// 环境音 / 特殊音效 / 角色图层目录重复枚举很多遍。
        /// </summary>
        private readonly Dictionary<string, (DateTime LastWriteUtc, List<string> Paths)> _storyAssetPathLists =
            new(StringComparer.OrdinalIgnoreCase);

        private List<string> GetCachedStoryAssetPaths(string folderPath, Func<string, List<string>> loader)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            {
                return [];
            }

            var lastWriteUtc = Directory.GetLastWriteTimeUtc(folderPath);
            if (_storyAssetPathLists.TryGetValue(folderPath, out var cached) &&
                cached.LastWriteUtc == lastWriteUtc)
            {
                return cached.Paths;
            }

            var paths = loader(folderPath);
            _storyAssetPathLists[folderPath] = (lastWriteUtc, paths);
            return paths;
        }

        private void ClearStoryAssetPathCache()
        {
            _storyAssetPathLists.Clear();
        }

        private List<string> GetStoryBackgroundPaths()
        {
            return _currentStoryAssetLibrary is null
                ? []
                : GetCachedStoryAssetPaths(
                    GetBackgroundFolderPath(_currentStoryAssetLibrary),
                    ImageSetService.GetFilePaths);
        }

        private List<string> GetStoryBgmPaths()
        {
            return _currentStoryAssetLibrary is null
                ? []
                : GetCachedStoryAssetPaths(
                    GetMusicFolderPath(_currentStoryAssetLibrary),
                    AudioAssetService.GetFilePaths);
        }

        private List<string> GetStoryAmbientPaths()
        {
            return _currentStoryAssetLibrary is null
                ? []
                : GetCachedStoryAssetPaths(
                    GetAmbientSoundFolderPath(_currentStoryAssetLibrary),
                    AudioAssetService.GetFilePaths);
        }

        private List<string> GetStorySoundEffectPaths()
        {
            return _currentStoryAssetLibrary is null
                ? []
                : GetCachedStoryAssetPaths(
                    GetSoundEffectFolderPath(_currentStoryAssetLibrary),
                    AudioAssetService.GetFilePaths);
        }

        private List<string> GetStoryPropPaths()
        {
            return _currentStoryAssetLibrary is null
                ? []
                : GetCachedStoryAssetPaths(
                    GetPropImageFolderPath(_currentStoryAssetLibrary),
                    ImageSetService.GetFilePaths);
        }

        private List<string> GetStoryVideoPaths()
        {
            return _currentStoryAssetLibrary is null
                ? []
                : GetCachedStoryAssetPaths(
                    GetVideoFolderPath(_currentStoryAssetLibrary),
                    VideoAssetService.GetFilePaths);
        }

        private List<string> GetStoryCharacterLayerPaths(CharacterInfo character, CharacterLayerKind kind)
        {
            var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, kind);
            return GetCachedStoryAssetPaths(folderPath, _ => CharacterLayerAssetService.GetLayerPaths(character, kind));
        }

        private string? GetStoryCharacterLayerPath(CharacterInfo character, CharacterLayerKind kind, int storyIndex)
        {
            return CharacterLayerAssetService.GetStoryLayerPath(
                GetStoryCharacterLayerPaths(character, kind),
                kind,
                storyIndex);
        }
    }
}
