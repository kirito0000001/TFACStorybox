using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private enum WorkbenchReturnPage
        {
            Root,
            ProjectDetail,
            StoryEditor,
            ProjectTextTool,

            /// <summary>章节卡页（剧情/语音/本地化的中间层，项目自包含改造第 6 步）。</summary>
            ChapterBrowser
        }

        private WorkbenchReturnPage _workbenchReturnPage = WorkbenchReturnPage.Root;
        private int _shellNavigationRequestId;

        private async Task PrepareWorkbenchSessionForModuleChangeAsync()
        {
            if (_workbenchReturnPage == WorkbenchReturnPage.StoryEditor &&
                StoryEditorPage.Visibility == Visibility.Visible)
            {
                try
                {
                    SaveCurrentStoryRow();
                    SaveCurrentChapterProgress();
                    _storyEditSaveTimer?.Stop();
                    await _storySaveCoordinator.FlushAsync();
                }
                catch (Exception ex)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        "剧情保存失败",
                        "切换页面前未能完成保存，请查看 Log。",
                        ex,
                        "切换模块前保存剧情编辑状态失败。");
                }
                finally
                {
                    // 这里**故意不停**编辑器音频：切大分区要能继续听着 BGM 调音量
                    //（2026-11-09 用户要求）。真正关掉编辑器时由 Story.cs 的返回路径收。
                }
                return;
            }

            if (_workbenchReturnPage == WorkbenchReturnPage.ProjectTextTool &&
                ProjectTextToolPage.Visibility == Visibility.Visible)
            {
                StopProjectVoicePreview();
            }
        }
    }
}
