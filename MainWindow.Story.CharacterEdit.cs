using System;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private async Task CycleStoryCharacterLayerAsync(int slotIndex, CharacterLayerKind layerKind, int delta)
        {
            if (!CanEditStoryData())
            {
                return;
            }

            var layerSpec = GetStoryCharacterLayerSpec(layerKind);
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var character = ResolveStoryCharacter(row.Get(StoryCharacterSlotService.GetCharacterColumn(slotIndex)));
            if (character is null)
            {
                return;
            }

            if (layerSpec.Kind == CharacterLayerKind.Vfx)
            {
                var filters = GetStoryCharacterFilters();
                if (filters.Count == 0)
                {
                    ShowStoryStatus(InfoBarSeverity.Warning, $"没有{layerSpec.DisplayName}", "当前素材库还没有角色滤镜。");
                    return;
                }

                var filterColumn = StoryCharacterSlotService.GetLayerColumn(slotIndex, layerSpec.FieldPrefix);
                var filterCurrentIndex = ParseInt(row.Get(filterColumn));
                var nextIndex = ((filterCurrentIndex + delta) % filters.Count + filters.Count) % filters.Count;
                if (nextIndex == filterCurrentIndex)
                {
                    return;
                }

                CaptureStoryRowUndoState($"快捷切换{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}{layerSpec.DisplayName}");
                row.Set(filterColumn, nextIndex.ToString());
                QueueCurrentStoryDocumentSave();
                ShowStoryLayerChangedStatus(slotIndex, layerSpec.DisplayName, nextIndex, CharacterFilterService.GetDisplayName(filters[nextIndex], nextIndex));
                await RefreshStoryPreviewAsync();
                return;
            }

            var paths = GetStoryCharacterLayerPaths(character, layerSpec.Kind);
            var layerColumn = StoryCharacterSlotService.GetLayerColumn(slotIndex, layerSpec.FieldPrefix);
            var layerCurrentIndex = ParseInt(row.Get(layerColumn));
            var validIndexes = GetStoryCompatibleLayerIndexes(character, layerSpec, paths, row, slotIndex);
            if (validIndexes.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, $"没有{layerSpec.DisplayName}", $"角色 {character.Name} 还没有可用的{layerSpec.DisplayName}素材。");
                return;
            }

            var currentPosition = validIndexes.IndexOf(layerCurrentIndex);
            var layerNextIndex = currentPosition < 0
                ? validIndexes[0]
                : validIndexes[(currentPosition + delta + validIndexes.Count) % validIndexes.Count];
            if (layerNextIndex == layerCurrentIndex)
            {
                return;
            }

            CaptureStoryRowUndoState($"快捷切换{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}{layerSpec.DisplayName}");
            row.Set(layerColumn, layerNextIndex.ToString());
            if (layerSpec.Kind == CharacterLayerKind.Cloth)
            {
                NormalizeStoryRowLayerCompatibility(row, character, slotIndex);
            }

            QueueCurrentStoryDocumentSave();
            ShowStoryLayerChangedStatus(slotIndex, layerSpec.DisplayName, layerNextIndex, StoryCharacterLayerChoiceFactory.GetDisplayName(layerSpec, paths, layerNextIndex));
            await RefreshStoryPreviewAsync();
        }

        private async Task CycleStoryCharacterAsync(int slotIndex, int delta)
        {
            if (!CanEditStoryData())
            {
                return;
            }

            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var characters = GetStoryCharactersByFolderOrder();
            if (characters.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var characterColumn = StoryCharacterSlotService.GetCharacterColumn(slotIndex);
            var currentCharacter = ResolveStoryCharacter(row.Get(characterColumn));
            var currentIndex = currentCharacter is null
                ? -1
                : characters.FindIndex(character => string.Equals(character.Code, currentCharacter.Code, StringComparison.OrdinalIgnoreCase));
            var nextIndex = currentIndex < 0
                ? (delta > 0 ? 0 : characters.Count - 1)
                : ((currentIndex + delta) % characters.Count + characters.Count) % characters.Count;

            if (string.Equals(row.Get(characterColumn), characters[nextIndex].Code, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // 换角色 = 一定清那四列图层（旧角色的服装号对新角色没意义）。
            // ⚠️ 这条判定的"权威版本"在 StorySpeakerService.CreateWritePlan ——
            // 说话人弹窗走那条；这里因为"循环一定是换人"，直接沿用同样的后果。
            // 改口径时两处要一起看（CreateWritePlan 里 StorySpeakerIntent.ReplaceSlot 那段）。
            CaptureStoryRowUndoState($"快捷切换{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}角色");
            row.Set(characterColumn, characters[nextIndex].Code);
            StoryCharacterSlotService.ResetLayerColumns(row, slotIndex);
            SyncStorySpeakerTextIfNeeded(slotIndex, characters[nextIndex].Code);
            QueueCurrentStoryDocumentSave();
            await RefreshStoryPreviewAsync();
        }
        private void ClearStoryCharacterSlot(int slotIndex)
        {
            if (!CanEditStoryData())
            {
                return;
            }

            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            if (StoryCharacterSlotService.IsEmpty(row, slotIndex))
            {
                return;
            }

            CaptureStoryRowUndoState($"清空{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}立绘位");
            row.Set(StoryCharacterSlotService.GetCharacterColumn(slotIndex), string.Empty);
            StoryCharacterSlotService.ResetLayerColumns(row, slotIndex);
            SyncStorySpeakerTextIfNeeded(slotIndex, string.Empty);
            QueueCurrentStoryDocumentSave();
            _ = RefreshStoryPreviewAsync();
        }

        private void SyncStorySpeakerTextIfNeeded(int slotIndex, string value)
        {
            if (slotIndex != 0)
            {
                return;
            }

            _isLoadingStoryRow = true;
            try
            {
                _storyEditorViewModel.SpeakerText = value;
                UpdateStorySpeakerButton();
            }
            finally
            {
                _isLoadingStoryRow = false;
            }
        }

        /// <summary>
        /// 清掉这一行里"角色已经不在"的立绘分层（保存当前句、粘贴立绘时都会顺手跑一遍）。
        ///
        /// 规则在 <see cref="StoryRowNormalizationService.NormalizeDetachedCharacterLayers"/>：
        /// 空角色 / 中文残留 / 有素材库但查不到这个名字 → 视为掉队；
        /// **没有素材库时不猜**（认不出来不等于不存在，删了就是丢数据）。
        /// </summary>
        private bool NormalizeStoryDetachedCharacterLayers(StoryRow row)
        {
            Func<string, CharacterInfo?>? resolveCharacter = null;
            if (_currentStoryAssetLibrary is not null)
            {
                resolveCharacter = ResolveStoryCharacter;
            }

            return StoryRowNormalizationService.NormalizeDetachedCharacterLayers(row, resolveCharacter);
        }

        private void ShowStoryLayerChangedStatus(int slotIndex, string title, int index, string displayName)
        {
            ShowStoryStatus(
                InfoBarSeverity.Success,
                $"已更换{title}",
                $"{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}：{displayName}（索引 {index}）");
        }
    }
}
