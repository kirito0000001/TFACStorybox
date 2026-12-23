using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>上次创建运镜分支选的章节（会话内记忆，下次默认选它）。null = 通用。</summary>
    private string? _lastCameraBranchChapterCode;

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

        var filter = FunctionBranchSearchBox.Text.Trim();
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
        if (_currentFunctionEntry is not { } entry)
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
}
