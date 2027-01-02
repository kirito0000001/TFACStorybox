using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using GalExcleTools.ViewModels;

namespace GalExcleTools;

/// <summary>
/// 左栏门禁（项目自包含改造 · 第 4 步）。
///
/// 【口径】用户 2026-11-30 明确：**没选项目时，后面各分区根本进不去**。
///
/// 【为什么是「禁用」而不是「点了再弹回来」】
/// 点了才弹提示会让人以为界面坏了 —— 按钮看起来能按，按了却没反应。
/// 禁用 + 悬停说明「先选择一个项目」是唯一不产生歧义的做法。
///
/// 【为什么不写在 XAML 里】哪些项需要项目由
/// <see cref="ToolboxModuleDefinition.RequiresProject"/> 决定，
/// 那份清单在 ViewModel；XAML 里再写一遍就等于有两份真源。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>左栏项的 Tag → 控件。由 XAML 的 x:Name 一次性登记，见 <see cref="RegisterNavigationItems"/>。</summary>
    private readonly Dictionary<string, NavigationViewItem> _navigationItemsByTag =
        new(StringComparer.OrdinalIgnoreCase);

    private bool _hasSelectedProject;

    /// <summary>
    /// 把 XAML 里造出来的左栏项按 Tag 登记下来。
    ///
    /// 为什么不让调用方直接传控件：门禁是**一处**逻辑，
    /// 调用点只需要说「我现在有没有项目」，不该还负责找控件。
    /// </summary>
    private void RegisterNavigationItems()
    {
        _navigationItemsByTag.Clear();
        AddNavigationItem("Workbench", WorkbenchNavItem);
        AddNavigationItem("Assets", AssetLibraryNavItem);
        AddNavigationItem("Story", StoryNavItem);
        AddNavigationItem("Text", TextNavItem);
        AddNavigationItem("Voice", VoiceNavItem);
        AddNavigationItem("Localization", LocalizationNavItem);
        AddNavigationItem("SourceFiles", SourceFilesNavItem);
        AddNavigationItem("UnrealSync", UnrealSyncNavItem);
        AddNavigationItem("Git", CollaborationNavItem);
        AddNavigationItem("Toolbox", ToolboxNavItem);
        AddNavigationItem("Settings", GlobalSettingsNavItem);
    }

    private void AddNavigationItem(string tag, NavigationViewItem? item)
    {
        if (item is not null)
        {
            _navigationItemsByTag[tag] = item;
        }
    }

    /// <summary>
    /// 告诉门禁「现在有没有选中项目」。
    ///
    /// 选项目 / 切项目 / 返回项目列表 / 项目被删——所有会改变这件事的地方都调它，
    /// 不要在别处各写一遍控件赋值。
    /// </summary>
    private void SetNavigationHasProject(bool hasProject)
    {
        if (_hasSelectedProject == hasProject)
        {
            return;
        }

        _hasSelectedProject = hasProject;
        UpdateNavigationAvailability();
    }

    /// <summary>
    /// 按「有没有项目」刷新左栏各项的可用状态。
    ///
    /// 需要项目却还没有项目时：禁用 + 悬停提示。
    /// 不需要项目的项（项目概览 / 工具箱 / 整体设置）永远可用。
    /// </summary>
    private void UpdateNavigationAvailability()
    {
        if (_navigationItemsByTag.Count == 0)
        {
            return;
        }

        var modules = _applicationViewModel.Modules;
        foreach (var (tag, item) in _navigationItemsByTag)
        {
            var module = FindModuleByTag(modules, tag);
            if (module is null)
            {
                continue;
            }

            var enabled = !module.RequiresProject || _hasSelectedProject;
            item.IsEnabled = enabled;

            ToolTipService.SetToolTip(
                item,
                enabled
                    ? module.Description
                    : "先选择一个项目");
        }
    }

    private static ToolboxModuleDefinition? FindModuleByTag(
        IReadOnlyList<ToolboxModuleDefinition> modules,
        string tag)
    {
        foreach (var module in modules)
        {
            if (string.Equals(module.Tag, tag, StringComparison.OrdinalIgnoreCase))
            {
                return module;
            }
        }

        return null;
    }

    /// <summary>
    /// 这个模块现在能不能进去。导航处理器和别处要「跳过去」的地方都问它。
    ///
    /// 返回 false 时**什么都不做**（不弹窗、不跳转）：项已经被禁用了，
    /// 走到这里只可能是内部代码调用，静默拒绝比打断用户好。
    /// </summary>
    private bool CanEnterModule(ToolboxModuleKey key)
    {
        var module = _applicationViewModel.Modules.FirstOrDefault(item => item.Key == key);
        return module is null || !module.RequiresProject || _hasSelectedProject;
    }

    /// <summary>
    /// 被门禁拦下时，把左栏选中项拨回当前真正在显示的页。
    ///
    /// 不做这一步的话，NavigationView 会停在那个被禁用的项上，
    /// 而正文还是旧页面 —— 看起来就像"点了没反应且状态错乱"。
    /// </summary>
    private void RestoreShellSelectionToCurrent()
    {
        var currentModule = _applicationViewModel.SelectedModule;
        if (!_navigationItemsByTag.TryGetValue(GetTagForModule(currentModule), out var item))
        {
            return;
        }

        if (!ReferenceEquals(ShellNavigation.SelectedItem, item))
        {
            SelectShellNavigationItem(item);
        }
    }

    /// <summary>模块 → 左栏 Tag。清单本身在 ViewModel，这里只负责翻译。</summary>
    private string GetTagForModule(ToolboxModuleKey key)
    {
        foreach (var module in _applicationViewModel.Modules)
        {
            if (module.Key == key)
            {
                return module.Tag;
            }
        }

        return "Workbench";
    }

    /// <summary>
    /// 左栏「剧情」的入口。
    ///
    /// 三级回退（用户 2026-11-30：各分区记自己的页面）：
    /// 1. **会话内**刚才就在编辑器里 → 原样恢复（撤销栈和当前行都不丢）；
    /// 2. **上次（含上次启动）编辑的是哪一章** → 直接打开它；
    /// 3. 都没有 → 章节卡页。
    /// </summary>
    /// <summary>
    /// 左栏「剧情」的入口：回到**这一分区上次停的那一层**。
    ///
    /// 【语义（用户 2026-12-01 明确）】记忆的是「层」，不是「哪一章」：
    /// 离开时停在章节选择页 → 回来还是章节选择页；
    /// 离开时停在某一章的编辑器里 → 回来还是那一章的编辑器。
    /// 两者是不同的事，早先只记了 <c>StoryChapterCode</c>（哪一章），
    /// 记不出"停在哪一层"，于是只能用"有记录就进详情"来猜 ——
    /// 结果停在章节选择页的人点左栏也被送进详情，
    /// 用户报的「剧情编辑器不会回到章节选择页面」就是这个。
    /// </summary>
    private void OpenStoryModuleEntry()
    {
        if (_currentProject is null)
        {
            RestoreShellSelectionToCurrent();
            return;
        }

        var state = ReadProjectViewState();
        if (state.StoryInDetail &&
            FindChapterByCode(state.StoryChapterCode) is { } rememberedChapter)
        {
            OpenStoryEditorFromUi(rememberedChapter);
            return;
        }

        ShowChapterBrowser(ChapterBrowserMode.Story);
    }

    /// <summary>
    /// 左栏「语音 / 本地化」的入口：回到这一分区上次停的那一层。
    ///
    /// 语音分区先看是否停在配音台本页；该页不占左栏，但比语音文本页更深一层。
    /// 否则记着语音文本页就进文本页，没有就进章节卡页。本地化同样按文本页 / 章节卡页恢复。
    /// 语种这类附属状态跟着记忆走，但它不决定停在哪一页。
    /// </summary>
    private void OpenProjectTextToolFromNavigation(ProjectTextToolMode mode)
    {
        if (_currentProject is null)
        {
            RestoreShellSelectionToCurrent();
            return;
        }

        var isVoice = mode == ProjectTextToolMode.Voice;
        var state = ReadProjectViewState();

        // 语音分区最后停在配音台本页时先回台本：该页不占左栏，但比语音文本页更深一层。
        if (isVoice &&
            state.VoiceScriptOpen &&
            FindChapterByCode(state.VoiceScriptChapterCode) is { } voiceScriptChapter)
        {
            _ = OpenVoiceScriptPageAsync(voiceScriptChapter);
            return;
        }

        // 本地化还要把上次的语种恢复回来，否则切到本地化会退回默认语言。
        if (!isVoice && !string.IsNullOrWhiteSpace(state.LocalizationLanguage))
        {
            _selectedLocalizationLanguage = state.LocalizationLanguage;
        }

        var inDetail = isVoice ? state.VoiceInDetail : state.LocalizationInDetail;
        var chapterCode = isVoice ? state.VoiceChapterCode : state.LocalizationChapterCode;
        if (inDetail && FindChapterByCode(chapterCode) is { } rememberedChapter)
        {
            OpenProjectTextTool(mode, rememberedChapter);
            return;
        }

        ShowChapterBrowser(isVoice ? ChapterBrowserMode.Voice : ChapterBrowserMode.Localization);
    }
}
