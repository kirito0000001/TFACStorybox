using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private void UpdateStoryEditorHeader()
        {
            if (_currentStoryChapter is null)
            {
                return;
            }

            _storyEditorViewModel.Title = $"{_currentStoryChapter.Name} / {BuildCurrentStoryChapterSectionCode()}";
        }

        /// <summary>
        /// 特殊音效候选（只读展示用）：编号和 <see cref="ChooseStorySoundEffectIndexAsync"/> 完全同一套。
        /// 检查器里「播放一次性特殊音效」那一行靠它把下标翻译成素材名。
        /// </summary>
        private List<StoryAssetChoice> GetStorySoundEffectChoices()
        {
            if (_currentStoryAssetLibrary is null)
            {
                return [];
            }

            return GetStorySoundEffectPaths()
                .Select((path, index) =>
                {
                    var (cardTitle, cardSubtitle) = AudioAssetService.BuildCardText(AudioAssetKind.SoundEffect, path);
                    var name = string.IsNullOrWhiteSpace(cardTitle) ? cardSubtitle : cardTitle;
                    return new StoryAssetChoice(index, name, AudioPath: path);
                })
                .ToList();
        }

        /// <summary>
        /// 道具图候选，编号和 <see cref="ChooseStoryItemIndexAsync"/> 使用同一套顺序。
        /// 检查器里「显示道具」那一行靠它把下标翻译成道具名。
        ///
        /// <para>下标 = <see cref="ImageSetService.GetFilePaths"/> 的顺序，和素材库里
        /// <c>Item00_戒指.png</c> 那个编号一致（重排时两者一起变，见 ApplyPropImageOrderAsync）。</para>
        /// </summary>
        private List<StoryAssetChoice> GetStoryItemChoices()
        {
            if (_currentStoryAssetLibrary is null)
            {
                return [];
            }

            return GetStoryPropPaths()
                .Select((path, index) =>
                {
                    // 备注可能是空的 —— 退回文件名，别只给一个号。
                    var remark = ImageSetService.ParseFileName(path, ImageSetPrefix.Prop).Remark;
                    var name = string.IsNullOrWhiteSpace(remark)
                        ? Path.GetFileNameWithoutExtension(path)
                        : remark;
                    return new StoryAssetChoice(index, name, PreviewPath: path);
                })
                .ToList();
        }

        /// <summary>「播放视频」候选（只读展示用）：编号和 <see cref="ChooseStoryVideoIndexAsync"/> 同一套。</summary>
        private List<StoryAssetChoice> GetStoryVideoChoices()
        {
            if (_currentStoryAssetLibrary is null)
            {
                return [];
            }

            return GetStoryVideoPaths()
                .Select((path, index) =>
                {
                    var (cardTitle, cardSubtitle) = VideoAssetService.BuildCardText(path);
                    var name = string.IsNullOrWhiteSpace(cardTitle) ? cardSubtitle : cardTitle;
                    return new StoryAssetChoice(index, name);
                })
                .ToList();
        }

        /// <summary>
        /// 把「本句检查器」刷成当前这一句的。
        ///
        /// 判定与文案都在 <see cref="StoryRowInspectorService"/>（号越界 = 无、未登记函数要标、
        /// 转场是"本句先应用"还是"沿用"），这里只负责把结果赋给 ViewModel。
        /// </summary>
        private void UpdateStoryToolbarCurrentInfo(IReadOnlyList<FunctionEntry>? functions = null)
        {
            if (_storyRows.Count == 0)
            {
                return;
            }

            // 持续状态（到这一句为止）：BGM 有没有被前面的 BGM_Stop 关掉。
            // 直接从前缀状态表查，和播放器走的是同一份口径。
            // 代号可改 → 先刷新语义取值（BGM 开始/停止、转场代号），再查。
            var functionCatalog = functions ?? GetStoryFunctions();
            _storyPersistentState.Semantics = StoryFunctionService.ResolveSemantics(functionCatalog);
            var bgmSuppressed = _storyPersistentState.IsBgmSuppressed(_storyRows, _currentStoryRowIndex);
            var itemChoices = GetStoryItemChoices();
            var snapshot = StoryRowInspectorService.Build(
                _storyRows[_currentStoryRowIndex],
                GetStoryBackgroundChoices(),
                GetStoryBgmChoices(),
                GetStorySceneChoices(),
                functionCatalog,
                GetCurrentStoryChoiceValues(),
                _storyEditorViewModel.Document,
                _storyBackgroundTransitionMode,
                bgmSuppressed,
                _storyPersistentState.Semantics.TransitionIndicator,
                GetStorySoundEffectChoices(),
                GetStoryVideoChoices(),
                itemChoices);

            // 转场模式是**有状态**的：本句的函数可能把它改掉，后面的句沿用这个值。
            _storyBackgroundTransitionMode = snapshot.TransitionMode;
            _storyEditorViewModel.CurrentBackgroundText = snapshot.BackgroundText;
            _storyEditorViewModel.CurrentBgmText = snapshot.BgmText;
            _storyEditorViewModel.CurrentSceneText = snapshot.SceneText;
            _storyEditorViewModel.CurrentBackgroundValue = snapshot.BackgroundValue;
            _storyEditorViewModel.CurrentBgmRowValue = snapshot.BgmRowValue;
            _storyEditorViewModel.CurrentSceneRowValue = snapshot.SceneRowValue;
            _storyEditorViewModel.CurrentAssetWarningText = snapshot.AssetWarningText;
            _storyEditorViewModel.CurrentVoiceStatusText = BuildCurrentStoryVoiceStatusText();
            _storyEditorViewModel.CurrentVoiceStatusTip = BuildCurrentStoryVoiceStatusTip();
            _storyEditorViewModel.HasCurrentFunction = snapshot.HasFunction;
            _storyEditorViewModel.HasMultipleCurrentFunctions = snapshot.HasMultipleFunctions;
            _storyEditorViewModel.HasCurrentChoices = snapshot.HasChoices;
            _storyEditorViewModel.SetCurrentChoiceItems(snapshot.ChoiceItems);
            _storyEditorViewModel.CurrentTransitionText = snapshot.TransitionText;
            _storyEditorViewModel.SetCurrentFunctionItems(snapshot.FunctionRows);

            // 本函数是所有检查器更新的统一出口；说话人分区也在这里刷新，
            // 避免改服装/表情/滤镜等十余条路径各自遗漏刷新。
            UpdateStorySpeakerInspector();
            UpdateStoryPersistingFunctionsInspector(itemChoices, functionCatalog);
        }

        /// <summary>
        /// 这一句有没有语音：查项目语音映射（按稳定行 ID），再看文件还在不在。
        /// 和真正播放语音用的是同一个键，所以"检查器说有、实际不响"不会出现。
        /// </summary>
        private string BuildCurrentStoryVoiceStatusText()
        {
            if (_currentProject is null || _currentStoryChapter is null || _storyRows.Count == 0)
            {
                return "无";
            }

            var rowKey = ProjectTextDataService.BuildStableTextRowId(
                _currentStoryChapter.Code,
                _storyRows[_currentStoryRowIndex].StableId);
            var voicePath = _projectVoiceMapState.GetPath(rowKey, StoryVoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath))
            {
                return "无";
            }

            // 直接显示映射结果，具体文件名放入 tooltip。
            return File.Exists(voicePath) ? "有" : "有（文件缺失）";
        }

        /// <summary>
        /// 「语音」行的悬停提示：有语音时给文件名，没有就说明去哪配。
        ///
        /// <para>状态文字只能说「有 / 无」，但排错时最先要看的是"到底是哪个文件"，
        /// 所以这里把文件名（或缺失原因）带上。</para>
        /// </summary>
        private string BuildCurrentStoryVoiceStatusTip()
        {
            if (_currentProject is null || _currentStoryChapter is null || _storyRows.Count == 0)
            {
                return "打开语音设置并定位到这一句";
            }

            var rowKey = ProjectTextDataService.BuildStableTextRowId(
                _currentStoryChapter.Code,
                _storyRows[_currentStoryRowIndex].StableId);
            var voicePath = _projectVoiceMapState.GetPath(rowKey, StoryVoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath))
            {
                return "这一句还没有语音。点这一行打开语音设置并定位到它。";
            }

            return File.Exists(voicePath)
                ? $"{System.IO.Path.GetFileName(voicePath)}\n点这一行打开语音设置并定位到它。"
                : $"已映射但文件不存在：{voicePath}";
        }

        /// <summary>
        /// 函数列被改过后的统一收尾：重算前缀状态、刷新检查器，并重刷预览
        /// （道具图可见性由自定义函数决定，函数变化会影响预览）。
        /// </summary>
        private void RefreshCurrentStoryFunctionStateAfterEdit()
        {
            RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            UpdateStoryToolbarCurrentInfo();
            _ = RefreshStoryPreviewAsync();
        }

        private void ClearStoryFunction()
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var removedChoices = GetCurrentStoryChoiceValues();
            if (!string.IsNullOrWhiteSpace(_storyRows[_currentStoryRowIndex].Get("Custom")))
            {
                CaptureStoryUndoState("清空当前句函数");
            }

            _storyRows[_currentStoryRowIndex].Set("Custom", string.Empty);
            var migratedChoiceNotes = RemoveUnusedStoryChoiceNotes(removedChoices);
            QueueCurrentStoryDocumentSave(choiceNotes: migratedChoiceNotes);
            RefreshCurrentStoryFunctionStateAfterEdit();
            ShowStoryStatus(InfoBarSeverity.Success, "函数已清空", "当前句的 Custom 字段已清空。");
        }

        private void ClearCurrentStoryRow()
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var currentName = _storyRows[_currentStoryRowIndex].Get("Name");
            var removedChoices = GetCurrentStoryChoiceValues();
            CaptureStoryUndoState("清空当前行数据");
            var row = StoryDocument.CreateEmptyRow();
            row.StableId = _storyRows[_currentStoryRowIndex].StableId;
            row.Set("Name", currentName);
            _storyRows[_currentStoryRowIndex] = row;
            var migratedChoiceNotes = RemoveUnusedStoryChoiceNotes(removedChoices);
            QueueCurrentStoryDocumentSave(choiceNotes: migratedChoiceNotes);
            ClearStoryFunctionTips();
            StopStoryEditorAudio();
            RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            LoadStoryRowIntoUi();
            ShowStoryStatus(InfoBarSeverity.Success, "当前行已清空", "已保留句子位置并重置当前行数据。");
        }

        private async Task ChooseStoryFunctionAsync()
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var functions = GetStoryFunctions();
            if (functions.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可用函数", "当前项目绑定的素材库里还没有函数卡。");
                return;
            }

            var function = await _functionDialogService.SelectFunctionAsync(
                "填写函数",
                functions,
                BuildNextStoryChoiceFunctionIndicator());
            if (function is null)
            {
                return;
            }

            _pendingStoryChoiceNotes = null;
            CaptureStoryUndoState("添加函数");
            var functionValue = await BuildStoryFunctionValueAsync(function, functions);
            if (functionValue is null)
            {
                _storyEditorViewModel.UndoService.CancelPending();
                _pendingStoryChoiceNotes = null;
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var currentValue = row.Get("Custom").Trim();
            // 道具图开关（ItemShow / ItemOFF）是互斥的一对，先摘掉旧的那条再追加。
            // 其它函数原样拼在后面 —— ApplyStoryItemToggleExclusion 只处理这一对。
            var merged = string.IsNullOrWhiteSpace(currentValue) ? functionValue : $"{currentValue}/{functionValue}";
            row.Set("Custom", ApplyStoryItemToggleExclusion(merged, functionValue, functions));
            QueueCurrentStoryDocumentSave(choiceNotes: _pendingStoryChoiceNotes);
            _pendingStoryChoiceNotes = null;
            RefreshCurrentStoryFunctionStateAfterEdit();
            ShowStoryStatus(InfoBarSeverity.Success, "函数已填写", functionValue);
            await ApplyCurrentStoryRowMediaAndFunctionAsync();
        }

        private async Task RemoveStoryFunctionAsync()
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var functions = StoryFunctionService.SplitFunctionValues(row.Get("Custom")).ToList();
            if (functions.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可移除函数", "当前句还没有填写函数。");
                return;
            }

            var selected = await _storyDialogService.SelectSimpleChoiceAsync(
                "移除函数",
                functions.Select((function, index) => new StoryObjectChoice(index.ToString(), function, index)).ToList());
            if (selected is not int selectedIndex || selectedIndex < 0 || selectedIndex >= functions.Count)
            {
                return;
            }

            var removed = functions[selectedIndex];
            CaptureStoryUndoState("移除函数");
            functions.RemoveAt(selectedIndex);
            row.Set("Custom", string.Join("/", functions));
            var migratedChoiceNotes = RemoveUnusedStoryChoiceNotes([removed]);
            QueueCurrentStoryDocumentSave(choiceNotes: migratedChoiceNotes);
            RefreshCurrentStoryFunctionStateAfterEdit();
            ShowStoryStatus(InfoBarSeverity.Success, "函数已移除", removed);
            await ApplyCurrentStoryRowMediaAndFunctionAsync();
        }

        /// <summary>
        /// 点「函数」那一行：弹出这一项的操作菜单（删除 / 更换取值 / 详情）。
        /// 菜单在代码里搭而不是 XAML 里绑命令，是因为要按"这条值属于哪条函数"动态开关"更换取值"。
        /// </summary>
        private void StoryFunctionRow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: StoryFunctionRow rowValue } button)
            {
                return;
            }

            var functions = GetStoryFunctions();
            var function = FindStoryFunctionForValue(functions, rowValue.Value);
            var flyout = new MenuFlyout();

            var changeItem = new MenuFlyoutItem
            {
                Text = "更换取值…",
                // 未登记的函数没有候选可算；选项函数的取值要在「选项与分支」里改。
                IsEnabled = function is not null && !StoryFunctionService.IsChoiceFunctionTemplate(function)
            };
            changeItem.Click += async (_, _) => await ReplaceStoryFunctionValueAsync(rowValue);
            flyout.Items.Add(changeItem);

            var detailsItem = new MenuFlyoutItem { Text = "函数详情…" };
            detailsItem.Click += async (_, _) => await ShowStoryFunctionDetailsAsync(rowValue);
            flyout.Items.Add(detailsItem);

            flyout.Items.Add(new MenuFlyoutSeparator());

            var removeItem = new MenuFlyoutItem
            {
                Text = "删除这一项",
                Icon = new SymbolIcon(Symbol.Delete)
            };
            removeItem.Click += async (_, _) => await RemoveStoryFunctionValueAsync(rowValue);
            flyout.Items.Add(removeItem);

            flyout.ShowAt(button);
        }

        private static FunctionEntry? FindStoryFunctionForValue(
            IReadOnlyList<FunctionEntry> functions,
            string value)
        {
            return functions.FirstOrDefault(function => StoryFunctionService.ValueBelongsTo(function, value));
        }

        /// <summary>删掉本句函数里的一整项（值可能是 <c>BGM_Start</c> / <c>Scene_3</c> 这种）。</summary>
        private async Task RemoveStoryFunctionValueAsync(StoryFunctionRow rowValue)
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var values = StoryFunctionService.SplitFunctionValues(row.Get("Custom")).ToList();
            var index = values.FindIndex(value =>
                string.Equals(value.Trim(), rowValue.Value.Trim(), StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有找到这个函数", rowValue.Value);
                return;
            }

            CaptureStoryUndoState("删除本句函数");
            var removed = values[index];
            values.RemoveAt(index);
            row.Set("Custom", string.Join("/", values));
            var migratedChoiceNotes = RemoveUnusedStoryChoiceNotes([removed]);
            QueueCurrentStoryDocumentSave(choiceNotes: migratedChoiceNotes);
            RefreshCurrentStoryFunctionStateAfterEdit();
            ShowStoryStatus(InfoBarSeverity.Success, "函数已删除", removed);
            await ApplyCurrentStoryRowMediaAndFunctionAsync();
        }

        /// <summary>
        /// 换掉这一项的取值：走和「添加函数」同一套取值选择（分支 / 章节跳转 / 小节 / 特殊音效），
        /// 只是换完之后**原位替换**，不新加一项。
        /// </summary>
        private async Task ReplaceStoryFunctionValueAsync(StoryFunctionRow rowValue)
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var functions = GetStoryFunctions();
            var function = FindStoryFunctionForValue(functions, rowValue.Value);
            if (function is null)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "未登记的函数", "素材库里没有这条函数，先把函数卡建出来再换取值。");
                return;
            }

            if (StoryFunctionService.IsChoiceFunctionTemplate(function))
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "选项请用选项编辑器改", "这是选项函数，取值对应一组选项，请用「选项与分支」修改。");
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var values = StoryFunctionService.SplitFunctionValues(row.Get("Custom")).ToList();
            var index = values.FindIndex(value =>
                string.Equals(value.Trim(), rowValue.Value.Trim(), StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return;
            }

            var newValue = await BuildStoryFunctionValueAsync(function, functions);
            if (string.IsNullOrWhiteSpace(newValue) ||
                string.Equals(newValue, values[index], StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            CaptureStoryUndoState("更换函数取值");
            var oldValue = values[index];
            values[index] = newValue;
            // 道具图开关互斥，同一句里不能同时留下显示和关闭两条（见 ApplyStoryItemToggleExclusion）。
            row.Set("Custom", ApplyStoryItemToggleExclusion(string.Join("/", values), newValue, functions));
            var migratedChoiceNotes = RemoveUnusedStoryChoiceNotes([oldValue]);
            QueueCurrentStoryDocumentSave(choiceNotes: migratedChoiceNotes);
            RefreshCurrentStoryFunctionStateAfterEdit();
            ShowStoryStatus(InfoBarSeverity.Success, "函数取值已更换", $"{oldValue} → {newValue}");
            await ApplyCurrentStoryRowMediaAndFunctionAsync();
        }

        /// <summary>只读看这条函数的定义：取的是哪张函数卡、什么分支模式、有哪些分支。</summary>
        private async Task ShowStoryFunctionDetailsAsync(StoryFunctionRow rowValue)
        {
            var function = FindStoryFunctionForValue(GetStoryFunctions(), rowValue.Value);

            // ChapterShow_2 这类存储格式是「代号_分支码」，显示时要按函数的取值规则翻译；
            // 分支上写了备注就该显示备注，没写才退回分支码 —— 翻译规则在
            // StoryFunctionService.DescribeFunctionValue，和检查器里那一栏同一份，
            // 别在这儿再写一套。
            var displayValue = function is null
                ? rowValue.Value
                : StoryFunctionService.DescribeFunctionValue(function, rowValue.Value);
            // 翻译结果和原始值不一样时两个都给（前面是人话，括号里是表里真正存的东西）——
            // 对着 CSV 排查的时候还要用原值。
            var lines = new List<string>
            {
                string.Equals(displayValue, rowValue.Value, StringComparison.Ordinal)
                    ? $"本句取值：{rowValue.Value}"
                    : $"本句取值：{displayValue}（{rowValue.Value}）"
            };
            if (function is null)
            {
                lines.Add("状态：素材库里没有登记这条函数（检查器里标着「未登记函数」）。");
                lines.Add("处理：到素材库 → 函数 新建同名的函数卡，或者把这一项删掉。");
            }
            else
            {
                lines.Add($"函数名：{function.Name}");
                lines.Add($"代号：{function.Indicator}");
                lines.Add($"分类：{(string.IsNullOrWhiteSpace(function.Category) ? "（未分类）" : function.Category)}");
                lines.Add($"分支模式：{DescribeFunctionBranchMode(function.BranchMode)}");
                lines.Add(function.Branches.Count == 0
                    ? "分支：无（代号本身就是取值）"
                    : "分支：" + string.Join("、", function.Branches.Select(branch =>
                        string.IsNullOrWhiteSpace(branch.Remark) ? branch.Code : $"{branch.Code}（{branch.Remark}）")));
                if (!string.IsNullOrWhiteSpace(function.Description))
                {
                    lines.Add($"说明：{function.Description}");
                }
            }

            await _dialogService.ShowAsync(new DialogRequest(
                "函数详情",
                string.Join(Environment.NewLine, lines),
                "好",
                "关闭"));
        }

        private static string DescribeFunctionBranchMode(FunctionBranchMode mode)
        {
            return mode switch
            {
                FunctionBranchMode.Fixed => "固定分支（取值从分支表里选）",
                FunctionBranchMode.AssetIndex => "按素材下标（取值来自素材目录）",
                FunctionBranchMode.Numeric => "数值取值（代号_数字，数字在剧情编辑器里输入）",
                FunctionBranchMode.Text => "文本取值（代号_文本，文本在剧情编辑器里输入）",
                FunctionBranchMode.Toggle => "开关取值（代号_ON / 代号_OFF，剧情编辑器里二选一）",
                FunctionBranchMode.System => "系统内置（取值自动生成）",
                _ => "无分支"
            };
        }

        /// <summary>
        /// 剧情编辑器使用的函数表，顺序遵循素材库配置的 <c>Order</c>（1..N）。
        /// </summary>
        private List<FunctionEntry> GetStoryFunctions()
        {
            return _currentStoryAssetLibrary is null
                ? []
                : StoryFunctionService.ReadFunctions(_currentStoryAssetLibrary, _jsonOptions);
        }
    }
}
