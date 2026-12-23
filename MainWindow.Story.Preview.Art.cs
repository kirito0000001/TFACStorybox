using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>别名绑不上时的那条提示；正常角色 / 独立角色返回 <c>null</c>。</summary>
        private string? DescribeStoryCharacterBrokenLink(CharacterInfo character)
        {
            return StoryCharacterAvailabilityService.DescribeBrokenLink(
                character,
                code => _currentStoryAssetLibrary is null
                    ? null
                    : _characterWorkspaceService.FindCharacterByCode(_currentStoryAssetLibrary, code));
        }

        /// <summary>
        /// 主视口立绘提示框的表情 / 装饰 / 滤镜三行，只显示有值的层。
        /// 索引语义由 <see cref="CharacterLayerAssetService.GetStoryLayerDisplayName"/> 统一处理。
        /// </summary>
        private static List<string> BuildStoryCharacterPreviewDetailLines(
            IReadOnlyList<string> facePaths,
            int faceIndex,
            IReadOnlyList<string> adornPaths,
            int adornIndex,
            string? filterName)
        {
            var lines = new List<string>();

            var faceName = CharacterLayerAssetService.GetStoryLayerDisplayName(facePaths, CharacterLayerKind.Face, faceIndex);
            if (!string.IsNullOrWhiteSpace(faceName))
            {
                lines.Add($"表情：{faceName}");
            }

            var adornName = CharacterLayerAssetService.GetStoryLayerDisplayName(adornPaths, CharacterLayerKind.Adorn, adornIndex);
            if (!string.IsNullOrWhiteSpace(adornName))
            {
                lines.Add($"装饰：{adornName}");
            }

            if (!string.IsNullOrWhiteSpace(filterName))
            {
                lines.Add($"滤镜：{filterName}");
            }

            return lines;
        }

        /// <summary>
        /// 主视口立绘的文字标签：位置、名称及可选的表情 / 装饰 / 滤镜。
        /// 说话人卡的信息已在右栏，返回 <c>null</c>。
        /// </summary>
        private static Border? CreateStoryCharacterPreviewLabel(
            string displayName,
            string positionLabel,
            bool compact,
            IReadOnlyList<string> detailLines,
            bool brokenLink = false)
        {
            // 说话人那一格：信息已经在右栏分区里，这里什么都不放。
            if (compact)
            {
                return null;
            }

            var lines = new List<string> { positionLabel, displayName };
            lines.AddRange(detailLines);
            if (brokenLink)
            {
                lines.Add("绑定失效");
            }

            // 第一行位置字号小、名称加粗，用逐行 TextBlock 以区分字号和字重。
            // 标签不拦鼠标，否则会挡住立绘位的悬停与快捷键。
            var stack = new StackPanel
            {
                Spacing = 1,
                IsHitTestVisible = false
            };
            for (var i = 0; i < lines.Count; i++)
            {
                var isPosition = i == 0;
                var isName = i == 1;
                var isBrokenBadge = brokenLink && i == lines.Count - 1;
                stack.Children.Add(new TextBlock
                {
                    Text = lines[i],
                    Foreground = isBrokenBadge
                        ? StoryPortraitLabelBrokenTextBrush
                        : StoryPortraitLabelTextBrush,
                    FontSize = isPosition ? 12 : 13,
                    FontWeight = isPosition || isName
                        ? Microsoft.UI.Text.FontWeights.SemiBold
                        : Microsoft.UI.Text.FontWeights.Normal,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    // 限制宽度，避免长文件名在窄立绘位里横向溢出；到上限后换行。
                    MaxWidth = 150
                });
            }

            return new Border
            {
                // 标签按内容居中；宽度由 TextBlock.MaxWidth 控制，不铺满整格。
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                // 可见立绘位为 3 个时，容器顶部负边距会让格子顶到标题栏下沿；标签顶部留 28px 以免被遮。
                // 不要通过改容器的负边距来解决，那会影响立绘取景位置。
                Margin = new Thickness(4, 28, 4, 0),
                Padding = new Thickness(8, 5, 8, 6),
                CornerRadius = new CornerRadius(6),
                Background = StoryPortraitLabelBackgroundBrush,
                BorderBrush = brokenLink ? StoryPortraitLabelBrokenBorderBrush : null,
                BorderThickness = brokenLink ? new Thickness(1) : new Thickness(0),
                IsHitTestVisible = false,
                Child = stack
            };
        }

        /// <summary>
        /// 说话人卡不显示文字，绑定失效时用一个小角标与“未配角色”区分。
        /// </summary>
        private static Border CreateBrokenLinkBadge()
        {
            return new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 2, 0),
                Padding = new Thickness(6, 2, 6, 2),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 60, 40, 10)),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 230, 160, 60)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "绑定失效",
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
                }
            };
        }

        private int GetVisibleStoryCharacterSlotCount()
        {
            var count = 3;
            if (ShowCharacterSlot4CheckBox?.IsChecked == true)
            {
                count++;
            }

            if (ShowCharacterSlot5CheckBox?.IsChecked == true)
            {
                count++;
            }

            return count;
        }

        /// <summary>
        /// 立绘缩放的中心点（RenderTransformOrigin，0..1 相对图片元素本身）。
        /// 值越小画面越靠上、人物在框里越靠下；可见区间为 [y - y/scale, y + (1-y)/scale]。
        /// 主视口用固定锚点，说话人卡按角色体型取景。
        /// </summary>
        private static readonly double StorySlotPreviewAnchorY = 0.34;

        /// <summary>
        /// 说话人卡的取景按角色头身比计算：头高 = (脚底 - 头顶) / 头身数，锚点放在头中心。
        /// 体型取角色记录的 <c>PortraitCanvas.ReferencePreset</c>，没记录时退回默认体型。
        /// </summary>
        private StorySpeakerHeadFraming GetStorySpeakerHeadFraming(CharacterInfo? character)
        {
            var presetId = character is null
                ? null
                : _characterWorkspaceService.GetPortraitCanvasProfile(character)?.ReferencePreset;
            return StorySpeakerService.GetHeadFraming(presetId, PortraitCanvasSpec.Height);
        }

        /// <summary>
        /// 立绘的显示缩放；同一位的服装 / 表情 / 装饰共用同一系数，避免层间错位。
        /// </summary>
        /// <param name="headFraming">
        /// 说话人卡的体型取景（只有 compact 才非空）。见 <see cref="GetStorySpeakerHeadFraming"/>。
        /// </param>
        private double GetStoryCharacterPreviewScale(bool compact, bool showFull, StorySpeakerHeadFraming? headFraming = null)
        {
            if (compact)
            {
                // 说话人那一格（190×124）只看得见头。
                // 系数按体型自适应，由一个头的画布高度反推缩放；没记体型时使用默认体型。
                if (showFull)
                {
                    return 1.75;
                }

                return headFraming?.Scale ?? 9.0;
            }

            return GetVisibleStoryCharacterSlotCount() switch
            {
                <= 3 => showFull ? 2.05 : 4.4,
                4 => showFull ? 1.85 : 3.85,
                _ => showFull ? 1.7 : 3.4
            };
        }

        private static bool IsPreviewableImagePath(string? imagePath)
        {
            return !string.IsNullOrWhiteSpace(imagePath) &&
                File.Exists(imagePath) &&
                ImageSetService.Extensions.Contains(Path.GetExtension(imagePath), StringComparer.OrdinalIgnoreCase);
        }

        // 预览会频繁刷新，固定颜色共用画刷，避免重复创建对象。
        private static readonly SolidColorBrush StorySlotIdleBrush =
            new(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        private static readonly SolidColorBrush StorySpeakerIdleBrush =
            new(Windows.UI.Color.FromArgb(34, 255, 255, 255));

        private static readonly SolidColorBrush StorySlotHoverBrush =
            new(Windows.UI.Color.FromArgb(42, 255, 255, 255));

        private static readonly SolidColorBrush StorySlotHoverBorderBrush =
            new(Microsoft.UI.Colors.White);

        // 顶部提示标签同样每次刷新都会重建，颜色共用这些画刷。
        private static readonly SolidColorBrush StoryPortraitLabelBackgroundBrush =
            new(Windows.UI.Color.FromArgb(140, 0, 0, 0));

        private static readonly SolidColorBrush StoryPortraitLabelTextBrush =
            new(Microsoft.UI.Colors.White);

        private static readonly SolidColorBrush StoryPortraitLabelBrokenTextBrush =
            new(Windows.UI.Color.FromArgb(255, 230, 160, 60));

        private static readonly SolidColorBrush StoryPortraitLabelBrokenBorderBrush =
            new(Windows.UI.Color.FromArgb(255, 230, 160, 60));

        private static void ClipPreviewBorderToBounds(Border border)
        {
            border.SizeChanged -= StoryPreviewBorder_SizeChanged;
            border.SizeChanged += StoryPreviewBorder_SizeChanged;
            UpdatePreviewBorderClip(border, border.ActualWidth, border.ActualHeight);
        }

        private static void StoryPreviewBorder_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is Border border)
            {
                UpdatePreviewBorderClip(border, e.NewSize.Width, e.NewSize.Height);
            }
        }

        private static void UpdatePreviewBorderClip(Border border, double width, double height)
        {
            if (width <= 0 || height <= 0)
            {
                return;
            }

            // 尺寸没变就不替换几何体，避免触发额外的布局和合成失效。
            if (border.Clip is RectangleGeometry existing &&
                Math.Abs(existing.Rect.Width - width) < 0.5 &&
                Math.Abs(existing.Rect.Height - height) < 0.5)
            {
                return;
            }

            border.Clip = new RectangleGeometry
            {
                Rect = new Windows.Foundation.Rect(0, 0, width, height)
            };
        }
    }
}
