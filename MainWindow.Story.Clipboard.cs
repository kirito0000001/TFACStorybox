using System;
using System.Globalization;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private void CopyStoryCharacterSlot(int slotIndex)
        {
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            _storyCharacterSlotClipboard = StoryCharacterSlotService.CreateClipboard(row, slotIndex);
            var slotDisplayName = StoryCharacterSlotService.GetSlotDisplayName(slotIndex);
            var clipboardText = StoryCharacterSlotService.FormatClipboard(_storyCharacterSlotClipboard);
            ShowStoryStatus(InfoBarSeverity.Success, "已复制立绘数据", $"{slotDisplayName}：{clipboardText}");
            AppendLog(LogKind.User, $"复制立绘数据：{slotDisplayName}（{clipboardText}）");
        }

        private async Task PasteStoryCharacterSlotAsync(int slotIndex)
        {
            if (!CanEditStoryData())
            {
                return;
            }

            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            // 范围只有当前一句时 ConfirmStoryReplacementAsync 不弹窗。

            if (_storyCharacterSlotClipboard is null)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可粘贴数据", "先悬停一个立绘位并按 Ctrl+C 复制。");
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var slotDisplayName = StoryCharacterSlotService.GetSlotDisplayName(slotIndex);
            var characterField = StoryCharacterSlotService.GetCharacterColumn(slotIndex);

            // 先按整份立绘数据（角色 / 服装 / 表情 / 装饰 / 滤镜）计算连续范围，再确认后落地；
            // 任一列不同就停止，先确认再改，取消不会留下半截修改。
            var replacementPlan = StoryAssetFieldService.BuildForwardContiguousCharacterSlotPlan(
                _storyRows,
                _currentStoryRowIndex,
                slotIndex,
                _storyCharacterSlotClipboard);

            if (IsStoryCharacterSlotPasteNoop(replacementPlan))
            {
                return;
            }

            var stopText = replacementPlan.StopReason switch
            {
                StoryAssetReplacementStopReason.DifferentContext =>
                    $"到第 {replacementPlan.StoppingIndex!.Value + 1} 句{replacementPlan.StoppingFieldLabel ?? "立绘数据"}不同后停止。",
                StoryAssetReplacementStopReason.EndOfChapter => "连续范围一直到本章最后一句。",
                _ => string.Empty
            };
            var confirmedPlan = await ConfirmStoryReplacementAsync(
                replacementPlan,
                new StoryReplacementPrompt(
                    "连续粘贴立绘数据",
                    $"将第 {replacementPlan.StartIndex + 1}-{replacementPlan.EndIndex + 1} 句，共 {replacementPlan.Count} 句的{slotDisplayName}立绘数据粘贴为“{StoryCharacterSlotService.FormatClipboard(replacementPlan.Clipboard)}”。\n{stopText}\n\n只覆盖“立绘数据和当前句一样”的句子（角色 / 服装 / 表情 / 装饰 / 滤镜，任一列不同就停）；也可以只粘当前这一句（第 {replacementPlan.StartIndex + 1} 句）。",
                    "连续粘贴",
                    "只粘这一句"),
                plan => plan with { EndIndex = plan.StartIndex, Count = 1 });
            if (confirmedPlan is null)
            {
                // 弹窗关闭视为取消。
                return;
            }

            // 选了「只粘这一句」= 范围被压过：压完可能这一段本来就和剪贴板一样，说一句就停。
            if (!ReferenceEquals(confirmedPlan, replacementPlan) && IsStoryCharacterSlotPasteNoop(confirmedPlan))
            {
                return;
            }

            var changedCount = CommitStoryReplacement(
                confirmedPlan,
                $"粘贴{slotDisplayName}立绘数据",
                $"连续粘贴{slotDisplayName}立绘数据",
                plan => StoryAssetFieldService.ApplyForwardContiguousCharacterSlotPlan(_storyRows, plan),
                _ =>
                {
                    // 说话人那一位的按钮跟着走；整段都按剪贴板写过了，图层不会再留旧的。
                    SyncStorySpeakerTextIfNeeded(slotIndex, row.Get(characterField));
                    NormalizeStoryDetachedCharacterLayers(row);
                });
            ShowStoryStatus(
                InfoBarSeverity.Success,
                confirmedPlan.Count > 1 ? $"{slotDisplayName}立绘已连续粘贴" : "已粘贴立绘数据",
                confirmedPlan.Count > 1
                    ? $"共修改 {changedCount} 句（第 {confirmedPlan.StartIndex + 1}-{confirmedPlan.EndIndex + 1} 句）。"
                    : $"{slotDisplayName}：{StoryCharacterSlotService.FormatClipboard(_storyCharacterSlotClipboard)}");
            await RefreshStoryPreviewAsync();
        }

        /// <summary>
        /// 这一段已经等于剪贴板内容：不弹窗、不写盘、不进撤销栈，只说明没有变化及下一步。
        /// </summary>
        private bool IsStoryCharacterSlotPasteNoop(StoryCharacterSlotReplacementPlan replacementPlan)
        {
            if (StoryAssetFieldService.HasCharacterSlotChange(_storyRows, replacementPlan))
            {
                return false;
            }

            var slotDisplayName = StoryCharacterSlotService.GetSlotDisplayName(replacementPlan.SlotIndex);
            var clipboardText = StoryCharacterSlotService.FormatClipboard(replacementPlan.Clipboard);
            var hint = StoryCharacterSlotService.MatchesClipboard(
                _storyRows[replacementPlan.StartIndex],
                replacementPlan.SlotIndex,
                replacementPlan.Clipboard)
                ? "复制的是当前这一句自己的数据；要把别处的立绘刷过来，先在那一句上 Ctrl+C。只想改服装 / 表情 / 装饰：用右键菜单里对应的那一项，它可以连续更换。"
                : "连续粘贴只覆盖“立绘数据和当前句一样”的句子；只想改服装 / 表情 / 装饰：用右键菜单里对应的那一项，它可以连续更换。";
            ShowStoryStatus(
                InfoBarSeverity.Informational,
                "立绘数据相同",
                $"第 {replacementPlan.StartIndex + 1}-{replacementPlan.EndIndex + 1} 句的{slotDisplayName}已经是“{clipboardText}”，没有要改的。{hint}");
            return true;
        }

        private void CopyStoryAssetField(string fieldName)
        {
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            _storyAssetClipboard = StoryAssetFieldService.CreateClipboard(row, fieldName);
            var displayName = StoryAssetFieldService.GetDisplayName(fieldName);
            ShowStoryStatus(InfoBarSeverity.Success, "已复制基础素材", $"{displayName}：{_storyAssetClipboard.Value}");
            AppendLog(LogKind.User, $"复制基础素材：{displayName}（{_storyAssetClipboard.Value}）");
        }

        private async Task PasteStoryAssetFieldAsync(string fieldName)
        {
            if (!CanEditStoryData())
            {
                return;
            }

            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            // 弹窗让用户自己选（连续更换 / 只换这一句）——同样是**范围只有一句时不问**。

            if (_storyAssetClipboard is null)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可粘贴数据", "先悬停基础素材并按 Ctrl+C 复制。");
                return;
            }

            if (!StoryAssetFieldService.IsSameField(_storyAssetClipboard, fieldName))
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "素材类型不一致", $"复制的是{StoryAssetFieldService.GetDisplayName(_storyAssetClipboard.FieldName)}，当前悬停的是{StoryAssetFieldService.GetDisplayName(fieldName)}。");
                return;
            }

            var displayName = StoryAssetFieldService.GetDisplayName(fieldName);
            var row = _storyRows[_currentStoryRowIndex];
            if (StoryAssetFieldService.MatchesValue(row, fieldName, _storyAssetClipboard))
            {
                // 和当前这一句一样 = 这一段本来就是这个号，没有要改的。说一句，别静默吞掉。
                ShowStoryStatus(
                    InfoBarSeverity.Informational,
                    "素材相同",
                    $"这一句的{displayName}已经是 {_storyAssetClipboard.Value} 了。");
                return;
            }

            // 这三个字段是索引列，必须用索引计划；值计划只接受角色字段，传 BGindex/BGM/Scene 会抛异常。
            var replacementPlan = StoryAssetFieldService.BuildForwardContiguousPlan(
                _storyRows,
                _currentStoryRowIndex,
                fieldName,
                ParseInt(_storyAssetClipboard.Value));
            if (replacementPlan.Count == 0)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Informational,
                    "素材相同",
                    $"这一句的{displayName}已经是 {FormatStoryAssetFieldValue(fieldName, ParseInt(_storyAssetClipboard.Value))} 了。");
                return;
            }

            Func<int, string> formatValue = index => FormatStoryAssetFieldValue(fieldName, index);
            var stopText = replacementPlan.StopReason switch
            {
                StoryAssetReplacementStopReason.DifferentValue =>
                    $"到第 {replacementPlan.StoppingIndex!.Value + 1} 句遇到不同素材“{formatValue(replacementPlan.StoppingValue!.Value)}”后停止。",
                StoryAssetReplacementStopReason.DifferentContext =>
                    $"到第 {replacementPlan.StoppingIndex!.Value + 1} 句角色或服装发生变化后停止。",
                StoryAssetReplacementStopReason.EndOfChapter => "连续范围一直到本章最后一句。",
                _ => string.Empty
            };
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

            var changedCount = CommitStoryReplacement(
                confirmedPlan,
                $"粘贴{displayName}",
                $"连续粘贴{displayName}",
                plan => StoryAssetFieldService.ApplyForwardContiguousPlan(_storyRows, plan),
                // 用户自己粘的素材 → 身份指纹重记成现状（指纹只跟"用户的意思"走）。
                plan => CaptureStoryAssetIdentities(plan.StartIndex, plan.EndIndex));
            UpdateStoryToolbarCurrentInfo();
            ShowStoryStatus(
                InfoBarSeverity.Success,
                changedCount > 1 ? $"{displayName}已连续粘贴" : "已粘贴基础素材",
                changedCount > 1
                    ? $"共修改 {changedCount} 句（第 {confirmedPlan.StartIndex + 1}-{confirmedPlan.EndIndex + 1} 句）。"
                    : $"{displayName}：{FormatStoryAssetFieldValue(fieldName, ParseInt(_storyAssetClipboard.Value))}");
            if (fieldName == "BGM")
            {
                await ApplyCurrentStoryRowMediaAndFunctionAsync();
            }
            else if (fieldName == "Scene")
            {
                await PlayCurrentStorySceneFromUiAsync();
            }

            // 预览即发即忘：它要解码图片，await 会把这条粘贴拖住不返回。
            _ = RefreshStoryPreviewAsync();
        }

        /// <summary>
        /// 素材索引在弹窗和提示里怎么显示（"13: bg_room" 这种）；查不到名字就退回号。
        /// 候选表就是「更换背景图 / BGM / 环境音」那三张，和更换那条路保持同一个口径。
        /// </summary>
        private string FormatStoryAssetFieldValue(string fieldName, int index)
        {
            var choices = fieldName switch
            {
                "BGindex" => GetStoryBackgroundChoices(),
                "BGM" => GetStoryBgmChoices(),
                "Scene" => GetStorySceneChoices(),
                _ => null
            };
            return choices is null
                ? index.ToString(CultureInfo.InvariantCulture)
                : FormatStoryAssetChoiceValue(choices, index);
        }
    }
}
