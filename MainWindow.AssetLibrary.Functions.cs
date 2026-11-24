using System;
using System.Collections.Generic;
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
        SetAssetLibraryPath(GetFunctionFolderPath(_currentAssetLibrary));
        SetAssetLibraryUpEnabled(true);
        PushAssetLayerEntry(
            new AssetLibraryLayerEntry(
                AssetLibraryLayerKind.FunctionDetail,
                FunctionId: isNew ? null : entry.Id,
                IsNewFunction: isNew),
            replaceSameKind: true);

        FunctionDetailPage.Visibility = Visibility.Visible;
        if (!_suppressAssetLayerPush)
        {
            PlayLayerSlide(FunctionDetailPage, forward: true);
        }

        RenderFunctionDetail(entry);
        await Task.CompletedTask;
        AppendLog(LogKind.User, isNew ? "新建函数：打开详情页。" : $"打开函数详情：{entry.Name}");
    }

    private void RenderFunctionDetail(FunctionEntry entry)
    {
        var definition = FunctionDefinitionRegistry.For(FunctionTypeIds.Resolve(entry));
        FunctionDetailTitleText.Text = string.IsNullOrWhiteSpace(entry.Name)
            ? string.IsNullOrWhiteSpace(entry.Indicator) ? "新建函数" : entry.Indicator
            : entry.Name;
        FunctionInfoType.Value = definition.DisplayName;
        FunctionInfoOrder.Value = $"第 {entry.Order} 位";
        FunctionInfoBranches.Value = entry.Branches.Count == 0 ? "无分支" : $"{entry.Branches.Count} 个";
        FunctionInfoId.Value = string.IsNullOrWhiteSpace(entry.Id) ? "保存后生成" : entry.Id;
        FunctionDeleteButton.Value = _isCreatingFunction ? "取消新建" : "不可撤销";
        FunctionDeleteButton.IsReadOnly = !_isCreatingFunction && definition.AllLocked;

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
            !definition.CodeLocked,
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

        if (!string.IsNullOrWhiteSpace(definition.Hint))
        {
            FunctionEditorHost.Children.Add(new TextBlock
            {
                Text = definition.Hint,
                Style = (Style)Application.Current.Resources["SubtleTextStyle"],
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 2, 2, 4)
            });
        }

        if (!definition.BranchesVisible)
        {
            return;
        }

        foreach (var branch in entry.Branches)
        {
            var row = new SettingRowButton
            {
                Label = branch.Code,
                Value = string.IsNullOrWhiteSpace(branch.Remark) ? "（无备注）" : branch.Remark,
                IsReadOnly = !definition.BranchesEditable
            };
            if (definition.BranchesEditable)
            {
                row.Click += async (_, _) =>
                {
                    var edited = await EditFunctionBranchAsync(branch);
                    if (edited is null)
                    {
                        return;
                    }

                    var branches = entry.Branches
                        .Select(item => string.Equals(item.Code, branch.Code, StringComparison.OrdinalIgnoreCase)
                            ? new FunctionBranch(edited.Value.Code, edited.Value.Remark)
                            : item)
                        .ToList();
                    if (branches.Count(item => string.Equals(item.Code, edited.Value.Code, StringComparison.OrdinalIgnoreCase)) > 1)
                    {
                        ShowFloatingTip(InfoBarSeverity.Warning, "分支代号重复", edited.Value.Code);
                        return;
                    }

                    await SaveFunctionEntryAsync(entry with { Branches = branches });
                };
                row.ContextFlyout = GridViewItemFactory.CreateMenu(
                    GridViewItemFactory.CreateMenuItem("编辑分支", async (_, _) => await EditFunctionBranchFromMenuAsync(entry, branch)),
                    GridViewItemFactory.CreateMenuItem("删除分支", async (_, _) => await DeleteFunctionBranchAsync(entry, branch)));
            }

            FunctionEditorHost.Children.Add(row);
        }

        if (definition.BranchesEditable)
        {
            var addRow = new SettingRowButton
            {
                Label = "新增分支",
                Value = "+ 添加"
            };
            addRow.Click += async (_, _) =>
            {
                var added = await EditFunctionBranchAsync(new FunctionBranch(string.Empty, string.Empty));
                if (added is null)
                {
                    return;
                }

                if (entry.Branches.Any(branch => string.Equals(branch.Code, added.Value.Code, StringComparison.OrdinalIgnoreCase)))
                {
                    ShowFloatingTip(InfoBarSeverity.Warning, "分支代号重复", added.Value.Code);
                    return;
                }

                var branches = entry.Branches
                    .Append(new FunctionBranch(added.Value.Code, added.Value.Remark))
                    .ToList();
                await SaveFunctionEntryAsync(entry with { Branches = branches });
            };
            FunctionEditorHost.Children.Add(addRow);
        }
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

    private async Task<(string Code, string Remark)?> EditFunctionBranchAsync(FunctionBranch branch)
    {
        var codeBox = new TextBox
        {
            Text = branch.Code,
            Header = "实际代号",
            PlaceholderText = "例如：Sunshine",
            MinWidth = 420
        };
        var remarkBox = new TextBox
        {
            Text = branch.Remark,
            Header = "备注",
            PlaceholderText = "例如：阳光特效",
            MinWidth = 420
        };
        var form = ToolboxDialog.BuildForm(
            ToolboxDialog.BuildField("实际代号", codeBox),
            ToolboxDialog.BuildField("备注", remarkBox));
        if (!await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "编辑分支", form, "确定", "取消"))
        {
            return null;
        }

        var code = codeBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(code))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "分支代号不能为空", "分支代号会拼在主函数代号后面。");
            return null;
        }

        return (code, remarkBox.Text.Trim());
    }

    private async Task EditFunctionBranchFromMenuAsync(FunctionEntry entry, FunctionBranch branch)
    {
        var edited = await EditFunctionBranchAsync(branch);
        if (edited is null)
        {
            return;
        }

        var branches = entry.Branches
            .Select(item => string.Equals(item.Code, branch.Code, StringComparison.OrdinalIgnoreCase)
                ? new FunctionBranch(edited.Value.Code, edited.Value.Remark)
                : item)
            .ToList();
        if (branches.Count(item => string.Equals(item.Code, edited.Value.Code, StringComparison.OrdinalIgnoreCase)) > 1)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "分支代号重复", edited.Value.Code);
            return;
        }

        await SaveFunctionEntryAsync(entry with { Branches = branches });
    }

    private async Task DeleteFunctionBranchAsync(FunctionEntry entry, FunctionBranch branch)
    {
        var confirmed = await ShowDeleteConfirmDialogAsync(
            "删除分支",
            $"确定删除分支 {branch.Code} 吗？已经写到剧情里的取值不会自动清空。");
        if (!confirmed)
        {
            return;
        }

        await SaveFunctionEntryAsync(entry with
        {
            Branches = entry.Branches
                .Where(item => !string.Equals(item.Code, branch.Code, StringComparison.OrdinalIgnoreCase))
                .ToList()
        });
    }

    private async Task<bool> SaveFunctionEntryAsync(FunctionEntry updated)
    {
        if (_currentAssetLibrary is null)
        {
            return false;
        }

        var indicator = updated.Indicator.Trim();
        var name = updated.Name.Trim();

        // 新建时名称/代号往往是一行一行填的：先留在草稿里，等两项都齐了再写文件，
        // 避免“填了名称却因为代号为空被丢掉”。
        if (_isCreatingFunction && (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(indicator)))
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

        if (string.IsNullOrWhiteSpace(name))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "名称不能为空", "先填中文名称再保存。");
            return false;
        }

        if (string.IsNullOrWhiteSpace(indicator))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "主函数代号不能为空", "先填代号再保存。");
            return false;
        }

        if (indicator.Contains('_') || indicator.Contains('/') || indicator.Any(char.IsWhiteSpace))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "主函数代号不合法", "代号里不要有下划线、斜杠或空格。");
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

        var functions = StoryFunctionService.ReadFunctions(_currentAssetLibrary, _jsonOptions);
        if (functions.Any(function =>
                !string.Equals(function.Id, updated.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(function.Indicator, indicator, StringComparison.OrdinalIgnoreCase)))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "主函数已存在", indicator);
            return false;
        }

        var requestedType = FunctionTypeIds.Resolve(updated);
        var kind = StoryFunctionService.ResolveKind(updated with
        {
            Type = requestedType,
            Kind = FunctionKind.Auto
        });
        var type = FunctionTypeIds.FromKind(kind, updated);
        var normalized = updated with
        {
            Indicator = indicator,
            Name = updated.Name.Trim(),
            Description = updated.Description?.Trim() ?? string.Empty,
            Type = type,
            Kind = kind,
            BranchMode = StoryFunctionService.ToBranchMode(kind)
        };

        StoryFunctionService.WriteFunction(_currentAssetLibrary, normalized, _jsonOptions);
        _currentFunctionEntry = normalized;
        if (_isCreatingFunction)
        {
            _isCreatingFunction = false;
            _currentFunctionId = normalized.Id;
            UpdateFunctionLayerEntry(normalized.Id);
        }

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
