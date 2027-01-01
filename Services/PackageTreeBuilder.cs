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

    /// <summary>图集构建缓存（立绘/&lt;角色&gt;/tool）。和素材分开，默认不勾。</summary>
    public const string CacheKey = "cache";

    /// <summary>孤儿数据（分类目录里认不出来的文件）。和素材分开，默认不勾。</summary>
    public const string OrphanKey = "orphan";

    /// <summary>源文件下"规整前原件"那个子项的 key。</summary>
    public const string SourceArchiveKey = "sources." + WorkspacePathUtility.SourceArchiveFolderName;

    /// <summary>造导出树。项目没迁到自包含结构（没有 Assets/）时照样造，只是素材全是 0 项。</summary>
    public static PackageTree BuildExportTree(ProjectInfo project)
    {
        ArgumentNullException.ThrowIfNull(project);

        var extra = AssetExtraDataService.Scan(project);
        var root = new PackageNode { Key = RootKey, Title = "项目包" };

        root.Children.Add(new PackageNode
        {
            Key = ProjectKey,
            Title = "项目数据",
            OwnPaths = ["Chapters", "Tools"],
            DefaultChecked = true,
            Description = "章节正文、项目元数据、函数、标签、语音映射、语音文件锁。最少要带的就是这一项。"
                + "同步状态、AI 填表备份这些本机工件不进包。"
        });

        root.Children.Add(BuildAssetsNode(extra));
        root.Children.Add(BuildSourceFilesNode(project));
        root.Children.Add(BuildDerivedNode(project));

        var cacheNode = BuildCacheNode(extra);
        if (cacheNode is not null)
        {
            root.Children.Add(cacheNode);
        }

        var orphanNode = BuildOrphanNode(extra);
        if (orphanNode is not null)
        {
            root.Children.Add(orphanNode);
        }

        return new PackageTree(root);
    }

    private static PackageNode BuildAssetsNode(AssetExtraData extra)
    {
        var assets = new PackageNode
        {
            Key = AssetsKey,
            Title = "素材",
            DefaultChecked = true,
            Description = "背景图、道具图片、音乐、环境音、特殊音效、视频、立绘、函数、角色滤镜、项目图标、语音。"
                + "源文件单独一项，不在这里面。"
        };

        foreach (var folderName in WorkspacePathUtility.AssetLibraryCategoryFolderNames)
        {
            assets.Children.Add(new PackageNode
            {
                Key = $"assets.{folderName}",
                Title = folderName,
                OwnPaths = [$"Assets/{folderName}"],
                // 缓存与孤儿数据从这一项里刨掉：它们各有自己的勾选项。
                ExcludedPaths = CollectExclusionsForCategory(extra, folderName),
                DefaultChecked = true,
                Description = $"素材分类：{folderName}。"
            });
        }

        // 语音也算素材：它同样是「做游戏要用的资源」，只是不放在 Assets/ 下。
        // 早先它单开在根上（2026-12-09 用户：语音应该算作素材的子类），
        // 结果勾「素材」全选时会漏掉语音，得另外再勾一次。
        // 键名 "voice" 保持不变：老项目记住的勾选状态照样能读回来。
        assets.Children.Add(new PackageNode
        {
            Key = VoiceKey,
            Title = "语音",
            OwnPaths = ["Voice"],
            DefaultChecked = true,
            Description = "按章节存放的配音 wav。"
        });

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
            OwnPaths = Directory.Exists(sourceRoot) ? new[] { SourceRootRelativePath } : Array.Empty<string>(),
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
            OwnPaths = Directory.Exists(derivedRoot) ? new[] { "Derived" } : Array.Empty<string>(),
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

    /// <summary>某个素材分类里要刨掉的路径（缓存 + 孤儿）。</summary>
    private static IReadOnlyList<string> CollectExclusionsForCategory(AssetExtraData extra, string folderName)
    {
        var prefix = $"Assets/{folderName}/";
        return extra.AtlasCachePaths
            .Concat(extra.OrphanFiles)
            .Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>「缓存数据」：立绘/&lt;角色&gt;/tool。没有就整项不显示。</summary>
    private static PackageNode? BuildCacheNode(AssetExtraData extra)
    {
        if (extra.AtlasCachePaths.Count == 0)
        {
            return null;
        }

        var node = new PackageNode
        {
            Key = CacheKey,
            Title = "缓存数据",
            DefaultChecked = false,
            Badge = "可丢弃",
            Description = "图集构建缓存（立绘/<角色>/tool）。删了会重新生成，不进游戏；"
                + "和素材分开，一般不用勾。"
        };

        foreach (var cachePath in extra.AtlasCachePaths)
        {
            // Assets/立绘/<角色>/tool → 取 <角色> 当标题
            var segments = cachePath.Split('/');
            var characterName = segments.Length >= 2 ? segments[^2] : cachePath;
            node.Children.Add(new PackageNode
            {
                Key = $"cache.{characterName}",
                Title = $"{characterName} · tool",
                OwnPaths = [cachePath],
                Badge = "缓存",
                Description = cachePath
            });
        }

        return node;
    }

    /// <summary>「孤儿数据」：分类目录里认不出来的文件，平铺列出（用户：不需要做区分）。</summary>
    private static PackageNode? BuildOrphanNode(AssetExtraData extra)
    {
        if (extra.OrphanFiles.Count == 0)
        {
            return null;
        }

        var node = new PackageNode
        {
            Key = OrphanKey,
            Title = "孤儿数据",
            DefaultChecked = false,
            Badge = "不勾选",
            Description = "素材分类里不认识的文件（.bak、压缩包…）。和素材分开、默认不勾；"
                + "选中后可以「打开到位置」再删。"
        };

        for (var index = 0; index < extra.OrphanFiles.Count; index++)
        {
            var orphanPath = extra.OrphanFiles[index];
            node.Children.Add(new PackageNode
            {
                Key = $"orphan.{index}",
                Title = Path.GetFileName(orphanPath),
                OwnPaths = [orphanPath],
                Badge = "孤儿",
                Description = orphanPath
            });
        }

        return node;
    }

    private const string SourceRootRelativePath = "Assets/源文件";

    private const string SourceFolderName = "源文件";

    // ---------- 导入：按包里的条目建树 ----------

    /// <summary>
    /// 按包内条目建导入树：只收包里真有的节点，路径写死到具体目录。
    ///
    /// 【为什么不能复用导出树】导出树按本机磁盘展开；导入要看**包里**有什么，
    /// 而且替换模式的删除范围会读这棵树 —— 多写一条路径就等于多删一片目录。
    /// </summary>
    public static PackageTree BuildImportTree(
        IReadOnlyList<PackageArchiveEntry> entries,
        out int skippedFileCount)
    {
        var groups = new Dictionary<string, ImportGroup>(StringComparer.OrdinalIgnoreCase);
        var topFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;

        foreach (var entry in entries)
        {
            var path = PackageArchiveLayout.NormalizePath(entry.RelativePath);
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2)
            {
                // 根级散文件：工具箱自己的包不会有，忽略并把数量报给界面。
                skipped++;
                continue;
            }

            var top = segments[0];
            string key;
            switch (top.ToLowerInvariant())
            {
                case "assets":
                    if (segments.Length < 3)
                    {
                        skipped++;
                        continue;
                    }

                    if (string.Equals(segments[1], SourceFolderName, StringComparison.Ordinal))
                    {
                        key = segments.Length >= 4 ? $"{SourceFilesKey}.{segments[2]}" : SourceFilesKey;
                    }
                    else
                    {
                        key = $"{AssetsKey}.{segments[1]}";
                    }

                    break;

                case "derived":
                    key = segments.Length >= 3 ? $"{DerivedKey}.{segments[1]}" : DerivedKey;
                    break;

                case "voice":
                    key = VoiceKey;
                    break;

                case "chapters":
                case "tools":
                    key = ProjectKey;
                    break;

                default:
                    key = $"other.{top}";
                    break;
            }

            topFolders.Add(top);
            if (!groups.TryGetValue(key, out var group))
            {
                group = new ImportGroup();
                groups[key] = group;
            }

            group.Add(path, entry.Length);
        }

        var root = new PackageNode { Key = RootKey, Title = "项目包" };

        // 项目数据：只把包里真出现过的顶层目录算进来（替换模式就只删这些范围）。
        var projectPaths = new List<string>();
        if (topFolders.Contains("Chapters"))
        {
            projectPaths.Add("Chapters");
        }

        if (topFolders.Contains("Tools"))
        {
            projectPaths.Add("Tools");
        }

        if (projectPaths.Count > 0)
        {
            root.Children.Add(BuildStatNode(
                ProjectKey,
                "项目数据",
                projectPaths,
                groups,
                "包里的章节正文与工具箱元数据。"));
        }

        AddAssetsImportNode(root, groups);

        if (groups.ContainsKey(VoiceKey))
        {
            root.Children.Add(BuildStatNode(VoiceKey, "语音", ["Voice"], groups, "包里的配音 wav。"));
        }

        AddSourceFilesImportNode(root, groups);
        AddDerivedImportNode(root, groups);
        AddOtherImportNodes(root, groups);

        PackageTreeStats.Aggregate(root);
        skippedFileCount = skipped;
        return new PackageTree(root);
    }

    private static void AddAssetsImportNode(PackageNode root, Dictionary<string, ImportGroup> groups)
    {
        var knownFolders = WorkspacePathUtility.AssetLibraryCategoryFolderNames;
        var knownKeys = knownFolders
            .Select(name => $"{AssetsKey}.{name}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknownKeys = groups.Keys
            .Where(key => key.StartsWith(AssetsKey + ".", StringComparison.OrdinalIgnoreCase))
            .Where(key => !knownKeys.Contains(key))
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var node = new PackageNode
        {
            Key = AssetsKey,
            Title = "素材",
            Description = "包里带上的素材分类（只列包里真有的）。"
        };

        foreach (var folderName in knownFolders)
        {
            var key = $"{AssetsKey}.{folderName}";
            if (groups.ContainsKey(key))
            {
                node.Children.Add(BuildStatNode(key, folderName, [$"Assets/{folderName}"], groups));
            }
        }

        foreach (var key in unknownKeys)
        {
            var folderName = key[(AssetsKey.Length + 1)..];
            node.Children.Add(BuildStatNode(
                key,
                $"其他 · {folderName}",
                [$"Assets/{folderName}"],
                groups,
                "包里出现的分类不在当前工具箱的清单里，按原目录导入。",
                "未知分类"));
        }

        if (node.Children.Count > 0)
        {
            root.Children.Add(node);
        }
    }

    private static void AddSourceFilesImportNode(PackageNode root, Dictionary<string, ImportGroup> groups)
    {
        var prefix = SourceFilesKey + ".";
        var childKeys = groups.Keys
            .Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var archiveKeys = new[]
        {
            $"{prefix}{WorkspacePathUtility.SourceArchiveFolderName}",
            $"{prefix}{WorkspacePathUtility.LegacySourceArchiveFolderName}"
        };

        var node = new PackageNode
        {
            Key = SourceFilesKey,
            Title = "源文件",
            OwnPaths = groups.ContainsKey(SourceFilesKey) ? new[] { SourceRootRelativePath } : Array.Empty<string>(),
            Description = "包里的原始件（工程文件与只有一份的原件）。"
        };

        foreach (var archiveKey in archiveKeys)
        {
            if (!childKeys.Contains(archiveKey, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var isLegacy = archiveKey.EndsWith(
                WorkspacePathUtility.LegacySourceArchiveFolderName,
                StringComparison.OrdinalIgnoreCase);
            var folderName = isLegacy
                ? WorkspacePathUtility.LegacySourceArchiveFolderName
                : WorkspacePathUtility.SourceArchiveFolderName;
            node.Children.Add(BuildStatNode(
                archiveKey,
                isLegacy ? "规整前原件（旧目录）" : "规整前原件",
                [$"{SourceRootRelativePath}/{folderName}"],
                groups,
                "工具在规整 / 替换素材之前留下的原件。源文件分区里是只读区，分享时一般不带。",
                isLegacy ? "只读 · 旧目录" : "只读 · 工具旧原件",
                readOnly: true));
        }

        foreach (var key in childKeys)
        {
            if (archiveKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var folderName = key[prefix.Length..];
            node.Children.Add(BuildStatNode(key, folderName, [$"{SourceRootRelativePath}/{folderName}"], groups));
        }

        if (node.Children.Count > 0 || node.OwnPaths.Count > 0)
        {
            root.Children.Add(node);
        }
    }

    private static void AddDerivedImportNode(PackageNode root, Dictionary<string, ImportGroup> groups)
    {
        var prefix = DerivedKey + ".";
        var childKeys = groups.Keys
            .Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var node = new PackageNode
        {
            Key = DerivedKey,
            Title = "派生数据",
            OwnPaths = groups.ContainsKey(DerivedKey) ? new[] { "Derived" } : Array.Empty<string>(),
            Description = "包里的派生数据（响度缓存、原始版副本、快照、图集产物）。"
        };

        foreach (var key in childKeys)
        {
            var folderName = key[prefix.Length..];
            node.Children.Add(BuildStatNode(key, folderName, [$"Derived/{folderName}"], groups));
        }

        if (node.Children.Count > 0 || node.OwnPaths.Count > 0)
        {
            root.Children.Add(node);
        }
    }

    private static void AddOtherImportNodes(PackageNode root, Dictionary<string, ImportGroup> groups)
    {
        var otherKeys = groups.Keys
            .Where(key => key.StartsWith("other.", StringComparison.OrdinalIgnoreCase))
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var key in otherKeys)
        {
            var folderName = key["other.".Length..];
            root.Children.Add(BuildStatNode(
                key,
                $"其他 · {folderName}",
                [folderName],
                groups,
                "包里有当前工具箱不认识的顶层目录，按原目录导入；替换模式只会动这个目录。",
                "未知目录"));
        }
    }

    private static PackageNode BuildStatNode(
        string key,
        string title,
        IReadOnlyList<string> paths,
        Dictionary<string, ImportGroup> groups,
        string description = "",
        string? badge = null,
        bool readOnly = false)
    {
        var node = new PackageNode
        {
            Key = key,
            Title = title,
            OwnPaths = paths,
            Description = description,
            Badge = badge,
            IsReadOnly = readOnly
        };

        if (groups.TryGetValue(key, out var group))
        {
            node.OwnFileCount = group.Files;
            node.OwnTotalBytes = group.Bytes;
            foreach (var pair in group.ExtensionCounts)
            {
                node.ExtensionCounts[pair.Key] = pair.Value;
            }

            node.SampleFiles.AddRange(group.Samples);
        }

        return node;
    }

    /// <summary>导入树里一个节点对应的文件累计（读包时一次扫出来）。</summary>
    private sealed class ImportGroup
    {
        public int Files { get; private set; }

        public long Bytes { get; private set; }

        public Dictionary<string, int> ExtensionCounts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Samples { get; } = [];

        public void Add(string path, long length)
        {
            Files++;
            Bytes += length;

            var extension = Path.GetExtension(path);
            if (!string.IsNullOrWhiteSpace(extension))
            {
                var key = extension.ToLowerInvariant();
                ExtensionCounts[key] = ExtensionCounts.GetValueOrDefault(key) + 1;
            }

            if (Samples.Count < 5)
            {
                Samples.Add(Path.GetFileName(path));
            }
        }
    }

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
