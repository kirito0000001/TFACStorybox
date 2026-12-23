using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

            // 换 BGM 时要不要**连前一句一起改**（条件 2026-12-18 修正到"这一句开始时"的状态）。
            //
            // 只在**这一句开始时处于暂停中**才连前一句：
            //   - 暂停中途的普通句：开始前 = 暂停中 → 连上一句改（"从停着的 BGM 切过去"）
            //   - BGM_Start 那一句：开始前 = 暂停中 → 也要连上一句改（"292 句有 BGM_Start，
            //     改 BGM 要从 291 句开始改"——否则 Start 当句才改索引，会先响旧曲）
            //   - BGM_Stop 那一句：开始前 = 还在播放 → 不连上一句（上一句是正常在播的，
            //     提前改会把人家听到的曲子改掉）
            //   - 播放中的普通句：不连（上一句可能是另一首 BGM 的起点）
            //
            // ⚠️ 2026-12-13 第一次修的时候用的是"这一句结束时"的状态，于是 Start 行反而不改前一句、
            // Stop 行反而改前一句 —— 两端各错一句。BGM 检查里的"暂停中"口径也是"开始时"。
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
