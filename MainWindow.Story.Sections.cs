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
        private void StorySectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingStoryRow || _isUpdatingStorySectionOptions || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var selectedSection = GetSelectedStorySection();
            if (selectedSection == GetCurrentStorySection())
            {
                return;
            }

            var targetIndex = Enumerable.Range(0, _storyRows.Count)
                .FirstOrDefault(index => GetStorySectionAtRowIndex(index) == selectedSection, -1);
            if (targetIndex >= 0)
            {
                NavigateToStoryRow(targetIndex, rebuildPersistentState: true);
            }
        }

        private void EnsureStorySectionOptions(int requiredSection)
        {
            var maxSection = Math.Max(1, Math.Max(requiredSection, _storyRowSections.Values.DefaultIfEmpty(1).Max()));
            if (StorySectionComboBox.Items.Count == maxSection)
            {
                return;
            }

            _isUpdatingStorySectionOptions = true;
            try
            {
                StorySectionComboBox.Items.Clear();
                for (var i = 1; i <= maxSection; i++)
                {
                    StorySectionComboBox.Items.Add(new ComboBoxItem
                    {
                        Content = StorySectionDisplay.FormatName(i),
                        Tag = i
                    });
                }
            }
            finally
            {
                _isUpdatingStorySectionOptions = false;
            }
        }

        /// <summary>
        /// 从当前句拆出一个新小节。
        ///
        /// 这里只做"窗口该做的事"：存当前句、问一句能不能拆、进撤销栈、刷界面、报结果。
        /// 真正那一串规则（加边界 → Choice 函数名跟着迁移）在
        /// <see cref="StoryEditorService.SplitSectionAtCurrentWithMigration"/>，
        /// 顺序错不了 —— 迁移必须排在拆完之后（它按"当前行所在小节"算目标前缀）。
        /// </summary>
        private void AddStorySection()
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            SaveCurrentStoryRow();
            if (!_storyEditorService.CanSplitSectionAtCurrent(_storyRows, _storyRowSections, _currentStoryRowIndex))
            {
                ShowStoryStatus(InfoBarSeverity.Informational, "无法拆分小节", "当前句已经是小节第一句，或章节中没有可拆分的前置句子。");
                return;
            }

            CaptureStoryUndoState("从当前句拆分新小节");
            var result = _storyEditorService.SplitSectionAtCurrentWithMigration(
                _storyEditorViewModel.Document,
                _currentStoryRowIndex,
                _currentStoryChapter?.Code,
                _currentProject?.Code);
            if (!result.Applied)
            {
                _storyEditorViewModel.UndoService.CancelPending();
                ShowStoryStatus(InfoBarSeverity.Warning, "无法拆分小节", "小节边界和刚才看到的不一样了，请再看一眼当前句所在的小节。");
                return;
            }

            EnsureStorySectionOptions(_storyRowSections.Values.DefaultIfEmpty(1).Max());
            SelectStorySection(result.Section);
            // （这里原来还要重算小节那边的「自定义跳转逻辑」开关，2026-10-15 随那个开关一起删了。）
            QueueCurrentStoryDocumentSave(choiceNotes: result.MigratedChoiceNotes);
            UpdateStoryRowIndexInput();
            UpdateStoryEditorHeader();
            UpdateStoryToolbarCurrentInfo();
            _storyEditorViewModel.RefreshCommandStates();
            ShowStoryStatus(InfoBarSeverity.Success, "已拆分小节", $"当前句现在是{StorySectionDisplay.FormatName(result.Section)}的第一句。");
        }

        private void MergePreviousStorySection()
        {
            MergeStorySection(mergeWithPrevious: true);
        }

        private void MergeNextStorySection()
        {
            MergeStorySection(mergeWithPrevious: false);
        }

        private async void DeleteStorySectionButton_Click(object sender, RoutedEventArgs e)
        {
            await DeleteStorySectionAsync();
        }

        /// <summary>
        /// 删除当前小节：**把这一节里的句子全删掉**，后面的小节号往前补一位。
        ///
        /// <para>和「向前 / 向后合并」不一样 —— 合并只去掉一条边界、行一句都不少；
        /// 这个是真的删行，所以有确认框，而且能 Ctrl+Z 撤回。</para>
        ///
        /// <para><b>逐行调用 <see cref="StoryEditorService.DeleteCurrentRowWithRepair"/>，从后往前删。</b>
        /// 不自己拼一套删行逻辑 —— 那里面的四步（小节锚点顺延 → 选项备注剪枝 →
        /// 补小节号空洞 → Choice 名迁移）顺序是硬约束，重写一遍必然漏。
        /// 从后往前是为了让"待删范围前面的下标"在删的过程中一直有效。</para>
        /// </summary>
        private async Task DeleteStorySectionAsync()
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            // 先把当前句的编辑落进行里，否则待会儿删掉的就是"没保存的那份"。
            SaveCurrentStoryRow();

            var section = GetCurrentStorySection();
            var sectionRowIndexes = Enumerable.Range(0, _storyRows.Count)
                .Where(index => GetStorySectionAtRowIndex(index) == section)
                .ToList();
            if (sectionRowIndexes.Count == 0)
            {
                return;
            }

            // 只有一节时不删：那样会把整章删空，而"删空章节"不是这个按钮的意思
            //（真要从头重来，用逐句删除或「清空当前行数据」）。
            var lastSection = _storyRowSections.Values.DefaultIfEmpty(1).Max();
            if (lastSection <= 1)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Informational,
                    "无法删除小节",
                    "本章只有一个小节。要删空整章请逐句删除，或者重新导入章节。");
                return;
            }

            var sectionName = StorySectionDisplay.FormatName(section);
            var hasFollowingSection = section < lastSection;
            var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                "删除此小节",
                $"将删除 {sectionName} 的全部 {sectionRowIndexes.Count} 句。"
                    + (hasFollowingSection
                        ? $"后面的小节号会往前补一位，Choice 函数名一并更新。{Environment.NewLine}"
                        : Environment.NewLine)
                    + "可以用 Ctrl+Z 撤回。",
                "删除",
                "取消",
                PrimarySound: DialogSoundIntent.Negative));
            if (!confirmed)
            {
                return;
            }

            CaptureStoryUndoState("删除此小节");
            var firstRowIndex = sectionRowIndexes[0];
            for (var index = sectionRowIndexes[^1]; index >= firstRowIndex; index--)
            {
                var deleteResult = _storyEditorService.DeleteCurrentRowWithRepair(
                    _storyEditorViewModel.Document,
                    index,
                    _currentStoryChapter?.Code,
                    _currentProject?.Code);

                // ⚠️ **每一行的迁移结果都要立刻落回文档**（2026-12-08 用户：「改变小节的都要改选项代号，
                // 不然对不上」）。NormalizeChoiceFunctionPrefixes 会把行里的 Choice 代号改名，
                // 但迁移后的「选项备注」只以返回值的形式给出、**不会自动写回** document.ChoiceNotes。
                // 删一整节是逐行删的，中间几次若丢掉这个返回值，备注就还挂在旧代号上：
                // 行里已经是 M3-01-Choice1、备注的键还是 M3-04-Choice1 —— 于是那组选项变成
                // "没有对应的触发行"，在「选项与分支」里彻底对不上（正是用户看到的第三章那种）。
                if (deleteResult.MigratedChoiceNotes is not null)
                {
                    _storyEditorViewModel.Document.ChoiceNotes = deleteResult.MigratedChoiceNotes.Clone();
                }
            }

            // 逐次删除内部的 Choice 名迁移只覆盖它自己那一步；收尾再对齐一次，
            // 保证最终小节号和函数名一致（和打开章节走的是同一个归一化）。
            // 这时多半已经全对，返回 null（= 备注没变），传下去也不会覆盖刚写好的备注。
            NormalizeStoryChoiceFunctionPrefixes(out var finalChoiceNotes);

            _currentStoryRowIndex = Math.Clamp(firstRowIndex, 0, Math.Max(0, _storyRows.Count - 1));
            QueueCurrentStoryDocumentSave(choiceNotes: finalChoiceNotes);
            SaveCurrentChapterProgress();
            RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            EnsureStorySectionOptions(_storyRowSections.Values.DefaultIfEmpty(1).Max());
            _storyEditorViewModel.RefreshCommandStates();
            LoadStoryRowIntoUi();
            ShowStoryStatus(
                InfoBarSeverity.Success,
                "小节已删除",
                $"{sectionName}的 {sectionRowIndexes.Count} 句已移除"
                    + (hasFollowingSection ? "，后面的小节号已往前补一位。" : "。"));
        }

        /// <summary>
        /// 合并小节：向前 = 并进前面那一节，向后 = 把后面那一节并进来。
        ///
        /// 和「创建新小节」是**互为逆操作**的一对，所以这条链照着它抄：
        /// 拆分是"在当前句这里**加**一条小节边界"，合并是"**去掉**一条小节边界"。
        ///
        /// 那两条连带影响（Choice 函数名迁移、「自定义跳转逻辑」标记跟随）现在都在
        /// <see cref="StoryEditorService.MergeSectionWithPreviousWithMigration"/> /
        /// <see cref="StoryEditorService.MergeSectionWithNextWithMigration"/> 里，
        /// 这里只剩撤销栈、界面刷新和提示文案。
        ///
        /// 行一条都不动，所以小节锚点（选项目标 / 自定义标记存的都是行 StableId）不受影响。
        /// </summary>
        private void MergeStorySection(bool mergeWithPrevious)
        {
            if (!CanEditStoryData() || _currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            SaveCurrentStoryRow();
            var currentSection = GetCurrentStorySection();
            var canMerge = mergeWithPrevious
                ? _storyEditorService.CanMergeSectionWithPrevious(_storyRows, _storyRowSections, _currentStoryRowIndex)
                : _storyEditorService.CanMergeSectionWithNext(_storyRows, _storyRowSections, _currentStoryRowIndex);
            if (!canMerge)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Informational,
                    "无法合并小节",
                    mergeWithPrevious
                        ? "当前句已经在第一个小节里，前面没有可合并的小节。"
                        : "当前句已经在最后一个小节里，后面没有可合并的小节。");
                return;
            }

            // 前后两节：合并后留下的是前面那一节的号（小节号整体往前收一位）。
            var precedingSection = mergeWithPrevious ? currentSection - 1 : currentSection;
            var followingSection = mergeWithPrevious ? currentSection : currentSection + 1;

            CaptureStoryUndoState(mergeWithPrevious ? "向前合并小节" : "向后合并小节");
            var result = mergeWithPrevious
                ? _storyEditorService.MergeSectionWithPreviousWithMigration(
                    _storyEditorViewModel.Document,
                    _currentStoryRowIndex,
                    _currentStoryChapter?.Code,
                    _currentProject?.Code)
                : _storyEditorService.MergeSectionWithNextWithMigration(
                    _storyEditorViewModel.Document,
                    _currentStoryRowIndex,
                    _currentStoryChapter?.Code,
                    _currentProject?.Code);
            if (!result.Applied)
            {
                // 正常走不到（能不能合并在上面刚问过）。真走到这儿：把这次没提交的撤销事务撤掉，
                // 免得它挂在 UndoService 里，把下一次操作的快照顶掉。
                _storyEditorViewModel.UndoService.CancelPending();
                ShowStoryStatus(InfoBarSeverity.Warning, "无法合并小节", "小节边界和刚才看到的不一样了，请再看一眼当前句所在的小节。");
                return;
            }

            EnsureStorySectionOptions(_storyRowSections.Values.DefaultIfEmpty(1).Max());
            SelectStorySection(result.KeptSection);
            QueueCurrentStoryDocumentSave(choiceNotes: result.MigratedChoiceNotes);
            UpdateStoryRowIndexInput();
            UpdateStoryEditorHeader();
            UpdateStoryToolbarCurrentInfo();
            _storyEditorViewModel.RefreshCommandStates();
            ShowStoryStatus(
                InfoBarSeverity.Success,
                mergeWithPrevious ? "已向前合并" : "已向后合并",
                $"{StorySectionDisplay.FormatName(precedingSection)}和{StorySectionDisplay.FormatName(followingSection)}现在是同一节了。");
        }

        private void SelectStorySection(int section)
        {
            foreach (var item in StorySectionComboBox.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag is int value && value == section)
                {
                    StorySectionComboBox.SelectedItem = item;
                    return;
                }
            }

            StorySectionComboBox.SelectedIndex = 0;
        }

        private int GetSelectedStorySection()
        {
            return StorySectionComboBox.SelectedItem is ComboBoxItem { Tag: int section }
                ? Math.Max(1, section)
                : 1;
        }

        private int GetCurrentStorySection()
        {
            return _storyEditorViewModel.GetCurrentSection();
        }

        // UpdateStoryCustomBranchLogicToggle / StoryCustomBranchLogicToggle_Toggled 已删除（2026-10-15）：
        // 「自定义跳转逻辑」那个开关从小节这边封存了，详见
        // Docs/2026-10-15-小节自定义跳转逻辑-封存说明.md。
        // 数据本身没动：标记仍然是 StoryDocument.CustomBranchSectionFirstRowIds，
        // 而且选项管理器那个入口也一起收了 —— 现在界面上没有任何地方能改它。

        private int GetStorySectionAtRowIndex(int rowIndex)
        {
            return _storyEditorViewModel.GetSectionAtRowIndex(rowIndex);
        }

        private bool SynchronizeStorySectionState()
        {
            return _storyEditorService.NormalizeContiguousSections(_storyRows, _storyRowSections);
        }

        private string BuildNextStoryChoiceFunctionIndicator()
        {
            if (_currentStoryChapter is null)
            {
                return "Choice1";
            }

            return StoryFunctionService.BuildNextChoiceIndicator(
                _currentStoryChapter.Code,
                GetCurrentStorySection(),
                _currentProject?.Code,
                _storyRows);
        }

        private string BuildCurrentStoryChapterSectionChoicePrefix()
        {
            if (_currentStoryChapter is null)
            {
                return "Choice";
            }

            return StoryFunctionService.BuildChapterSectionChoicePrefix(
                _currentStoryChapter.Code,
                GetCurrentStorySection(),
                _currentProject?.Code);
        }

        private string BuildCurrentStoryChapterSectionCode()
        {
            return _currentStoryChapter is null
                ? string.Empty
                : StoryFunctionService.BuildChapterSectionCode(_currentStoryChapter.Code, GetCurrentStorySection());
        }

    }
}
