using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>进入语音页后待恢复的纵向位置；只在同章且列表铺完后用一次。</summary>
        private double? _pendingVoiceScrollRestoreOffset;

        /// <summary>
        /// 记下语音页的筛选和滚动位置。只在语音页可见时写，避免离开后或页面隐藏时
        /// 用清零的偏移盖掉原来那一份；筛选点击时传 0，因为重铺会回到顶部。
        /// </summary>
        private void RememberProjectTextVoiceViewState(double? scrollOffsetOverride = null)
        {
            if (_currentProject is null ||
                _projectTextToolMode != ProjectTextToolMode.Voice ||
                ProjectTextToolPage.Visibility != Visibility.Visible ||
                _selectedTextToolChapter is null)
            {
                return;
            }

            var filter = _voiceRowFilter.ToString();
            var speaker = _voiceRowFilterSpeaker;
            var scrollOffset = scrollOffsetOverride ?? ProjectTextVoiceScrollViewer.VerticalOffset;
            var offset = double.IsFinite(scrollOffset) && scrollOffset > 0 ? scrollOffset : 0d;

            UpdateProjectViewState(state =>
            {
                state.VoiceFilter = filter;
                state.VoiceFilterSpeaker = speaker;
                state.VoiceScrollOffset = offset;
            });
        }

        /// <summary>
        /// 从项目浏览位置恢复语音页筛选与滚动位置。只认同一章，避免把上一章的筛选
        /// 带进新章节后让人误以为丢行；滚动位置也只恢复一次，后续重铺仍按原逻辑回顶。
        /// </summary>
        private void RestoreProjectTextVoiceViewState(ProjectViewState state, ChapterInfo chapter)
        {
            _voiceRowFilter = VoiceRowFilter.All;
            _voiceRowFilterSpeaker = null;
            _pendingVoiceScrollRestoreOffset = null;

            if (!string.Equals(state.VoiceChapterCode, chapter.Code, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(state.VoiceFilter))
            {
                if (!Enum.TryParse(state.VoiceFilter, ignoreCase: true, out VoiceRowFilter filter) ||
                    !Enum.IsDefined(filter) ||
                    (filter == VoiceRowFilter.Speaker && string.IsNullOrWhiteSpace(state.VoiceFilterSpeaker)))
                {
                    return;
                }

                _voiceRowFilter = filter;
                _voiceRowFilterSpeaker = filter == VoiceRowFilter.Speaker ? state.VoiceFilterSpeaker : null;
            }

            if (double.IsFinite(state.VoiceScrollOffset) && state.VoiceScrollOffset > 0)
            {
                _pendingVoiceScrollRestoreOffset = state.VoiceScrollOffset;
            }
        }

        /// <summary>
        /// 列表铺完后再恢复滚动位置。新列表要先布局才能量出可滚高度，
        /// 所以和素材库一样等两拍，第二拍校正虚拟化布局带来的高度变化；
        /// 期间若页面已经重铺（换了筛选 / 章节）就作废。
        /// </summary>
        private void QueueRestoreProjectTextVoiceScroll(double offset, int renderGeneration)
        {
            if (!double.IsFinite(offset) || offset <= 0)
            {
                return;
            }

            void Restore()
            {
                if (renderGeneration != _projectTextRowRenderGeneration ||
                    _projectTextToolMode != ProjectTextToolMode.Voice ||
                    ProjectTextToolPage.Visibility != Visibility.Visible ||
                    _pendingVoiceLocateTextRowId is not null)
                {
                    return;
                }

                ProjectTextVoiceScrollViewer.UpdateLayout();
                var maximum = Math.Max(0d, ProjectTextVoiceScrollViewer.ScrollableHeight);
                ProjectTextVoiceScrollViewer.ChangeView(null, Math.Clamp(offset, 0d, maximum), null, true);
            }

            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (renderGeneration != _projectTextRowRenderGeneration ||
                    _projectTextToolMode != ProjectTextToolMode.Voice ||
                    ProjectTextToolPage.Visibility != Visibility.Visible)
                {
                    return;
                }

                Restore();
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Restore);
            }))
            {
                Restore();
            }
        }
    }
}
