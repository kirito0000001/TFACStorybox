using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// 刷新一个立绘位；折叠的位直接跳过，展开时预览 key 会随可见位数量变化而重建。
        /// </summary>
        private async Task RefreshStoryCharacterSlotAsync(
            Border slot,
            int slotIndex,
            StoryRow row,
            CancellationToken cancellationToken)
        {
            if (slot.Visibility != Visibility.Visible)
            {
                return;
            }

            await SetStoryCharacterSlotAsync(
                slot,
                slotIndex,
                row.Get($"Chara{slotIndex}"),
                ParseInt(row.Get($"Body{slotIndex}")),
                ParseInt(row.Get($"Face{slotIndex}")),
                ParseInt(row.Get($"Adorn{slotIndex}")),
                ParseInt(row.Get($"Vfx{slotIndex}")),
                cancellationToken);
        }

        private async Task SetStoryCharacterSlotAsync(Border slot, int slotIndex, string characterName, int bodyIndex, int faceIndex, int adornIndex, int vfxIndex, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PrepareStoryCharacterPreviewSlot(slot, slotIndex, compact: false);
            await SetStoryCharacterPreviewAsync(
                slot,
                characterName,
                bodyIndex,
                faceIndex,
                adornIndex,
                vfxIndex,
                $"{slotIndex}号位",
                false,
                cancellationToken);
        }

        private async Task SetStorySpeakerPreviewAsync(string characterName, int bodyIndex, int faceIndex, int adornIndex, int vfxIndex, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PrepareStoryCharacterPreviewSlot(StorySpeakerPreviewSlot, 0, compact: true);

            await SetStoryCharacterPreviewAsync(
                StorySpeakerPreviewSlot,
                characterName,
                bodyIndex,
                faceIndex,
                adornIndex,
                vfxIndex,
                "说话人",
                true,
                cancellationToken);
        }

        private void PrepareStoryCharacterPreviewSlot(Border slot, int slotIndex, bool compact)
        {
            slot.Tag = slotIndex;
            if (!compact && !ReferenceEquals(slot.Background, StorySlotIdleBrush))
            {
                slot.Background = StorySlotIdleBrush;
            }

            if (slot.ContextFlyout is null)
            {
                slot.ContextFlyout = compact
                    ? CreateStorySpeakerSlotMenu()
                    : CreateStoryCharacterSlotMenu(slotIndex);
            }

            slot.PointerMoved -= StoryCharacterSlot_PointerMoved;
            slot.PointerExited -= StoryCharacterSlot_PointerExited;
            slot.PointerMoved += StoryCharacterSlot_PointerMoved;
            slot.PointerExited += StoryCharacterSlot_PointerExited;
            ClipPreviewBorderToBounds(slot);
        }

        private async Task SetStoryCharacterPreviewAsync(
            Border slot,
            string characterName,
            int bodyIndex,
            int faceIndex,
            int adornIndex,
            int vfxIndex,
            string positionLabel,
            bool compact,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var showFull = ShowFullCharacterArtCheckBox?.IsChecked == true;
            var previewSlotIndex = (int)slot.Tag;
            var character = ResolveStoryCharacter(characterName);
            var brokenLink = character is null ? null : DescribeStoryCharacterBrokenLink(character);
            // 绑定状态也进 key：主角色被删 / 被找回来时，角色的代号和图号可能一个都没变，
            // 只有"绑得上"变成"绑不上"（或反过来）—— 不带上它就不会重画，
            // 会一直显示旧的那块"绑定失效"标签（或该有的提示出不来）。
            var brokenLinkMarker = brokenLink is not null ? "1" : "0";
            var previewKey = string.Join(
                "|",
                characterName,
                bodyIndex,
                faceIndex,
                adornIndex,
                vfxIndex,
                positionLabel,
                compact,
                showFull,
                brokenLinkMarker,
                GetVisibleStoryCharacterSlotCount());
            if (_storyCharacterPreviewKeys.TryGetValue(previewSlotIndex, out var existingKey) &&
                string.Equals(existingKey, previewKey, StringComparison.Ordinal) &&
                slot.Child is not null)
            {
                return;
            }

            // 先画完再记 key；中途取消时移除半成品，避免旧图命中新 key。
            var grid = new Grid();
            slot.Child = grid;

            var displayName = character?.Name ?? (string.IsNullOrWhiteSpace(characterName) ? "无角色" : characterName);
            // 表情 / 装饰的路径列表在这里就取好：标签要显示它们的**名字**，画图要它们的**路径**，
            // 分开调会把同一个目录枚举两遍 —— 而这是每次编辑、每次切句都要走的路。
            List<string> facePaths = character is null ? [] : GetStoryCharacterLayerPaths(character, CharacterLayerKind.Face);
            List<string> adornPaths = character is null ? [] : GetStoryCharacterLayerPaths(character, CharacterLayerKind.Adorn);
            // 别名绑不上目标（主角色被删/改了代号）时，预览里就是一片空白 ——
            // 必须和"这位本来就没填角色"区分开，否则用户以为是自己填错了。
            Border? label = null;
            if (!compact)
            {
                var filterName = character is null ? null : ResolveStoryCharacterFilterName(vfxIndex);
                label = CreateStoryCharacterPreviewLabel(
                    displayName,
                    positionLabel,
                    compact: false,
                    BuildStoryCharacterPreviewDetailLines(facePaths, faceIndex, adornPaths, adornIndex, filterName),
                    brokenLink is not null);
            }

            if (_currentStoryAssetLibrary is null || string.IsNullOrWhiteSpace(characterName) || character is null)
            {
                // label 在说话人那一格是 null（那格不显示文字），主视口才会有。
                if (label is not null)
                {
                    grid.Children.Add(label);
                }
                else if (brokenLink is not null)
                {
                    // 说话人那一格虽然没有文字标签，但"绑定失效"必须还能看出来 ——
                    // 否则右栏说绑定断了、预览却和"没配角色"一模一样。
                    grid.Children.Add(CreateBrokenLinkBadge());
                }

                // 这种情况没有图要解，画完就是画完，可以立刻记 key。
                _storyCharacterPreviewKeys[previewSlotIndex] = previewKey;
                return;
            }

            var bodyPath = GetStoryCharacterLayerPath(character, CharacterLayerKind.Cloth, bodyIndex);
            var facePath = CharacterLayerAssetService.GetStoryLayerPath(facePaths, CharacterLayerKind.Face, faceIndex);
            var adornPath = CharacterLayerAssetService.GetStoryLayerPath(adornPaths, CharacterLayerKind.Adorn, adornIndex);
            var imagePaths = new[]
            {
                bodyPath,
                _characterLayerAssetService.IsCompatibleWithCloth(character, bodyPath, facePath) ? facePath : null,
                _characterLayerAssetService.IsCompatibleWithCloth(character, bodyPath, adornPath) ? adornPath : null
            };

            var completed = false;
            // 说话人卡按角色体型取景，让不同头身比的角色都能看到脸。
            var headFraming = compact
                ? GetStorySpeakerHeadFraming(character)
                : null;
            try
            {
                foreach (var imagePath in imagePaths.Where(IsPreviewableImagePath))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var image = new Image
                    {
                        Stretch = Stretch.Uniform,
                        VerticalAlignment = showFull ? VerticalAlignment.Bottom : VerticalAlignment.Stretch,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        RenderTransformOrigin = showFull
                            ? new Windows.Foundation.Point(0.5, 1.0)
                            : new Windows.Foundation.Point(
                                0.5,
                                headFraming?.AnchorY ?? StorySlotPreviewAnchorY)
                    };

                    var scale = GetStoryCharacterPreviewScale(compact, showFull, headFraming);
                    if (Math.Abs(scale - 1) > 0.01)
                    {
                        image.RenderTransform = new CompositeTransform
                        {
                            ScaleX = scale,
                            ScaleY = scale
                        };
                    }

                    grid.Children.Add(image);
                    await LoadStoryPreviewImageAsync(image, imagePath!, StoryCharacterPreviewDecodeWidth, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (label is not null)
                {
                    grid.Children.Add(label);
                }

                completed = true;
            }
            finally
            {
                // 只有**整格画完**才记 key；被取消则把半成品撤掉，
                // 让下一次刷新看到 Child == null 时重新画。
                if (completed)
                {
                    _storyCharacterPreviewKeys[previewSlotIndex] = previewKey;
                }
                else
                {
                    _storyCharacterPreviewKeys.Remove(previewSlotIndex);
                    slot.Child = null;
                }
            }

        }

        private void UpdateStoryCharacterSlotLayout()
        {
            var visibleSlots = new List<Border>
            {
                StoryCharacterSlot1,
                StoryCharacterSlot2,
                StoryCharacterSlot3
            };

            var showSlot4 = ShowCharacterSlot4CheckBox?.IsChecked == true;
            var showSlot5 = ShowCharacterSlot5CheckBox?.IsChecked == true;
            StoryCharacterSlot4.Visibility = showSlot4 ? Visibility.Visible : Visibility.Collapsed;
            StoryCharacterSlot5.Visibility = showSlot5 ? Visibility.Visible : Visibility.Collapsed;

            if (showSlot4)
            {
                visibleSlots.Add(StoryCharacterSlot4);
            }

            if (showSlot5)
            {
                visibleSlots.Add(StoryCharacterSlot5);
            }

            var count = visibleSlots.Count;
            var columns = count switch
            {
                3 => new[] { 0, 3, 6 },
                4 => new[] { 0, 2, 5, 7 },
                _ => Enumerable.Range(0, count).Select(i => i * 2).ToArray()
            };

            var spans = count switch
            {
                3 => new[] { 4, 4, 4 },
                4 => new[] { 3, 3, 3, 3 },
                _ => Enumerable.Repeat(2, count).ToArray()
            };

            for (var i = 0; i < visibleSlots.Count; i++)
            {
                Grid.SetColumn(visibleSlots[i], columns[i]);
                Grid.SetColumnSpan(visibleSlots[i], spans[i]);
                visibleSlots[i].Margin = count <= 3
                    ? new Thickness(4, -24, 4, -44)
                    : count == 4
                        ? new Thickness(4, -10, 4, -24)
                        : new Thickness(6, 16 + (i % 2 == 0 ? 0 : 22), 6, 146);
                visibleSlots[i].VerticalAlignment = VerticalAlignment.Stretch;
                visibleSlots[i].HorizontalAlignment = HorizontalAlignment.Stretch;
            }
        }
    }
}
