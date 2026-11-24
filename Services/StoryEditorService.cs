using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

internal sealed class StoryEditorService
{
    private readonly StoryCsvService _storyCsvService;

    public StoryEditorService(StoryCsvService storyCsvService)
    {
        _storyCsvService = storyCsvService;
    }

    public List<int> GetSectionsInRowOrder(IReadOnlyList<StoryRow> rows, IReadOnlyDictionary<string, int> rowSections)
    {
        var sections = new List<int>();
        var previousSection = 1;
        foreach (var row in rows)
        {
            var rowName = row.Get("Name");
            if (rowSections.TryGetValue(rowName, out var section))
            {
                previousSection = Math.Max(1, section);
            }

            sections.Add(previousSection);
        }

        return sections;
    }

    public void ApplySectionsInRowOrder(IReadOnlyList<StoryRow> rows, Dictionary<string, int> rowSections, IReadOnlyList<int> sections)
    {
        rowSections.Clear();
        for (var i = 0; i < rows.Count; i++)
        {
            var section = i < sections.Count ? sections[i] : 1;
            rowSections[rows[i].Get("Name")] = Math.Max(1, section);
        }
    }

    public void RenameRowsInOrder(IList<StoryRow> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Set("Name", StoryCsvService.CreateRowName(i));
        }
    }

    public StoryRowsEditResult MoveNext(
        IList<StoryRow> rows,
        Dictionary<string, int> rowSections,
        int currentRowIndex)
    {
        if (rows.Count == 0)
        {
            return new StoryRowsEditResult(0, false, []);
        }

        currentRowIndex = Math.Clamp(currentRowIndex, 0, rows.Count - 1);
        return new StoryRowsEditResult(Math.Min(currentRowIndex + 1, rows.Count - 1), false, []);
    }

    public StoryRowsEditResult InsertAtCurrent(
        IList<StoryRow> rows,
        Dictionary<string, int> rowSections,
        int currentRowIndex)
    {
        return InsertRelativeToCurrent(rows, rowSections, currentRowIndex, insertAfter: false);
    }

    public StoryRowsEditResult InsertAfterCurrent(
        IList<StoryRow> rows,
        Dictionary<string, int> rowSections,
        int currentRowIndex)
    {
        return InsertRelativeToCurrent(rows, rowSections, currentRowIndex, insertAfter: true);
    }

    private StoryRowsEditResult InsertRelativeToCurrent(
        IList<StoryRow> rows,
        Dictionary<string, int> rowSections,
        int currentRowIndex,
        bool insertAfter)
    {
        if (rows.Count == 0)
        {
            return new StoryRowsEditResult(0, false, []);
        }

        currentRowIndex = Math.Clamp(currentRowIndex, 0, rows.Count - 1);
        var sections = GetSectionsInRowOrder(rows.ToList(), rowSections);
        var copiedSection = currentRowIndex < sections.Count ? sections[currentRowIndex] : 1;
        var insertedRow = rows[currentRowIndex].Clone();
        insertedRow.StableId = StoryRow.CreateStableId();
        insertedRow.Set("Tesxt", string.Empty);
        insertedRow.Set("Custom", string.Empty);
        var insertIndex = currentRowIndex + (insertAfter ? 1 : 0);
        rows.Insert(insertIndex, insertedRow);
        sections.Insert(insertIndex, copiedSection);
        RenameRowsInOrder(rows);
        ApplySectionsInRowOrder(rows.ToList(), rowSections, sections);
        return new StoryRowsEditResult(insertIndex, true, []);
    }

    public bool NormalizeContiguousSections(
        IList<StoryRow> rows,
        Dictionary<string, int> rowSections)
    {
        if (rows.Count == 0)
        {
            rowSections.Clear();
            return false;
        }

        var rawSections = GetSectionsInRowOrder(rows.ToList(), rowSections);
        var normalizedSections = new List<int>(rawSections.Count);
        var nextSection = 1;
        var previousRawSection = rawSections[0];
        for (var index = 0; index < rawSections.Count; index++)
        {
            if (index > 0 && rawSections[index] != previousRawSection)
            {
                nextSection++;
                previousRawSection = rawSections[index];
            }

            normalizedSections.Add(nextSection);
        }

        var changed = !rawSections.SequenceEqual(normalizedSections);
        ApplySectionsInRowOrder(rows.ToList(), rowSections, normalizedSections);
        return changed;
    }

    public bool CanSplitSectionAtCurrent(
        IReadOnlyList<StoryRow> rows,
        IReadOnlyDictionary<string, int> rowSections,
        int currentRowIndex)
    {
        if (currentRowIndex <= 0 || currentRowIndex >= rows.Count)
        {
            return false;
        }

        var sections = GetSectionsInRowOrder(rows, rowSections);
        return sections[currentRowIndex - 1] == sections[currentRowIndex];
    }

    /// <summary>
    /// 「从当前句拆分新小节」的**完整规则**：加小节边界 → 算出新小节号 → Choice 函数名跟着迁移。
    ///
    /// 顺序不能换：迁移是按"当前行所在小节"算目标前缀的，先迁移再拆会让所有 Choice 少一格。
    /// 这一串原来写在窗口分部里，拆成 Service 之后调用方只有一条路，漏掉迁移那个坑就没了。
    /// </summary>
    public StorySectionSplitResult SplitSectionAtCurrentWithMigration(
        StoryDocument document,
        int currentRowIndex,
        string? chapterCode,
        string? projectCode)
    {
        var currentSection = GetSectionAtRowIndex(document, currentRowIndex);
        if (!CanSplitSectionAtCurrent(document.Rows, document.RowSections, currentRowIndex))
        {
            return new StorySectionSplitResult(false, currentSection, null);
        }

        SplitSectionAtCurrent(document.Rows, document.RowSections, currentRowIndex);
        var newSection = GetSectionAtRowIndex(document, currentRowIndex);
        var migration = StoryChoiceFunctionService.NormalizeChoiceFunctionPrefixes(
            document,
            chapterCode,
            projectCode);
        return new StorySectionSplitResult(true, newSection, migration.MigratedChoiceNotes);
    }

    public bool SplitSectionAtCurrent(
        IList<StoryRow> rows,
        Dictionary<string, int> rowSections,
        int currentRowIndex)
    {
        if (!CanSplitSectionAtCurrent(rows.ToList(), rowSections, currentRowIndex))
        {
            return false;
        }

        var sections = GetSectionsInRowOrder(rows.ToList(), rowSections);
        for (var index = currentRowIndex; index < sections.Count; index++)
        {
            sections[index] = sections[index] + 1;
        }

        ApplySectionsInRowOrder(rows.ToList(), rowSections, sections);
        return true;
    }

    /// <summary>当前小节能不能和**前面**那一节合并（当前句已经在第一个小节里就不能）。</summary>
    public bool CanMergeSectionWithPrevious(
        IReadOnlyList<StoryRow> rows,
        IReadOnlyDictionary<string, int> rowSections,
        int currentRowIndex)
    {
        return FindMergeBoundaryIndex(rows, rowSections, currentRowIndex, mergeWithPrevious: true) > 0;
    }

    /// <summary>当前小节能不能和**后面**那一节合并（当前句已经在最后一个小节里就不能）。</summary>
    public bool CanMergeSectionWithNext(
        IReadOnlyList<StoryRow> rows,
        IReadOnlyDictionary<string, int> rowSections,
        int currentRowIndex)
    {
        return FindMergeBoundaryIndex(rows, rowSections, currentRowIndex, mergeWithPrevious: false) > 0;
    }

    /// <summary>
    /// 把当前小节并进**前面**那一节。
    ///
    /// 合并和拆分是**互为逆操作**的一对（见 <see cref="SplitSectionAtCurrent"/>）：
    ///   - 拆分 = 在某一行**加**一条小节边界（从那一行起，所有小节号 +1）；
    ///   - 合并 = **去掉**一条小节边界（从那条边界起，所有小节号 -1）。
    /// 所以两个方向只差"去掉哪条边界"这一个判断，实现共用一套。
    ///
    /// 行本身**一条都不动** —— 小节号只是给连续行块编的序号，
    /// 去掉一条边界之后剩下的号天然还是连续的，不用再补。
    /// </summary>
    public bool MergeSectionWithPrevious(
        IList<StoryRow> rows,
        Dictionary<string, int> rowSections,
        int currentRowIndex)
    {
        return MergeSectionBoundary(rows, rowSections, currentRowIndex, mergeWithPrevious: true);
    }

    /// <summary>把**后面**那一节并进当前小节。</summary>
    public bool MergeSectionWithNext(
        IList<StoryRow> rows,
        Dictionary<string, int> rowSections,
        int currentRowIndex)
    {
        return MergeSectionBoundary(rows, rowSections, currentRowIndex, mergeWithPrevious: false);
    }

    /// <summary>
    /// 「向前合并小节」的完整规则：合并边界 → 保留「自定义跳转逻辑」标记 → Choice 函数名迁移。
    ///
    /// ⚠️ **这里修掉了一个真 bug**：原来窗口分部里写的是
    /// <c>if (SynchronizeStorySectionState()) NormalizeStoryChoiceFunctionPrefixes(...)</c>，
    /// 而合并之后剩下的小节号天然连续，`NormalizeContiguousSections` 判的又是
    /// "归一后的序列和原序列不同" —— 于是它永远返回 false，迁移那一支**从来没执行过**。
    /// 表现是合完小节，原来第 2 节起的 Choice 函数名还带着旧的小节号：
    /// 「编辑选项」按钮认不出它，同步时 AllRoad 也会按错的小节生成跳转。
    /// 现在改成合并成功就迁移（迁移自己会跳过已经正确的名字，不会白改）。
    /// </summary>
    public StorySectionMergeResult MergeSectionWithPreviousWithMigration(
        StoryDocument document,
        int currentRowIndex,
        string? chapterCode,
        string? projectCode)
    {
        return MergeSectionWithMigration(document, currentRowIndex, mergeWithPrevious: true, chapterCode, projectCode);
    }

    /// <summary>「向后合并小节」的完整规则，见 <see cref="MergeSectionWithPreviousWithMigration"/>。</summary>
    public StorySectionMergeResult MergeSectionWithNextWithMigration(
        StoryDocument document,
        int currentRowIndex,
        string? chapterCode,
        string? projectCode)
    {
        return MergeSectionWithMigration(document, currentRowIndex, mergeWithPrevious: false, chapterCode, projectCode);
    }

    private StorySectionMergeResult MergeSectionWithMigration(
        StoryDocument document,
        int currentRowIndex,
        bool mergeWithPrevious,
        string? chapterCode,
        string? projectCode)
    {
        var currentSection = GetSectionAtRowIndex(document, currentRowIndex);
        var canMerge = mergeWithPrevious
            ? CanMergeSectionWithPrevious(document.Rows, document.RowSections, currentRowIndex)
            : CanMergeSectionWithNext(document.Rows, document.RowSections, currentRowIndex);
        if (!canMerge)
        {
            return new StorySectionMergeResult(false, currentSection, null, false);
        }

        // 合并后留下的是**前面**那一节的号（边界之后整体 -1）。
        var precedingSection = mergeWithPrevious ? currentSection - 1 : currentSection;
        var followingSection = mergeWithPrevious ? currentSection : currentSection + 1;
        // 「自定义跳转逻辑」标记存的是小节第一行的 StableId；两节里只要有一节标着，
        // 合并后就继续标着 —— 否则合并会把手工维护的 AllRoad 变成"下次同步自动重建"，而且不报错。
        var keepCustomBranchLogic =
            StoryBranchService.IsCustomBranchSection(document, precedingSection) ||
            StoryBranchService.IsCustomBranchSection(document, followingSection);

        var merged = mergeWithPrevious
            ? MergeSectionWithPrevious(document.Rows, document.RowSections, currentRowIndex)
            : MergeSectionWithNext(document.Rows, document.RowSections, currentRowIndex);
        if (!merged)
        {
            return new StorySectionMergeResult(false, currentSection, null, false);
        }

        if (keepCustomBranchLogic)
        {
            StoryBranchService.SetCustomBranchSection(document, precedingSection, true);
        }

        NormalizeContiguousSections(document.Rows, document.RowSections);
        var migration = StoryChoiceFunctionService.NormalizeChoiceFunctionPrefixes(
            document,
            chapterCode,
            projectCode);
        return new StorySectionMergeResult(
            true,
            precedingSection,
            migration.MigratedChoiceNotes,
            keepCustomBranchLogic);
    }

    private static int GetSectionAtRowIndex(StoryDocument document, int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= document.Rows.Count)
        {
            return 1;
        }

        var rowName = document.Rows[rowIndex].Get("Name");
        return document.RowSections.TryGetValue(rowName, out var section)
            ? Math.Max(1, section)
            : 1;
    }

    private bool MergeSectionBoundary(
        IList<StoryRow> rows,
        Dictionary<string, int> rowSections,
        int currentRowIndex,
        bool mergeWithPrevious)
    {
        var readOnlyRows = rows as IReadOnlyList<StoryRow> ?? rows.ToList();
        var boundaryIndex = FindMergeBoundaryIndex(readOnlyRows, rowSections, currentRowIndex, mergeWithPrevious);
        if (boundaryIndex <= 0)
        {
            return false;
        }

        var sections = GetSectionsInRowOrder(readOnlyRows, rowSections);
        for (var index = boundaryIndex; index < sections.Count; index++)
        {
            sections[index] = Math.Max(1, sections[index] - 1);
        }

        ApplySectionsInRowOrder(readOnlyRows, rowSections, sections);
        return true;
    }

    /// <summary>
    /// 要**去掉**的那条小节边界落在第几行（-1 = 没有可合并的边界）。
    ///
    /// 向前合并去掉的是「当前小节的开头」，向后合并去掉的是「下一小节的开头」——
    /// 两条边界的共同点是"从这一行起，小节号都要减 1"。
    /// 当前小节本来就从第 0 行开始的那一档算作没有边界：前面没有东西可并。
    /// </summary>
    private int FindMergeBoundaryIndex(
        IReadOnlyList<StoryRow> rows,
        IReadOnlyDictionary<string, int> rowSections,
        int currentRowIndex,
        bool mergeWithPrevious)
    {
        if (rows.Count == 0)
        {
            return -1;
        }

        currentRowIndex = Math.Clamp(currentRowIndex, 0, rows.Count - 1);
        var sections = GetSectionsInRowOrder(rows, rowSections);
        var currentSection = sections[currentRowIndex];
        if (mergeWithPrevious)
        {
            // 往前走到小节号变化的那一行的下一行 = 当前小节的第一行。
            var firstRowIndex = currentRowIndex;
            while (firstRowIndex > 0 && sections[firstRowIndex - 1] == currentSection)
            {
                firstRowIndex--;
            }

            return firstRowIndex > 0 ? firstRowIndex : -1;
        }

        // 往后找到第一个小节号不同的行 = 下一小节的第一行（小节是连续块，中间不会夹别的）。
        for (var index = currentRowIndex + 1; index < sections.Count; index++)
        {
            if (sections[index] != currentSection)
            {
                return index;
            }
        }

        return -1;
    }

    public StoryRowsEditResult DeleteCurrent(
        IList<StoryRow> rows,
        Dictionary<string, int> rowSections,
        int currentRowIndex,
        IReadOnlyList<string> removedChoiceValues)
    {
        if (rows.Count == 0)
        {
            return new StoryRowsEditResult(0, false, removedChoiceValues);
        }

        currentRowIndex = Math.Clamp(currentRowIndex, 0, rows.Count - 1);
        var sections = GetSectionsInRowOrder(rows.ToList(), rowSections);
        if (rows.Count == 1)
        {
            rows[0] = _storyCsvService.CreateDefaultRow();
            rowSections.Clear();
            ApplySectionsInRowOrder(rows.ToList(), rowSections, [1]);
            return new StoryRowsEditResult(0, true, removedChoiceValues);
        }

        rowSections.Remove(rows[currentRowIndex].Get("Name"));
        if (currentRowIndex < sections.Count)
        {
            sections.RemoveAt(currentRowIndex);
        }

        rows.RemoveAt(currentRowIndex);
        RenameRowsInOrder(rows);
        var nextIndex = Math.Min(currentRowIndex, rows.Count - 1);
        ApplySectionsInRowOrder(rows.ToList(), rowSections, sections);
        return new StoryRowsEditResult(nextIndex, true, removedChoiceValues);
    }

    /// <summary>
    /// 删除当前句，并把四件连带的事一次做完 —— **每一步的顺序都是硬约束**：
    ///   ① 小节锚点顺延（选项目标 / 「自定义跳转逻辑」标记存的都是行 StableId，行没了引用就悬空）；
    ///   ② 剪掉被删句子上再没人用的选项备注（要赶在 ④ 之前：迁移认的是**迁移前**那套函数名）；
    ///   ③ 补小节号空洞（删掉"只有一句的小节"会留下 1,2,4 这种号）；
    ///   ④ 小节号真变了就迁移嵌在 Choice 函数名里的号（<c>WHK-M6-06-Choice3</c>）。
    ///
    /// 这一串原来整段写在窗口分部里，挪一个顺序就会留下悬空锚点或错位的选项名，
    /// 而症状离原因很远（要到下次同步、或者点选项编辑器时才看得出来）。
    /// 收进 Service 之后调用方只有一条路。
    /// </summary>
    public StoryRowDeleteResult DeleteCurrentRowWithRepair(
        StoryDocument document,
        int currentRowIndex,
        string? chapterCode,
        string? projectCode)
    {
        var currentSection = GetSectionAtRowIndex(document, currentRowIndex);
        var choicePrefix = string.IsNullOrWhiteSpace(chapterCode)
            ? null
            : StoryFunctionService.BuildChapterSectionChoicePrefix(chapterCode, currentSection, projectCode);
        List<string> removedChoices = [];
        if (choicePrefix is not null && document.Rows.Count > 0)
        {
            removedChoices = StoryChoiceFunctionService.GetChoiceFunctionValues(
                document.Rows[Math.Clamp(currentRowIndex, 0, document.Rows.Count - 1)].Get("Custom"),
                choicePrefix);
        }

        // 这一句可能是某个小节的锚点（小节第一句）。删之前先把身份记下来 ——
        // 删完就查不到它属于哪一节了，而「接替行是不是还在同一节里」正是接手规则要用到的判断。
        var deletedRowId = document.Rows.Count == 0
            ? string.Empty
            : document.Rows[Math.Clamp(currentRowIndex, 0, document.Rows.Count - 1)].StableId;

        var editResult = DeleteCurrent(document.Rows, document.RowSections, currentRowIndex, removedChoices);
        var replacementRowId = document.Rows.Count == 0
            ? null
            : document.Rows[Math.Clamp(editResult.RowIndex, 0, document.Rows.Count - 1)].StableId;

        // ① 小节锚点顺延。
        var anchorsRepointed = StoryBranchService.RepointSectionAnchorsAfterRowDelete(
            document,
            deletedRowId,
            currentSection,
            replacementRowId);

        // ② 剪掉再没人用的选项备注。
        StoryChoiceNoteState? prunedNotes = null;
        if (choicePrefix is not null)
        {
            prunedNotes = StoryChoiceFunctionService.RemoveUnusedChoiceNotes(
                document,
                editResult.RemovedChoiceValues,
                choicePrefix);
        }

        if (prunedNotes is not null)
        {
            // 先落进文档：前缀迁移是从**文档当前状态**克隆的，不先落这一步，
            // 刚剪掉的备注会在迁移结果里复活（迁移产物后面会整个覆盖 ChoiceNotes）。
            document.ChoiceNotes = prunedNotes.Clone();
        }

        // ③ 补小节号空洞。
        var sectionsRenumbered = NormalizeContiguousSections(document.Rows, document.RowSections);

        // ④ 号真变了就迁移 Choice 函数名。
        StoryChoiceNoteState? migratedNotes = null;
        if (sectionsRenumbered)
        {
            migratedNotes = StoryChoiceFunctionService.NormalizeChoiceFunctionPrefixes(
                document,
                chapterCode,
                projectCode).MigratedChoiceNotes;
        }

        return new StoryRowDeleteResult(
            editResult.RowIndex,
            anchorsRepointed,
            sectionsRenumbered,
            migratedNotes);
    }
}

/// <summary>拆分小节的结果：<paramref name="Section"/> 是当前句现在所在的新小节号。</summary>
internal sealed record StorySectionSplitResult(
    bool Applied,
    int Section,
    StoryChoiceNoteState? MigratedChoiceNotes);

/// <summary>
/// 合并小节的结果：<paramref name="KeptSection"/> 是合并后留下的那一节，
/// <paramref name="CustomBranchPreserved"/> 表示「自定义跳转逻辑」标记被带到了合并后的那一节。
/// </summary>
internal sealed record StorySectionMergeResult(
    bool Applied,
    int KeptSection,
    StoryChoiceNoteState? MigratedChoiceNotes,
    bool CustomBranchPreserved);

/// <summary>
/// 删除当前句的结果：<paramref name="RowIndex"/> 是删除后停在哪一句；
/// 后三项只用来决定"要不要给一句提示"，业务动作都已经在 Service 里做完了。
/// </summary>
internal sealed record StoryRowDeleteResult(
    int RowIndex,
    bool SectionAnchorsRepointed,
    bool SectionsRenumbered,
    StoryChoiceNoteState? MigratedChoiceNotes);
