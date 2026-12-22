using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private string? _currentFunctionId;
    private FunctionEntry? _currentFunctionEntry;
    private bool _isCreatingFunction;

    /// <summary>分支搜索框过滤的是"最近一次渲染的那张卡"；输入时用它重画分支行。</summary>
    private FunctionEntry? _renderedFunctionEntry;

    /// <summary>上次创建运镜分支选的章节（会话内记忆，下次默认选它）。null = 通用。</summary>
    private string? _lastCameraBranchChapterCode;

    private sealed record FunctionMoveItem(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private async Task ShowFunctionDetailPageAsync(string? functionId, bool isNew = false)
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        FunctionEntry entry;
        if (isNew)
        {
            var functions = StoryFunctionService.ReadFunctions(_currentAssetLibrary, _jsonOptions);
            entry = new FunctionEntry(
                Guid.NewGuid().ToString("N"),
                string.Empty,
                string.Empty,
                "函数",
                [],
                string.Empty)
            {
                Type = FunctionTypeIds.Generic,
                Kind = FunctionKind.Value,
                BranchMode = FunctionBranchMode.None,
                Order = functions.Count == 0 ? 1 : functions.Max(function => function.Order) + 1
            };
        }
        else
        {
            var found = StoryFunctionService.ReadFunctions(_currentAssetLibrary, _jsonOptions)
                .FirstOrDefault(function => string.Equals(function.Id, functionId, StringComparison.OrdinalIgnoreCase));
            if (found is null)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "函数不存在", "可能已经被删除，返回列表刷新。");
                return;
            }

            entry = found;
        }

        _currentFunctionId = isNew ? null : entry.Id;
        _currentFunctionEntry = entry;
        _isCreatingFunction = isNew;

        AssetBrowserHost?.SetCardsVisible(false);
        // 路径栏指向这张卡的 JSON（新函数还没落盘时退回函数目录）：
        // 「在资源管理器里打开」就能直接选中这个文件，不用在一堆 JSON 里找那张卡。
        var functionFilePath = !isNew && !string.IsNullOrWhiteSpace(entry.Id)
            ? StoryFunctionService.GetFunctionFilePath(_currentAssetLibrary, entry)
            : string.Empty;
        SetAssetLibraryPath(
            functionFilePath.Length > 0 && File.Exists(functionFilePath)
                ? functionFilePath
                : GetFunctionFolderPath(_currentAssetLibrary));
        PushAssetLayerEntry(
            new AssetLibraryLayerEntry(
                AssetLibraryLayerKind.FunctionDetail,
                FunctionId: isNew ? null : entry.Id,
                IsNewFunction: isNew),
            replaceSameKind: true);

        FunctionDetailPage.Visibility = Visibility.Visible;
        UpdateAssetLibraryImportAvailability();
        if (!_suppressAssetLayerPush)
        {
            PlayLayerSlide(FunctionDetailPage, forward: true);
        }

        // 换了一张卡：上一张的分支搜索不能带过来，否则新卡的分支可能被筛没。
        if (FunctionBranchSearchBox is not null)
        {
            FunctionBranchSearchBox.Text = string.Empty;
        }

        RenderFunctionDetail(entry);
        await Task.CompletedTask;
        AppendLog(LogKind.User, isNew ? "新建函数：打开详情页。" : $"打开函数详情：{entry.Name}");
    }

    private void RenderFunctionDetail(FunctionEntry entry)
    {
        _renderedFunctionEntry = entry;
        var definition = ResolveFunctionDefinition(entry);
        FunctionDetailTitleText.Text = string.IsNullOrWhiteSpace(entry.Name)
            ? string.IsNullOrWhiteSpace(entry.Indicator) ? "新建函数" : entry.Indicator
            : entry.Name;
        FunctionInfoType.Value = definition.DisplayName;
        FunctionInfoOrder.Value = $"第 {entry.Order} 位";
        FunctionInfoBranches.Value = entry.Branches.Count == 0 ? "无分支" : $"{entry.Branches.Count} 个";
        FunctionInfoId.Value = string.IsNullOrWhiteSpace(entry.Id) ? "保存后生成" : entry.Id;

        // 取值方式（2026-12-12）：分支列表 / 数值 / 文本 / 开关 / 无。
        // 切换不会丢数据 —— 每种方式各自的配套数据存在函数元数据的 StylePayloads 里。
        FunctionStyleRow.Value = DescribeFunctionValueStyle(entry.BranchMode);
        // 内置语义函数的取值形态由程序约定，统一由服务判断；页面不再逐个判 Kind。
        var valueStyleEditable = !definition.AllLocked &&
            StoryFunctionService.CanChangeValueStyle(entry);
        FunctionStyleRow.IsReadOnly = !valueStyleEditable;

        var cannotDelete = definition.AllLocked ||
            StoryFunctionService.IsRequiredBuiltInFunction(entry);
        FunctionDeleteButton.Value = _isCreatingFunction
            ? "取消新建"
            : cannotDelete ? "内置函数，不可删除" : "不可撤销";
        FunctionDeleteButton.IsReadOnly = !_isCreatingFunction && cannotDelete;
        ToolTipService.SetToolTip(
            FunctionDeleteButton,
            cannotDelete
                ? "内置函数随读取自动补齐，不能删除。"
                : "删除这个函数；已经填进剧情 Custom 字段的取值不会自动清空。");

        FunctionEditorHost.Children.Clear();
        AddFunctionTextRow(
            "中文名称",
            string.IsNullOrWhiteSpace(entry.Name) ? "（未命名）" : entry.Name,
            definition.NameEditable,
            async () =>
            {
                var value = await EditFunctionTextAsync("修改名称", "中文名称", entry.Name);
                if (value is null)
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(value))
                {
                    ShowFloatingTip(InfoBarSeverity.Warning, "名称不能为空", "中文名称需要至少一个字符。");
                    return;
                }

                await SaveFunctionEntryAsync(entry with { Name = value });
            });

        AddFunctionTextRow(
            "主函数代号",
            string.IsNullOrWhiteSpace(entry.Indicator) ? "（未设置）" : entry.Indicator,
            // 代号对**所有类型**都开放（系统内置除外 —— 那是程序兜底，改不了）。
            !definition.AllLocked,
            async () =>
            {
                var value = await EditFunctionTextAsync("修改主函数代号", "主函数代号", entry.Indicator);
                if (value is null)
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(value))
                {
                    ShowFloatingTip(InfoBarSeverity.Warning, "代号不能为空", "主函数代号是写进剧情 Custom 的取值。");
                    return;
                }

                await SaveFunctionEntryAsync(entry with { Indicator = value });
            });

        AddFunctionTextRow(
            "介绍",
            string.IsNullOrWhiteSpace(entry.Description) ? "（无介绍）" : entry.Description,
            definition.DescriptionEditable,
            async () =>
            {
                var value = await EditFunctionTextAsync("修改介绍", "介绍", entry.Description, multiline: true);
                if (value is not null)
                {
                    await SaveFunctionEntryAsync(entry with { Description = value });
                }
            });

        // 分支单独一张卡：标题 + 一行说明 + 「创建分支」+ 各分支。
        // ⚠️ 不再往基础卡里塞"按类型不同"的说明文字 —— 那会让每个函数的页面长得不一样
        //（用户 2026-11-25 指出：排版要统一，提示只保留分支卡里那一行通用说明）。
        FunctionBranchCard.Visibility = definition.BranchesVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!definition.BranchesVisible)
        {
            FunctionBranchHost.Children.Clear();
            return;
        }

        RenderFunctionBranchRows(entry, definition);
    }

    /// <summary>
    /// 函数详情用的定义：注册表那份 + 两条运行期规则。
    /// 抽出来是因为搜索框每次输入都要重画分支行，得重新算一遍同样的定义。
    /// </summary>
    private static FunctionDefinition ResolveFunctionDefinition(FunctionEntry entry)
    {
        var definition = FunctionDefinitionRegistry.For(FunctionTypeIds.Resolve(entry));
        if (StoryFunctionService.IsVfxOffFunctionTemplate(entry))
        {
            // 「关闭指定特效」的分支表只读（2026-12-06）：它由 VFXON 同步过来。
            definition = definition with { BranchesEditable = false };
        }

        // 数值 / 文本 / 开关取值都没有分支表，分支卡整块收起来（2026-12-12）。
        if (entry.BranchMode is FunctionBranchMode.Numeric
            or FunctionBranchMode.Text
            or FunctionBranchMode.Toggle)
        {
            definition = definition with { BranchesVisible = false };
        }

        return definition;
    }

    /// <summary>
    /// 分支卡里的行（「创建分支」+ 各分支）。搜索框每输入一次只重建这一块。
    ///
    /// <para>搜索只过滤显示，不动 <c>entry.Branches</c> —— 行上的右键菜单仍按完整分支表定位，
    /// 删/改/副本都不会误伤被筛掉的行。</para>
    /// </summary>
    private void RenderFunctionBranchRows(FunctionEntry entry, FunctionDefinition definition)
    {
        FunctionBranchHost.Children.Clear();

        // 第一行永远是「创建分支」，分支都在它下面（用户 2026-11-25 指定的顺序）。
        // 「有没有对应的关闭」只问**成对的特效开关**（VFXON ↔ VFXOFF）：
        // 别的分支（BGM 开始/停止、章节号……）谈不上"关掉对方"，给了开关反而误导。
        var askHasClose = StoryFunctionService.IsVfxOnFunctionTemplate(entry);
        if (definition.BranchesEditable)
        {
            var addRow = new SettingRowButton
            {
                Label = "创建分支",
                Value = "+ 添加"
            };
            addRow.Click += async (_, _) =>
            {
                // 运镜走"选章节 + 自动序号"的专用弹窗（2026-12-15）：
                // 手打 M1c7 迟早重名或跳号。
                var added = StoryFunctionService.IsCameraFunctionTemplate(entry)
                    ? await CreateCameraFunctionBranchAsync(entry)
                    : await EditFunctionBranchAsync(new FunctionBranch(string.Empty, string.Empty), askHasClose);
                if (added is null)
                {
                    return;
                }

                if (entry.Branches.Any(branch => string.Equals(branch.Code, added.Code, StringComparison.OrdinalIgnoreCase)))
                {
                    ShowFloatingTip(InfoBarSeverity.Warning, "分支代号重复", added.Code);
                    return;
                }

                var branches = entry.Branches.Append(added).ToList();
                if (await SaveFunctionEntryAsync(entry with { Branches = branches }))
                {
                    AppendLog(LogKind.User, $"新增函数分支：{entry.Indicator}_{added.Code}");
                }
            };
            FunctionBranchHost.Children.Add(addRow);
        }

        var filter = FunctionBranchSearchBox?.Text?.Trim() ?? string.Empty;
        var visibleCount = 0;
        foreach (var branch in entry.Branches)
        {
            if (filter.Length > 0 &&
                !branch.Code.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !branch.Remark.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            visibleCount++;
            var remarkText = string.IsNullOrWhiteSpace(branch.Remark) ? "（无备注）" : branch.Remark;
            var row = new SettingRowButton
            {
                Label = branch.Code,
                // 一次性分支在卡片上就标出来：进「持续中函数」的时候一眼能看出为什么它不在。
                Value = branch.HasClose ? remarkText : $"{remarkText} · 一次性",
                IsReadOnly = !definition.BranchesEditable
            };
            if (definition.BranchesEditable)
            {
                row.Click += async (_, _) => await EditFunctionBranchFromMenuAsync(entry, branch, askHasClose);
                row.ContextFlyout = GridViewItemFactory.CreateMenu(
                    GridViewItemFactory.CreateMenuItem("编辑分支", async (_, _) => await EditFunctionBranchFromMenuAsync(entry, branch, askHasClose)),
                    GridViewItemFactory.CreateMenuItem("创建副本", async (_, _) => await DuplicateFunctionBranchAsync(entry, branch, askHasClose)),
                    GridViewItemFactory.CreateMenuItem("删除分支", async (_, _) => await DeleteFunctionBranchAsync(entry, branch)));
            }

            FunctionBranchHost.Children.Add(row);
        }

        if (filter.Length > 0 && visibleCount == 0)
        {
            FunctionBranchHost.Children.Add(new TextBlock
            {
                Text = $"没有匹配「{filter}」的分支。",
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap
            });
        }
    }

    private void FunctionBranchSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_renderedFunctionEntry is not { } entry)
        {
            return;
        }

        var definition = ResolveFunctionDefinition(entry);
        if (!definition.BranchesVisible)
        {
            return;
        }

        RenderFunctionBranchRows(entry, definition);
    }

    private void AddFunctionTextRow(string label, string value, bool editable, Func<Task> click)
    {
        var row = new SettingRowButton
        {
            Label = label,
            Value = value,
            IsReadOnly = !editable
        };
        if (editable)
        {
            row.Click += async (_, _) => await click();
        }

        FunctionEditorHost.Children.Add(row);
    }

    private async Task<string?> EditFunctionTextAsync(string title, string label, string initial, bool multiline = false)
    {
        var box = new TextBox
        {
            Text = initial,
            MinWidth = 420,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 96 : 0
        };
        var form = ToolboxDialog.BuildForm(ToolboxDialog.BuildField(label, box));
        return await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, title, form, "确定", "取消")
            ? box.Text.Trim()
            : null;
    }

    private async Task<FunctionBranch?> EditFunctionBranchAsync(
        FunctionBranch branch,
        bool showHasClose = false,
        string title = "编辑分支")
    {
        // ⚠️ 这两个输入框**不要再设 Header**：BuildField 已经画了字段名，
        // 再给 TextBox 一个 Header 就成了「实际代号」写两遍（用户 2026-11-25 指出的重复）。
        // 框里的灰字是 PlaceholderText，写的是例子，不是字段名。
        var codeBox = new TextBox
        {
            Text = branch.Code,
            PlaceholderText = "例如：Sunshine",
            MinWidth = 420
        };
        var remarkBox = new TextBox
        {
            Text = branch.Remark,
            PlaceholderText = "例如：阳光特效",
            MinWidth = 420
        };

        // 「有没有对应的关闭」（2026-12-13）：只对**成对的特效开关**有意义（VFXON ↔ VFXOFF）。
        // 像 WaterOnce 这种一次性特效，开了就播完，没有 VFXOFF_WaterOnce 可写 ——
        // 勾掉之后：VFXOFF 的分支表不同步它，「持续中函数」也不再列出它。
        var hasCloseBox = new CheckBox
        {
            Content = "有对应的关闭",
            IsChecked = branch.HasClose
        };
        var form = showHasClose
            ? ToolboxDialog.BuildForm(
                ToolboxDialog.BuildField("实际代号", codeBox),
                ToolboxDialog.BuildField("备注", remarkBox),
                ToolboxDialog.BuildField(
                    "关闭",
                    hasCloseBox,
                    "一次性特效（播完就结束、没有对应的关闭函数）把这个勾去掉。"))
            : ToolboxDialog.BuildForm(
                ToolboxDialog.BuildField("实际代号", codeBox),
                ToolboxDialog.BuildField("备注", remarkBox));
        if (!await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, title, form, "确定", "取消"))
        {
            return null;
        }

        var code = codeBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(code))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "分支代号不能为空", "分支代号会拼在主函数代号后面。");
            return null;
        }

        // 角色（程序语义，比如 BGM 的开始/停止）跟着分支走，改名不影响它。
        // HasClose 同样跟着走：这个对话框没问的字段不能被重置成默认值。
        return new FunctionBranch(code, remarkBox.Text.Trim(), branch.Role)
        {
            HasClose = showHasClose ? hasCloseBox.IsChecked == true : branch.HasClose
        };
    }

    private async Task EditFunctionBranchFromMenuAsync(FunctionEntry entry, FunctionBranch branch, bool askHasClose = false)
    {
        var edited = await EditFunctionBranchAsync(branch, askHasClose);
        if (edited is null)
        {
            return;
        }

        // 用编辑结果整条替换：代号/备注/角色/HasClose 一次带走，
        // 不要再按字段挑着拼 —— 漏一个字段就是静默丢设置。
        var branches = entry.Branches
            .Select(item => string.Equals(item.Code, branch.Code, StringComparison.OrdinalIgnoreCase)
                ? edited
                : item)
            .ToList();
        if (branches.Count(item => string.Equals(item.Code, edited.Code, StringComparison.OrdinalIgnoreCase)) > 1)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "分支代号重复", edited.Code);
            return;
        }

        if (await SaveFunctionEntryAsync(entry with { Branches = branches }))
        {
            AppendLog(
                LogKind.User,
                string.Equals(branch.Code, edited.Code, StringComparison.OrdinalIgnoreCase)
                    ? $"修改函数分支：{entry.Indicator}_{edited.Code}"
                    : $"函数分支改名：{entry.Indicator}_{branch.Code} → {entry.Indicator}_{edited.Code}");
        }
    }

    /// <summary>
    /// 分支的「创建副本」（2026-12-15 用户要求）：预填一条一模一样的分支、代号自动避重，给你改名。
    ///
    /// <para>为什么不直接插一条就完事：分支代号是写进剧情 Custom 的取值，重名会被
    /// <see cref="SaveFunctionEntryAsync"/> 挡下来；插一条叫 <c>KeyTime2</c> 又不知道你要叫什么。
    /// 所以复用分支编辑弹窗，只是一进来就填好副本的值 —— 确认之后才落盘。</para>
    ///
    /// <para><b>Role 不复制</b>：那是程序语义（BGM 的开始 / 停止），复制出两个 "start"
    /// 只会让语义解析挑到其中一个，另一个永远是死分支。</para>
    /// </summary>
    private async Task DuplicateFunctionBranchAsync(FunctionEntry entry, FunctionBranch branch, bool askHasClose)
    {
        var sourceIndex = entry.Branches.IndexOf(branch);
        if (sourceIndex < 0)
        {
            return;
        }

        var draft = new FunctionBranch(
            BuildDuplicateBranchCode(entry.Branches, branch.Code),
            branch.Remark,
            Role: string.Empty)
        {
            HasClose = branch.HasClose
        };
        var edited = await EditFunctionBranchAsync(draft, askHasClose, "创建副本");
        if (edited is null)
        {
            return;
        }

        if (entry.Branches.Any(item => string.Equals(item.Code, edited.Code, StringComparison.OrdinalIgnoreCase)))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "分支代号重复", edited.Code);
            return;
        }

        var branches = entry.Branches.ToList();
        branches.Insert(sourceIndex + 1, edited);
        if (!await SaveFunctionEntryAsync(entry with { Branches = branches }))
        {
            return;
        }

        AppendLog(LogKind.User, $"复制函数分支：{entry.Indicator}_{branch.Code} → {entry.Indicator}_{edited.Code}");
        ShowFloatingTip(
            InfoBarSeverity.Success,
            "已创建副本",
            $"{branch.Code} → {edited.Code}（按代号顺序排列）");
    }

    /// <summary>
    /// 副本的初始代号：源代号以数字结尾就从那个数字往上数（<c>L1Close1 → L1Close2</c>），
    /// 否则从 2 开始（<c>KeyTime → KeyTime2</c>）；撞名继续往上加。
    /// </summary>
    private static string BuildDuplicateBranchCode(IReadOnlyList<FunctionBranch> branches, string sourceCode)
    {
        var code = sourceCode.Trim();
        var digitsStart = code.Length;
        while (digitsStart > 0 && char.IsDigit(code[digitsStart - 1]))
        {
            digitsStart--;
        }

        var hasNumberSuffix = digitsStart > 0 && digitsStart < code.Length;
        var baseCode = hasNumberSuffix ? code[..digitsStart] : code;
        var start = hasNumberSuffix && int.TryParse(code[digitsStart..], out var number)
            ? number + 1
            : 2;

        for (var index = start; index < start + 1000; index++)
        {
            var candidate = $"{baseCode}{index}";
            if (!branches.Any(item => string.Equals(item.Code, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }

        // 一千个候选都被占了：退回"原代号 + 副本"，让用户在弹窗里自己改。
        return $"{code}副本";
    }

    /// <summary>
    /// 「创建分支」的运镜专用弹窗（2026-12-15）：**选章节 + 自动序号**，通用运镜自己填代号。
    ///
    /// <para>代号前缀 = 章节短码（<c>WHK-M1-00 → M1</c>），序号取该章已有最大 + 1、不复用空号
    /// （老剧情里可能还写着被删掉的那个号）。不选章节 = 通用运镜（KeyTime / NoCM 这类跨章控制），
    /// 代号手填。</para>
    /// </summary>
    private async Task<FunctionBranch?> CreateCameraFunctionBranchAsync(FunctionEntry entry)
    {
        var chapters = _currentProject is null
            ? new List<ChapterInfo>()
            : _projectWorkspaceService.GetChapters(_currentProject)
                .OrderBy(chapter => chapter.Code, NaturalSortComparer.Instance)
                .ToList();
        var projectCode = _currentProject?.Code;

        var chapterBox = new ComboBox { MinWidth = 420 };
        chapterBox.Items.Add("无章节（通用运镜）");
        foreach (var chapter in chapters)
        {
            var shortCode = StoryFunctionService.GetChapterShortCode(chapter, projectCode);
            chapterBox.Items.Add($"{chapter.Name}（{shortCode}）");
        }

        var codeBox = new TextBox
        {
            MinWidth = 420,
            PlaceholderText = "通用运镜自己起名，例如：NoCM"
        };
        var remarkBox = new TextBox
        {
            MinWidth = 420,
            PlaceholderText = "例如：开场追逐"
        };

        // 有章节时代号是自动编号、只读；通用可手填。切换时只清掉"上一次自动填进去的"，
        // 不碰用户自己敲的内容。
        var autoFilled = false;
        void ApplyChapterSelection()
        {
            var index = chapterBox.SelectedIndex;
            if (index <= 0 || index - 1 >= chapters.Count)
            {
                codeBox.IsReadOnly = false;
                if (autoFilled)
                {
                    codeBox.Text = string.Empty;
                    autoFilled = false;
                }

                return;
            }

            var chapter = chapters[index - 1];
            var shortCode = StoryFunctionService.GetChapterShortCode(chapter, projectCode);
            codeBox.Text = StoryFunctionService.BuildCameraBranchCode(entry.Branches, shortCode);
            codeBox.IsReadOnly = true;
            autoFilled = true;
        }

        // 默认选上次建运镜时用的章节。
        var selectedIndex = 0;
        for (var index = 0; index < chapters.Count; index++)
        {
            if (string.Equals(chapters[index].Code, _lastCameraBranchChapterCode, StringComparison.OrdinalIgnoreCase))
            {
                selectedIndex = index + 1;
                break;
            }
        }

        chapterBox.SelectionChanged += (_, _) => ApplyChapterSelection();
        chapterBox.SelectedIndex = selectedIndex;
        ApplyChapterSelection();

        var form = ToolboxDialog.BuildForm(
            ToolboxDialog.BuildField("章节", chapterBox, "运镜按章节分类：代号前缀就是章节短码。"),
            ToolboxDialog.BuildField("实际代号", codeBox, "有章节时自动编号；通用运镜自己填。"),
            ToolboxDialog.BuildField("备注", remarkBox));
        if (!await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "创建运镜分支", form, "确定", "取消"))
        {
            return null;
        }

        var code = codeBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(code))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "分支代号不能为空", "章节分支会自动编号，通用分支需要自己填。");
            return null;
        }

        if (code.Contains('/') || code.Any(char.IsWhiteSpace))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "分支代号不合法", "代号里不要有斜杠或空格。");
            return null;
        }

        if (code[^1] is 'B' or 'b')
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "运镜分支不能以 B 结尾",
                "B 是「反向播放」的标记（M1c1B），分支代号不能用它收尾。");
            return null;
        }

        if (entry.Branches.Any(branch => string.Equals(branch.Code, code, StringComparison.OrdinalIgnoreCase)))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "分支代号重复", code);
            return null;
        }

        _lastCameraBranchChapterCode = chapterBox.SelectedIndex > 0 && chapterBox.SelectedIndex - 1 < chapters.Count
            ? chapters[chapterBox.SelectedIndex - 1].Code
            : null;
        return new FunctionBranch(code, remarkBox.Text.Trim());
    }

    private async Task DeleteFunctionBranchAsync(FunctionEntry entry, FunctionBranch branch)
    {
        if (!string.IsNullOrWhiteSpace(branch.Role))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "程序语义分支不能删除",
                "这是 BGM 开始/停止依赖的角色分支，删掉会在读取时自动补回；需要换名字可以直接编辑分支代号。");
            return;
        }

        var confirmed = await ShowDeleteConfirmDialogAsync(
            "删除分支",
            $"确定删除分支 {branch.Code} 吗？已经写到剧情里的取值不会自动清空。");
        if (!confirmed)
        {
            return;
        }

        var saved = await SaveFunctionEntryAsync(entry with
        {
            Branches = entry.Branches
                .Where(item => !string.Equals(item.Code, branch.Code, StringComparison.OrdinalIgnoreCase))
                .ToList()
        });
        if (saved)
        {
            AppendLog(LogKind.User, $"删除函数分支：{entry.Indicator}_{branch.Code}");
        }
    }

    /// <summary>取值方式的显示名（函数详情右栏那一行）。</summary>
    private static string DescribeFunctionValueStyle(FunctionBranchMode mode)
    {
        return mode switch
        {
            FunctionBranchMode.Fixed => "分支列表",
            FunctionBranchMode.Numeric => "数值",
            FunctionBranchMode.Text => "文本",
            FunctionBranchMode.Toggle => "开关",
            FunctionBranchMode.AssetIndex => "素材下标",
            FunctionBranchMode.System => "系统内置",
            _ => "无"
        };
    }

    /// <summary>
    /// 点「取值方式」：列出五种可选样式（2026-12-12）。
    ///
    /// 切换走 <see cref="StoryFunctionService.SwitchValueStyle"/>：离开分支列表时把分支表
    /// 存进函数元数据的 <c>StylePayloads</c>，切回来自动取回 —— 切多少次都不丢。
    /// </summary>
    private void FunctionStyleRow_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFunctionEntry is not { } entry)
        {
            return;
        }

        if (!StoryFunctionService.CanChangeValueStyle(entry))
        {
            return;
        }

        var flyout = new MenuFlyout();
        foreach (var (mode, label, hint) in new (FunctionBranchMode Mode, string Label, string Hint)[]
                 {
                     (FunctionBranchMode.Fixed, "分支列表", "值 = 代号_分支码，分支在下面的卡片里维护"),
                     (FunctionBranchMode.Numeric, "数值", "值 = 代号_数字，数字在剧情编辑器里现场填"),
                     (FunctionBranchMode.Text, "文本", "值 = 代号_文本，文本在剧情编辑器里现场填"),
                     (FunctionBranchMode.Toggle, "开关", "值 = 代号_ON / 代号_OFF，剧情编辑器里二选一"),
                     (FunctionBranchMode.None, "无", "值就是代号本身（开关型函数）")
                 })
        {
            var item = new MenuFlyoutItem
            {
                Text = entry.BranchMode == mode ? $"✓ {label}" : label
            };
            ToolTipService.SetToolTip(item, hint);
            item.Click += async (_, _) =>
            {
                if (_currentFunctionEntry is not { } current || current.BranchMode == mode)
                {
                    return;
                }

                if (await SaveFunctionEntryAsync(StoryFunctionService.SwitchValueStyle(current, mode)))
                {
                    AppendLog(
                        LogKind.User,
                        $"切换函数取值方式：{current.Indicator} → {DescribeFunctionValueStyle(mode)}");
                }
            };
            flyout.Items.Add(item);
        }

        flyout.ShowAt(FunctionStyleRow);
    }

    private async Task<bool> SaveFunctionEntryAsync(FunctionEntry updated)
    {
        if (_currentAssetLibrary is null)
        {
            return false;
        }

        var indicator = updated.Indicator.Trim();
        var name = updated.Name.Trim();

        // 新建时只差「主函数代号」才留在草稿里 —— 代号是写进剧情 CSV 的取值，必须由人给。
        //
        // 【名称为什么不再是必需项】读取那边（StoryFunctionService.ReadFunctions）
        // 本来就把空名称显示成代号，保存这边却要求先填名称，于是"填了代号、名字还没想好"
        // 就一直挂着不落盘；用户以为建好了，一返回列表什么都没有，
        // 再回来草稿也没了（2026-12-08 报的「无法创建代号为 END 的函数」就是这个）。
        // 现在名称留空就退成代号，和读取同一口径。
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
        // 否则值会有两种读法（2026-12-15）。老数据里已经存在的 *B 分支先保留，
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

        var functions = StoryFunctionService.ReadFunctions(_currentAssetLibrary, _jsonOptions);
        if (functions.Any(function =>
                !string.Equals(function.Id, updated.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(function.Indicator, indicator, StringComparison.OrdinalIgnoreCase)))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "主函数已存在", indicator);
            return false;
        }

        var exclusiveRole = StoryFunctionService.GetExclusiveFunctionRole(updated);
        FunctionEntry? roleConflict = null;
        if (exclusiveRole is not null)
        {
            roleConflict = functions.FirstOrDefault(function =>
                !string.Equals(function.Id, updated.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    StoryFunctionService.GetExclusiveFunctionRole(function),
                    exclusiveRole,
                    StringComparison.Ordinal));
        }

        if (roleConflict is not null)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "同类函数已存在",
                $"{roleConflict.Name}（{roleConflict.Indicator}）已经负责这类行为；同一类只允许一张函数卡。");
            return false;
        }

        // 文件名会把 Windows 不允许的字符去掉、代号截到 40 字、Id 只取前 8 位。
        // 光比 Indicator 挡不住“VFX:ON → VFXON”这种清洗后撞到另一张卡的情况。
        var targetPath = StoryFunctionService.GetFunctionFilePath(
            _currentAssetLibrary,
            updated with { Indicator = indicator });
        var conflictingFunction = functions.FirstOrDefault(function =>
            !string.Equals(function.Id, updated.Id, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(
                StoryFunctionService.GetFunctionFilePath(_currentAssetLibrary, function),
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
        //（用户 2026-11-25 定的口径：手动迁移、不做旧版兼容）。
        // 先只读收集成"计划"，用户确认后再写盘 —— 取消时一个字都不动。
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
            if (_currentProject is null)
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

                renamePlan = BuildFunctionRenamePlan(
                    previousIndicator,
                    indicator,
                    branchRename,
                    // 运镜的分支改名要把反向值（_M1c1B）一起搬。
                    includeReverseSuffix,
                    additionalExactRenames: pairedVfxRenames);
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

        StoryFunctionService.WriteFunction(_currentAssetLibrary, normalized, _jsonOptions);
        if (renamePlan is { Changed: true })
        {
            ApplyFunctionRenamePlan(renamePlan, branchRename is not null ? "分支改名" : "主代号改名");
        }

        _currentFunctionEntry = normalized;
        if (_isCreatingFunction)
        {
            _isCreatingFunction = false;
            _currentFunctionId = normalized.Id;
            UpdateFunctionLayerEntry(normalized.Id);
        }

        // 新建/改名之后文件名会变（<代号>__<Id前8>.json）：路径栏跟着更新，
        // 否则「在资源管理器里打开」还停在上一个名字上。
        SetAssetLibraryPath(StoryFunctionService.GetFunctionFilePath(_currentAssetLibrary, normalized));

        TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
        if (AssetBrowserHost is not null)
        {
            FillAssetBrowserWithFunctions(AssetBrowserHost, _currentAssetLibrary);
        }

        RenderFunctionDetail(normalized);
        RequestDelayedRefresh();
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
    private StoryFunctionRenamePlan? BuildFunctionRenamePlan(
        string oldIndicator,
        string newIndicator,
        (string OldCode, string NewCode)? branchRename,
        bool includeReverseSuffix = false,
        IReadOnlyList<(string OldValue, string NewValue)>? additionalExactRenames = null)
    {
        if (_currentProject is null)
        {
            return null;
        }

        var chapters = _projectWorkspaceService.GetChapters(_currentProject);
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
                break;
            }
        }
    }

    private async void FunctionDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        if (_isCreatingFunction)
        {
            await GoBackOneAssetLayerAsync();
            return;
        }

        if (_currentFunctionEntry is null)
        {
            return;
        }

        var confirmed = await ShowDeleteConfirmDialogAsync(
            "删除函数",
            $"确定删除函数 {_currentFunctionEntry.Name}（{_currentFunctionEntry.Indicator}）吗？已经填入剧情 Custom 字段的取值不会自动清空。");
        if (!confirmed)
        {
            return;
        }

        var functions = StoryFunctionService.ReadFunctions(_currentAssetLibrary, _jsonOptions)
            .Where(function => !string.Equals(function.Id, _currentFunctionEntry.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        StoryFunctionService.WriteFunctions(_currentAssetLibrary, functions, _jsonOptions);
        AppendLog(
            LogKind.User,
            $"删除函数：{_currentFunctionEntry.Name}（{_currentFunctionEntry.Indicator}）");
        TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
        _currentFunctionEntry = null;
        await GoBackOneAssetLayerAsync();
    }

    private async Task ApplyFunctionOrderAsync(IReadOnlyList<string> orderedIds)
    {
        if (_currentAssetLibrary is null || orderedIds.Count == 0)
        {
            return;
        }

        var functions = StoryFunctionService.ReadFunctions(_currentAssetLibrary, _jsonOptions);
        var byId = functions.ToDictionary(function => function.Id, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<FunctionEntry>();
        foreach (var id in orderedIds)
        {
            if (byId.TryGetValue(id, out var function))
            {
                ordered.Add(function);
            }
        }

        ordered.AddRange(functions.Where(function => ordered.All(item => item.Id != function.Id)));
        for (var index = 0; index < ordered.Count; index++)
        {
            ordered[index] = ordered[index] with { Order = index + 1 };
        }

        StoryFunctionService.WriteFunctions(_currentAssetLibrary, ordered, _jsonOptions);
        AppendLog(LogKind.User, $"调整函数顺序：{ordered.Count} 个函数");
        TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
        if (AssetBrowserHost is not null)
        {
            FillAssetBrowserWithFunctions(AssetBrowserHost, _currentAssetLibrary);
        }

        RequestDelayedRefresh();
        ShowFloatingTip(InfoBarSeverity.Success, "函数顺序已调整", $"{ordered.Count} 个函数");
        await Task.CompletedTask;
    }
}
