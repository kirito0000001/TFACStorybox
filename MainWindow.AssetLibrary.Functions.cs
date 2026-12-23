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
    private FunctionEntry? _currentFunctionEntry;
    private bool _isCreatingFunction;

    private sealed record FunctionMoveItem(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private async Task ShowFunctionDetailPageAsync(string? functionId, bool isNew = false, bool fromReplay = false)
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        if (!fromReplay)
        {
            BeginAssetLibraryNavigation();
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
        if (!fromReplay)
        {
            PushAssetLayerEntry(
                new AssetLibraryLayerEntry(
                    AssetLibraryLayerKind.FunctionDetail,
                    FunctionId: isNew ? null : entry.Id,
                    IsNewFunction: isNew),
                replaceSameKind: true);
        }

        FunctionDetailPage.Visibility = Visibility.Visible;
        UpdateAssetLibraryImportAvailability();
        if (!_suppressAssetLayerPush && !fromReplay)
        {
            PlayLayerSlide(FunctionDetailPage, forward: true);
        }

        // 换了一张卡：上一张的分支搜索不能带过来，否则新卡的分支可能被筛没。
        FunctionBranchSearchBox.Text = string.Empty;

        RenderFunctionDetail(entry);
        await Task.CompletedTask;
        AppendLog(LogKind.User, isNew ? "新建函数：打开详情页。" : $"打开函数详情：{entry.Name}");
    }

    private void RenderFunctionDetail(FunctionEntry entry)
    {
        var definition = ResolveFunctionDefinition(entry);
        FunctionDetailTitleText.Text = string.IsNullOrWhiteSpace(entry.Name)
            ? string.IsNullOrWhiteSpace(entry.Indicator) ? "新建函数" : entry.Indicator
            : entry.Name;
        FunctionInfoType.Value = definition.DisplayName;
        FunctionInfoOrder.Value = $"第 {entry.Order} 位";
        FunctionInfoBranches.Value = entry.Branches.Count == 0 ? "无分支" : $"{entry.Branches.Count} 个";
        FunctionInfoId.Value = _isCreatingFunction ? "保存后生成" : entry.Id;

        // 取值方式：分支列表 / 数值 / 文本 / 开关 / 无。
        // 切换不会丢数据 —— 每种方式各自的配套数据存在函数元数据的 StylePayloads 里。
        FunctionStyleRow.Value = DescribeFunctionValueStyle(entry.BranchMode);
        // 内置语义函数的取值形态由程序约定，统一由服务判断；页面不再逐个判 Kind。
        var valueStyleEditable = !definition.AllLocked &&
            StoryFunctionService.CanChangeValueStyle(entry);
        FunctionStyleRow.IsReadOnly = !valueStyleEditable;

        var cannotDelete = definition.AllLocked ||
            StoryFunctionService.IsRequiredBuiltInFunction(entry);
        FunctionDeleteButton.Label = _isCreatingFunction ? "取消新建" : "删除";
        FunctionDeleteButton.Value = _isCreatingFunction
            ? "不保存草稿"
            : cannotDelete
                ? "内置函数，不可删除"
                : "不可撤销";
        FunctionDeleteButton.IsReadOnly = !_isCreatingFunction && cannotDelete;
        ToolTipService.SetToolTip(
            FunctionDeleteButton,
            _isCreatingFunction
                ? "返回函数列表；当前未写盘的草稿不会保存。"
                : cannotDelete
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
        // 基础卡不按类型塞说明文字；提示只保留分支卡里那一行通用说明。
        FunctionBranchCard.Visibility = definition.BranchesVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!definition.BranchesVisible)
        {
            FunctionBranchSearchBox.Text = string.Empty;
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
            // 「关闭指定特效」的分支表只读：它由 VFXON 同步过来。
            definition = definition with { BranchesEditable = false };
        }

        // 数值 / 文本 / 开关取值都没有分支表，分支卡整块收起来。
        if (entry.BranchMode is FunctionBranchMode.Numeric
            or FunctionBranchMode.Text
            or FunctionBranchMode.Toggle)
        {
            definition = definition with { BranchesVisible = false };
        }

        return definition;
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
    /// 点「取值方式」：列出五种可选样式。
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

        if (!DeleteFunctionEntry(_currentFunctionEntry))
        {
            return;
        }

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
