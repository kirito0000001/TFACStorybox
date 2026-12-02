using System;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Views;

/// <summary>
/// 特殊音效、立绘图层、背景图 / 道具图、角色滤镜共用的「英文 / 中文」重命名弹窗。
///
/// 参数顺序必须和 <see cref="AudioAssetService.SplitRemarkParts"/> /
/// <see cref="AudioAssetService.ComposeRemark"/> 保持一致：中文在前、英文在后。
/// 立绘曾经因为按 (English, Chinese) 调这两个方法，保存一次就把中英文写反了。
/// </summary>
internal static class TwoPartRemarkDialog
{
    public static async Task<string?> ShowAsync(
        XamlRoot? xamlRoot,
        string title,
        string currentRemark,
        Func<string, string> buildPreview,
        string englishPlaceholder = "例如：GetMoney",
        string chinesePlaceholder = "例如：收银",
        string previewLabel = "文件名")
    {
        var (initialChinese, initialEnglish) = AudioAssetService.SplitRemarkParts(currentRemark);

        var englishBox = new TextBox
        {
            Text = initialEnglish,
            PlaceholderText = englishPlaceholder,
            MinWidth = 320
        };
        var chineseBox = new TextBox
        {
            Text = initialChinese,
            PlaceholderText = chinesePlaceholder,
            MinWidth = 320
        };
        var preview = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.72
        };

        void UpdatePreview()
        {
            var remark = AudioAssetService.ComposeRemark(chineseBox.Text, englishBox.Text);
            if (string.IsNullOrWhiteSpace(remark))
            {
                preview.Text = "文件名：英文或中文至少填一项";
                return;
            }

            try
            {
                preview.Text = $"{previewLabel}：{buildPreview(remark)}";
            }
            catch
            {
                preview.Text = $"{previewLabel}：—";
            }
        }

        englishBox.TextChanged += (_, _) => UpdatePreview();
        chineseBox.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        var form = ToolboxDialog.BuildForm(
            ToolboxDialog.BuildField("英文", englishBox, "拼在文件名里，建议只用英文字母 / 数字。"),
            ToolboxDialog.BuildField("中文", chineseBox, "显示为卡片标题；留空则只显示英文。"),
            preview);
        var applied = await ToolboxDialog.ShowAsync(
            xamlRoot,
            title,
            form,
            "保存",
            "取消");
        if (!applied)
        {
            return null;
        }

        var remarkInput = AudioAssetService.ComposeRemark(chineseBox.Text, englishBox.Text);
        return string.IsNullOrWhiteSpace(remarkInput) ? null : remarkInput;
    }
}
