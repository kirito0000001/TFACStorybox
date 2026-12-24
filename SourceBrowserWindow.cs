using System;
using System.Runtime.InteropServices;
using GalExcleTools.Controls;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace GalExcleTools;

/// <summary>
/// 源文件区的独立窗口 —— 给双屏用：一屏主窗口（素材区），一屏这个。
///
/// 采用同进程多窗口：窗口共享同一份内存状态，避免两个进程分别写
/// <c>Tools/*.json</c> 时相互覆盖。
///
/// 这个窗口只承载源文件区，不包含左栏导航；切换分区仍在主窗口进行。
/// </summary>
internal sealed class SourceBrowserWindow
{
    private readonly Window _window;
    private readonly SourceBrowserView _view;
    private bool _closed;

    /// <param name="startRelativePath">
    /// 从哪一层开始（相对 <c>Assets/源文件</c>）。传主窗口当前停的那层 ——
    /// 拆出去的时候人正看着某个目录，新窗口要是回到根目录，等于白拆。
    /// </param>
    /// <param name="onClosed">窗口关掉时回调（主窗口据此把「已分离」换回内容）。</param>
    /// <param name="onNavigated">
    /// 这个窗口内切换目录时回调，主窗口据此更新分区记忆。
    /// </param>
    /// <param name="logAction">把用户操作写入主窗口日志；未设置时只保留文件日志。</param>
    /// <param name="showArchive">是否显示只读的「规整前原件」目录（整体设置里的开关）。</param>
    public SourceBrowserWindow(
        string projectRootPath,
        string? startRelativePath = null,
        Action? onClosed = null,
        Action<string>? onNavigated = null,
        Action<LogKind, string>? logAction = null,
        bool showArchive = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRootPath);

        _view = new SourceBrowserView();
        _view.LogAction = logAction;
        _view.ShowArchive = showArchive;

        // 每次换层都回报：主窗口靠它写 last-view.json。
        if (onNavigated is not null)
        {
            _view.NavigationChanged += (_, _) => onNavigated(_view.RelativePath);
        }

        // 独立窗口铺那张壁纸；上面盖 50% 黑压暗，卡片和字才看得清。
        // 主窗口内嵌时用的是主窗口自己的背景，这块不参与。
        var root = new Grid
        {
            Background = new ImageBrush
            {
                ImageSource = new BitmapImage(
                    new Uri("ms-appx:///Assets/SeparatedPartitionBackground.png")),
                Stretch = Stretch.UniformToFill
            },
            Children =
            {
                new Microsoft.UI.Xaml.Shapes.Rectangle
                {
                    Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0, 0, 0))
                },
                _view
            }
        };

        // 提示层随本窗口挂载，避免提示显示在主窗口所在屏幕。
        TipToast.Attach(root);
        _window = new Window
        {
            Title = "源文件区（独立窗口）",
            Content = root
        };

        // 文件选择器（比如"用 PS 打开"第一次要选 exe）要靠窗口句柄模态到本窗口。
        _view.HostWindow = _window;

        _window.Closed += (_, _) =>
        {
            _closed = true;
            // 常驻提示挂在窗口上的：这个窗口没了就得把宿主和里面的提示一起摘掉。
            _view.ResetTransientState();
            TipToast.Detach(root);
            // 主窗口那边据此把「已分离」的提示换回内容。
            onClosed?.Invoke();
        };

        // 打开就放在主窗口右边一点，方便拖到第二个屏上。
        TryPlaceOnSecondaryScreen();

        _view.Load(projectRootPath, startRelativePath);
        _window.Activate();
    }

    /// <summary>窗口是不是已经关掉了 —— 关了就得重新 new 一个。</summary>
    public bool IsClosed => _closed;

    /// <summary>整体设置里的「显示规整前原件」变了：本窗口视图跟着刷新。</summary>
    public void SetShowArchive(bool showArchive) => _view.SetShowArchive(showArchive);

    /// <summary>重复点击入口时把已有窗口提到前面，不重复创建。</summary>
    public void BringToFront()    {
        if (_closed)
        {
            return;
        }

        _window.Activate();
    }

    /// <summary>主窗口关了，这个窗口也得跟着关，否则进程退不掉。</summary>
    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _window.Close();
        _closed = true;
    }

    private void TryPlaceOnSecondaryScreen()
    {
        try
        {
            var appWindow = _window.AppWindow;
            if (appWindow is null)
            {
                return;
            }

            var displays = DisplayArea.FindAll();
            // 有第二个屏就放第二个屏，没有就居中在第一个屏。
            var target = displays.Count > 1 ? displays[1] : DisplayArea.GetFromWindowId(
                appWindow.Id,
                DisplayAreaFallback.Primary);

            if (target is null)
            {
                return;
            }

            var work = target.WorkArea;
            var width = Math.Min(1280, Math.Max(720, work.Width - 160));
            var height = Math.Min(900, Math.Max(520, work.Height - 160));

            appWindow.MoveAndResize(new RectInt32(
                work.X + (work.Width - width) / 2,
                work.Y + (work.Height - height) / 2,
                width,
                height));
        }
        catch (Exception)
        {
            // 摆不下就用系统默认位置 —— 摆设失败不该拦住窗口打开。
        }
    }
}
