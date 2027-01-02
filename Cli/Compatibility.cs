using System;
using GalExcleTools.Services;

namespace GalExcleTools
{
    /// <summary>
    /// CLI 版本的项目身份。字段与桌面端 <c>ProjectInfo</c> 的主构造函数一致，
    /// 只保留链接进来的语音、配音台本与源文件服务需要的字段。
    /// </summary>
    internal sealed record ProjectInfo(
        string Name,
        string Code,
        string FolderName,
        string Path,
        string? ThumbnailPath,
        string AssetLibraryName,
        string? AssetLibraryFolderName,
        DateTime LastEditedAt);
}

namespace GalExcleTools.Services
{
    /// <summary>
    /// CLI 需要的路径规则。正式实现是 <c>Services/WorkspacePathUtility.cs</c>；
    /// 这里只保留 CLI 复用的语音、配音台本与源文件服务实际调用到的成员，并保持同一套新旧目录判断。
    /// 改桌面端存储位置时，这里也要同步。
    /// </summary>
    internal static class WorkspacePathUtility
    {
        public const string ToolsFolderName = "Tools";

        private const string AssetsFolderName = "Assets";
        public const string AssetsFolderNamePublic = AssetsFolderName;
        public const string SourceFileFolderName = "源文件";
        public const string SourceArchiveFolderName = "规整前原件";
        public const string LegacySourceArchiveFolderName = "自动归档";
        private const string VoiceArchiveCategoryName = "语音";
        private const string DerivedFolderName = "Derived";
        private const string DerivedLoudnessFolderName = "Loudness";
        private const string DerivedSnapshotsFolderName = "Snapshots";
        private const string DerivedDenoiseFolderName = "Denoise";
        private const string VoiceLoudnessFolderName = "VoiceLoudness";
        private const string VoiceOriginalsFolderName = "VoiceOriginals";

        public static string GetProjectVoiceFolderPath(ProjectInfo project) =>
            Path.Combine(project.Path, "Voice");

        public static string GetProjectSourceFileFolderPath(ProjectInfo project) =>
            Path.Combine(project.Path, AssetsFolderName, SourceFileFolderName);

        public static string GetProjectChapterVoiceFolderPath(ProjectInfo project, string chapterCode, string language) =>
            Path.Combine(
                GetProjectVoiceFolderPath(project),
                TextUtility.SanitizeCharacterFolderName(chapterCode),
                TextUtility.SanitizeCharacterFolderName(language));

        public static string GetProjectDerivedFolderPath(ProjectInfo project) =>
            Path.Combine(project.Path, DerivedFolderName);

        public static string GetProjectVoiceLoudnessFolderPath(ProjectInfo project) =>
            Directory.Exists(GetProjectDerivedFolderPath(project))
                ? Path.Combine(GetProjectDerivedFolderPath(project), DerivedLoudnessFolderName, "Voice")
                : Path.Combine(project.Path, ToolsFolderName, VoiceLoudnessFolderName);

        public static string GetProjectVoiceLoudnessCachePath(ProjectInfo project, string chapterCode, string language) =>
            Path.Combine(
                GetProjectVoiceLoudnessFolderPath(project),
                $"{TextUtility.SanitizeCharacterFolderName(chapterCode)}__{TextUtility.SanitizeCharacterFolderName(language)}.json");

        /// <summary>
        /// 原始版落点：项目已有 <c>Assets</c> 时走 <c>Assets/源文件/规整前原件/语音/...</c>，
        /// 老结构退回 <c>Tools/VoiceOriginals/...</c>（与桌面端一致）。
        /// </summary>
        public static string GetProjectVoiceOriginalsFolderPath(ProjectInfo project, string chapterCode, string language)
        {
            var root = Directory.Exists(Path.Combine(project.Path, AssetsFolderName))
                ? Path.Combine(project.Path, AssetsFolderName, SourceFileFolderName, SourceArchiveFolderName, VoiceArchiveCategoryName)
                : Path.Combine(project.Path, ToolsFolderName, VoiceOriginalsFolderName);

            return Path.Combine(
                root,
                TextUtility.SanitizeCharacterFolderName(chapterCode),
                TextUtility.SanitizeCharacterFolderName(language));
        }

        public static string GetProjectVoiceSnapshotFolderPath(ProjectInfo project, string snapshotKind)
        {
            var derived = GetProjectDerivedFolderPath(project);
            var root = Directory.Exists(derived)
                ? Path.Combine(derived, DerivedSnapshotsFolderName)
                : Path.Combine(project.Path, ToolsFolderName, "Backups");
            return Path.Combine(root, snapshotKind);
        }

        public static string GetProjectDerivedDenoiseFolderPath(ProjectInfo project) =>
            Path.Combine(GetProjectDerivedFolderPath(project), DerivedDenoiseFolderName);
    }
}
