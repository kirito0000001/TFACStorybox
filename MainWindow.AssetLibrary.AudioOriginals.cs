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

        /// <summary>备份规整前的原始版；已有备份不覆盖。落点见 <see cref="GetBgmOriginalPath(AssetLibraryInfo, AudioAssetKind, string)"/>。</summary>
        private bool BackupBgmOriginal(AssetLibraryInfo library, AudioAssetKind kind, string path)
        {
            var target = GetBgmOriginalPath(library, kind, path);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target))
                {
                    File.Copy(path, target);
                }

                return File.Exists(target);
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"备份 {AudioAssetService.GetDisplayName(kind)} 原始版失败：{path}", error);
                return false;
            }
        }

        /// <summary>
        /// 原始版的落点：项目自包含时在项目源文件分区对应类别下；
        /// 老式独立素材库时在素材库的 Derived/BgmOriginals 下。
        /// </summary>
        private string GetBgmOriginalPath(AssetLibraryInfo library, AudioAssetKind kind, string path)
        {
            var kindName = AudioAssetService.GetDisplayName(kind);
            var root = library.IsProjectScoped
                ? WorkspacePathUtility.GetProjectSourceArchiveCategoryFolderPath(
                    library.ProjectPath!,
                    kindName)
                : Path.Combine(library.DerivedDataRoot, "BgmOriginals", kindName);
            return Path.Combine(root, Path.GetFileName(path));
        }

        private void RenameBgmOriginal(AssetLibraryInfo library, AudioAssetKind kind, string oldPath, string newPath)
        {
            var oldOriginal = GetBgmOriginalPath(library, kind, oldPath);
            var newOriginal = GetBgmOriginalPath(library, kind, newPath);
            if (!File.Exists(oldOriginal))
            {
                return;
            }

            if (File.Exists(newOriginal))
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(newOriginal)!);
                File.Move(oldOriginal, newOriginal);
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"重命名音频原始版失败：{oldOriginal}", error);
            }
        }

        /// <summary>文件改名后迁移标签、原始版、响度缓存、会话内声音种类和正在播放的路径。</summary>
        private void MigrateAudioMetadataForRename(
            AssetLibraryInfo library,
            AudioAssetKind kind,
            string oldPath,
            string newPath)
        {
            var oldFileName = Path.GetFileName(oldPath);
            var newFileName = Path.GetFileName(newPath);
            if (string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            RenameBgmOriginal(library, kind, oldPath, newPath);
            MigrateAssetTagPath(library, oldPath, newPath);
            new BgmLoudnessCacheService().RenameEntries(
                library.Path,
                AudioAssetService.GetDisplayName(kind),
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [oldFileName] = newFileName
                });

            if (_soundCategoryOverrides.Remove(oldPath, out var category))
            {
                _soundCategoryOverrides[newPath] = category;
            }

            if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, oldPath))
            {
                _playingMusicPath = newPath;
            }
        }

        /// <summary>
        /// 按内容迁移整批重排后的元数据：<paramref name="orderedPaths"/> 是旧路径按新顺序排列，
        /// 与 <paramref name="afterPaths"/> 逐位对应；标签、原始版、响度缓存、会话内声音种类
        /// 和正在播放的路径一起迁移。
        /// </summary>
        private void MigrateAudioMetadataForOrder(
            AssetLibraryInfo library,
            AudioAssetKind kind,
            IReadOnlyList<string> beforePaths,
            IReadOnlyList<string> afterPaths,
            IReadOnlyList<string> orderedPaths)
        {
            MigrateAssetTagPaths(library, beforePaths, afterPaths, orderedPaths);
            var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var backupPairs = new List<(string OldPath, string NewPath)>();
            var count = Math.Min(orderedPaths.Count, afterPaths.Count);
            for (var index = 0; index < count; index++)
            {
                var oldPath = orderedPaths[index];
                var newPath = afterPaths[index];
                var oldFileName = Path.GetFileName(oldPath);
                var newFileName = Path.GetFileName(afterPaths[index]);
                if (string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                renames[oldFileName] = newFileName;
                backupPairs.Add((oldPath, newPath));
                if (_soundCategoryOverrides.Remove(oldPath, out var category))
                {
                    _soundCategoryOverrides[newPath] = category;
                }

                if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, oldPath))
                {
                    _playingMusicPath = newPath;
                }
            }

            // 备份要两段式搬（先全部挪到临时名，再落到目标名），否则 A→B、B→A 这种互换会互相覆盖。
            MigrateBgmOriginalsBatch(library, kind, backupPairs);

            if (renames.Count == 0)
            {
                return;
            }

            new BgmLoudnessCacheService().RenameEntries(
                library.Path,
                AudioAssetService.GetDisplayName(kind),
                renames);
        }

        private void MigrateBgmOriginalsBatch(
            AssetLibraryInfo library,
            AudioAssetKind kind,
            IReadOnlyList<(string OldPath, string NewPath)> pairs)
        {
            if (pairs.Count == 0)
            {
                return;
            }

            var tempRoot = CreateOperationTempFolder("BgmOriginalMigrate");
            var staged = new List<(string Temp, string Target)>();
            try
            {
                foreach (var pair in pairs)
                {
                    var oldOriginal = GetBgmOriginalPath(library, kind, pair.OldPath);
                    var newOriginal = GetBgmOriginalPath(library, kind, pair.NewPath);
                    if (!File.Exists(oldOriginal))
                    {
                        continue;
                    }

                    Directory.CreateDirectory(tempRoot);
                    var temp = Path.Combine(tempRoot, $"{Guid.NewGuid():N}.wav");
                    File.Move(oldOriginal, temp);
                    staged.Add((temp, newOriginal));
                }

                foreach (var (temp, target) in staged)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (File.Exists(target))
                    {
                        File.Delete(temp);
                        continue;
                    }

                    File.Move(temp, target);
                }
            }
            catch (Exception error)
            {
                ToolboxLog.Warn("批量迁移音频原始版失败", error);
            }
            finally
            {
                DeleteOperationTempFolder(tempRoot, "音频原始版迁移");
            }
        }

        /// <summary>删掉某条音频的原始版（替换 / 删除素材时调用，避免还原到上一版）。</summary>
        private void DeleteBgmOriginal(AssetLibraryInfo library, AudioAssetKind kind, string path)
        {
            var original = GetBgmOriginalPath(library, kind, path);
            if (!File.Exists(original))
            {
                return;
            }

            try
            {
                RecycleBinUtility.DeleteFile(original);
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"删除 {AudioAssetService.GetDisplayName(kind)} 原始版失败：{original}", error);
            }
        }

        /// <summary>有没有原始版：有就等于这条被规整过（规整前才写备份）。</summary>
        private bool HasBgmOriginal(string path)
            => _currentAssetLibrary is not null &&
               File.Exists(GetBgmOriginalPath(_currentAssetLibrary, _playingAudioKind, path));
    }
}
