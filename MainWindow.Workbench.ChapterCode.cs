using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>章节类型选择弹窗（新建章节和详情页改类型共用）。</summary>
        private async Task<ChapterTypeOption?> ShowChapterTypePickerAsync(string title, string? initialType)
        {
            var typeBox = new ComboBox
            {
                Header = "章节类型",
                Width = 360
            };
            ComboBoxItem? selectedItem = null;
            foreach (var option in ChapterTypes.Options)
            {
                var item = new ComboBoxItem
                {
                    Content = option.DisplayName,
                    Tag = option
                };
                typeBox.Items.Add(item);
                if (string.Equals(option.Kind, initialType, StringComparison.OrdinalIgnoreCase))
                {
                    selectedItem = item;
                }
            }

            typeBox.SelectedItem = selectedItem ?? typeBox.Items.FirstOrDefault();
            var result = await _dialogService.ShowContentAsync(new ContentDialogRequest(
                title,
                typeBox,
                "确定",
                "取消"));
            if (result != DialogResultKind.Primary ||
                typeBox.SelectedItem is not ComboBoxItem { Tag: ChapterTypeOption selectedType })
            {
                return null;
            }

            return selectedType;
        }

        /// <summary>章节代号弹窗（新建章节、详情页改代号、跨主线类别改类型共用）。</summary>
        private async Task<ChapterCodeDialogResult?> ShowChapterCodeDialogAsync(
            ProjectInfo project,
            IReadOnlyList<ChapterInfo> chapters,
            ChapterInfo? excludeChapter,
            string chapterType,
            string initialSequence,
            bool useProjectCodePrefix,
            bool useCustomCode,
            string? customCodeText,
            string title)
        {
            var content = new ChapterCodeDialogContent(
                project,
                chapters,
                excludeChapter,
                chapterType,
                initialSequence,
                useProjectCodePrefix,
                useCustomCode,
                customCodeText);
            var result = await _dialogService.ShowContentAsync(new ContentDialogRequest(
                title,
                content.Content,
                "确定",
                "取消",
                ConfigureDialog: dialog => content.AttachDialog(dialog)));
            if (result != DialogResultKind.Primary || content.Error is not null)
            {
                return null;
            }

            return content.ReadResult();
        }

        /// <summary>
        /// 应用章节类型 / 代号修改；文件夹、文档、语音、本地化、TODO、认领、浏览位置、
        /// 完成度阶段和派生缓存由迁移服务整体搬迁，失败时它自己回滚。
        /// </summary>
        private ChapterInfo? ApplyChapterIdentityChange(
            ChapterInfo chapter,
            string newCode,
            string newType,
            string? customCode,
            string failureTitle)
        {
            if (_currentProject is not { } project)
            {
                return null;
            }

            try
            {
                var updated = _projectIdentityMigrationService.ChangeChapterIdentity(
                    project,
                    chapter,
                    newCode,
                    newType,
                    customCode);
                _chapterDetailChapter = updated;
                ApplyChapterDetailChapter(updated);
                return updated;
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, failureTitle, ex.Message);
                AppendLog(LogKind.Error, $"{failureTitle}。", ex);
                return null;
            }
        }
    }
}
