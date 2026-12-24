using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace GalExcleTools
{
    /// <summary>「同步台配置」里点一行之后干什么。</summary>
    public sealed partial class MainWindow
    {
        /// <summary>
        /// 点检测表里的一行：
        /// · 引擎 / 工程 —— 这两项"填错了要重选文件"，点整行弹选择器；
        /// · 其余各项 —— 直接把**正确的名称**复制走，拿去 Unreal 里建。
        ///
        /// 行内已经显示位置与类型，点击直接复制正确名称，不再弹窗解释。
        /// </summary>
        private async Task OnUnrealSyncCheckItemClickedAsync(UnrealSyncCheckRow row)
        {
            // 引擎 / 工程这两行会弹选择器、改绑定并重新校验；同步台正在跑时不能改输入。
            // 复制名字那一类只是写剪贴板，不碰工程，忙的时候也允许。
            if ((row.Item.ReplaceTarget is UnrealSyncCheckReplaceTarget.Engine or UnrealSyncCheckReplaceTarget.Project) &&
                _isUnrealSyncOperationRunning)
            {
                ShowUnrealSyncBusyTip("更换绑定");
                return;
            }

            switch (row.Item.ReplaceTarget)
            {
                case UnrealSyncCheckReplaceTarget.Engine:
                    await ChooseUnrealEngineAsync();
                    return;
                case UnrealSyncCheckReplaceTarget.Project:
                    await ChooseUnrealProjectAsync();
                    return;
                default:
                    CopyUnrealSyncCorrectName(row.Item.CorrectName);
                    return;
            }
        }

        private void CopyUnrealSyncCorrectName(string correctName)
        {
            if (string.IsNullOrWhiteSpace(correctName))
            {
                return;
            }

            var package = new DataPackage();
            package.SetText(correctName);
            Clipboard.SetContent(package);
            AppendLog(LogKind.User, $"复制同步台配置名称：{correctName}");
            // 复制完说一声，否则点击后界面上没有可见变化。
            ShowFloatingTip(InfoBarSeverity.Success, "已复制正确名称", correctName);
        }
    }
}
