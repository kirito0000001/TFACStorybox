using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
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
        /// 「更换背景图 / BGM / 环境音 / 特殊音效」的点击日志。
        /// 与选择弹窗自己的 `[弹窗] …开始` 日志配合，能区分点击没到达按钮和命令没执行两种情况。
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

            // 换 BGM 是否连上一句一起改，按这一句开始时是否处于暂停中来决定：
            // 暂停中的普通句或 BGM_Start 句改上一句，避免当句才起播旧曲；
            // BGM_Stop 句和播放中的普通句不动上一句。BGM 检查里的暂停判断也按“开始时”。
            var bgmPausedBefore = fieldName == "BGM" &&
                _currentStoryRowIndex > 0 &&
                _storyPersistentState.IsBgmSuppressed(_storyRows, _currentStoryRowIndex - 1);
            var bgmWasSuppressed = fieldName == "BGM" &&
                _storyPersistentState.IsBgmSuppressed(_storyRows, _currentStoryRowIndex);
            var includePreviousBgmRow = bgmPausedBefore;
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
            var autoAddedBgmStart = false;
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

                    // 暂停中换了 BGM：在当前句补一个 BGM_Start，否则换完曲子仍是暂停状态。
                    // 放在 afterApply 里，自动补的函数才和换曲共用同一条撤销记录。
                    autoAddedBgmStart = fieldName == "BGM" &&
                        bgmWasSuppressed &&
                        !NextStoryRowHasBgmStart(plan.EndIndex) &&
                        TryAppendBgmStartFunction(plan.StartIndex, queueSave: false);
                });
            if (previousBgmChanged)
            {
                changedCount++;
            }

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

            // 预览需要解码图片，不 await，避免按钮在刷新期间不可用。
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
        /// 「更换BGM」列表里置顶的动作行，按当前 BGM 状态显示暂停或播放。
        ///
        /// <para>号是 <see cref="StoryAssetChoice.ActionIndex"/>（负），弹窗里不带编号：</para>
        /// <list type="bullet">
        /// <item>BGM 正在响 → 「暂停BGM」</item>
        /// <item>BGM 已经停着 → 「播放BGM」（恢复上一首，不换曲子）</item>
        /// </list>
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
        private bool TryAppendBgmStartFunction(int rowIndex, bool queueSave = true)
        {
            return TryAppendStoryFunctionValue(
                rowIndex,
                _storyPersistentState.Semantics.BgmStartValue,
                queueSave);
        }

        /// <summary>
        /// 下一句是不是已经写了 <c>BGM_Start</c>。
        ///
        /// <para>用于判断「暂停中换 BGM」是否需要补开始函数：下一句已经写了 BGM_Start 时，
        /// 在这里再补会把播放点提前一句。</para>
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
        private bool TryAppendStoryFunctionValue(int rowIndex, string functionValue, bool queueSave = true)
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
            if (queueSave)
            {
                QueueCurrentStoryDocumentSave();
            }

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

            // 候选取自函数卡的分支表，并只收能解析成模式号的分支；
            // 显示与存储都以函数卡为唯一出处，不写死模式列表。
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

        private sealed record StoryAssetDetailTarget(
            string DisplayName,
            string CategoryKey,
            string Path,
            AudioAssetKind? AudioKind);

        /// <summary>右键本句的背景 / BGM / 环境音行：打开当前素材的素材详情页。</summary>
        private async void StoryAssetRow_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string fieldName })
            {
                return;
            }

            e.Handled = true;
            await OpenCurrentStoryAssetDetailAsync(fieldName);
        }

        /// <summary>
        /// 从本句素材行进入素材区对应详情：先落盘当前句，再按「素材分类 → 详情」的层栈打开，
        /// 返回时回到该分类而不是素材分类根页。
        /// </summary>
        private async Task OpenCurrentStoryAssetDetailAsync(string fieldName)
        {
            try
            {
                if (_currentStoryAssetLibrary is not { } library)
                {
                    ShowStoryStatus(InfoBarSeverity.Warning, "无法打开素材详情", "当前项目没有可用的素材库。");
                    return;
                }

                if (_storyRows.Count == 0)
                {
                    return;
                }

                var row = _storyRows[_currentStoryRowIndex];
                var rowNumber = _currentStoryRowIndex + 1;
                var target = fieldName switch
                {
                    "BGindex" => ResolveStoryAssetDetailTarget(
                        fieldName,
                        row,
                        "BGindex",
                        GetStoryBackgroundPaths(),
                        "backgrounds",
                        audioKind: null),
                    "BGM" => ResolveStoryAssetDetailTarget(
                        fieldName,
                        row,
                        "BGM",
                        GetStoryBgmPaths(),
                        "music",
                        AudioAssetKind.Music),
                    "Scene" => ResolveStoryAssetDetailTarget(
                        fieldName,
                        row,
                        "Scene",
                        GetStoryAmbientPaths(),
                        "ambient",
                        AudioAssetKind.Ambient),
                    _ => null
                };
                if (target is null)
                {
                    var displayName = StoryAssetFieldService.GetDisplayName(fieldName);
                    ShowStoryStatus(
                        InfoBarSeverity.Warning,
                        "当前句没有素材",
                        $"当前句还没有选择可查看的{displayName}。");
                    return;
                }

                if (!File.Exists(target.Path))
                {
                    ShowStoryStatus(
                        InfoBarSeverity.Warning,
                        "素材文件不存在",
                        Path.GetFileName(target.Path));
                    return;
                }

                AppendLog(
                    LogKind.User,
                    $"右键打开素材详情：第 {rowNumber} 句 · {target.DisplayName} · {Path.GetFileName(target.Path)}");

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (StoryEditorPage.Visibility != Visibility.Visible)
                {
                    // 保存期间已经切去别的页面，不再抢导航。
                    return;
                }

                // 直达详情不铺分类首页、不跑后台规范化；用分类层压住详情，返回时落在该分类。
                ResetAssetLayerStack();
                ClearRememberedAssetLibrarySession();
                ShowAssetLibraryDetailPage(library, restoreSession: true);
                await OpenAssetCategoryAsync(target.CategoryKey);
                var topLayer = _currentAssetLayerStackTop;
                if (AssetLibraryDetailPage.Visibility != Visibility.Visible ||
                    topLayer is null ||
                    topLayer.Kind != AssetLibraryLayerKind.CategoryItems ||
                    !string.Equals(topLayer.CategoryKey, target.CategoryKey, StringComparison.OrdinalIgnoreCase))
                {
                    // 分类加载期间用户已离开或打开了别处，不覆盖新的导航结果。
                    return;
                }

                if (target.AudioKind is { } audioKind)
                {
                    await ShowBgmDetailPageAsync(target.Path, audioKind);
                }
                else
                {
                    ShowBackgroundImageViewerPage(target.Path);
                }
            }
            catch (Exception ex)
            {
                AppendLog(
                    LogKind.Error,
                    $"右键打开素材详情失败：{fieldName}",
                    ex);
                ShowStoryStatus(
                    InfoBarSeverity.Error,
                    "打开素材详情失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "从剧情编辑器打开素材详情失败");
            }
        }

        private static StoryAssetDetailTarget? ResolveStoryAssetDetailTarget(
            string fieldName,
            StoryRow row,
            string columnName,
            IReadOnlyList<string> paths,
            string categoryKey,
            AudioAssetKind? audioKind)
        {
            var index = ResolveStoryAssetIndex(ParseInt(row.Get(columnName)), paths.Count);
            return index is null
                ? null
                : new StoryAssetDetailTarget(
                    StoryAssetFieldService.GetDisplayName(fieldName),
                    categoryKey,
                    paths[index.Value],
                    audioKind);
        }
    }
}
