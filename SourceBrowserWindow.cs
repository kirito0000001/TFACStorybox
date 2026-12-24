using System;
using GalExcleTools.Controls;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace GalExcleTools;

/// <summary>
/// 源文件独立窗口：与主窗口同进程，共享内存状态与项目文件写入；
/// 窗口只承载源文件浏览视图，分区切换仍在主窗口进行。
/// </summary>
internal sealed class SourceBrowserWindow
{
    private readonly Window _window;
    private readonly SourceBrowserView _view;
    private bool _closed;

    /// <param name="startRelativePath">初始目录，相对 <c>Assets/源文件</c>。</param>
    /// <param name="onClosed">窗口关闭回调。</param>
    /// <param name="onNavigated">目录切换回调，参数为新的相对目录。</param>
    /// <param name="logAction">操作日志回调。</param>
    /// <param name="showArchive">是否显示只读的「规整前原件」目录。</param>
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

        // 每次换层都回报，用于同步浏览位置。
        if (onNavigated is not null)
        {
            _view.NavigationChanged += (_, _) => onNavigated(_view.RelativePath);
        }

        // 独立窗口使用壁纸并叠一层黑色半透明遮罩。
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

        // 提示层挂到本窗口根节点。
        TipToast.Attach(root);
        _window = new Window
        {
            Title = "源文件区（独立窗口）",
            Content = root
        };

        // 文件选择器等模态窗口需要本窗口句柄。
        _view.HostWindow = _window;

        _window.Closed += (_, _) =>
        {
            _closed = true;
            _view.ResetTransientState();
            TipToast.Detach(root);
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
