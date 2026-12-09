using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 剧情 JSON 的三方语义合并（P7）。
///
/// 【为什么不是文本合并】<c>story.document.json</c> 是缩进 JSON，一行台词跨好几行；
/// 两个人分别改同一章的不同行时，文本合并会报「整段冲突」，但语义上根本不冲突。
/// 每行有 <see cref="StoryDocumentLineFile.StableId"/>，用它当锚点，按「行 → 单元格」
/// 对齐，只有同一行同一格被两人改成不同值才算真冲突。
///
/// 【顺序怎么定】以「我方」的章节/行顺序为准（当前工作区是用户看到的版本）；
/// 对方新增的行插到他在那一节里的位置后面；对方的节如果在我方不存在，追加到末尾。
///
/// 【保守原则】删除 vs 修改、两边都新增同一 id 但内容不同，都只报告冲突、不擅自选边；
/// 报告冲突时输出仍保留我方的值，方便界面直接让人看清差异。
/// </summary>
internal static class StoryDocumentMerger
{
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    public static StoryMergeOutcome Merge(string baseJson, string oursJson, string theirsJson)
    {
        StoryDocumentFile? baseDoc;
        StoryDocumentFile? ours;
        StoryDocumentFile? theirs;
        try
        {
            baseDoc = JsonSerializer.Deserialize<StoryDocumentFile>(baseJson, ReadOptions);
            ours = JsonSerializer.Deserialize<StoryDocumentFile>(oursJson, ReadOptions);
            theirs = JsonSerializer.Deserialize<StoryDocumentFile>(theirsJson, ReadOptions);
        }
        catch (JsonException)
        {
            return new StoryMergeOutcome(false, null, ["剧情 JSON 解析失败。"], 0);
        }

        if (baseDoc is null || ours is null || theirs is null)
        {
            return new StoryMergeOutcome(false, null, ["剧情 JSON 有一边是空的。"], 0);
        }

        var baseLines = Flatten(baseDoc);
        var oursLines = Flatten(ours);
        var theirsLines = Flatten(theirs);
        var conflicts = new List<string>();
        var applied = 0;

        var outputSections = new List<StoryDocumentSectionFile>();
        foreach (var section in ours.Sections)
        {
            var outputSection = new StoryDocumentSectionFile { Number = section.Number };
            foreach (var line in section.Lines)
            {
                var id = line.StableId;
                baseLines.TryGetValue(id, out var baseLine);
                theirsLines.TryGetValue(id, out var theirLine);

                if (theirLine is null)
                {
                    if (baseLine is null)
                    {
                        // 我方新增、对方没有：保留。
                        outputSection.Lines.Add(line);
                        continue;
                    }

                    if (LinesEqual(baseLine, line))
                    {
                        // 我方没改、对方删了：跟着删。
                        continue;
                    }

                    conflicts.Add($"行 {id}：你改了，对方删了");
                    outputSection.Lines.Add(line);
                    continue;
                }

                if (baseLine is null)
                {
                    outputSection.Lines.Add(LinesEqual(line, theirLine)
                        ? line
                        : MergeLine(null, line, theirLine, conflicts, ref applied));
                    continue;
                }

                var ourChanged = !LinesEqual(baseLine, line);
                var theirChanged = !LinesEqual(baseLine, theirLine);
                if (!ourChanged)
                {
                    outputSection.Lines.Add(theirLine);
                    if (theirChanged)
                    {
                        applied++;
                    }
                }
                else if (!theirChanged)
                {
                    outputSection.Lines.Add(line);
                }
                else
                {
                    outputSection.Lines.Add(MergeLine(baseLine, line, theirLine, conflicts, ref applied));
                }
            }

            outputSections.Add(outputSection);
        }

        // 我方删了、对方改了：不擅自恢复，但要报出来。
        foreach (var (id, baseLine) in baseLines)
        {
            if (oursLines.ContainsKey(id) || !theirsLines.TryGetValue(id, out var theirLine))
            {
                continue;
            }

            if (!LinesEqual(baseLine, theirLine))
            {
                conflicts.Add($"行 {id}：你删了，对方改了");
            }
        }

        // 对方新增、我方没有：插回对方所在的那一节。
        foreach (var (id, theirLine) in theirsLines)
        {
            if (oursLines.ContainsKey(id) || baseLines.ContainsKey(id))
            {
                continue;
            }

            var sectionNumber = FindSectionNumber(theirs, id);
            var target = outputSections.FirstOrDefault(section => section.Number == sectionNumber)
                ?? outputSections.LastOrDefault();
            target?.Lines.Add(theirLine);
            applied++;
        }

        var merged = new StoryDocumentFile
        {
            SchemaVersion = ours.SchemaVersion,
            ChapterCode = ours.ChapterCode,
            SavedAt = DateTimeOffset.Now,
            ChoiceNotes = ours.ChoiceNotes,
            BranchRoutes = ours.BranchRoutes,
            CustomBranchSectionFirstRowIds = ours.CustomBranchSectionFirstRowIds,
            Sections = outputSections
        };

        return new StoryMergeOutcome(
            conflicts.Count == 0,
            JsonSerializer.Serialize(merged, WriteOptions),
            conflicts,
            applied);
    }

    private static StoryDocumentLineFile MergeLine(
        StoryDocumentLineFile? baseLine,
        StoryDocumentLineFile ours,
        StoryDocumentLineFile theirs,
        List<string> conflicts,
        ref int applied)
    {
        var merged = new StoryDocumentLineFile { StableId = ours.StableId };

        var cellKeys = new HashSet<string>(ours.Cells.Keys, StringComparer.Ordinal);
        cellKeys.UnionWith(theirs.Cells.Keys);
        if (baseLine is not null)
        {
            cellKeys.UnionWith(baseLine.Cells.Keys);
        }

        foreach (var key in cellKeys)
        {
            var baseValue = GetValue(baseLine?.Cells, key);
            var ourValue = GetValue(ours.Cells, key);
            var theirValue = GetValue(theirs.Cells, key);

            string? value;
            if (string.Equals(ourValue, theirValue, StringComparison.Ordinal))
            {
                value = ourValue;
            }
            else if (string.Equals(ourValue, baseValue, StringComparison.Ordinal))
            {
                value = theirValue;
                applied++;
            }
            else if (string.Equals(theirValue, baseValue, StringComparison.Ordinal))
            {
                value = ourValue;
            }
            else
            {
                conflicts.Add($"{ours.StableId} / {key}");
                value = ourValue;
            }

            if (value is not null)
            {
                merged.Cells[key] = value;
            }
        }

        var assetKeys = new HashSet<string>(ours.AssetIdentities.Keys, StringComparer.Ordinal);
        assetKeys.UnionWith(theirs.AssetIdentities.Keys);
        if (baseLine is not null)
        {
            assetKeys.UnionWith(baseLine.AssetIdentities.Keys);
        }

        foreach (var key in assetKeys)
        {
            var baseValue = GetValue(baseLine?.AssetIdentities, key);
            var ourValue = GetValue(ours.AssetIdentities, key);
            var theirValue = GetValue(theirs.AssetIdentities, key);

            string? value;
            if (string.Equals(ourValue, theirValue, StringComparison.Ordinal))
            {
                value = ourValue;
            }
            else if (string.Equals(ourValue, baseValue, StringComparison.Ordinal))
            {
                value = theirValue;
                applied++;
            }
            else if (string.Equals(theirValue, baseValue, StringComparison.Ordinal))
            {
                value = ourValue;
            }
            else
            {
                conflicts.Add($"{ours.StableId} / 素材 {key}");
                value = ourValue;
            }

            if (value is not null)
            {
                merged.AssetIdentities[key] = value;
            }
        }

        return merged;
    }

    private static Dictionary<string, StoryDocumentLineFile> Flatten(StoryDocumentFile document)
    {
        var result = new Dictionary<string, StoryDocumentLineFile>(StringComparer.Ordinal);
        foreach (var section in document.Sections)
        {
            foreach (var line in section.Lines)
            {
                if (!string.IsNullOrWhiteSpace(line.StableId))
                {
                    result[line.StableId] = line;
                }
            }
        }

        return result;
    }

    private static int FindSectionNumber(StoryDocumentFile document, string stableId)
    {
        foreach (var section in document.Sections)
        {
            if (section.Lines.Any(line => string.Equals(line.StableId, stableId, StringComparison.Ordinal)))
            {
                return section.Number;
            }
        }

        return 0;
    }

    private static bool LinesEqual(StoryDocumentLineFile left, StoryDocumentLineFile right)
    {
        return DictionariesEqual(left.Cells, right.Cells)
            && DictionariesEqual(left.AssetIdentities, right.AssetIdentities);
    }

    private static bool DictionariesEqual(
        Dictionary<string, string> left,
        Dictionary<string, string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var other)
                || !string.Equals(value, other, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string? GetValue(Dictionary<string, string>? values, string key)
    {
        return values is not null && values.TryGetValue(key, out var value) ? value : null;
    }
}
