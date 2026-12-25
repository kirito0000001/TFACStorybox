using System;
using System.Threading.Tasks;
using GalExcleTools.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private async void ShellNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)        {
            if (args.SelectedItemContainer?.Tag is not string tag)
            {
                return;
            }

            var module = _applicationViewModel.FindModuleByTag(tag);

            // 程序自己拨的左栏（ShowShellPage 切页时同步 / 启动恢复 / 门禁回滚）：
            // 页面已经由调用方切好了，这里**只更新"当前分区"的记忆**，不再跑一遍分区入口。
            // 再跑会在跳转途中把目标页重新打开一次 —— 从素材库引用跳剧情时，
            // 编辑器会被重新加载，滚动位置和刚定位好的那一行都被冲掉（2026-12-12）。
            if (_isChangingShellSelectionInternally)
            {
                if (module is not null)
                {
                    _applicationViewModel.SelectedModule = module.Key;
                    RememberLastModule(module.Key);
                }

                if (module?.Key != ToolboxModuleKey.AssetLibrary)
                {
                    RememberAssetLibrarySession();
                }

                return;
            }

            var navigationRequestId = ++_shellNavigationRequestId;

            if (module is not null)
            {
                _applicationViewModel.SelectedModule = module.Key;
                // 记住"我在哪个分区"：重启后回到这里，而不是永远回项目概览。
                RememberLastModule(module.Key);
            }

            // 离开素材库模块前记住库/层/滚动位置；项目、设置、同步都用同一份。
            if (module?.Key != ToolboxModuleKey.AssetLibrary)
            {
                RememberAssetLibrarySession();
            }

            if (module?.Key == ToolboxModuleKey.Settings)
            {
                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                ShowSettingsPage();
                return;
            }

            if (module?.Key == ToolboxModuleKey.UnrealSync)
            {
                if (!CanEnterModule(ToolboxModuleKey.UnrealSync))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                ShowUnrealSyncPage();
                return;
            }

            // 「素材」= 原来的素材库入口（合并成项目自包含之后不再是独立实体，
            // 只是项目里的一批素材目录）。
            if (module?.Key == ToolboxModuleKey.AssetLibrary)
            {
                if (!CanEnterModule(ToolboxModuleKey.AssetLibrary))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }

                if (await RestoreRememberedAssetLibraryAsync())
                {
                    return;
                }

                ShowAssetLibraryPage();
                return;
            }

            // 「剧情」先落在章节卡列表，再由用户点章节进编辑器（第 6 步）。
            if (module?.Key == ToolboxModuleKey.StoryEditor)
            {
                if (!CanEnterModule(ToolboxModuleKey.StoryEditor))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                OpenStoryModuleEntry();
                return;
            }

            // 「文本」：表格形态的章节文本工作台（用户 2026-12-08）。
            // 不需要章节卡这一层 —— 它直接显示"剧情编辑器当前那一章"，
            // 换章节在页面顶部那个按钮里换。
            if (module?.Key == ToolboxModuleKey.Text)
            {
                if (!CanEnterModule(ToolboxModuleKey.Text))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                ShowTextTablePage();
                return;
            }

            // 「语音」「本地化」共用 ProjectTextToolPage，只是 mode 不同。
            if (module?.Key == ToolboxModuleKey.Voice)
            {
                if (!CanEnterModule(ToolboxModuleKey.Voice))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                OpenProjectTextToolFromNavigation(ProjectTextToolMode.Voice);
                return;
            }

            if (module?.Key == ToolboxModuleKey.Localization)
            {
                if (!CanEnterModule(ToolboxModuleKey.Localization))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                OpenProjectTextToolFromNavigation(ProjectTextToolMode.Localization);
                return;
            }

            // 「源文件」：按素材用途分类的原始件（设计 §8）。
            // 和其它分区同一个骨架：先过门禁，再切「工作台会话」，最后进页面。
            if (module?.Key == ToolboxModuleKey.SourceFiles)
            {
                if (!CanEnterModule(ToolboxModuleKey.SourceFiles))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                ShowSourceFilesPage();
                return;
            }

            // 「协作」：版本管理、推送、更新与合并请求（用户 2026-12-09）。
            // 和别的分区同一个骨架：先过门禁，再切「工作台会话」，最后进页面。
            if (module?.Key == ToolboxModuleKey.Collaboration)
            {
                if (!CanEnterModule(ToolboxModuleKey.Collaboration))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }

                ShowCollaborationPage();
                return;
            }

            // 「工具箱」：目前是音频规整（2026-12-12）。和别的分区同一个骨架：
            // 先过门禁，再切「工作台会话」，最后进页面。
            if (module?.Key == ToolboxModuleKey.Toolbox)
            {
                if (!CanEnterModule(ToolboxModuleKey.Toolbox))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }

                ShowAudioToolPage();
                return;
            }

            // 左栏「项目概览」= 它自己的页面（有项目看概览，没有看列表），
            // 不是"回到工作台里上次停的地方"。见 ShowProjectOverviewPage 的注释。
            ShowProjectOverviewPage();
        }
    }
}
