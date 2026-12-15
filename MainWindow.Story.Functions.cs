using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// Choice 函数名里的「章节-小节」前缀迁移 —— **逻辑已下沉**到
        /// <see cref="StoryChoiceFunctionService.NormalizeChoiceFunctionPrefixes"/>，
        /// 这里只剩"把当前章节状态喂进去、把结果带回给调用点"这一层。
        ///
        /// 调用点有四处，全都在小节结构变化之后：打开章节、拆分小节、合并小节、删除当前句。
        /// </summary>
        private bool NormalizeStoryChoiceFunctionPrefixes(out StoryChoiceNoteState? migratedChoiceNotes)
        {
            var migration = StoryChoiceFunctionService.NormalizeChoiceFunctionPrefixes(
                _storyEditorViewModel.Document,
                _currentStoryChapter?.Code,
                _currentProject?.Code);
            migratedChoiceNotes = migration.MigratedChoiceNotes;
            return migration.Changed;
        }

        private void UpdateStoryEditorHeader()
        {
            if (_currentStoryChapter is null)
            {
                return;
            }

            _storyEditorViewModel.Title = $"{_currentStoryChapter.Name} / {BuildCurrentStoryChapterSectionCode()}";
        }

        /// <summary>
        /// 把「本句检查器」刷成当前这一句的。
        ///
        /// 判定与文案都在 <see cref="StoryRowInspectorService"/>（号越界 = 无、未登记函数要标、
        /// 转场是"本句先应用"还是"沿用"），这里只负责把结果赋给 ViewModel。
        /// </summary>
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

            return AudioAssetService.GetFilePaths(GetSoundEffectFolderPath(_currentStoryAssetLibrary))
                .Select((path, index) =>
                {
                    var (cardTitle, cardSubtitle) = AudioAssetService.BuildCardText(AudioAssetKind.SoundEffect, path);
                    var name = string.IsNullOrWhiteSpace(cardTitle) ? cardSubtitle : cardTitle;
                    return new StoryAssetChoice(index, name, AudioPath: path);
                })
                .ToList();
        }

        /// <summary>
        /// 道具图候选（2026-12-05）：编号和 <see cref="ChooseStoryItemIndexAsync"/> 完全同一套。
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

            return ImageSetService.GetFilePaths(GetPropImageFolderPath(_currentStoryAssetLibrary))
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

            return VideoAssetService.GetFilePaths(GetVideoFolderPath(_currentStoryAssetLibrary))
                .Select((path, index) =>
                {
                    var (cardTitle, cardSubtitle) = VideoAssetService.BuildCardText(path);
                    var name = string.IsNullOrWhiteSpace(cardTitle) ? cardSubtitle : cardTitle;
                    return new StoryAssetChoice(index, name);
                })
                .ToList();
        }

        private void UpdateStoryToolbarCurrentInfo()
        {
            if (_storyRows.Count == 0)
            {
                return;
            }

            // 持续状态（到这一句为止）：BGM 有没有被前面的 BGM_Stop 关掉。
            // 直接从前缀状态表查，和播放器走的是同一份口径。
            // 代号可改 → 先刷新语义取值（BGM 开始/停止、转场代号），再查。
            RefreshStoryFunctionSemantics();
            var bgmSuppressed = _storyPersistentState.IsBgmSuppressed(_storyRows, _currentStoryRowIndex);
            var snapshot = StoryRowInspectorService.Build(
                _storyRows[_currentStoryRowIndex],
                GetStoryBackgroundChoices(),
                GetStoryBgmChoices(),
                GetStorySceneChoices(),
                GetStoryFunctions(),
                GetCurrentStoryChoiceValues(),
                _storyEditorViewModel.Document,
                GetCurrentStorySection(),
                _storyBackgroundTransitionMode,
                bgmSuppressed,
                _storyPersistentState.Semantics.TransitionIndicator,
                GetStorySoundEffectChoices(),
                GetStoryVideoChoices(),
                GetStoryItemChoices());

            // 转场模式是**有状态**的：本句的函数可能把它改掉，后面的句沿用这个值。
            _storyBackgroundTransitionMode = snapshot.TransitionMode;
            _storyEditorViewModel.CurrentBackgroundText = snapshot.BackgroundText;
            _storyEditorViewModel.CurrentBgmText = snapshot.BgmText;
            _storyEditorViewModel.CurrentSceneText = snapshot.SceneText;
            _storyEditorViewModel.CurrentBackgroundValue = snapshot.BackgroundValue;
            _storyEditorViewModel.CurrentBgmValue = snapshot.BgmValue;
            _storyEditorViewModel.CurrentSceneValue = snapshot.SceneValue;
            _storyEditorViewModel.CurrentBgmRowValue = snapshot.BgmRowValue;
            _storyEditorViewModel.CurrentSceneRowValue = snapshot.SceneRowValue;
            _storyEditorViewModel.CurrentBgmStatusText = snapshot.BgmStatusText;
            _storyEditorViewModel.CurrentBgmStatusTip = snapshot.BgmStatusTip;
            _storyEditorViewModel.CurrentAssetWarningText = snapshot.AssetWarningText;
            _storyEditorViewModel.CurrentVoiceStatusText = BuildCurrentStoryVoiceStatusText();
            _storyEditorViewModel.CurrentVoiceStatusTip = BuildCurrentStoryVoiceStatusTip();
            _storyEditorViewModel.CurrentFunctionText = snapshot.FunctionText;
            _storyEditorViewModel.HasCurrentFunction = snapshot.HasFunction;
            _storyEditorViewModel.HasMultipleCurrentFunctions = snapshot.HasMultipleFunctions;
            _storyEditorViewModel.HasCurrentChoices = snapshot.HasChoices;
            _storyEditorViewModel.SetCurrentBranchItems(snapshot.BranchItems);
            _storyEditorViewModel.SetCurrentChoiceItems(snapshot.ChoiceItems);
            _storyEditorViewModel.CurrentTransitionText = snapshot.TransitionText;
            _storyEditorViewModel.HasCurrentTransitionFunction = snapshot.HasTransitionFunction;
            _storyEditorViewModel.SetCurrentFunctionItems(snapshot.FunctionRows);

            // 「说话人」分区（角色 / 服装 / 表情 / 滤镜）**挂在这里刷**，2026-12-04 修。
            //
            // ⚠️ 为什么必须挂在这个函数里：它是"本句检查器"的**唯一出口** ——
            // 换句、撤销、换图层、换素材、连续更换、函数增删全都走它。
            // 之前分区只在 UpdateStorySpeakerButton 里刷，而那条路径只有"换说话人"会走到，
            // 于是改服装/表情/滤镜之后右栏一直是旧值（用户报的「改了参数右栏不刷新」）。
            //
            // 挂在这儿的好处是**不用去十几个编辑入口各加一行** ——
            // 那种做法漏一处就是一个新的"不刷新"。
            UpdateStorySpeakerInspector();
            UpdateStoryPersistingFunctionsInspector();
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

            // 2026-12-04：文案改成「有 / 缺文件」。原来写「已映射」——
            // 那是**实现层**的说法（映射表里有这条），坐在编辑器前的人看不出"到底有没有语音"。
            // 现在直接说结果，文件名放 tooltip（太长，塞进这一行会被截）。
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
        /// 函数列被改过之后**唯一的收尾出口**（增 / 删 / 改取值 / 清空都走它）。
        ///
        /// <para>⚠️ <b>必须连预览一起刷</b>（2026-12-05 用户：「顾头不顾尾，关闭怎么没做」）。
        ///
        /// 原来这里只有"重算前缀状态 + 刷右栏"，不刷预览 —— 因为在此之前，
        /// 改函数从来不影响预览区（BGM / 音效 / 视频都是"播一下"，背景和立绘另有入口）。
        /// 但道具图是**画在预览区**的：加了 <c>ItemOFF</c> 之后右栏立刻变成
        /// 「关闭道具图显示」，屏幕上那张道具图却一直挂着，要切到别的句子再切回来才消失。
        ///
        /// 所以把预览刷新挂到这个公共出口上，不再去"增 / 删 / 改"三条路径各加一行 ——
        /// 那正是本项目反复踩过的坑（漏一处就是一个新的"不刷新"）。</para>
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
            var functionValue = await BuildStoryFunctionValueAsync(function);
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
            row.Set("Custom", ApplyStoryItemToggleExclusion(merged, functionValue, GetStoryFunctions()));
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

            var function = FindStoryFunctionForValue(rowValue.Value);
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

        private FunctionEntry? FindStoryFunctionForValue(string value)
        {
            return GetStoryFunctions().FirstOrDefault(function => StoryFunctionService.ValueBelongsTo(function, value));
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

            var function = FindStoryFunctionForValue(rowValue.Value);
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

            var newValue = await BuildStoryFunctionValueAsync(function);
            if (string.IsNullOrWhiteSpace(newValue) ||
                string.Equals(newValue, values[index], StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            CaptureStoryUndoState("更换函数取值");
            var oldValue = values[index];
            values[index] = newValue;
            // 道具图开关互斥：原来写的是 ItemShow_3，换成 ItemShow_5 或 ItemOFF 时，
            // 同一句里不该同时留着两条（见 ApplyStoryItemToggleExclusion）。
            row.Set("Custom", ApplyStoryItemToggleExclusion(string.Join("/", values), newValue, GetStoryFunctions()));
            var migratedChoiceNotes = RemoveUnusedStoryChoiceNotes([oldValue]);
            QueueCurrentStoryDocumentSave(choiceNotes: migratedChoiceNotes);
            RefreshCurrentStoryFunctionStateAfterEdit();
            ShowStoryStatus(InfoBarSeverity.Success, "函数取值已更换", $"{oldValue} → {newValue}");
            await ApplyCurrentStoryRowMediaAndFunctionAsync();
        }

        /// <summary>只读看这条函数的定义：取的是哪张函数卡、什么分支模式、有哪些分支。</summary>
        private async Task ShowStoryFunctionDetailsAsync(StoryFunctionRow rowValue)
        {
            var function = FindStoryFunctionForValue(rowValue.Value);

            // 「本句取值」不能直接甩原始值（2026-12-06 用户：「不应该写死，要按自己写的分支显示」）。
            //
            // ChapterShow_2 这种在表里存的是「代号_分支码」，但那只是**存储格式**。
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
        /// 剧情编辑器用的函数表：**顺序就是素材库「函数」里调好的那个顺序**（<c>Order</c> 1..N）。
        ///
        /// 这里原来还过一遍"按使用频率重排"（BGM 永远第一、然后特效…），结果是：
        /// 用户在素材库里把 播放音效 拖到第一张卡，剧情编辑器「填写函数」的列表仍然把 BGM 顶在最前
        ///（用户 2026-11-25 报的）。排序权只该有一处 —— 素材库那边，这里原样用。
        /// </summary>
        private List<FunctionEntry> GetStoryFunctions()
        {
            return _currentStoryAssetLibrary is null
                ? []
                : StoryFunctionService.ReadFunctions(_currentStoryAssetLibrary, _jsonOptions);
        }

        private async Task<string?> BuildStoryFunctionValueAsync(FunctionEntry function)
        {
            var indicator = function.Indicator.Trim();
            var kind = StoryFunctionService.ResolveKind(function);

            if (kind == FunctionKind.Choice)
            {
                var choiceIndicator = BuildNextStoryChoiceFunctionIndicator();
                var choiceResult = await ShowStoryChoiceEditorAsync(
                    choiceIndicator,
                    StoryBranchService.GetTargetOptions(_storyEditorViewModel.Document));
                if (choiceResult is null)
                {
                    return null;
                }

                SaveChoiceFunctionDefinition(choiceIndicator, choiceResult);
                return choiceIndicator;
            }

            if (kind == FunctionKind.ChapterJump)
            {
                return await ChooseChapterJumpFunctionValueAsync();
            }

            if (kind == FunctionKind.SegmentJump)
            {
                return await ChooseSegmentJumpFunctionValueAsync();
            }

            // 「播放视频」：值 = 视频分类下标（视频有名字，列出来选）。
            if (kind == FunctionKind.AssetIndex && StoryFunctionService.IsVideoFunctionTemplate(function))
            {
                var videoIndex = await ChooseStoryVideoIndexAsync(function.Name);
                return videoIndex is null ? null : $"{indicator}_{videoIndex.Value}";
            }

            // 「播放一次性特殊音效」：值 = Scene_{特殊音效下标}。
            // ⚠️ 必须在"有分支"之前处理：旧数据里这条函数的分支可能是扫描来的 0..6 快照，
            // 先走分支会把新导入的音效挡住（用户 2026-11-24 报的那条）。
            // 只认内置模板本身 —— 自定义的 AssetIndex 函数下标指向什么由用户自己决定。
            if (kind == FunctionKind.AssetIndex && StoryFunctionService.IsSoundEffectFunctionTemplate(function))
            {
                var soundEffectIndex = await ChooseStorySoundEffectIndexAsync(function.Name);
                return soundEffectIndex is null ? null : $"{indicator}_{soundEffectIndex.Value}";
            }

            // 「显示道具」：值 = ItemShow_{道具图下标}（2026-12-05）。
            // 和特殊音效一样，必须在"有分支"之前拦下 —— 这两条本身没有分支，
            // 会一路落到最后那个 `return indicator`，变成只写个 ItemShow 什么都没说。
            if (StoryFunctionService.IsItemShowFunctionTemplate(function))
            {
                // 本句已经指定过道具就预选上，换的时候不用再找一遍。
                var currentItemIndex = -1;
                if (_storyRows.Count > 0)
                {
                    foreach (var existing in StoryFunctionService.SplitFunctionValues(
                                 _storyRows[_currentStoryRowIndex].Get("Custom")))
                    {
                        if (StoryFunctionService.TryParseItemShowIndex(existing, out var parsedItem, indicator))
                        {
                            currentItemIndex = parsedItem;
                            break;
                        }
                    }
                }

                var itemIndex = await ChooseStoryItemIndexAsync(function.Name, currentItemIndex);
                return itemIndex is null ? null : $"{indicator}_{itemIndex.Value}";
            }

            // 「关闭道具图显示」：取值就是主代号本身，一个开关没有参数。
            if (StoryFunctionService.IsItemOffFunctionTemplate(function))
            {
                return indicator;
            }

            // 「关闭指定特效」的候选**必须用「开启指定特效」的分支表**（2026-12-06）。
            //
            // 两张卡描述的是同一批特效，各存一份就必然会不同步：老数据里 VFXOFF 少了两条
            // （ChromaGlitch / WaterOnce），备注还全空 —— 用户在关闭列表里看到的是一列裸代号，
            // 和开启那边完全对不上。目录归一化会持续把 VFXOFF 的分支表对齐过去
            // （StoryFunctionService.SyncVfxOffBranches），这里直接用对齐后的来源取候选，
            // 值仍然写成 VFXOFF_{code}。
            if (StoryFunctionService.IsVfxOffFunctionTemplate(function))
            {
                var pairedVfx = GetStoryFunctions()
                    .FirstOrDefault(StoryFunctionService.IsVfxOnFunctionTemplate);
                if (pairedVfx is { Branches.Count: > 0 })
                {
                    // 只列"有对应的关闭"的分支：一次性特效（WaterOnce）在 VFXON 那边勾掉之后，
                    // 这里也不该再给一个关不掉的 VFXOFF_x（2026-12-13）。
                    var closableBranches = pairedVfx.Branches
                        .Where(branch => branch.HasClose)
                        .ToList();
                    if (closableBranches.Count == 0)
                    {
                        return null;
                    }

                    var pairedChoices = StoryFunctionService.CreateFunctionBranchChoices(
                        function,
                        closableBranches);
                    return await _storyDialogService.SelectSimpleChoiceAsync(
                        function.Name,
                        pairedChoices) as string;
                }
            }

            // 「数值取值」函数（2026-12-12）：值 = 代号_数字，数字让用户直接敲。
            // 排在"有分支"之前 —— 这类函数没有分支表，落下去只会变成一个裸代号。
            if (StoryFunctionService.ResolveKind(function) == FunctionKind.Numeric)
            {
                var number = await PromptStoryFunctionNumberAsync(function);
                return number is null ? null : $"{indicator}_{number.Value}";
            }

            // 「文本取值」函数：值 = 代号_文本，文本现场输入（Flag_QuestStarted 这种）。
            if (StoryFunctionService.ResolveKind(function) == FunctionKind.Text)
            {
                var textValue = await PromptStoryFunctionTextAsync(function);
                return textValue is null ? null : $"{indicator}_{textValue}";
            }

            // 「开关取值」函数：值 = 代号_ON / 代号_OFF，二选一（2026-12-12）。
            if (StoryFunctionService.ResolveKind(function) == FunctionKind.Toggle)
            {
                var toggleChoices = new List<StoryObjectChoice>
                {
                    new("ON", $"开（{indicator}_ON）", $"{indicator}_ON"),
                    new("OFF", $"关（{indicator}_OFF）", $"{indicator}_OFF")
                };
                return await _storyDialogService.SelectSimpleChoiceAsync(
                    function.Name,
                    toggleChoices) as string;
            }

            // 「运镜」（2026-12-15）：只列**当前章节 + 通用**的分支，
            // 另给一个「反向播放」开关（勾上值后面加 B，M1c1B）。反向不复制分支。
            if (StoryFunctionService.IsCameraFunctionTemplate(function))
            {
                return await ChooseCameraFunctionValueAsync(function);
            }

            // 固定分支（以及老数据里"有分支"的自定义函数）：从分支表里选一个。
            if (function.Branches.Count > 0)
            {
                return await _storyDialogService.SelectSimpleChoiceAsync(
                    function.Name,
                    StoryFunctionService.CreateFunctionBranchChoices(function)) as string;
            }

            if (function.BranchMode is FunctionBranchMode.Fixed or FunctionBranchMode.AssetIndex)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "函数没有可用分支", $"请先到素材库为 {function.Name} 添加分支。");
                return null;
            }

            return indicator;
        }

        /// <summary>
        /// 运镜取值（2026-12-15）：只列**当前章节**的分支 + 通用分支（没有章节前缀的那些）。
        ///
        /// <para>章节判定按代号前缀（章节短码 <c>WHK-M1-00 → M1</c>），和素材库里创建分支时
        /// 用的同一条规则 —— 前缀不带章节的就是跨章控制（KeyTime / NoCM），永远列出来。</para>
        ///
        /// <para>「反向播放」是**值上的标记**（<c>CM_M1c1B</c>），不是分支：
        /// 勾上就在代号后面加 B，游戏侧据此反向播放。</para>
        /// </summary>
        private async Task<string?> ChooseCameraFunctionValueAsync(FunctionEntry function)
        {
            if (_currentProject is null)
            {
                return null;
            }

            var indicator = function.Indicator.Trim();
            var projectCode = _currentProject.Code;
            var chapters = _projectWorkspaceService.GetChapters(_currentProject)
                .OrderBy(chapter => chapter.Code, NaturalSortComparer.Instance)
                .ToList();
            var shortCodes = chapters
                .Select(chapter => StoryFunctionService.GetChapterShortCode(chapter, projectCode))
                .Where(code => !string.IsNullOrWhiteSpace(code))
                // 长的排前面：同时存在 M1 / M10 时，"M10c1" 必须先匹配到 M10，不能算成 M1。
                .OrderByDescending(code => code.Length)
                .ToList();
            var currentShortCode = _currentStoryChapter is null
                ? string.Empty
                : StoryFunctionService.GetChapterShortCode(_currentStoryChapter, projectCode);

            var candidates = function.Branches
                .Select(branch => new
                {
                    Branch = branch,
                    OwnerShortCode = shortCodes.FirstOrDefault(shortCode =>
                        branch.Code.Trim().StartsWith(shortCode, StringComparison.OrdinalIgnoreCase))
                })
                .Where(item =>
                    item.OwnerShortCode is null ||
                    (currentShortCode.Length > 0 &&
                        string.Equals(item.OwnerShortCode, currentShortCode, StringComparison.OrdinalIgnoreCase)))
                // 当前章节的排前面，通用的排最后 —— 常用的跨章控制不用每次都往下翻。
                .OrderBy(item => item.OwnerShortCode is null ? 1 : 0)
                .ThenBy(item => item.Branch.Code, NaturalSortComparer.Instance)
                .ToList();

            if (candidates.Count == 0)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "没有可用的运镜",
                    "当前章节还没有运镜分支，也没有通用运镜。先去素材库给「运镜」建分支。");
                return null;
            }

            // 一列单选（不用 ListView）：这层弹窗外面已经套了 ScrollViewer，
            // ListView 再套一个自己的滚动区，滚轮会打架。
            var optionsPanel = new StackPanel { Spacing = 4 };
            RadioButton? firstOption = null;
            foreach (var item in candidates)
            {
                var label = string.IsNullOrWhiteSpace(item.Branch.Remark)
                    ? item.Branch.Code
                    : $"{item.Branch.Remark} / {item.Branch.Code}";
                if (item.OwnerShortCode is null)
                {
                    label = $"通用 · {label}";
                }

                var option = new RadioButton
                {
                    Content = label,
                    Tag = item.Branch,
                    GroupName = "story-camera-branch"
                };
                optionsPanel.Children.Add(option);
                firstOption ??= option;
            }

            if (firstOption is not null)
            {
                firstOption.IsChecked = true;
            }

            var reverseBox = new CheckBox
            {
                Content = "反向播放（代号后面加 B）"
            };
            var form = ToolboxDialog.BuildForm(
                ToolboxDialog.BuildField(
                    _currentStoryChapter is null ? "运镜" : $"运镜（{_currentStoryChapter.Name}）",
                    optionsPanel),
                ToolboxDialog.BuildField(
                    "反向",
                    reverseBox,
                    "勾上后写成 CM_M1c1B —— 游戏侧对应反向播放。"));
            if (!await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, function.Name, form, "确定", "取消"))
            {
                return null;
            }

            var selected = optionsPanel.Children
                .OfType<RadioButton>()
                .FirstOrDefault(option => option.IsChecked == true);
            if (selected?.Tag is not FunctionBranch selectedBranch)
            {
                return null;
            }

            var suffix = reverseBox.IsChecked == true ? "B" : string.Empty;
            return $"{indicator}_{selectedBranch.Code}{suffix}";
        }

        private async Task<string?> ChooseChapterJumpFunctionValueAsync()
        {
            if (_currentProject is null)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可跳转章节", "当前没有打开项目。");
                return null;
            }

            List<ChapterInfo> chapters = _projectWorkspaceService.GetChapters(_currentProject)
                .OrderBy(chapter => chapter.Code)
                .ToList();
            if (chapters.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可跳转章节", "当前项目还没有章节。");
                return null;
            }

            var choices = StoryFunctionService.CreateChapterJumpChoices(chapters, _currentProject.Code);
            return await _storyDialogService.SelectSimpleChoiceAsync("跳转章节", choices) as string;
        }

        private async Task<string?> ChooseSegmentJumpFunctionValueAsync()
        {
            if (_currentStoryChapter is null || _storyRows.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可跳转小节", "请先打开一个章节。");
                return null;
            }

            var sectionCount = GetCurrentStorySectionCount();
            var choices = StoryFunctionService.CreateSegmentJumpChoices(sectionCount);
            return await _storyDialogService.SelectSimpleChoiceAsync("跳转小节", choices) as string;
        }

        private int GetCurrentStorySectionCount()
        {
            var sectionCount = 1;
            if (_storyRowSections.Count > 0)
            {
                sectionCount = Math.Max(sectionCount, _storyRowSections.Values.DefaultIfEmpty(1).Max());
            }

            foreach (var item in StorySectionComboBox.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag is int section)
                {
                    sectionCount = Math.Max(sectionCount, section);
                }
            }

            if (_currentStoryChapter is not null)
            {
                sectionCount = Math.Max(
                    sectionCount,
                    _storyRowSections.Values
                        .DefaultIfEmpty(1)
                        .Max());
            }

            return Math.Max(1, sectionCount);
        }

        private void SaveChoiceFunctionDefinition(
            string choiceIndicator,
            StoryChoiceEditorResult choiceResult)
        {
            if (_currentStoryChapter is null)
            {
                return;
            }

            var state = _storyEditorViewModel.Document.ChoiceNotes.Clone();
            state.Choices[choiceIndicator] = choiceResult.Options
                .Select(option => NormalizeFunctionChoiceNote(option.Text))
                .ToList();
            StoryBranchService.ReplaceRoutesForChoice(
                _storyEditorViewModel.Document,
                choiceIndicator,
                choiceResult.Options);
            _pendingStoryChoiceNotes = state;
        }

        /// <summary>当前这一句触发的那几个 Choice 函数值（前缀按当前小节算）。</summary>
        private List<string> GetCurrentStoryChoiceValues()
        {
            if (_storyRows.Count == 0)
            {
                return [];
            }

            return StoryChoiceFunctionService.GetChoiceFunctionValues(
                _storyRows[_currentStoryRowIndex].Get("Custom"),
                BuildCurrentStoryChapterSectionChoicePrefix());
        }

        private async Task ShowCurrentStoryChoicesAsync()
        {
            var choices = GetCurrentStoryChoiceValues();
            if (choices.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Informational, "没有选项", "当前句还没有触发选项。");
                return;
            }

            if (_isStoryDebugModeEnabled)
            {
                await _storyDialogService.ShowCurrentChoicesAsync(choices, GetChoiceFunctionNoteMap());
                return;
            }

            var choice = choices.Count == 1
                ? choices[0]
                : await _storyDialogService.SelectSimpleChoiceAsync(
                    "选择要编辑的 Choice",
                    choices.Select((value, index) => new StoryObjectChoice(index.ToString(), value, value)).ToList()) as string;
            if (string.IsNullOrWhiteSpace(choice))
            {
                return;
            }

            await EditStoryChoiceAsync(choice);
        }

        /// <summary>
        /// 编辑某一组选项（选项文字 + 跳转目标）。
        ///
        /// 【为什么单独一段】「工具 → 编辑选项」和「本句 → 选项」里点某一行，
        /// 落地的都是同一件事：入撤销 → 换备注和路线 → 入队保存 → 刷面板。
        /// 以前这条路只有入口一个，现在多了"点行直达"，所以收成一处，
        /// 免得两处各写一遍、哪天只改了一处（备注和路线一旦不同步，改一次选项才发现）。
        /// </summary>
        /// <param name="choice">要编辑的 Choice 函数值（如 <c>WHK-M6-06-Choice1</c>）。</param>
        private async Task EditStoryChoiceAsync(string choice)
        {
            if (_isStoryDebugModeEnabled)
            {
                // 调试模式下只看不改：和"编辑选项"按钮的表现保持一致。
                await _storyDialogService.ShowCurrentChoicesAsync([choice], GetChoiceFunctionNoteMap());
                return;
            }

            var document = _storyEditorViewModel.Document;
            // 初值（选项文字 + 跳转目标）由 Service 按 optionIndex 对齐，见 BuildEditorInitialOptions。
            var initialOptions = StoryBranchService.BuildEditorInitialOptions(document, choice);
            var result = await ShowStoryChoiceEditorAsync(
                choice,
                StoryBranchService.GetTargetOptions(document),
                initialOptions);
            if (result is null)
            {
                return;
            }

            CaptureStoryUndoState("编辑触发选项");
            var state = document.ChoiceNotes.Clone();
            state.Choices[choice] = result.Options
                .Select(option => NormalizeFunctionChoiceNote(option.Text))
                .ToList();
            StoryBranchService.ReplaceRoutesForChoice(document, choice, result.Options);
            QueueCurrentStoryDocumentSave(choiceNotes: state);
            UpdateStoryToolbarCurrentInfo();
            ShowStoryStatus(InfoBarSeverity.Success, "选项已更新", choice);
        }

        /// <summary>
        /// 点「本句 → 选项」里的一行：直接编辑它所属的那一组选项。
        /// 和函数行一样是"整行按钮 = 一个动作"，不先让人选"要编辑哪个 Choice"。
        /// </summary>
        private async void StoryChoiceRow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: StoryChoiceInspectorItem item } ||
                string.IsNullOrWhiteSpace(item.ChoiceValue))
            {
                return;
            }

            // 只读与否交给 EditStoryChoiceAsync 判：调试模式下它会改走"查看选项"。
            await EditStoryChoiceAsync(item.ChoiceValue);
        }

        private Dictionary<string, List<string>> GetChoiceFunctionNoteMap()
        {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (_currentStoryChapter is null)
            {
                return result;
            }

            var state = _storyEditorViewModel.Document.ChoiceNotes;
            foreach (var pair in state.Choices)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key))
                {
                    result[pair.Key] = pair.Value
                        .Select(NormalizeFunctionChoiceNote)
                        .ToList();
                }
            }

            return result;
        }

        /// <summary>
        /// 剪掉再没人用的选项备注（清空函数 / 移除函数之后）—— 规则在
        /// <see cref="StoryChoiceFunctionService.RemoveUnusedChoiceNotes"/>，整章扫描过才删。
        /// </summary>
        private StoryChoiceNoteState? RemoveUnusedStoryChoiceNotes(IEnumerable<string> removedFunctions)
        {
            if (_currentStoryChapter is null)
            {
                return null;
            }

            return StoryChoiceFunctionService.RemoveUnusedChoiceNotes(
                _storyEditorViewModel.Document,
                removedFunctions,
                BuildCurrentStoryChapterSectionChoicePrefix());
        }

        /// <summary>
        /// 选一个特殊音效（「播放一次性特殊音效」这类函数要填的值是 <c>Scene_下标</c>）。
        ///
        /// ⚠️ **候选表读的是当前素材目录，不是函数卡里记的分支**。
        /// 分支表是「从剧情里收集到的旧值」的快照（<c>CollectFunctionsFromChapters</c>），
        /// 新导入的音效不会自己长进去 —— 表现就是用户说的"导入了一首、弹窗里还是没有它"。
        /// 标签沿用素材卡的读法（<c>索引 · 中文备注</c>），和在素材库里看到的名字对得上。
        /// </summary>
        /// <summary>「播放视频」候选：视频分类里的素材（带名字），值 = 函数代号_下标。</summary>
        private async Task<int?> ChooseStoryVideoIndexAsync(string title)
        {
            if (_currentStoryAssetLibrary is null)
            {
                return null;
            }

            var choices = VideoAssetService.GetFilePaths(GetVideoFolderPath(_currentStoryAssetLibrary))
                .Select((path, index) =>
                {
                    var (cardTitle, cardSubtitle) = VideoAssetService.BuildCardText(path);
                    var label = string.IsNullOrWhiteSpace(cardTitle)
                        ? cardSubtitle
                        : $"{index} · {cardTitle}";
                    return new StoryObjectChoice(index.ToString(), label, index);
                })
                .ToList();
            if (choices.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有视频", "当前素材库里还没有导入视频。");
                return null;
            }

            var selected = await _storyDialogService.SelectSimpleChoiceAsync(title, choices);
            return selected is int index ? index : null;
        }

        /// <summary>
        /// 基础素材里的常驻「特殊音效」：选一个音效，给当前句补/换一次
        /// 「播放一次性特殊音效」函数（值 = 代号_下标）。
        ///
        /// 只留一条：已经有 <c>Scene_n</c> 时替换第一条，并删掉多余的同名函数；
        /// 没有就追加。选音效走和「更换背景 / BGM / 环境音」同一个带搜索的素材弹窗。
        /// </summary>
        private async Task ChooseStorySoundEffectFunctionAsync()
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var function = GetStoryFunctions().FirstOrDefault(item =>
                StoryFunctionService.ResolveKind(item) == FunctionKind.AssetIndex &&
                StoryFunctionService.IsSoundEffectFunctionTemplate(item));
            if (function is null)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "没有特殊音效函数",
                    "素材库里找不到「播放一次性特殊音效」函数卡。");
                return;
            }

            var choices = GetStorySoundEffectChoices();
            if (choices.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有特殊音效", "当前素材库里还没有导入特殊音效。");
                return;
            }

            var indicator = function.Indicator.Trim();
            var row = _storyRows[_currentStoryRowIndex];
            var values = StoryFunctionService.SplitFunctionValues(row.Get("Custom")).ToList();
            var existingIndex = -1;
            var currentIndex = -1;
            for (var index = 0; index < values.Count; index++)
            {
                if (StoryFunctionService.TryParseSoundEffectIndex(values[index], out var parsed, indicator))
                {
                    existingIndex = index;
                    currentIndex = parsed;
                    break;
                }
            }

            var selected = await _storyDialogService.SelectAssetChoiceAsync(
                "特殊音效",
                choices,
                currentIndex);
            if (selected is null || selected.IsAction)
            {
                return;
            }

            var newValue = $"{indicator}_{selected.Index}";
            CaptureStoryUndoState("设置特殊音效");

            if (existingIndex >= 0)
            {
                values[existingIndex] = newValue;
                // 手工 / 旧数据里可能有多条，只留第一条。
                for (var index = values.Count - 1; index > existingIndex; index--)
                {
                    if (StoryFunctionService.TryParseSoundEffectIndex(values[index], out _, indicator))
                    {
                        values.RemoveAt(index);
                    }
                }
            }
            else
            {
                values.Add(newValue);
            }

            row.Set("Custom", string.Join("/", values));
            QueueCurrentStoryDocumentSave();
            RefreshCurrentStoryFunctionStateAfterEdit();
            ShowStoryStatus(
                InfoBarSeverity.Success,
                "特殊音效已设置",
                $"{selected.Index}: {selected.Name}");
            await ApplyCurrentStoryRowMediaAndFunctionAsync();
        }

        /// <summary>
        /// 选一张道具图（「显示道具」用）。返回道具图在**道具图片目录**里的下标，取消返回 <c>null</c>。
        ///
        /// <para>和 <see cref="ChooseStorySoundEffectIndexAsync"/> 是同一类：候选永远从素材目录现取，
        /// 不落在函数卡的分支表上（素材会导入 / 删除 / 重排，分支表跟不上）。</para>
        ///
        /// <para>不同的是这里带**图片预览**：道具图是给人看的，只列名字没法挑。
        /// 走 <see cref="StoryDialogService.SelectAssetChoiceAsync"/> 而不是 SelectSimpleChoiceAsync，
        /// 就是为了那个悬停预览。</para>
        /// </summary>
        private async Task<int?> ChooseStoryItemIndexAsync(string title, int currentIndex)
        {
            var choices = GetStoryItemChoices();
            if (choices.Count == 0)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "没有道具图",
                    "请先在素材库的「道具图片」里导入图片。");
                return null;
            }

            var selected = await _storyDialogService.SelectAssetChoiceAsync(title, choices, currentIndex);
            return selected is null || selected.IsAction ? null : selected.Index;
        }

        /// <summary>
        /// 道具图开关是**互斥的一对**（<c>ItemShow_n</c> / <c>ItemOFF</c>），同一句只留一条。
        ///
        /// <para>为什么必须互斥：这两条描述的是"道具图现在显不显示"这一个状态。
        /// 同一句里两个都写，引擎按顺序执行、最终状态取决于谁在后面 —— 用户在界面上看到的
        /// 却是"两条函数都挂着"，右栏还会出现两行互相矛盾的状态。所以写入前先把
        /// **同类的那一条**（不管是显示还是关闭）摘掉，再追加新的。</para>
        ///
        /// <para>返回处理好的 <c>Custom</c> 全文；<paramref name="newValue"/> 不是道具图开关时原样返回。</para>
        /// </summary>
        private string ApplyStoryItemToggleExclusion(string custom, string newValue, IReadOnlyList<FunctionEntry> functions)
        {
            var showIndicator = functions
                .FirstOrDefault(StoryFunctionService.IsItemShowFunctionTemplate)
                ?.Indicator.Trim();
            var offIndicator = functions
                .FirstOrDefault(StoryFunctionService.IsItemOffFunctionTemplate)
                ?.Indicator.Trim();

            var isNewShow = showIndicator is not null &&
                StoryFunctionService.TryParseItemShowIndex(newValue, out _, showIndicator);
            var isNewOff = offIndicator is not null &&
                string.Equals(newValue, offIndicator, StringComparison.OrdinalIgnoreCase);
            if (!isNewShow && !isNewOff)
            {
                // 不是道具图开关，别碰别人的函数。
                return custom;
            }

            var values = StoryFunctionService.SplitFunctionValues(custom)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Where(value =>
                {
                    if (showIndicator is not null &&
                        StoryFunctionService.TryParseItemShowIndex(value, out _, showIndicator))
                    {
                        return false;
                    }

                    return offIndicator is null ||
                        !string.Equals(value.Trim(), offIndicator, StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
            values.Add(newValue);
            return string.Join("/", values);
        }

        /// <summary>
        /// 「数值取值」函数：让用户直接敲一个数字（2026-12-12）。
        ///
        /// <para>这类函数在素材库里被标成"数值取值"，取值就是 <c>代号_数字</c>，
        /// 数字本身没有枚举可列（「解锁图鉴」的 1 / 2 / 3 是游戏侧约定），
        /// 所以不弹选项列表，直接给输入框。</para>
        ///
        /// <para>会预填本句已经用过的数字 —— "更换取值"时只想改一位，不用从头敲。</para>
        /// </summary>
        private async Task<int?> PromptStoryFunctionNumberAsync(FunctionEntry function)
        {
            var indicator = function.Indicator.Trim();
            var existing = string.Empty;
            if (_storyRows.Count > 0)
            {
                foreach (var value in StoryFunctionService.SplitFunctionValues(
                             _storyRows[_currentStoryRowIndex].Get("Custom")))
                {
                    var trimmedValue = value.Trim();
                    if (trimmedValue.StartsWith($"{indicator}_", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(trimmedValue[(indicator.Length + 1)..], out var parsedValue))
                    {
                        existing = parsedValue.ToString(CultureInfo.InvariantCulture);
                        break;
                    }
                }
            }

            var numberBox = new TextBox
            {
                Text = existing,
                PlaceholderText = "数字，例如 1",
                MinWidth = 320
            };
            var form = ToolboxDialog.BuildForm(ToolboxDialog.BuildField("取值数字", numberBox));
            var result = await ToolboxDialog.ShowWithResultAsync(
                RootGrid.XamlRoot,
                function.Name,
                form,
                "确定",
                "取消",
                dialog =>
                {
                    dialog.Opened += (_, _) =>
                    {
                        numberBox.Focus(FocusState.Programmatic);
                        numberBox.SelectAll();
                    };
                });
            if (result != ContentDialogResult.Primary)
            {
                return null;
            }

            if (!int.TryParse(numberBox.Text.Trim(), out var number) || number < 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "取值不合法", "请填一个不小于 0 的整数。");
                return null;
            }

            return number;
        }

        /// <summary>
        /// 「文本取值」函数：让用户直接敲一段文本（2026-12-12）。
        ///
        /// <para>取值 = <c>代号_文本</c>，文本不校验内容，但**不许带斜杠和空白** ——
        /// 斜杠是 <c>Custom</c> 列里多个函数的分隔符，写进去读回来会变成两条函数；
        /// 空白在 CSV/同步链路里也容易被裁掉。</para>
        /// </summary>
        private async Task<string?> PromptStoryFunctionTextAsync(FunctionEntry function)
        {
            var indicator = function.Indicator.Trim();
            var existing = string.Empty;
            if (_storyRows.Count > 0)
            {
                foreach (var value in StoryFunctionService.SplitFunctionValues(
                             _storyRows[_currentStoryRowIndex].Get("Custom")))
                {
                    var trimmedValue = value.Trim();
                    if (trimmedValue.StartsWith($"{indicator}_", StringComparison.OrdinalIgnoreCase))
                    {
                        existing = trimmedValue[(indicator.Length + 1)..];
                        break;
                    }
                }
            }

            var textBox = new TextBox
            {
                Text = existing,
                PlaceholderText = "文本值，例如 Flag_QuestStarted",
                MinWidth = 320
            };
            var form = ToolboxDialog.BuildForm(ToolboxDialog.BuildField("取值文本", textBox));
            var result = await ToolboxDialog.ShowWithResultAsync(
                RootGrid.XamlRoot,
                function.Name,
                form,
                "确定",
                "取消",
                dialog =>
                {
                    dialog.Opened += (_, _) =>
                    {
                        textBox.Focus(FocusState.Programmatic);
                        textBox.SelectAll();
                    };
                });
            if (result != ContentDialogResult.Primary)
            {
                return null;
            }

            var text = textBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(text) ||
                text.Contains('/') ||
                text.Any(char.IsWhiteSpace))
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "取值不合法",
                    "文本不能为空，也不能包含斜杠或空格（斜杠是多个函数之间的分隔符）。");
                return null;
            }

            return text;
        }

        private async Task<int?> ChooseStorySoundEffectIndexAsync(string title)
        {
            if (_currentStoryAssetLibrary is null)
            {
                return null;
            }

            var choices = AudioAssetService.GetFilePaths(GetSoundEffectFolderPath(_currentStoryAssetLibrary))
                .Select((path, index) =>
                {
                    var (cardTitle, cardSubtitle) = AudioAssetService.BuildCardText(AudioAssetKind.SoundEffect, path);
                    // 备注可能是空的 —— 退回到 "SE00 · 英文名" 里的英文名，别只给一个号。
                    var label = string.IsNullOrWhiteSpace(cardTitle)
                        ? cardSubtitle
                        : $"{index} · {cardTitle}";
                    // 特殊音效试听从头播（用户口径）。
                    return new StoryObjectChoice(index.ToString(), label, index, AudioPath: path);
                })
                .ToList();
            if (choices.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有特殊音效", "请先在素材库里导入特殊音效。");
                return null;
            }

            var selected = await _storyDialogService.SelectSimpleChoiceAsync(title, choices);
            return selected is int index ? index : null;
        }

        /// <summary>
        /// 「更换背景图 / BGM / 环境音」三个按钮的点击探针。
        ///
        /// 只做一件事：在日志里留一行"点击到了按钮"。用来区分两种"点了没反应"：
        ///   · **连这行都没有** → 点击压根没到按钮（被浮层挡住 / 按钮是禁用态 / 窗口没焦点）；
        ///   · 有这行、但没有 `[弹窗] …开始` → 命令没执行（CanExecute 为 false，命令还挂着）。
        /// 两种情况的修法完全不同。排查完可以整段删掉，开销只有一次字符串拼接。
        /// </summary>
        private void StoryAssetChangeButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Content: string label })
            {
                AppendLog(LogKind.Info, $"[按钮] {label}：点击已到达");
            }
        }

        /// <param name="actionRow">
        /// 置顶的动作行（目前只有 BGM 的「停止BGM」）。选它不写素材号，
        /// 而是往当前这一句的函数列里补一次停止函数，见 <see cref="StopStoryBgmWithFunction"/>。
        /// </param>
        private async Task ChooseStoryAssetIndexAsync(
            string title,
            string fieldName,
            List<StoryAssetChoice> choices,
            StoryAssetChoice? actionRow = null)
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            // 素材库空着也照样能开弹窗（动作行不依赖素材）—— 只有真的连动作行都没有才拦。
            if (choices.Count == 0 && actionRow is null)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可用素材", "当前项目绑定的素材库里没有对应素材。");
                return;
            }

            var currentIndex = ParseInt(_storyRows[_currentStoryRowIndex].Get(fieldName));
            // 诊断用：这条日志在、下一条不在 = 弹窗打开后没返回；两条都没有 = 点击根本没进来
            //（命令还挂着 / 按钮被别的东西拦住）。两种问题的修法完全不同，先分清楚。
            AppendLog(LogKind.Info, $"[弹窗] {title}：开始（{choices.Count} 项，当前号 {currentIndex}）");
            var selectedChoice = await _storyDialogService.SelectAssetChoiceAsync(title, choices, currentIndex, actionRow);
            AppendLog(
                LogKind.Info,
                selectedChoice is null
                    ? $"[弹窗] {title}：未选择（取消 / 关掉）"
                    : selectedChoice.IsAction
                        ? $"[弹窗] {title}：选择动作「{selectedChoice.Name}」"
                        : $"[弹窗] {title}：选择 {selectedChoice.Index}");
            if (selectedChoice is null)
            {
                return;
            }

            // 动作行（号是负的）：补一次开始 / 暂停函数就走，不写 BGM 号、也不走"连续更换"——
            // 起停只对当前这一句有意义，把后面二十句也加上不是用户要的。
            if (selectedChoice.IsAction)
            {
                if (_storyPersistentState.IsBgmSuppressed(_storyRows, _currentStoryRowIndex))
                {
                    StartStoryBgmWithFunction();
                }
                else
                {
                    StopStoryBgmWithFunction();
                }

                return;
            }

            if (selectedChoice.Index == currentIndex)
            {
                return;
            }

            var displayName = StoryAssetFieldService.GetDisplayName(fieldName);

            // 换 BGM 时要不要**连前一句一起改**（条件 2026-12-13 修正）。
            //
            // 只在**暂停中**（前面写过 BGM_Stop、还没遇到 BGM_Start）才连前一句：
            // 这种"从停着的 BGM 切过去"的情况，前一句还挂着旧曲子号，
            // 虚幻那边会同时存在两条 BGM，所以把上一句也切成新曲子。
            //
            // ⚠️ **播放中正常换曲子不能动前一句**。上一句很可能是另一首 BGM 的起点，
            // 提前一个索引改会把人家改掉 —— 2026-12-13 用户报的就是这个：
            // 单纯改了本句的 BGM，结果上一句的 BGM 也被换成了新曲子。
            var bgmWasSuppressed = fieldName == "BGM" &&
                _storyPersistentState.IsBgmSuppressed(_storyRows, _currentStoryRowIndex);
            var includePreviousBgmRow = bgmWasSuppressed && _currentStoryRowIndex > 0;
            var previousBgmRowIndex = includePreviousBgmRow ? _currentStoryRowIndex - 1 : -1;

            var replacementPlan = StoryAssetFieldService.BuildForwardContiguousPlan(
                _storyRows,
                _currentStoryRowIndex,
                fieldName,
                selectedChoice.Index);
            Func<int, string> formatValue = index => FormatStoryAssetChoiceValue(choices, index);
            var stopText = replacementPlan.StopReason switch
            {
                StoryAssetReplacementStopReason.DifferentValue =>
                    $"到第 {replacementPlan.StoppingIndex!.Value + 1} 句遇到不同素材“{formatValue(replacementPlan.StoppingValue!.Value)}”后停止。",
                StoryAssetReplacementStopReason.DifferentContext =>
                    $"到第 {replacementPlan.StoppingIndex!.Value + 1} 句角色或服装发生变化后停止。",
                StoryAssetReplacementStopReason.EndOfChapter => "连续范围一直到本章最后一句。",
                _ => string.Empty
            };
            if (previousBgmRowIndex >= 0)
            {
                // 提示里说清楚"上一句也会改"，否则用户看到多改了一句会以为出错。
                stopText += $"{Environment.NewLine}第 {previousBgmRowIndex + 1} 句（上一句）也会一起改成本次选的曲子。";
            }
            var confirmedPlan = await ConfirmStoryReplacementAsync(
                replacementPlan,
                new StoryReplacementPrompt(
                    $"连续更换{displayName}",
                    $"将第 {replacementPlan.StartIndex + 1}-{replacementPlan.EndIndex + 1} 句，共 {replacementPlan.Count} 句，从“{formatValue(replacementPlan.OriginalIndex)}”改为“{formatValue(replacementPlan.ReplacementIndex)}”。\n{stopText}\n\n也可以只换当前这一句（第 {replacementPlan.StartIndex + 1} 句）。",
                    "连续更换",
                    "只换一张"),
                plan => plan with { EndIndex = plan.StartIndex, Count = 1 });
            if (confirmedPlan is null)
            {
                return;
            }

            var previousBgmChanged = false;
            var changedCount = CommitStoryReplacement(
                confirmedPlan,
                $"更换{displayName}",
                $"连续更换{displayName}",
                plan => StoryAssetFieldService.ApplyForwardContiguousPlan(_storyRows, plan),
                // 用户自己挑的素材 → 身份指纹重记成现状（指纹只跟"用户的意思"走）。
                plan =>
                {
                    CaptureStoryAssetIdentities(plan.StartIndex, plan.EndIndex);
                    // 前一句一起改（见 includePreviousBgmRow）。放在 afterApply 里是为了
                    // 和主范围共享同一个撤销快照 —— 一次 Ctrl+Z 能把两句一起撤回。
                    if (previousBgmRowIndex >= 0 &&
                        ParseInt(_storyRows[previousBgmRowIndex].Get("BGM")) != plan.ReplacementIndex)
                    {
                        _storyRows[previousBgmRowIndex].Set(
                            "BGM",
                            plan.ReplacementIndex.ToString(CultureInfo.InvariantCulture));
                        CaptureStoryAssetIdentities(previousBgmRowIndex, previousBgmRowIndex);
                        previousBgmChanged = true;
                    }
                });
            if (previousBgmChanged)
            {
                changedCount++;
            }

            // 暂停中换了 BGM：自动补一个 BGM_Start。否则换了曲子还是静的，
            // 用户还得自己去「添加函数」里补一次（2026-11-25 用户提的）。
            //
            // ⚠️ **但下一句已经写了 BGM_Start 时不能补**（2026-12-06）：
            // 常见排法是「前一句只把 BGM 索引切过去，真正开始交给下一句的 BGM_Start」
            // —— 用户原话：「BGM_Start 的前一个文本就把索引切过去，现在那里被暂停中占用，
            // 我自己想改的话就会触发 start」。这时在这里再补一个 Start，播放点会整体提前一句，
            // 和作者排的时间线对不上。
            var autoAddedBgmStart = fieldName == "BGM" &&
                bgmWasSuppressed &&
                !NextStoryRowHasBgmStart(confirmedPlan.EndIndex) &&
                TryAppendBgmStartFunction(confirmedPlan.StartIndex);
            if (autoAddedBgmStart)
            {
                // 函数改了 → 前缀状态（BGM 是否暂停）要重算，否则右栏还显示"暂停中"。
                _storyPersistentState.Invalidate();
                RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            }

            UpdateStoryToolbarCurrentInfo();

            // 文案跟着实际范围走：选「只换一张」时范围已经被压成 1 句，
            // 再报"已连续更换"就名不副实了。
            var replaceMessage = changedCount > 1
                ? $"共修改 {changedCount} 句（第 {confirmedPlan.StartIndex + 1}-{confirmedPlan.EndIndex + 1} 句）。"
                : $"第 {confirmedPlan.StartIndex + 1} 句。";
            if (autoAddedBgmStart)
            {
                replaceMessage += "已自动补上 BGM_Start（原先这句是暂停中）。";
            }

            ShowStoryStatus(
                InfoBarSeverity.Success,
                changedCount > 1 ? $"{displayName}已连续更换" : $"{displayName}已更换",
                replaceMessage);

            // ⚠️ 预览**不 await**：它要解码图片，动辄几百毫秒；一 await 整条命令就挂在那儿，
            // 这段时间按钮是"不可用"的，连点第二下会被静默丢掉 —— 表现就是"点更换BGM没反应"
            //（用户 2026-11-24 报的）。预览本身是即发即忘的刷新，不需要命令等它。
            _ = RefreshStoryPreviewAsync();
            // 媒体同样不 await：BGM + 环境音两路起播加起来 100–300 ms，一 await 命令又挂住了。
            _ = RefreshStoryMediaAfterAssetChangeAsync(fieldName);
        }

        /// <summary>
        /// 换完素材后顺手刷媒体（BGM / 环境音）。**只给即发即忘调用**：
        /// 内部把异常吃掉并记日志，绝不让异常漏到一个没有 await 的任务里。
        /// </summary>
        private async Task RefreshStoryMediaAfterAssetChangeAsync(string fieldName)
        {
            try
            {
                if (fieldName == "BGM")
                {
                    await ApplyCurrentStoryRowMediaAndFunctionAsync();
                }
                else if (fieldName == "Scene")
                {
                    await PlayCurrentStorySceneFromUiAsync();
                }
            }
            catch (Exception ex)
            {
                AppendLog(LogKind.Error, "切换素材后的媒体刷新失败。", ex);
            }
        }

        /// <summary>
        /// 「更换BGM」列表里置顶的那一行动作行（2026-12-13 改为按状态显示）。
        ///
        /// <para>号是 <see cref="StoryAssetChoice.ActionIndex"/>（负），弹窗里不带编号：</para>
        /// <list type="bullet">
        /// <item>BGM 正在响 → 「暂停BGM」</item>
        /// <item>BGM 已经停着 → 「播放BGM」（恢复上一首，不换曲子）</item>
        /// </list>
        ///
        /// <para>只占一行，不额外加列 —— 用户的要求是"第一个变成判断式"。</para>
        /// </summary>
        private StoryAssetChoice BuildBgmActionRow()
        {
            var label = _storyPersistentState.IsBgmSuppressed(_storyRows, _currentStoryRowIndex)
                ? "播放BGM"
                : "暂停BGM";
            return new StoryAssetChoice(StoryAssetChoice.ActionIndex, label);
        }

        /// <summary>
        /// 在「更换BGM」里选了「停止BGM」：往**当前这一句**补一次停止函数。
        ///
        /// 【为什么是加函数，不是把 BGM 号清空】清空号等于"这一句没有 BGM 信息"，
        /// 编辑器会当它沿用上一句，曲子照样响；真正让它停下来的是停止函数
        ///（前缀状态就是按 BGM_Stop / BGM_Start 推的）。号留着还有个好处：
        /// 以后想看"这一句本来放的是哪首"仍然看得到。
        ///
        /// 【只加一次】同句已经有停止函数就不重复加（<see cref="StoryFunctionService.TryAppendFunctionValue"/>）。
        /// </summary>
        private void StopStoryBgmWithFunction()
        {
            // 停止函数的取值跟随函数卡（主代号可改），先把语义刷新再取。
            RefreshStoryFunctionSemantics();
            var stopValue = _storyPersistentState.Semantics.BgmStopValue;
            if (string.IsNullOrWhiteSpace(stopValue))
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "找不到停止函数",
                    "素材库里没有 BGM 函数卡，没法自动补停止函数。");
                return;
            }

            // 只动当前这一行 → 用单行撤销快照（整份快照是给多行操作用的）。
            CaptureStoryRowUndoState("停止BGM");
            if (!TryAppendStoryFunctionValue(_currentStoryRowIndex, stopValue))
            {
                // 没真加东西就别在撤销栈里留一条"什么都没变"。
                _storyEditorViewModel.UndoService.CancelPending();
                ShowStoryStatus(
                    InfoBarSeverity.Informational,
                    "本来就是停止状态",
                    $"这一句已经有 {stopValue}，不用再加一次。");
                return;
            }

            // 函数改了 → 前缀状态（BGM 是否暂停）要重算，否则右栏还显示"播放中"。
            RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            UpdateStoryToolbarCurrentInfo();
            ShowStoryStatus(
                InfoBarSeverity.Success,
                "BGM 已停止",
                $"第 {_currentStoryRowIndex + 1} 句已加上 {stopValue}；要恢复就用「更换BGM」选一首曲子（会自动补开始函数）。");

            // 媒体刷新不 await：起停两路加起来上百毫秒，命令挂住会连点第二下都丢掉。
            _ = RefreshStoryMediaAfterAssetChangeAsync("BGM");
        }

        /// <summary>
        /// 在「更换BGM」里选了「播放BGM」：往**当前这一句**补一次开始函数，恢复上一首。
        ///
        /// <para>和 <see cref="StopStoryBgmWithFunction"/> 对称：不改 BGM 号，只加函数。
        /// 号留着才能"从暂停里恢复同一首"。</para>
        /// </summary>
        private void StartStoryBgmWithFunction()
        {
            RefreshStoryFunctionSemantics();
            var startValue = _storyPersistentState.Semantics.BgmStartValue;
            if (string.IsNullOrWhiteSpace(startValue))
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "找不到开始函数",
                    "素材库里没有 BGM 函数卡，没法自动补开始函数。");
                return;
            }

            CaptureStoryRowUndoState("开始BGM");
            if (!TryAppendStoryFunctionValue(_currentStoryRowIndex, startValue))
            {
                _storyEditorViewModel.UndoService.CancelPending();
                ShowStoryStatus(
                    InfoBarSeverity.Informational,
                    "本来就是播放状态",
                    $"这一句已经有 {startValue}，不用再加一次。");
                return;
            }

            // 函数改了 → 前缀状态要重算，否则右栏还显示"暂停中"。
            _storyBgmPlaybackSuppressed = false;
            RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            UpdateStoryToolbarCurrentInfo();
            ShowStoryStatus(
                InfoBarSeverity.Success,
                "BGM 已恢复",
                $"第 {_currentStoryRowIndex + 1} 句已加上 {startValue}，从这一句起继续播放本节的 BGM。");

            _ = RefreshStoryMediaAfterAssetChangeAsync("BGM");
        }

        /// <summary>
        /// 给某一句补一个 <c>BGM_Start</c>（已经有就不重复加，返回是否真的补了）。
        ///
        /// 只用于「暂停中换 BGM」这一条路径：换了曲子却还停着，用户还得自己去加函数。
        /// </summary>
        private bool TryAppendBgmStartFunction(int rowIndex)
        {
            return TryAppendStoryFunctionValue(rowIndex, _storyPersistentState.Semantics.BgmStartValue);
        }

        /// <summary>
        /// 下一句是不是已经写了 <c>BGM_Start</c>。
        ///
        /// <para>用来决定「暂停中换 BGM」要不要顺手补一个开始函数：作者把开始放在下一句时，
        /// 在这里补就等于把播放点提前了一句（2026-12-06 用户报的那条）。</para>
        /// </summary>
        private bool NextStoryRowHasBgmStart(int rowIndex)
        {
            if (rowIndex < 0 || rowIndex + 1 >= _storyRows.Count)
            {
                return false;
            }

            return StoryFunctionService.ContainsExactFunction(
                _storyRows[rowIndex + 1].Get("Custom"),
                _storyPersistentState.Semantics.BgmStartValue);
        }

        /// <summary>
        /// 往某一句的函数列末尾追加一个函数值（已经有了就不加，返回是否真的加了）。
        ///
        /// 只用于"程序替你补函数"的两条路径：暂停中换 BGM 补开始函数、选「停止BGM」补停止函数。
        /// 追加在末尾：同句里本来有相反的那个函数时，执行顺序仍然是"先写先算"，最终状态以最后那条为准。
        /// </summary>
        private bool TryAppendStoryFunctionValue(int rowIndex, string functionValue)
        {
            if (rowIndex < 0 || rowIndex >= _storyRows.Count)
            {
                return false;
            }

            var row = _storyRows[rowIndex];
            if (!StoryFunctionService.TryAppendFunctionValue(row.Get("Custom"), functionValue, out var appendedValue))
            {
                return false;
            }

            row.Set("Custom", appendedValue);
            QueueCurrentStoryDocumentSave();
            return true;
        }

        private static string FormatStoryAssetChoiceValue(
            IReadOnlyList<StoryAssetChoice> choices,
            int index)
        {
            var choice = choices.FirstOrDefault(item => item.Index == index);
            return choice is null ? index.ToString(CultureInfo.InvariantCulture) : $"{choice.Index}: {choice.Name}";
        }

        /// <summary>
        /// 点「转场」那一行：切换这一句的背景过渡方式（0 / 1 / 2）。
        ///
        /// <para><b>参考的是「特殊音效」那条</b>（<see cref="ChooseStorySoundEffectFunctionAsync"/>），
        /// 因为它跟转场是同一类：值写在 <c>Custom</c> 里、<b>同一句只能有一个</b>，
        /// 改了要就地替换而不是再追加一条。背景 / BGM / 环境音那三行走的是"素材号列"，
        /// 结构不一样，不能照搬。</para>
        ///
        /// <para>三种模式各对应「背景切换模式」函数卡的一个分支（代号就是 0/1/2），
        /// 名字取 <see cref="StoryFunctionService.GetBackgroundTransitionModeRemark"/>，
        /// 和函数卡、tips 显示的是同一份。</para>
        ///
        /// <para>⚠️ <b>本句没有这条函数时，选完要追加</b> —— 那正是"本句先应用"的来源；
        /// 已经有的话就地把值换掉，结尾的重复项一并清掉（旧数据可能有几条）。</para>
        /// </summary>
        private async void StoryTransitionRow_Click(object sender, RoutedEventArgs e)
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var function = GetStoryFunctions().FirstOrDefault(item =>
                StoryFunctionService.IsBackgroundTransitionFunctionTemplate(item));
            if (function is null)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "没有转场函数",
                    "素材库里找不到「背景切换模式」函数卡，没法写入转场。");
                return;
            }

            // 候选由**函数卡自己的分支表**生成（2026-12-05 用户要求：不写死，跟随函数那边的设置）。
            //
            // 之前我在这里写死过 0/1/2 三种，理由是"分支表用户能改，0/1/2 是引擎协议"。
            // 但那样一来，函数卡上改过的名字（比如把「正常黑屏转场」改成别的说法）
            // 在右栏显示的仍是写死那一套，两边对不上；而且引擎以后多加一种模式，
            // 这里还得回来改代码。分支表本来就是这个东西的唯一出处 —— 跟随它。
            //
            // 只收**能解析成模式号**的分支：转场取值必须解析回 0/1/2，
            // 否则写进 Custom 也认不回来（见 StoryFunctionService.TryParseBackgroundTransitionMode）。
            var choices = function.Branches
                .Select(branch => new
                {
                    Branch = branch,
                    Mode = int.TryParse(branch.Code.Trim(), CultureInfo.InvariantCulture, out var mode) ? mode : -1
                })
                .Where(item => item.Mode is >= 0 and <= 2)
                .Select(item => new StoryAssetChoice(
                    item.Mode,
                    // 备注是分支自己的名字；没写备注就退回协议内置那三个名字，别只给一个号。
                    $"{item.Mode}：{(string.IsNullOrWhiteSpace(item.Branch.Remark)
                        ? StoryFunctionService.GetBackgroundTransitionModeRemark(item.Mode)
                        : item.Branch.Remark)}"))
                .ToList();
            if (choices.Count == 0)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "转场函数没有可用分支",
                    $"「{function.Name}」函数卡里没有 0 / 1 / 2 这类模式号的分支，请先到素材库补上。");
                return;
            }

            var indicator = function.Indicator.Trim();
            var row = _storyRows[_currentStoryRowIndex];
            var values = StoryFunctionService.SplitFunctionValues(row.Get("Custom")).ToList();
            var existingIndex = -1;
            var currentMode = _storyBackgroundTransitionMode;
            for (var index = 0; index < values.Count; index++)
            {
                if (StoryFunctionService.TryParseBackgroundTransitionMode(values[index], out var parsed, indicator))
                {
                    existingIndex = index;
                    currentMode = parsed;
                    break;
                }
            }

            var selected = await _storyDialogService.SelectAssetChoiceAsync("背景过渡方式", choices, currentMode);
            if (selected is null || selected.IsAction)
            {
                return;
            }

            if (selected.Index == currentMode && existingIndex >= 0)
            {
                // 已经是这个值、而且本句确实写了这条函数 —— 没有什么可改的。
                return;
            }

            var newValue = $"{indicator}_{selected.Index}";
            CaptureStoryUndoState("设置背景过渡方式");

            if (existingIndex >= 0)
            {
                values[existingIndex] = newValue;
                // 旧数据里可能有多条，只留第一条。
                for (var index = values.Count - 1; index > existingIndex; index--)
                {
                    if (StoryFunctionService.TryParseBackgroundTransitionMode(values[index], out _, indicator))
                    {
                        values.RemoveAt(index);
                    }
                }
            }
            else
            {
                values.Add(newValue);
            }

            row.Set("Custom", string.Join("/", values));
            QueueCurrentStoryDocumentSave();
            RefreshCurrentStoryFunctionStateAfterEdit();
            ShowStoryStatus(
                InfoBarSeverity.Success,
                "背景过渡方式已设置",
                $"{StoryFunctionService.GetBackgroundTransitionModeDisplay(selected.Index)}（本句生效）");
            await ApplyCurrentStoryRowMediaAndFunctionAsync();
        }
    }
}
