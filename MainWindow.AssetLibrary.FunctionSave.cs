using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.FileSystemUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private async Task<bool> SaveFunctionEntryAsync(FunctionEntry updated)
    {
        if (_currentAssetLibrary is not { } library)
        {
            return false;
        }

        var indicator = updated.Indicator.Trim();
        var name = updated.Name.Trim();

        // 新建时必须先给主函数代号：它要写进剧情 CSV。名称留空时以代号保存，
        // 与读取端的显示规则一致。
        if (_isCreatingFunction && string.IsNullOrWhiteSpace(indicator))
        {
            var draft = updated with
            {
                Name = name,
                Indicator = indicator,
                Description = updated.Description?.Trim() ?? string.Empty
            };
            _currentFunctionEntry = draft;
            RenderFunctionDetail(draft);
            return true;
        }

        if (string.IsNullOrWhiteSpace(indicator))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "主函数代号不能为空", "先填代号再保存。");
            return false;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            // 名称留空 → 用代号顶上（读取那边也是这么显示的），不再拦着不让建。
            name = indicator;
        }

        // 取值是章节/小节专用格式的三个内置类型不使用“主代号_分支”拼值，
        // 默认代号本身就带下划线（IntoChapter_{章节}）；下划线限制对它们没有意义。
        var underscoreAllowed =
            StoryFunctionService.IsChoiceFunctionTemplate(updated) ||
            StoryFunctionService.IsChapterJumpFunctionTemplate(updated) ||
            StoryFunctionService.IsSegmentJumpFunctionTemplate(updated);
        if (indicator.Contains('/') ||
            indicator.Any(char.IsWhiteSpace) ||
            (!underscoreAllowed && indicator.Contains('_')))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "主函数代号不合法",
                underscoreAllowed
                    ? "代号里不要有斜杠或空格。"
                    : "代号里不要有下划线、斜杠或空格。");
            return false;
        }

        var branchCodes = updated.Branches.Select(branch => branch.Code).ToList();
        if (branchCodes.Any(code => string.IsNullOrWhiteSpace(code) ||
                                    code.Contains('/') ||
                                    code.Any(char.IsWhiteSpace)) ||
            branchCodes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != branchCodes.Count)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "分支代号不合法", "分支代号不能为空、不能带斜杠/空格，也不能重复。");
            return false;
        }

        // 运镜的 B 收尾是「反向播放」的标记（CM_M1c1B），分支本身不能叫这个名字，
        // 否则值会有两种读法。老数据里已经存在的 *B 分支先保留，
        // 不因为改备注/改主代号就把整张卡拦在保存外面。
        var previousBranchCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!_isCreatingFunction && _currentFunctionEntry is { } previousEntry)
        {
            foreach (var branch in previousEntry.Branches)
            {
                previousBranchCodes.Add(branch.Code);
            }
        }

        if (StoryFunctionService.IsCameraFunctionTemplate(updated) &&
            branchCodes.Any(code =>
                code.Length > 0 &&
                (code[^1] is 'B' or 'b') &&
                !previousBranchCodes.Contains(code)))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "运镜分支不能以 B 结尾",
                "B 是「反向播放」的标记（M1c1B），分支代号不能用它收尾。");
            return false;
        }

        // 背景切换模式的取值由引擎按 0 / 1 / 2 解析（BGLerpMode_n）。分支代号可以改备注，
        // 但不能改成别的数字/文本，否则写进 Custom 的值工具自己认不出来。
        // 和运镜一样，老数据里已经存在的非标准分支先允许其保留，只拦新增/改成的非法代号。
        if (StoryFunctionService.IsBackgroundTransitionFunctionTemplate(updated) &&
            branchCodes.Any(code =>
                !previousBranchCodes.Contains(code) &&
                code.Trim() != "0" &&
                code.Trim() != "1" &&
                code.Trim() != "2"))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "转场分支代号不合法",
                "背景切换模式的分支代号只能是 0、1、2；要改显示文字请编辑备注。");
            return false;
        }

        var functions = StoryFunctionService.ReadFunctions(library, _jsonOptions);
        if (functions.Any(function =>
                !string.Equals(function.Id, updated.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(function.Indicator, indicator, StringComparison.OrdinalIgnoreCase)))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "主函数已存在", indicator);
            return false;
        }

        var exclusiveSemanticKey = StoryFunctionService.GetExclusiveSemanticKey(updated);
        FunctionEntry? semanticConflict = null;
        if (exclusiveSemanticKey is not null)
        {
            semanticConflict = functions.FirstOrDefault(function =>
                !string.Equals(function.Id, updated.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    StoryFunctionService.GetExclusiveSemanticKey(function),
                    exclusiveSemanticKey,
                    StringComparison.Ordinal));
        }

        if (semanticConflict is not null)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "同类函数已存在",
                $"{semanticConflict.Name}（{semanticConflict.Indicator}）已经负责这类行为；同一类只允许一张函数卡。");
            return false;
        }

        // 文件名会把 Windows 不允许的字符去掉、代号截到 40 字、Id 只取前 8 位。
        // 光比 Indicator 挡不住“VFX:ON → VFXON”这种清洗后撞到另一张卡的情况。
        var targetPath = StoryFunctionService.GetFunctionFilePath(
            library,
            updated with { Indicator = indicator });
        var conflictingFunction = functions.FirstOrDefault(function =>
            !string.Equals(function.Id, updated.Id, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(
                StoryFunctionService.GetFunctionFilePath(library, function),
                targetPath,
                StringComparison.OrdinalIgnoreCase));
        if (conflictingFunction is not null)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "函数文件重名",
                $"代号 “{indicator}” 保存后会与 “{conflictingFunction.Name}（{conflictingFunction.Indicator}）” 使用同一个 JSON 文件名，请换一个代号。");
            return false;
        }

        // 改名迁移：主代号或分支代号变了，就把所有章节里写死的旧取值一起改掉
        // 采用手动迁移，不保留旧写法的兼容路径。
        // 先只读收集成"计划"，确认后再写盘 —— 取消时一个字都不动。
        var previous = _currentFunctionEntry;
        var previousIndicator = previous?.Indicator?.Trim() ?? string.Empty;
        var indicatorChanged = !_isCreatingFunction &&
            previous is not null &&
            !string.IsNullOrWhiteSpace(previousIndicator) &&
            !string.Equals(previousIndicator, indicator, StringComparison.OrdinalIgnoreCase);
        // 选项 / 章节跳转 / 小节跳转的值由章节号或固定前缀决定，根本不含主代号；
        // 改它们的代号不该去扫剧情（尤其不能把 IntoChapter_X 当成“旧前缀_分支”改写）。
        var indicatorIsValuePrefix = StoryFunctionService.ResolveKind(updated) is not (
            FunctionKind.Choice or FunctionKind.ChapterJump or FunctionKind.SegmentJump);
        var indicatorMigrationNeeded = indicatorChanged && indicatorIsValuePrefix;
        var branchRename = !indicatorChanged && !_isCreatingFunction && previous is not null
            ? TryDetectBranchRename(previous.Branches, updated.Branches)
            : null;
        var includeReverseSuffix = StoryFunctionService.IsCameraFunctionTemplate(updated) &&
            branchRename is { } cameraRename &&
            !updated.Branches.Any(branch =>
                string.Equals(branch.Code, $"{cameraRename.OldCode}B", StringComparison.OrdinalIgnoreCase));

        StoryFunctionRenamePlan? renamePlan = null;
        var pairedVfxRenames = BuildPairedVfxBranchRenames(functions, updated, branchRename);
        if (indicatorMigrationNeeded || branchRename is not null)
        {
            var project = _currentProject;
            if (project is null)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "没有打开项目",
                    "改名要同步改写章节里的取值，但当前没有打开项目，所以没有剧情可改。");
            }
            else
            {
                // 改名计划直接读章节 JSON；先把剧情保存队列落完，避免拿到旧快照，
                // 也避免稍后一个排队的旧快照写回来把迁移结果覆盖。
                try
                {
                    await _storySaveCoordinator.FlushAsync();
                }
                catch (Exception ex)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        "剧情保存失败",
                        "改名要同步改写章节，当前剧情修改还没有保存成功，已取消。",
                        ex,
                        "函数改名迁移前保存剧情失败。");
                    return false;
                }

                if (_currentAssetLibrary is null ||
                    !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
                    !ReferenceEquals(_currentFunctionEntry, previous))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Informational,
                        "已离开函数详情",
                        "这次保存已取消。");
                    return false;
                }

                // 章节文件可能较多，扫描放后台，确认框出来之前界面不至于卡住。
                renamePlan = await Task.Run(() => BuildFunctionRenamePlan(
                    project,
                    previousIndicator,
                    indicator,
                    branchRename,
                    // 运镜的分支改名要把反向值（_M1c1B）一起搬。
                    includeReverseSuffix,
                    additionalExactRenames: pairedVfxRenames));
                if (_currentAssetLibrary is null ||
                    !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
                    !ReferenceEquals(_currentFunctionEntry, previous))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Informational,
                        "已离开函数详情",
                        "这次保存已取消。");
                    return false;
                }

                if (renamePlan is { Changed: true })
                {
                    var summary = branchRename is { } rename
                        ? $"分支代号 {rename.OldCode} → {rename.NewCode}"
                        : $"主函数代号 {previousIndicator} → {indicator}";
                    var pairedNote = pairedVfxRenames is { Count: > 0 }
                        ? $"\n关联的「关闭指定特效」取值也会同步：{pairedVfxRenames[0].OldValue} → {pairedVfxRenames[0].NewValue}。"
                        : string.Empty;
                    var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                        "修改代号",
                        $"{summary}。\n\n会把所有章节里对应的取值一起改掉：" +
                        $"{renamePlan.ChangedChapterCount} 个章节、{renamePlan.ChangedRowCount} 句。\n旧写法不会保留。" +
                        pairedNote,
                        "确定修改",
                        "取消"));
                    if (!confirmed)
                    {
                        return false;
                    }
                }
            }
        }

        var requestedType = FunctionTypeIds.Resolve(updated);
        var kind = StoryFunctionService.ResolveKind(updated with
        {
            Type = requestedType,
            Kind = FunctionKind.Auto
        });
        // Type 是函数的稳定身份（例如显示道具 / 运镜即使改了主代号也还是同一种行为），
        // 只有通用函数才需要按 Kind 重新推断一次。
        var type = requestedType == FunctionTypeIds.Generic
            ? FunctionTypeIds.FromKind(kind, updated)
            : requestedType;
        var normalized = updated with
        {
            Indicator = indicator,
            Name = name,
            Description = updated.Description?.Trim() ?? string.Empty,
            Type = type,
            Kind = kind,
            BranchMode = StoryFunctionService.ToBranchMode(kind),
            // 分支顺序由代号决定（归一化读回来也会这么排）；这里先排好，
            // 保存后详情页的显示顺序和重新打开时一致，不会"存一次跳一下"。
            Branches = updated.Branches
                .OrderBy(branch => branch.Code, NaturalSortComparer.Instance)
                .ToList()
        };

        try
        {
            StoryFunctionService.WriteFunction(library, normalized, _jsonOptions);
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "保存函数失败",
                "函数文件没有改动，错误详情已写入 Log。",
                error,
                $"保存函数失败：{normalized.Name}（{normalized.Indicator}）");
            return false;
        }

        Exception? migrationError = null;
        if (renamePlan is { Changed: true })
        {
            try
            {
                ApplyFunctionRenamePlan(renamePlan, branchRename is not null ? "分支改名" : "主代号改名");
            }
            catch (Exception error)
            {
                migrationError = error;
            }
        }

        _currentFunctionEntry = normalized;
        if (_isCreatingFunction)
        {
            _isCreatingFunction = false;
            UpdateFunctionLayerEntry(normalized.Id);
        }

        TouchAssetLibraryLastEditedAt(library);
        // 新建/改名之后文件名会变（<代号>__<Id前8>.json）：路径栏跟着更新，
        // 否则「在资源管理器里打开」还停在上一个名字上。底层卡片不在这里重铺：
        // 详情页还盖着它，返回分类时 ReplayAssetLayerAsync 会统一重铺。
        SetAssetLibraryPath(StoryFunctionService.GetFunctionFilePath(library, normalized));

        RenderFunctionDetail(normalized);
        RequestDelayedRefresh();
        if (migrationError is not null)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "函数已保存，但剧情取值未完全迁移",
                "函数文件已经是新代号；章节里可能还有旧取值，详情已写入 Log。",
                migrationError,
                $"函数已保存，但改名迁移失败：{normalized.Name}（{normalized.Indicator}）");
        }

        AppendLog(LogKind.Info, $"函数已保存：{normalized.Name}（{normalized.Indicator}）");
        return true;
    }

    /// <summary>
    /// 关闭指定特效的分支表跟着开启指定特效同步（VFXON↔VFXOFF），
    /// 所以 VFXON 分支改名时，剧情里用 VFXOFF 写的对应取值也要一起迁移。
    /// </summary>
    private static List<(string OldValue, string NewValue)>? BuildPairedVfxBranchRenames(
        IReadOnlyList<FunctionEntry> functions,
        FunctionEntry updated,
        (string OldCode, string NewCode)? branchRename)
    {
        if (branchRename is not { } rename ||
            !StoryFunctionService.IsVfxOnFunctionTemplate(updated))
        {
            return null;
        }

        var offFunction = functions.FirstOrDefault(StoryFunctionService.IsVfxOffFunctionTemplate);
        if (offFunction is null)
        {
            return null;
        }

        var indicator = offFunction.Indicator.Trim();
        return
        [
            ($"{indicator}_{rename.OldCode}", $"{indicator}_{rename.NewCode}")
        ];
    }

    /// <summary>
    /// 改名要改哪些章节、哪些句：只读收集，不落盘。分支改名时只换"完全等于 <c>旧代号_旧分支</c>"的那个取值。
    /// </summary>
    private StoryFunctionRenamePlan BuildFunctionRenamePlan(
        ProjectInfo project,
        string oldIndicator,
        string newIndicator,
        (string OldCode, string NewCode)? branchRename,
        bool includeReverseSuffix = false,
        IReadOnlyList<(string OldValue, string NewValue)>? additionalExactRenames = null)
    {
        var chapters = _projectWorkspaceService.GetChapters(project);
        return branchRename is { } rename
            ? StoryFunctionValueMigrationService.PlanExactValueRename(
                chapters,
                _storyDocumentRepository,
                $"{oldIndicator}_{rename.OldCode}",
                $"{newIndicator}_{rename.NewCode}",
                includeReverseSuffix,
                additionalExactRenames)
            : StoryFunctionValueMigrationService.PlanIndicatorRename(
                chapters,
                _storyDocumentRepository,
                oldIndicator,
                newIndicator);
    }

    /// <summary>落盘改名计划：章节文档 + CSV 一起写，编辑器正开着这一章就重载。</summary>
    private void ApplyFunctionRenamePlan(StoryFunctionRenamePlan plan, string description)
    {
        StoryFunctionValueMigrationService.Apply(plan, _storyDocumentRepository);
        foreach (var (chapter, _, _) in plan.Chapters)
        {
            _storyCsvExporter.ExportChapter(chapter);
        }

        if (_currentStoryChapter is not null &&
            plan.Chapters.Any(item =>
                string.Equals(item.Chapter.Path, _currentStoryChapter.Path, StringComparison.OrdinalIgnoreCase)))
        {
            LoadStoryDocument(_currentStoryChapter);
            SynchronizeStorySectionState();
        }

        InvalidateStoryPersistentStateCache();
        AppendLog(
            LogKind.User,
            $"函数{description}：已同步 {plan.ChangedChapterCount} 个章节、{plan.ChangedRowCount} 句里的取值。");
    }

    /// <summary>
    /// 一次保存里"旧分支少了一个、新分支多了一个"就当成改名（编辑分支走的就是这条路）。
    /// 只是改备注、加分支、删分支都不会命中。
    /// </summary>
    private static (string OldCode, string NewCode)? TryDetectBranchRename(
        IReadOnlyList<FunctionBranch> previous,
        IReadOnlyList<FunctionBranch> current)
    {
        var removed = previous
            .Where(item => !current.Any(candidate =>
                string.Equals(candidate.Code, item.Code, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var added = current
            .Where(item => !previous.Any(candidate =>
                string.Equals(candidate.Code, item.Code, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        return removed.Count == 1 && added.Count == 1
            ? (removed[0].Code, added[0].Code)
            : null;
    }

    private void UpdateFunctionLayerEntry(string functionId)
    {
        for (var index = _assetLayerStack.Count - 1; index >= 0; index--)
        {
            if (_assetLayerStack[index].Kind == AssetLibraryLayerKind.FunctionDetail)
            {
                _assetLayerStack[index] = _assetLayerStack[index] with
                {
                    FunctionId = functionId,
                    IsNewFunction = false
                };
                // 运行时的层栈改完要写回项目记忆，否则新建函数保存后重启仍会按旧的空 Id 截断。
                RememberAssetLayerStack();
                break;
            }
        }
    }

    /// <summary>写盘、记日志和时间。列表和详情两条删除入口共用；失败时返回 false，界面怎么退场由调用方决定。</summary>
    private bool DeleteFunctionEntry(FunctionEntry function)
    {
        if (_currentAssetLibrary is null)
        {
            return false;
        }

        try
        {
            var functions = StoryFunctionService.ReadFunctions(_currentAssetLibrary, _jsonOptions)
                .Where(entry => !string.Equals(entry.Id, function.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            StoryFunctionService.WriteFunctions(_currentAssetLibrary, functions, _jsonOptions);
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "删除函数失败",
                "函数文件未全部写入，请检查函数目录；错误详情已写入 Log。",
                error,
                $"删除函数失败：{function.Name}（{function.Indicator}）");
            return false;
        }

        AppendLog(LogKind.User, $"删除函数：{function.Name}（{function.Indicator}）");
        TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
        return true;
    }
}
