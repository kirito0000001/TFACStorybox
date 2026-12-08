using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 造勾选树（导出用；导入树在下一步接进来）。
///
/// 【结构从哪来】
///   · 项目数据 / 语音 / 素材的分类：写死的那几层，分类名从
///     <see cref="WorkspacePathUtility.AssetLibraryCategoryFolderNames"/> 这份唯一清单投影；
///   · 源文件 / 派生数据下的子项：**按磁盘现状**扫出来（目录名就是子项名）。
///
/// 【为什么源文件要扫磁盘】用户 2026-12-08：「对，都展开」。源文件那 19 GB 全在
/// 子目录里，只给一个整项等于让人要么全带、要么不带。
///
/// 【自动归档（现在叫规整前原件）】单独一个子项排第一，默认不勾：
/// 它是工具自己收的旧原件，分享时一般不带走；勾父项时按"全选 = 所有子项"带上它。
/// </summary>
internal static class PackageTreeBuilder
{
    public const string RootKey = "package";
    public const string ProjectKey = "project";
    public const string AssetsKey = "assets";
    public const string VoiceKey = "voice";
    public const string SourceFilesKey = "sources";
    public const string DerivedKey = "derived";

    /// <summary>源文件下"规整前原件"那个子项的 key。</summary>
    public const string SourceArchiveKey = "sources." + WorkspacePathUtility.SourceArchiveFolderName;

    /// <summary>造导出树。项目没迁到自包含结构（没有 Assets/）时照样造，只是素材全是 0 项。</summary>
    public static PackageTree BuildExportTree(ProjectInfo project)
    {
        ArgumentNullException.ThrowIfNull(project);

        var root = new PackageNode { Key = RootKey, Title = "项目包" };

        root.Children.Add(new PackageNode
        {
            Key = ProjectKey,
            Title = "项目数据",
            OwnPaths = ["Chapters", "Tools"],
            DefaultChecked = true,
            Description = "章节正文、项目元数据、函数、标签、语音映射。最少要带的就是这一项。"
                + "同步状态、AI 填表备份这些本机工件不进包。"
        });

        root.Children.Add(BuildAssetsNode());

        root.Children.Add(new PackageNode
        {
            Key = VoiceKey,
            Title = "语音",
            OwnPaths = ["Voice"],
            DefaultChecked = true,
            Description = "按章节存放的配音 wav。"
        });

        root.Children.Add(BuildSourceFilesNode(project));
        root.Children.Add(BuildDerivedNode(project));

        return new PackageTree(root);
    }

    private static PackageNode BuildAssetsNode()
    {
        var assets = new PackageNode
        {
            Key = AssetsKey,
            Title = "素材",
            DefaultChecked = true,
            Description = "背景图、道具图片、音乐、环境音、特殊音效、视频、立绘、函数、角色滤镜、项目图标。"
                + "源文件单独一项，不在这里面。"
        };

        foreach (var folderName in WorkspacePathUtility.AssetLibraryCategoryFolderNames)
        {
            assets.Children.Add(new PackageNode
            {
                Key = $"assets.{folderName}",
                Title = folderName,
                OwnPaths = [$"Assets/{folderName}"],
                DefaultChecked = true,
                Description = $"素材分类：{folderName}。"
            });
        }

        return assets;
    }

    private static PackageNode BuildSourceFilesNode(ProjectInfo project)
    {
        var sourceRoot = WorkspacePathUtility.GetProjectSourceFileFolderPath(project);
        var node = new PackageNode
        {
            Key = SourceFilesKey,
            Title = "源文件",
            // 只有根层真有文件时才把根目录算进来；否则父项 OwnPaths 为空，
            // 半选就不会波及整片源文件区。
            OwnPaths = Directory.Exists(sourceRoot) ? [SourceRootRelativePath] : [],
            DefaultChecked = false,
            Description = "PSD、CLIP 等工程文件与只有一份的原件。勾上会让包大很多，发出去一般不带。"
        };

        // 规整前原件排第一：新旧两个目录名哪个在就收哪个（改名迁移可能还没跑）。
        var archivePaths = new List<string>();
        if (Directory.Exists(Path.Combine(sourceRoot, WorkspacePathUtility.SourceArchiveFolderName)))
        {
            archivePaths.Add($"{SourceRootRelativePath}/{WorkspacePathUtility.SourceArchiveFolderName}");
        }

        if (Directory.Exists(Path.Combine(sourceRoot, WorkspacePathUtility.LegacySourceArchiveFolderName)))
        {
            archivePaths.Add($"{SourceRootRelativePath}/{WorkspacePathUtility.LegacySourceArchiveFolderName}");
        }

        if (archivePaths.Count > 0)
        {
            node.Children.Add(new PackageNode
            {
                Key = SourceArchiveKey,
                Title = "规整前原件",
                OwnPaths = archivePaths,
                DefaultChecked = false,
                IsReadOnly = true,
                Badge = "只读 · 工具旧原件",
                Description = "工具在规整 / 替换素材之前留下的原件（图片缩清晰度前、音频换格式前、视频重编码前）。"
                    + "源文件分区里是只读区。分享时一般不带，勾「源文件」全选会带上它。"
            });
        }

        if (Directory.Exists(sourceRoot))
        {
            foreach (var folderName in EnumerateChildFolderNames(sourceRoot))
            {
                if (IsArchiveFolderName(folderName))
                {
                    continue;
                }

                node.Children.Add(new PackageNode
                {
                    Key = $"sources.{folderName}",
                    Title = folderName,
                    OwnPaths = [$"{SourceRootRelativePath}/{folderName}"],
                    Description = "源文件里的一个用途目录。"
                });
            }
        }

        return node;
    }

    private static PackageNode BuildDerivedNode(ProjectInfo project)
    {
        var derivedRoot = WorkspacePathUtility.GetProjectDerivedFolderPath(project);
        var node = new PackageNode
        {
            Key = DerivedKey,
            Title = "派生数据",
            OwnPaths = Directory.Exists(derivedRoot) ? ["Derived"] : [],
            DefaultChecked = false,
            Description = "响度缓存、原始版副本、时间戳快照、图集产物。删了不损失内容，但还原与重算会变慢。"
        };

        if (Directory.Exists(derivedRoot))
        {
            foreach (var folderName in EnumerateChildFolderNames(derivedRoot))
            {
                node.Children.Add(new PackageNode
                {
                    Key = $"derived.{folderName}",
                    Title = folderName,
                    OwnPaths = [$"Derived/{folderName}"],
                    Description = "派生数据的一个子目录，删了不损失内容。"
                });
            }
        }

        return node;
    }

    private const string SourceRootRelativePath = "Assets/源文件";

    private static IEnumerable<string> EnumerateChildFolderNames(string folderPath)
    {
        return Directory
            .EnumerateDirectories(folderPath)
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsArchiveFolderName(string folderName)
    {
        return string.Equals(folderName, WorkspacePathUtility.SourceArchiveFolderName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(folderName, WorkspacePathUtility.LegacySourceArchiveFolderName, StringComparison.OrdinalIgnoreCase);
    }
}
