using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

/// <summary>
/// 源文件区的独立浏览视图：**路径栏 + 卡片网格**，不依赖主窗口。
///
/// 【为什么单独做一个】用户 2026-12-01：「我的想法每一分区都能独立拆出来，
/// 正好可以让代码从 main 里脱离」。第一步把分类表搬走（Services/SourceFileTaxonomy），
/// 第二步把卡片外观搬走（Views/SourceCardFactory），这一步把"浏览"搬走。
///
/// 【它是什么范围】只管**看**：进目录、回上一级、返回、在资源管理器定位、打开文件。
/// 重命名 / 删除 / 导入 / 多选 / 移动仍然留在主窗口 ——
/// 那些要改盘上的东西，和主窗口的提示、进度条、确认框是一套的，等这个视图站稳了再搬。
///
/// 【打开文件走系统关联】主窗口那边图片会开内置预览器；独立窗口先不复制那套
/// （预览器本身也是 MainWindow 的一部分），用系统默认程序打开。
/// </summary>
public sealed partial class SourceBrowserView : UserControl
{
    /// <summary>源文件根目录名（相对 <c>Assets/</c>）。</summary>
    private const string SourceRootFolderName = "源文件";

    /// <summary>工具自动归档的目录名，默认不显示（设计 §9.7）。</summary>
    private const string ArchiveFolderName = "自动归档";

    /// <summary>进游戏的内容用蓝，资料用绿（和主窗口同一套口径）。</summary>
    private static readonly Windows.UI.Color FeedsGameColor =
        ColorUtility.ParseColor("#4FB3D9", Microsoft.UI.Colors.CornflowerBlue);

    private static readonly Windows.UI.Color NoGameColor =
        ColorUtility.ParseColor("#5BC08A", Microsoft.UI.Colors.SeaGreen);

    private readonly Stack<string> _backStack = new();
    private string _sourceRoot = string.Empty;
    private string _relativePath = string.Empty;

    public SourceBrowserView()
    {
        InitializeComponent();

        BrowserPathBar.BackRequested += (_, _) => GoBack();
        BrowserPathBar.UpRequested += (_, _) => GoUp();
        BrowserPathBar.OpenFolderRequested += (_, _) => RevealCurrent();
        // 这个视图不提供导入 / 图集 / 查重入口（那些还在主窗口）。
        BrowserPathBar.SetImportVisible(false);
        BrowserPathBar.SetAtlasVisible(false);
        BrowserPathBar.SetFindDuplicateVisible(false);
    }

    /// <summary>当前停在哪（绝对路径）。</summary>
    public string CurrentPath => string.IsNullOrEmpty(_relativePath)
        ? _sourceRoot
        : Path.Combine(_sourceRoot, _relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>指向某个项目。传项目根目录，不是 <c>Assets/源文件</c>。</summary>
    public void Load(string projectRootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRootPath);

        _sourceRoot = Path.Combine(
            projectRootPath,
            WorkspacePathUtility.AssetsFolderNamePublic,
            SourceRootFolderName);
        _relativePath = string.Empty;
        _backStack.Clear();

        EnsureCategoryFolders();
        Fill();
    }

    /// <summary>原地刷新（外部删了/加了东西之后调）。</summary>
    public void Reload() => Fill();

    // ---------------- 导航 ----------------

    private void EnterFolder(string name)
    {
        _backStack.Push(_relativePath);
        _relativePath = string.IsNullOrEmpty(_relativePath) ? name : $"{_relativePath}/{name}";
        Fill();
    }

    private void GoUp()
    {
        if (string.IsNullOrEmpty(_relativePath))
        {
            return;
        }

        var index = _relativePath.LastIndexOf('/');
        _relativePath = index < 0 ? string.Empty : _relativePath[..index];
        Fill();
    }

    private void GoBack()
    {
        if (_backStack.Count == 0)
        {
            return;
        }

        _relativePath = _backStack.Pop();
        Fill();
    }

    private void RevealCurrent()
    {
        var path = CurrentPath;
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\""));
        }
        catch (Exception)
        {
            // 打不开资源管理器不值得弹框。
        }
    }

    private static void OpenFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // 没有关联程序时静默失败 —— 用户看到的就是"双击没反应"。
        }
    }

    // ---------------- 填充 ----------------

    /// <summary>
    /// 第一次进来时把九大类 + 固定二层补出来（和主窗口同一个口径：
    /// 固定结构等于一张"该有的东西"清单，哪格是空的就说明项目还缺它）。
    /// </summary>
    private void EnsureCategoryFolders()
    {
        if (string.IsNullOrEmpty(_sourceRoot))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_sourceRoot);
            foreach (var (name, _, children) in SourceFileTaxonomy.All)
            {
                var categoryPath = Path.Combine(_sourceRoot, name);
                Directory.CreateDirectory(categoryPath);
                foreach (var (child, _) in children)
                {
                    Directory.CreateDirectory(Path.Combine(categoryPath, child));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 建不出来就算了：下面 Fill 会按实际存在的目录画。
        }
    }

    private void Fill()
    {
        if (string.IsNullOrEmpty(_sourceRoot))
        {
            return;
        }

        var currentPath = CurrentPath;
        try
        {
            Directory.CreateDirectory(currentPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }

        BrowserPathBar.SetPath(BuildBreadcrumb());
        BrowserPathBar.SetUpEnabled(!string.IsNullOrEmpty(_relativePath));
        // 「返回」回本区第一层，已经在第一层就置灰。
        BrowserPathBar.SetBackEnabled(!string.IsNullOrEmpty(_relativePath));

        var cards = new List<object>();

        try
        {
            foreach (var directory in Directory
                         .EnumerateDirectories(currentPath)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(directory);
                if (string.IsNullOrEmpty(name) || name == ArchiveFolderName)
                {
                    continue;
                }

                cards.Add(CreateFolderCard(name));
            }

            foreach (var file in Directory
                         .EnumerateFiles(currentPath)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                cards.Add(CreateFileCard(file));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 目录读不了：已经攒下的照画。
        }

        // 换目录不保留滚动位置（上一个目录滚到一半，进新目录会落在半空）。
        BrowserHost.SetCards(cards, preserveScroll: false);
    }

    private Button CreateFolderCard(string name)
    {
        var directoryPath = Path.Combine(CurrentPath, name);
        var summary = SourceCardFactory.BuildFolderSummary(directoryPath);
        var visuals = SourceCardFactory.CreateFolderContent(
            name,
            summary,
            GetCategoryColor(name),
            titleBrush: null,
            SourceCardFactory.GetFormatColor(string.Empty));

        var card = visuals.Card;
        card.Click += (_, _) => EnterFolder(name);
        card.ContextFlyout = GridViewItemFactory.CreateMenu(
            GridViewItemFactory.CreateMenuItem("打开", (_, _) => EnterFolder(name)),
            GridViewItemFactory.CreateMenuItem(
                "在资源管理器里显示",
                (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directoryPath}\""))));

        // 悬停只给名字：完整路径一悬停就糊住半屏。
        ToolTipService.SetToolTip(card, name);
        return card;
    }

    private Button CreateFileCard(string path)
    {
        var visuals = SourceCardFactory.CreateFileContent(path);
        var card = visuals.Card;
        card.Click += (_, _) => OpenFile(path);
        card.ContextFlyout = GridViewItemFactory.CreateMenu(
            GridViewItemFactory.CreateMenuItem("打开", (_, _) => OpenFile(path)),
            GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => Process.Start(
                new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))));

        ToolTipService.SetToolTip(card, Path.GetFileName(path));
        return card;
    }

    /// <summary>面包屑：`源文件 / 音频 / 语音`。</summary>
    private string BuildBreadcrumb()
    {
        if (string.IsNullOrEmpty(_relativePath))
        {
            return SourceRootFolderName;
        }

        return SourceRootFolderName + " / " + _relativePath.Replace("/", " / ");
    }

    /// <summary>
    /// 第一层大类按「进不进游戏」染色（蓝 / 绿）；二层的单格和用户自建的目录不染
    /// —— 二层的染色要读表里对应那一格，等浏览逻辑站稳了再补。
    /// </summary>
    private static Windows.UI.Color GetCategoryColor(string name)
    {
        foreach (var (categoryName, feedsGame, _) in SourceFileTaxonomy.All)
        {
            if (string.Equals(categoryName, name, StringComparison.Ordinal))
            {
                return feedsGame ? FeedsGameColor : NoGameColor;
            }
        }

        return default;
    }
}
