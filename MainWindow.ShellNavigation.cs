using System;
using System.Threading.Tasks;
using GalExcleTools.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private async void ShellNavigation_SelectionChanged(
            NavigationView sender,
            NavigationViewSelectionChangedEventArgs args)
        {
            if (args.SelectedItemContainer?.Tag is not string tag)
            {
                return;
            }

            var module = _applicationViewModel.FindModuleByTag(tag);

            // 内部切页调用方已经切好页面，这里只更新当前分区记忆；
            // 再次执行分区入口会重新打开页面并丢失定位。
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
                // 记录当前分区供重启恢复。
                RememberLastModule(module.Key);
            }

            // 离开素材库前保存库、层和滚动位置。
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

            // 素材分区浏览项目内的素材目录。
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

            // 剧情分区先显示章节卡列表。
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

            // 文本分区直接显示剧情编辑器当前章节，无需章节卡层。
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

            // 源文件分区按素材用途分类；入口先过门禁、切换工作台会话，再打开页面。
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

            // 协作分区入口。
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

            // 工具箱分区入口。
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

            // 项目概览由 ShowProjectOverviewPage 根据当前项目选择显示概览或项目列表。
            ShowProjectOverviewPage();
        }
    }
}
