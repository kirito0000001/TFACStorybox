using System;
using System.Collections.Generic;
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
    }
}
