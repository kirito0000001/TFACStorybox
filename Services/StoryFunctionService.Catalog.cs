using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools.Services;

/// <summary>
/// 函数的**目录层**：函数表（functions.json）的读取、归一化、写回、缓存，以及从章节里收集函数。
///
/// 拆出来的原因：这一层是"持久化与自愈"（读的时候补内置模板、归一化、必要时回写），
/// 和内置模板（Templates）与取值解析/显示混在一个文件里时，很难说清"读一次函数表到底改了什么"。
/// </summary>
internal static partial class StoryFunctionService
{
    public static List<FunctionEntry> ReadFunctions(
        AssetLibraryInfo assetLibrary,
        JsonSerializerOptions jsonOptions)
    {
        var folderPath = GetFunctionFolderPath(assetLibrary);
        Directory.CreateDirectory(folderPath);
        var indexPath = GetFunctionIndexPath(assetLibrary);

        // 命中的话直接回一份**副本**（下面拿到的是可改的 List，调用方会往里 Add）。
        if (TryReadFunctionCache(indexPath) is { } cached)
        {
            return cached;
        }

        var index = ReadFunctionIndex(indexPath, jsonOptions);
        if (index?.Entries is not { Count: > 0 })
        {
            var defaults = CreateDefaultFunctions();
            WriteFunctions(assetLibrary, defaults, jsonOptions);
            StoreFunctionCache(indexPath, defaults);
            return defaults;
        }

        var changed = index.SchemaVersion < 2;
        if (index.SchemaVersion < 2)
        {
            var backupPath = indexPath + ".before-v2.bak";
            if (!File.Exists(backupPath))
            {
                File.Copy(indexPath, backupPath);
            }
        }
        var defaultDescriptions = CreateDefaultFunctions()
            .ToDictionary(entry => entry.Id, entry => entry.Description, StringComparer.OrdinalIgnoreCase);
        var cleanedEntries = index.Entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Indicator))
            .Select(entry =>
            {
                var id = entry.Id;
                if (string.IsNullOrWhiteSpace(id))
                {
                    id = Guid.NewGuid().ToString("N");
                    changed = true;
                }

                var name = string.IsNullOrWhiteSpace(entry.Name) ? entry.Indicator : entry.Name.Trim();
                var category = string.IsNullOrWhiteSpace(entry.Category) ? "自定义" : entry.Category.Trim();
                var description = string.IsNullOrWhiteSpace(entry.Description) &&
                    defaultDescriptions.TryGetValue(id, out var defaultDescription)
                        ? defaultDescription
                        : entry.Description?.Trim() ?? string.Empty;
                var choiceNotes = (entry.ChoiceNotes ?? [])
                    .Select(NormalizeFunctionChoiceNote)
                    .Where(note => !string.IsNullOrWhiteSpace(note))
                    .ToList();
                var originalChoiceNotes = entry.ChoiceNotes ?? [];
                if (id != entry.Id ||
                    name != entry.Name ||
                    category != entry.Category ||
                    description != entry.Description ||
                    !choiceNotes.SequenceEqual(originalChoiceNotes))
                {
                    changed = true;
                }

                var indicator = entry.Indicator.Trim();
                return entry with
                {
                    Id = id,
                    Name = name,
                    Indicator = indicator,
                    Category = category,
                    ChoiceNotes = choiceNotes,
                    Description = description
                };
            })
            .ToList();

        var normalized = NormalizeFunctionCatalogEntries(cleanedEntries);
        changed |= normalized.Count != cleanedEntries.Count ||
                   normalized.Where((entry, indexValue) => indexValue >= cleanedEntries.Count || entry != cleanedEntries[indexValue]).Any();

        changed |= EnsureBuiltInFunctionTemplates(normalized);

        if (changed || normalized.Count != index.Entries.Count)
        {
            WriteFunctions(assetLibrary, normalized, jsonOptions);
        }

        StoreFunctionCache(indexPath, normalized);
        return normalized;
    }

    public static void WriteFunctions(
        AssetLibraryInfo assetLibrary,
        IReadOnlyList<FunctionEntry> functions,
        JsonSerializerOptions jsonOptions)
    {
        var folderPath = GetFunctionFolderPath(assetLibrary);
        Directory.CreateDirectory(folderPath);
        var index = new FunctionIndex
        {
            SchemaVersion = 2,
            Entries = functions.ToList()
        };
        File.WriteAllText(GetFunctionIndexPath(assetLibrary), JsonSerializer.Serialize(index, jsonOptions));
        // 自己写过的文件，缓存立刻作废 —— 下一次 ReadFunctions 重新读一遍再存回去。
        // （不在这里直接塞进缓存：调用方手里的那份可能只是一段临时列表。）
        InvalidateFunctionCache();
    }

    private static bool RemoveLegacyBgmFunctionTemplates(List<FunctionEntry> functions)
    {
        var removed = functions.RemoveAll(function =>
            string.Equals(function.Id, "default-bgm-start", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Id, "default-bgm-stop", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator, "BGM_Start", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator, "BGM_Stop", StringComparison.OrdinalIgnoreCase));
        return removed > 0;
    }

    private static List<FunctionEntry> NormalizeFunctionCatalogEntries(IEnumerable<FunctionEntry> entries)
    {
        var result = new List<FunctionEntry>();
        foreach (var entry in entries)
        {
            if (string.Equals(entry.Id, "default-custom", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entry.Indicator, "CustomFunction", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsChoiceFunctionTemplate(entry) || IsChapterJumpFunctionTemplate(entry) || IsSegmentJumpFunctionTemplate(entry))
            {
                result.Add(entry with
                {
                    Kind = ResolveKind(entry),
                    BranchMode = FunctionBranchMode.System,
                    Branches = []
                });
                continue;
            }

            if (IsSoundEffectFunctionTemplate(entry))
            {
                // 「播放一次性特殊音效」的取值来自**素材目录**（Scene_n），不是可编辑分支。
                // 旧数据里它可能带着一份"扫描到的下标快照"（甚至被归一成 Fixed）——
                // 留着只会让编辑器展示一堆过时分支、并挡住新导入的音效，所以统一清成 AssetIndex。
                var sceneEntry = entry with
                {
                    Indicator = string.IsNullOrWhiteSpace(entry.Indicator) ? "Scene" : entry.Indicator.Trim(),
                    Kind = FunctionKind.AssetIndex,
                    BranchMode = FunctionBranchMode.AssetIndex,
                    Branches = []
                };
                var sceneIndex = result.FindIndex(item =>
                    string.Equals(item.Indicator, sceneEntry.Indicator, StringComparison.OrdinalIgnoreCase));
                if (sceneIndex < 0)
                {
                    result.Add(sceneEntry);
                }
                else
                {
                    result[sceneIndex] = result[sceneIndex] with
                    {
                        Kind = FunctionKind.AssetIndex,
                        BranchMode = FunctionBranchMode.AssetIndex,
                        Branches = []
                    };
                }

                continue;
            }

            var mainCode = entry.Indicator.Trim();
            var branches = (entry.Branches ?? [])
                .Where(branch => !string.IsNullOrWhiteSpace(branch.Code))
                .Select(branch => new FunctionBranch(branch.Code.Trim(), branch.Remark?.Trim() ?? string.Empty))
                .ToList();
            if (IsBgmFunctionTemplate(entry))
            {
                mainCode = "BGM";
                branches.AddRange([new FunctionBranch("Start", "开始"), new FunctionBranch("Stop", "停止")]);
            }
            else if (mainCode.EndsWith('_'))
            {
                mainCode = mainCode.TrimEnd('_');
            }
            else if (mainCode.Contains('_'))
            {
                var parts = mainCode.Split('_', 2, StringSplitOptions.TrimEntries);
                mainCode = parts[0];
                if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
                {
                    branches.Add(new FunctionBranch(parts[1], string.Empty));
                }
            }

            var existingIndex = result.FindIndex(item =>
                string.Equals(item.Indicator, mainCode, StringComparison.OrdinalIgnoreCase));
            var normalizedBranches = branches
                .GroupBy(branch => branch.Code, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.FirstOrDefault(branch => !string.IsNullOrWhiteSpace(branch.Remark)) ?? group.First())
                .OrderBy(branch => branch.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var normalized = entry with
            {
                Indicator = mainCode,
                BranchMode = entry.BranchMode == FunctionBranchMode.AssetIndex
                    ? FunctionBranchMode.AssetIndex
                    : normalizedBranches.Count > 0 ? FunctionBranchMode.Fixed : FunctionBranchMode.None,
                Branches = normalizedBranches,
                Kind = FunctionKind.Auto
            };
            // 种类按**归一化后的形态**推断一次并写实（分支表在 → 固定分支；否则就是一个值）。
            normalized = normalized with { Kind = ResolveKind(normalized) };
            if (existingIndex < 0)
            {
                result.Add(normalized);
                continue;
            }

            var existing = result[existingIndex];
            var mergedBranches = existing.Branches.Concat(normalized.Branches)
                .GroupBy(branch => branch.Code, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.FirstOrDefault(branch => !string.IsNullOrWhiteSpace(branch.Remark)) ?? group.First())
                .OrderBy(branch => branch.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var merged = existing with
            {
                BranchMode = existing.BranchMode == FunctionBranchMode.AssetIndex
                    ? FunctionBranchMode.AssetIndex
                    : mergedBranches.Count > 0 ? FunctionBranchMode.Fixed : FunctionBranchMode.None,
                Branches = mergedBranches,
                Kind = FunctionKind.Auto
            };
            result[existingIndex] = merged with { Kind = ResolveKind(merged) };
        }

        return result;
    }

    private static bool EnsureBuiltInFunctionTemplate(
        List<FunctionEntry> functions,
        FunctionEntry target,
        Func<FunctionEntry, bool> isTemplate,
        int desiredIndex)
    {
        var templateIndex = functions.FindIndex(function =>
            string.Equals(function.Id, target.Id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator, target.Indicator, StringComparison.OrdinalIgnoreCase) ||
            isTemplate(function));
        desiredIndex = Math.Clamp(desiredIndex, 0, functions.Count);
        if (templateIndex < 0)
        {
            functions.Insert(desiredIndex, target);
            return true;
        }

        var template = functions[templateIndex];
        var normalizedTemplate = template with
        {
            Id = target.Id,
            Name = string.IsNullOrWhiteSpace(template.Name) ? target.Name : template.Name.Trim(),
            Indicator = target.Indicator,
            Category = target.Category,
            ChoiceNotes = [],
            Description = string.IsNullOrWhiteSpace(template.Description)
                ? target.Description
                : template.Description.Trim(),
            BranchMode = target.BranchMode,
            Branches = template.Branches.Count > 0 ? template.Branches : target.Branches
        };
        var changed =
            !string.Equals(normalizedTemplate.Id, template.Id, StringComparison.Ordinal) ||
            !string.Equals(normalizedTemplate.Name, template.Name, StringComparison.Ordinal) ||
            !string.Equals(normalizedTemplate.Indicator, template.Indicator, StringComparison.Ordinal) ||
            !string.Equals(normalizedTemplate.Category, template.Category, StringComparison.Ordinal) ||
            !string.Equals(normalizedTemplate.Description, template.Description, StringComparison.Ordinal) ||
            normalizedTemplate.BranchMode != template.BranchMode ||
            !normalizedTemplate.Branches.SequenceEqual(template.Branches) ||
            (template.ChoiceNotes?.Count ?? 0) != 0 ||
            templateIndex != desiredIndex;

        functions.RemoveAt(templateIndex);
        if (templateIndex < desiredIndex)
        {
            desiredIndex--;
        }

        desiredIndex = Math.Clamp(desiredIndex, 0, functions.Count);
        functions.Insert(desiredIndex, normalizedTemplate);
        return changed;
    }

    /// <summary>
    /// 去掉章节码前面的项目码前缀（<c>WHK-WHK-M6-01</c> → <c>WHK-M6-01</c> 那种）。
    /// 公开是因为 Choice 前缀迁移（<see cref="StoryChoiceFunctionService"/>）要认同一份"章节基础码"。
    /// </summary>
    public static string RemoveProjectCodePrefix(string chapterCode, string? projectCode)
    {
        if (string.IsNullOrWhiteSpace(projectCode))
        {
            return chapterCode.Trim();
        }

        var prefix = $"{projectCode}-";
        return chapterCode.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? chapterCode[prefix.Length..]
            : chapterCode.Trim();
    }

    // ── 函数目录缓存 ────────────────────────────────────────────────
    // 【为什么要缓存】剧情编辑器的热路径上，读函数目录是**按切句 / 按改字**发生的：
    //   UpdateStoryToolbarCurrentInfo → GetStoryFunctions → ReadFunctions，
    // 而 ReadFunctions 原来每次都：CreateDirectory + File.ReadAllText + 反序列化
    // + **两次** CreateDefaultFunctions()（一次兜底、一次取默认描述）+ 全量归一化
    // + EnsureBuiltInFunctionTemplates（4 次查找，必要时整表重写）。
    // 改一个字 debounce 一次就白付一遍，切一句还要付两遍。
    //
    // 【失效口径】两条都要：
    //   · 文件 mtime 变了（外部改 functions.json 能发现）；
    //   · 本进程 WriteFunctions 写过 → 直接作废 —— 同一次 tick 里 mtime 可能不变，只靠 mtime 会读到旧表。
    // 交给调用方的永远是**副本**：拿回去的 List 会被 Add / Where 改，缓存本体不能被带坏。
    private static readonly object FunctionCacheSync = new();
    private static string? _cachedFunctionIndexPath;
    private static DateTime _cachedFunctionIndexWriteTimeUtc;
    private static List<FunctionEntry>? _cachedFunctions;

    private static List<FunctionEntry>? TryReadFunctionCache(string indexPath)
    {
        var writeTimeUtc = File.Exists(indexPath)
            ? File.GetLastWriteTimeUtc(indexPath)
            : DateTime.MinValue;
        lock (FunctionCacheSync)
        {
            if (_cachedFunctions is null ||
                _cachedFunctionIndexWriteTimeUtc != writeTimeUtc ||
                !string.Equals(_cachedFunctionIndexPath, indexPath, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return new List<FunctionEntry>(_cachedFunctions);
        }
    }

    private static void StoreFunctionCache(string indexPath, IReadOnlyList<FunctionEntry> functions)
    {
        var writeTimeUtc = File.Exists(indexPath)
            ? File.GetLastWriteTimeUtc(indexPath)
            : DateTime.MinValue;
        lock (FunctionCacheSync)
        {
            _cachedFunctionIndexPath = indexPath;
            _cachedFunctionIndexWriteTimeUtc = writeTimeUtc;
            _cachedFunctions = new List<FunctionEntry>(functions);
        }
    }

    private static void InvalidateFunctionCache()
    {
        lock (FunctionCacheSync)
        {
            _cachedFunctionIndexPath = null;
            _cachedFunctions = null;
        }
    }

    private static FunctionIndex? ReadFunctionIndex(string path, JsonSerializerOptions jsonOptions)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<FunctionIndex>(File.ReadAllText(path), jsonOptions);
        }
        catch
        {
            return null;
        }
    }
}