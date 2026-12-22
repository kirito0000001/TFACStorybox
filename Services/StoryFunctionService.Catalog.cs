using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools.Services;

/// <summary>
/// 函数的**目录层**：每函数一个 JSON 的读取、归一化、迁移、写回，以及从章节里收集函数。
///
/// 拆出来的原因：这一层是"持久化与自愈"（读的时候补内置模板、归一化、必要时回写），
/// 和内置模板（Templates）与取值解析/显示混在一个文件里时，很难说清"读一次函数表到底改了什么"。
/// </summary>
internal static partial class StoryFunctionService
{
    /// <summary>可选诊断输出：由窗口接到运行时日志；服务层不直接依赖 UI。</summary>
    internal static Action<string>? DiagnosticLog { get; set; }

    private static void LogCatalogDiagnostic(string message)
    {
        DiagnosticLog?.Invoke($"[性能] 函数目录：{message}");
    }

    public static List<FunctionEntry> ReadFunctions(
        AssetLibraryInfo assetLibrary,
        JsonSerializerOptions jsonOptions)
    {
        var totalWatch = Stopwatch.StartNew();
        var folderPath = GetFunctionFolderPath(assetLibrary);
        Directory.CreateDirectory(folderPath);
        var files = EnumerateFunctionFiles(folderPath);
        var cacheStamp = BuildFunctionCacheStamp(folderPath, files);
        if (files.Count > 0 && TryReadFunctionCache(cacheStamp) is { } cached)
        {
            LogCatalogDiagnostic($"缓存命中 {files.Count} 个文件，{totalWatch.ElapsedMilliseconds} ms");
            return cached;
        }

        var changed = false;
        List<FunctionEntry> entries;
        var readWatch = Stopwatch.StartNew();
        if (files.Count > 0)
        {
            entries = [];
            foreach (var file in files)
            {
                var fileWatch = Stopwatch.StartNew();
                var entry = ReadFunctionFile(file, jsonOptions);
                if (entry is null)
                {
                    changed = true;
                    LogCatalogDiagnostic($"跳过无法读取的文件：{Path.GetFileName(file)}");
                    continue;
                }

                entries.Add(entry);
                if (fileWatch.ElapsedMilliseconds >= 30)
                {
                    LogCatalogDiagnostic($"读取慢文件：{Path.GetFileName(file)} {fileWatch.ElapsedMilliseconds} ms");
                }
            }
        }
        else
        {
            entries = ReadLegacyOrCreateDefaults(assetLibrary, jsonOptions);
            changed = true;
        }

        var readMilliseconds = readWatch.ElapsedMilliseconds;
        var defaultDescriptions = CreateDefaultFunctions()
            .ToDictionary(entry => entry.Id, entry => entry.Description, StringComparer.OrdinalIgnoreCase);

        var cleanedEntries = entries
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
                if (id != entry.Id ||
                    name != entry.Name ||
                    category != entry.Category ||
                    description != entry.Description ||
                    !choiceNotes.SequenceEqual(entry.ChoiceNotes ?? []))
                {
                    changed = true;
                }

                return entry with
                {
                    Id = id,
                    Name = name,
                    Indicator = entry.Indicator.Trim(),
                    Category = category,
                    ChoiceNotes = choiceNotes,
                    Description = description
                };
            })
            .ToList();

        var changedAfterClean = changed;
        var cleanChanges = DescribeFunctionChanges(entries, cleanedEntries);

        var normalizeWatch = Stopwatch.StartNew();
        var normalized = NormalizeFunctionCatalogEntries(cleanedEntries);
        var normalizeChanged = !string.Equals(
            JsonSerializer.Serialize(cleanedEntries, jsonOptions),
            JsonSerializer.Serialize(normalized, jsonOptions),
            StringComparison.Ordinal);
        changed |= normalizeChanged;
        var normalizeMilliseconds = normalizeWatch.ElapsedMilliseconds;
        var normalizeChanges = normalizeChanged
            ? DescribeFunctionChanges(cleanedEntries, normalized)
            : string.Empty;

        var builtinWatch = Stopwatch.StartNew();
        var builtinChanged = EnsureBuiltInFunctionTemplates(normalized);
        changed |= builtinChanged;
        var builtinMilliseconds = builtinWatch.ElapsedMilliseconds;

        var metadataBefore = normalized.ToList();
        var metadataWatch = Stopwatch.StartNew();
        var metadataChanged = AssignFunctionMetadata(normalized);
        changed |= metadataChanged;
        var metadataMilliseconds = metadataWatch.ElapsedMilliseconds;
        var metadataChanges = metadataChanged
            ? DescribeFunctionChanges(metadataBefore, normalized)
            : string.Empty;

        var sorted = normalized
            .OrderBy(function => function.Order)
            .ThenBy(function => function.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // 文件数对不上的两种情况：有文件读失败、或者迁移后第一次落盘。
        var writeNeeded = changed || sorted.Count != files.Count;
        if (writeNeeded)
        {
            var writeWatch = Stopwatch.StartNew();
            WriteFunctions(assetLibrary, sorted, jsonOptions);
            LogCatalogDiagnostic(
                $"写盘 {sorted.Count} 个（changed={changed}，clean={changedAfterClean}，normalize={normalizeChanged}，builtin={builtinChanged}，metadata={metadataChanged}）：" +
                $"读 {readMilliseconds} / 归一 {normalizeMilliseconds} / 内置 {builtinMilliseconds} / 元数据 {metadataMilliseconds} / 写 {writeWatch.ElapsedMilliseconds} ms，总计 {totalWatch.ElapsedMilliseconds} ms" +
                (string.IsNullOrWhiteSpace(cleanChanges) ? string.Empty : $"；clean 改动：{cleanChanges}") +
                (string.IsNullOrWhiteSpace(normalizeChanges) ? string.Empty : $"；normalize 改动：{normalizeChanges}") +
                (string.IsNullOrWhiteSpace(metadataChanges) ? string.Empty : $"；metadata 改动：{metadataChanges}"));
        }
        else
        {
            StoreFunctionCache(BuildFunctionCacheStamp(folderPath, EnumerateFunctionFiles(folderPath)), sorted);
            LogCatalogDiagnostic(
                $"读取完成未写盘：{sorted.Count} 个，读 {readMilliseconds} / 归一 {normalizeMilliseconds} / 内置 {builtinMilliseconds} / 元数据 {metadataMilliseconds} ms，总计 {totalWatch.ElapsedMilliseconds} ms");
        }

        return sorted;
    }

    public static void WriteFunctions(
        AssetLibraryInfo assetLibrary,
        IReadOnlyList<FunctionEntry> functions,
        JsonSerializerOptions jsonOptions)
    {
        var folderPath = GetFunctionFolderPath(assetLibrary);
        Directory.CreateDirectory(folderPath);
        var keepFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var function in functions)
        {
            var path = GetFunctionFilePath(assetLibrary, function);
            keepFiles.Add(path);
            WriteFunctionFile(path, function, jsonOptions);
        }

        foreach (var file in EnumerateFunctionFiles(folderPath))
        {
            if (keepFiles.Contains(file))
            {
                continue;
            }

            // 读不动的文件不删：可能是手工改坏的 JSON，留给用户自己修；只清理能解析、
            // 但确实已经不在函数表里的旧条目。
            if (ReadFunctionFile(file, jsonOptions) is null)
            {
                continue;
            }

            TryDeleteFile(file);
        }

        InvalidateFunctionCache();
    }

    /// <summary>详情页立即保存：只写这一条，不动别的函数文件。</summary>
    public static void WriteFunction(
        AssetLibraryInfo assetLibrary,
        FunctionEntry function,
        JsonSerializerOptions jsonOptions)
    {
        var folderPath = GetFunctionFolderPath(assetLibrary);
        Directory.CreateDirectory(folderPath);
        var targetPath = GetFunctionFilePath(assetLibrary, function);
        WriteFunctionFile(targetPath, function, jsonOptions);

        // 主代号改了，文件名也会变：把**同一 Id** 的旧文件删掉（详情页立即保存时不会走全量对账）。
        //
        // ⚠️ 必须按文件内容里的 Id 比，**不能**按文件名里的 Id 片段比：
        // 文件名只保留 Id 的前 8 个字符，而内置函数的 Id 全是 "default-…"（前 8 位一模一样）——
        // 按片段清会把这一个库里**所有内置函数**都当成"同一个 Id 的旧文件"删掉。
        // 2026-11-25 用户只是改了「播放音效」的名称并保存，就丢了 7 个内置函数
        //（BGLerpMode / VFXON / VFXOFF / TransAnim / MedPlay / TitleShowMode / CloseAllFX）。
        var id = (function.Id ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(id))
        {
            foreach (var file in EnumerateFunctionFiles(folderPath))
            {
                if (string.Equals(file, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var existing = ReadFunctionFile(file, jsonOptions);
                if (existing is null ||
                    !string.Equals(existing.Id?.Trim(), id, StringComparison.OrdinalIgnoreCase))
                {
                    // 别的函数，或读不动的文件（可能是手工改坏的 JSON）——一律不动。
                    continue;
                }

                TryDeleteFile(file);
            }
        }

        InvalidateFunctionCache();
    }

    public static string GetFunctionFilePath(AssetLibraryInfo assetLibrary, FunctionEntry function)
    {
        var folderPath = GetFunctionFolderPath(assetLibrary);
        var rawCode = string.IsNullOrWhiteSpace(function.Indicator) ? "Function" : function.Indicator.Trim();
        var invalidChars = Path.GetInvalidFileNameChars().Concat(['_']).ToHashSet();
        var safeCode = new string(rawCode.Where(character => !invalidChars.Contains(character)).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(safeCode))
        {
            safeCode = "Function";
        }

        if (safeCode.Length > 40)
        {
            safeCode = safeCode[..40];
        }

        var id = (function.Id ?? string.Empty).Trim();
        var idPart = id.Length >= 8 ? id[..8] : id;
        var fileName = string.IsNullOrWhiteSpace(idPart)
            ? $"{safeCode}.json"
            : $"{safeCode}__{idPart}.json";
        return Path.Combine(folderPath, fileName);
    }

    private static void WriteFunctionFile(
        string path,
        FunctionEntry function,
        JsonSerializerOptions jsonOptions)
    {
        var json = JsonSerializer.Serialize(function, jsonOptions);
        if (File.Exists(path) &&
            string.Equals(File.ReadAllText(path), json, StringComparison.Ordinal))
        {
            return;
        }

        var tempPath = path + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static List<string> EnumerateFunctionFiles(string folderPath)
    {
        if (!Directory.Exists(folderPath))
        {
            return [];
        }

        return Directory
            .EnumerateFiles(folderPath, "*.json")
            .Where(path =>
            {
                var name = Path.GetFileName(path);
                return !name.StartsWith("functions.", StringComparison.OrdinalIgnoreCase) &&
                       !name.EndsWith(".meta.json", StringComparison.OrdinalIgnoreCase) &&
                       !name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) &&
                       !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(path => Path.GetFileName(path), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static FunctionEntry? ReadFunctionFile(string path, JsonSerializerOptions jsonOptions)
    {
        try
        {
            return JsonSerializer.Deserialize<FunctionEntry>(File.ReadAllText(path), jsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static List<FunctionEntry> ReadLegacyOrCreateDefaults(
        AssetLibraryInfo assetLibrary,
        JsonSerializerOptions jsonOptions)
    {
        var indexPath = GetFunctionIndexPath(assetLibrary);
        var legacyIndex = ReadFunctionIndex(indexPath, jsonOptions);
        var entries = legacyIndex?.Entries is { Count: > 0 }
            ? legacyIndex.Entries
            : CreateDefaultFunctions();

        // 旧表的数组顺序就是卡片顺序：迁移时写进 Order，之后不再依赖文件枚举顺序。
        entries = entries
            .Select((entry, index) => entry with { Order = entry.Order > 0 ? entry.Order : index + 1 })
            .ToList();

        // 先写分文件，再归档旧表；写失败时旧表还在，最多下次再迁移一遍。
        foreach (var entry in entries)
        {
            WriteFunctionFile(GetFunctionFilePath(assetLibrary, entry), entry, jsonOptions);
        }

        ArchiveLegacyFunctionIndex(assetLibrary, indexPath);
        return entries;
    }

    private static void ArchiveLegacyFunctionIndex(AssetLibraryInfo assetLibrary, string indexPath)
    {
        if (!File.Exists(indexPath))
        {
            return;
        }

        var folderPath = GetFunctionFolderPath(assetLibrary);
        var archivePath = Path.Combine(folderPath, "functions.legacy.json");
        if (File.Exists(archivePath))
        {
            archivePath = Path.Combine(folderPath, $"functions.legacy.{DateTime.Now:yyyyMMdd-HHmmss}.json");
        }

        try
        {
            File.Move(indexPath, archivePath);
        }
        catch (Exception)
        {
            // 归档失败不影响读：下次读会看到分文件，不会再走旧表。
        }
    }

    /// <summary>诊断用：列出哪些条目在某个阶段被改动、改了哪些字段（最多 3 条）。</summary>
    private static string DescribeFunctionChanges(
        IReadOnlyList<FunctionEntry> before,
        IReadOnlyList<FunctionEntry> after)
    {
        var beforeByKey = before
            .GroupBy(entry => string.IsNullOrWhiteSpace(entry.Id) ? entry.Indicator : entry.Id,
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var changes = new List<string>();
        foreach (var entry in after)
        {
            var key = string.IsNullOrWhiteSpace(entry.Id) ? entry.Indicator : entry.Id;
            if (!beforeByKey.TryGetValue(key, out var old))
            {
                changes.Add($"{entry.Name}（新增）");
                continue;
            }

            var fields = new List<string>();
            if (old.Name != entry.Name) fields.Add($"Name {old.Name}→{entry.Name}");
            if (old.Indicator != entry.Indicator) fields.Add($"Indicator {old.Indicator}→{entry.Indicator}");
            if (old.Category != entry.Category) fields.Add($"Category {old.Category}→{entry.Category}");
            if (old.Description != entry.Description) fields.Add("Description");
            if (old.BranchMode != entry.BranchMode) fields.Add($"BranchMode {old.BranchMode}→{entry.BranchMode}");
            if (old.Kind != entry.Kind) fields.Add($"Kind {old.Kind}→{entry.Kind}");
            if (old.Type != entry.Type) fields.Add($"Type {old.Type}→{entry.Type}");
            if (old.Order != entry.Order) fields.Add($"Order {old.Order}→{entry.Order}");
            if (!(old.ChoiceNotes ?? []).SequenceEqual(entry.ChoiceNotes ?? [])) fields.Add("ChoiceNotes");
            if (!(old.Branches ?? []).SequenceEqual(entry.Branches ?? [])) fields.Add("Branches");
            if (fields.Count > 0)
            {
                changes.Add($"{entry.Name}（{string.Join("，", fields)}）");
            }

            if (changes.Count >= 3)
            {
                break;
            }
        }

        return string.Join("；", changes);
    }

    /// <summary>补 Type 和 Order：老数据缺什么补什么，返回值表示是否真的改了。</summary>
    private static bool AssignFunctionMetadata(List<FunctionEntry> functions)
    {
        var changed = false;
        var nextOrder = functions
            .Where(function => function.Order > 0)
            .Select(function => function.Order)
            .DefaultIfEmpty(0)
            .Max() + 1;

        for (var index = 0; index < functions.Count; index++)
        {
            var function = functions[index];
            var type = FunctionTypeIds.Resolve(function);
            var order = function.Order > 0 ? function.Order : nextOrder++;
            var kind = ResolveKind(function with { Type = type, Kind = FunctionKind.Auto });
            if (!string.Equals(function.Type, type, StringComparison.Ordinal) ||
                function.Order != order ||
                function.Kind != kind)
            {
                functions[index] = function with { Type = type, Order = order, Kind = kind };
                changed = true;
            }
        }

        return changed;
    }

    private static string BuildFunctionCacheStamp(string folderPath, IReadOnlyList<string> files)
    {
        var builder = new System.Text.StringBuilder(folderPath);
        foreach (var file in files)
        {
            var info = new FileInfo(file);
            builder.Append('|')
                .Append(info.Name)
                .Append(':')
                .Append(info.Length)
                .Append(':')
                .Append(info.LastWriteTimeUtc.Ticks);
        }

        return builder.ToString();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // 清理失败不阻塞读写；下次对账还会再试一次。
        }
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

    /// <summary>
    /// 同一分支码可能有多份副本（模板 + 从剧情收集来的）：挑一份保留，
    /// **角色和备注分别取有的那个** —— 角色是程序语义，不能因为"这份没备注"就被丢掉。
    /// </summary>
    private static FunctionBranch MergeBranchCopies(IGrouping<string, FunctionBranch> group)
    {
        var copies = group.ToList();
        var withRole = copies.FirstOrDefault(branch => !string.IsNullOrWhiteSpace(branch.Role));
        var withRemark = copies.FirstOrDefault(branch => !string.IsNullOrWhiteSpace(branch.Remark));
        var chosen = withRole ?? withRemark ?? copies[0];
        return new FunctionBranch(
            chosen.Code,
            string.IsNullOrWhiteSpace(chosen.Remark) ? withRemark?.Remark ?? string.Empty : chosen.Remark,
            string.IsNullOrWhiteSpace(chosen.Role) ? withRole?.Role ?? string.Empty : chosen.Role)
        {
            // 「有没有对应的关闭」跟着分支走：同名副本里只要有一份说"没有"，
            // 就按一次性处理 —— 少一条假的关闭候选，比多一条误报安全。
            HasClose = copies.All(branch => branch.HasClose)
        };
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

            if (IsVideoFunctionTemplate(entry))
            {
                // 「播放视频」和特殊音效同一套思路：取值 = 代号_视频下标，列表来自素材目录，
                // 分支表不落在函数卡上（视频会增删换序，旧的下标快照只会误导）。
                var videoEntry = entry with
                {
                    Indicator = string.IsNullOrWhiteSpace(entry.Indicator) ? "MedPlay" : entry.Indicator.Trim(),
                    Kind = FunctionKind.AssetIndex,
                    BranchMode = FunctionBranchMode.AssetIndex,
                    Branches = []
                };
                var videoIndex = result.FindIndex(item =>
                    string.Equals(item.Indicator, videoEntry.Indicator, StringComparison.OrdinalIgnoreCase));
                if (videoIndex < 0)
                {
                    result.Add(videoEntry);
                }
                else
                {
                    result[videoIndex] = result[videoIndex] with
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
                .Select(branch => new FunctionBranch(branch.Code.Trim(), branch.Remark?.Trim() ?? string.Empty, branch.Role?.Trim() ?? string.Empty)
                {
                    // 归一化只裁空白：HasClose 是用户设的，别在这一步丢掉。
                    HasClose = branch.HasClose
                })
                .ToList();
            if (IsBgmFunctionTemplate(entry))
            {
                // 2026-11-25 起"主函数代号"对所有类型都可改：**保留用户改过的代号**
                //（比如改成 Music）。只有老数据那种 "BGM_Start/BGM_Stop" 形态才折回 "BGM"，
                // 否则每次读函数表都会把用户改的名字改回去。
                if (mainCode.Contains('/'))
                {
                    mainCode = "BGM";
                }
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
                .Select(MergeBranchCopies)
                // 自然排序：M1c2 排在 M1c10 前面、M2 排在 M10 前面（2026-12-15）。
                // 分支顺序只能由代号决定（归一化每次都会重排），所以排序规则本身得认数字。
                .OrderBy(branch => branch.Code, NaturalSortComparer.Instance)
                .ToList();
            if (IsBgmFunctionTemplate(entry))
            {
                // 只在缺失语义角色时补分支。以前无条件补 Start/Stop，会把用户改名后的
                // Begin 又补回一条 Start，语义解析最后读到 Start，改名等于没改。
                normalizedBranches = EnsureBgmBranchRoles(normalizedBranches)
                    .OrderBy(branch => branch.Code, NaturalSortComparer.Instance)
                    .ToList();
            }
            if (IsBackgroundTransitionFunctionTemplate(entry))
            {
                // 转场分支的备注 = 转场模式名（0 游戏入场黑屏 / 1 正常黑屏转场 / 2 背景图渐变过渡）。
                // 老数据和恢复出来的文件里这三个分支都没备注，这里静默补上，只补空的。
                normalizedBranches = FillBackgroundTransitionBranchRemarks(normalizedBranches);
            }
            var normalized = entry with
            {
                Indicator = mainCode,
                // Fixed 也原样保留（2026-12-12）：用户在函数详情里显式打开「有分支」、
                // 还没加第一条时，归一化不能把它推回「无分支」—— 那样开关看着像坏了，
                // 重新打开又变回"无"。没有分支时选它会提示"函数没有可用分支"，比悄悄改掉清楚。
                BranchMode = entry.BranchMode switch
                {
                    FunctionBranchMode.AssetIndex
                        or FunctionBranchMode.Numeric
                        or FunctionBranchMode.Text
                        or FunctionBranchMode.Toggle
                        or FunctionBranchMode.Fixed => entry.BranchMode,
                    // 老数据没存模式：按"有没有分支"推。
                    _ => normalizedBranches.Count > 0 ? FunctionBranchMode.Fixed : FunctionBranchMode.None
                },
                Branches = normalizedBranches,
                // 旧版单份暂存搬进按样式分的负载（2026-12-12）。
                StylePayloads = MigrateStashedBranches(entry),
                StashedBranches = null,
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
                .Select(MergeBranchCopies)
                .OrderBy(branch => branch.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var merged = existing with
            {
                BranchMode = existing.BranchMode switch
                {
                    FunctionBranchMode.AssetIndex
                        or FunctionBranchMode.Numeric
                        or FunctionBranchMode.Text
                        or FunctionBranchMode.Toggle
                        or FunctionBranchMode.Fixed => existing.BranchMode,
                    _ => mergedBranches.Count > 0 ? FunctionBranchMode.Fixed : FunctionBranchMode.None
                },
                StylePayloads = MigrateStashedBranches(existing),
                StashedBranches = null,
                Branches = mergedBranches,
                Kind = FunctionKind.Auto
            };
            result[existingIndex] = merged with { Kind = ResolveKind(merged) };
        }

        // 「关闭指定特效」的分支表跟随「开启指定特效」（2026-12-06 用户口径：
        // 关闭那张只读，清单和开启同步）。两张卡各存一份必然会不同步 ——
        // 老数据里 VFXOFF 就少了 ChromaGlitch / WaterOnce，备注也全空。
        SyncVfxOffBranches(result);

        return result;
    }

    private static bool EnsureBuiltInFunctionTemplate(
        List<FunctionEntry> functions,
        FunctionEntry target,
        Func<FunctionEntry, bool> isTemplate,
        int desiredIndex)
    {
        // 先按稳定 Id 找；同一张内置卡被改过主代号后，不能再被另一张碰巧撞名的卡顶掉。
        var templateIndex = functions.FindIndex(function =>
            string.Equals(function.Id, target.Id, StringComparison.OrdinalIgnoreCase));
        if (templateIndex < 0)
        {
            templateIndex = functions.FindIndex(function =>
                string.Equals(function.Indicator, target.Indicator, StringComparison.OrdinalIgnoreCase) ||
                isTemplate(function));
        }

        if (templateIndex < 0)
        {
            functions.Insert(Math.Clamp(desiredIndex, 0, functions.Count), target);
            return true;
        }

        var template = functions[templateIndex];
        var normalizedTemplate = template with
        {
            Id = target.Id,
            Name = string.IsNullOrWhiteSpace(template.Name) ? target.Name : template.Name.Trim(),
            // 代号是让用户改的：这里只补空值，不要每次读取都把用户改的名字改回模板默认值。
            Indicator = string.IsNullOrWhiteSpace(template.Indicator)
                ? target.Indicator
                : template.Indicator.Trim(),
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
            (template.ChoiceNotes?.Count ?? 0) != 0;

        // 顺序由每条的 Order 字段控制；这里**不再为了 desiredIndex 挪动已有条目**。
        // 老实现每次读都把 BGM 从 Order 位置挪到索引 3、排序又挪回去，
        // changed 永远为 true，于是每次打开分类都重写 14 个 JSON（G: 盘上 1.4 秒）。
        functions[templateIndex] = normalizedTemplate;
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
    //   UpdateStoryToolbarCurrentInfo → GetStoryFunctions → ReadFunctions。
    // 一个函数一个 JSON 之后，一次读取要枚举并反序列化整个目录；缓存仍然值得留。
    //
    // 【失效口径】用**目录指纹**：每个 json 的文件名 + 长度 + 最后写入时间拼成戳。
    // 外部改文件、本进程写单条，戳都会变；WriteFunctions/WriteFunction 另外直接作废。
    private static readonly object FunctionCacheSync = new();
    private static string? _cachedFunctionStamp;
    private static List<FunctionEntry>? _cachedFunctions;

    private static List<FunctionEntry>? TryReadFunctionCache(string stamp)
    {
        lock (FunctionCacheSync)
        {
            if (_cachedFunctions is null ||
                !string.Equals(_cachedFunctionStamp, stamp, StringComparison.Ordinal))
            {
                return null;
            }

            return new List<FunctionEntry>(_cachedFunctions);
        }
    }

    private static void StoreFunctionCache(string stamp, IReadOnlyList<FunctionEntry> functions)
    {
        lock (FunctionCacheSync)
        {
            _cachedFunctionStamp = stamp;
            _cachedFunctions = new List<FunctionEntry>(functions);
        }
    }

    private static void InvalidateFunctionCache()
    {
        lock (FunctionCacheSync)
        {
            _cachedFunctionStamp = null;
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
