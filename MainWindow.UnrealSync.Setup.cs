using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.Services.Atlas;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {

        private void ApplyUnrealSyncSettingsToUi()
        {
            if (SyncPanel is null)
            {
                return;
            }

            // 形态先铺：面板的 setter 内部会压住 Checked 事件，
            // 所以这里不会反过来触发一次"用户切换"。
            SyncPanel.LustrationMode = LustrationSyncModeExtensions.Parse(_appSettings.LustrationSyncMode);
            // 同步台只绑定一个项目：当前打开的那个。
            // 引擎 / .uproject 从它的 project.meta.json 读（见 ApplySelectedUnrealProjectBindingToUi）。
            ApplySelectedUnrealProjectBindingToUi();
        }

        /// <summary>
        /// 把当前工作台项目的 Unreal 绑定铺到界面上。
        ///
        /// 【真源口径（用户 2026-11-30 定：收）】**以项目里的 project.meta.json 为准**。
        /// 同步台不再让人选工作台项目：能进这个页面时项目已经开着（左栏门禁），
        /// 所以这里读的就是 <see cref="_currentProject"/> 自己那份绑定。
        ///
        /// 【为什么不再有"全局默认值"】AppSettings 里那三个 Unreal 路径已删。
        /// 留着它们会变成第二真源：项目没绑过时不知道该显示哪一份、绑过时又和项目里那份各说各话。
        /// 不做的旧版回退：老项目如果只写过全局设置，进页面会显示"还没选 .uproject"，重新选一次即可。
        /// </summary>
        private void ApplySelectedUnrealProjectBindingToUi()
        {
            if (_currentProject is null)
            {
                ApplyBindingToPanel(new UnrealProjectBinding(null, null));
                return;
            }

            ApplyBindingToPanel(_projectWorkspaceService.ReadProjectUnrealBinding(_currentProject));
        }

        private void ApplyBindingToPanel(UnrealProjectBinding binding)
        {
            SyncPanel.EnginePath = binding.EnginePath ?? string.Empty;
            SyncPanel.ProjectPath = binding.ProjectPath ?? string.Empty;
        }

        /// <summary>点检测层「UNREAL虚幻引擎」那一行：选引擎文件夹（里面的 cmd 由路径推导）。</summary>
        private async Task ChooseUnrealEngineAsync()
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

            var selectedFolder = await picker.PickSingleFolderAsync();
            if (selectedFolder is null)
            {
                AppendLog(LogKind.User, "取消选择虚幻引擎。");
                return;
            }

            SyncPanel.EnginePath = selectedFolder.Path;
            AppendLog(LogKind.User, $"选择虚幻引擎：{selectedFolder.Path}");
            SaveUnrealSyncSettingsFromUi();
            RefreshUnrealSyncStatus();
        }

        /// <summary>点检测层「项目工程」那一行。</summary>
        private async Task ChooseUnrealProjectAsync()
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add(".uproject");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

            var selectedFile = await picker.PickSingleFileAsync();
            if (selectedFile is null)
            {
                AppendLog(LogKind.User, "取消选择虚幻工程。");
                return;
            }

            SyncPanel.ProjectPath = selectedFile.Path;
            AppendLog(LogKind.User, $"选择虚幻工程：{selectedFile.Path}");
            SaveUnrealSyncSettingsFromUi();
            RefreshUnrealSyncStatus();
        }

        private void SaveUnrealSyncSettingsFromUi()
        {
            if (SyncPanel is null)
            {
                return;
            }

            var enginePath = SyncPanel.EnginePath.Trim();
            var unrealProjectPath = SyncPanel.ProjectPath.Trim();
            // 形态是同步策略（不属于某个项目的绑定），所以只记在应用设置里：切一次以后都按它走。
            _appSettings.LustrationSyncMode = SyncPanel.LustrationMode.ToSettingValue();
            SaveAppSettings();

            if (_currentProject is null)
            {
                // 同步台只能在打开项目之后进入（左栏门禁），这条分支走不到；
                // 但不把"没项目"的界面值写进别的项目，比写错强。
                return;
            }

            // 只存引擎和 .uproject：目标落点由 .uproject 推导，不留一份会过期的副本。
            _projectWorkspaceService.SaveProjectUnrealBinding(_currentProject, enginePath, unrealProjectPath);
        }

        /// <summary>
        /// 用户在面板上切换了立绘形态。
        ///
        /// <para>只做两件事：把设置写下去、把状态与"同步台配置"刷一遍。
        /// **不在这里问"要不要现在重新同步"**，也不自动跑差异检测 ——
        /// 每次切换都弹一次进度浮条太重了。形态已经进哈希，点「重新检测差异」
        /// 或直接同步时都会按新形态全量重来，点不点由用户决定。</para>
        /// </summary>
        private void OnUnrealSyncLustrationModeChanged()
        {
            if (_isUnrealSyncOperationRunning)
            {
                // 开关已经被用户拨过去了，但这次任务用的是旧形态：把界面拨回设置里的值，
                // 否则界面显示的形态和本次任务 / 设置里的不一致，下次保存又会写入新值。
                SyncPanel.LustrationMode = LustrationSyncModeExtensions.Parse(_appSettings.LustrationSyncMode);
                ShowUnrealSyncBusyTip("切换立绘形态");
                return;
            }

            SaveUnrealSyncSettingsFromUi();
            RefreshUnrealSyncStatus();
            AppendLog(
                LogKind.User,
                $"立绘形态已切到「{SyncPanel.LustrationMode.ToDisplayName()}」。下一次同步会按新形态整体重来一次。");
        }
    }
}
