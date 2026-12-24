using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

public sealed partial class SourceBrowserView : UserControl
{
    // ---------------- 填充 ----------------

    private readonly Dictionary<string, string> _folderSummaryCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<string>> _folderSummaryTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _folderSummaryTargets = new(StringComparer.OrdinalIgnoreCase);
    private int _folderSummaryGeneration;

    /// <summary>按分类表补齐缺失的固定分类与二层目录。</summary>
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
            ToolboxLog.Warn($"创建源文件分类目录失败：{_sourceRoot}", error);
        }
    }

    private void Fill(bool preserveScroll = true)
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
            ToolboxLog.Warn($"创建源文件目录失败：{currentPath}", error);
            return;
        }

        BrowserPathBar.SetPath(BuildBreadcrumb());
        // ↑ 上一层：在根目录置灰。
        BrowserPathBar.SetBackEnabled(!string.IsNullOrEmpty(_relativePath));
        // ← 回本区根：已经在根目录就置灰。
        BrowserPathBar.SetRootEnabled(!string.IsNullOrEmpty(_relativePath));
        BrowserPathBar.SetImportVisible(CanImport);

        var cards = new List<object>();
        _badges.Clear();
        _folderSummaryTargets.Clear();

        // 重铺 = 卡片对象全换新，旧角标引用没意义了。
        // 选中**不清空**（重铺可能只是"选中变了要重排动作卡"），
        // 但要把已经不存在的路径剔掉（刚才删了 / 改名了）。
        _selection.RemoveWhere(path => !File.Exists(path) && !Directory.Exists(path));

        var readOnly = IsInsideArchive(_relativePath);

        // 移动模式：第一张卡是「移动到此处」，代表当前所在目录。
        if (_moveSession is not null)
        {
            cards.Add(CanDropIntoFolder(currentPath)
                ? CreateMoveHereCard()
                : CreateMoveBlockedCard());
        }

        // 多选动作卡排最前并让「新建文件夹」让位；移动模式下不叠加多选动作。
        var selectionActive = _moveSession is null && _selection.Count > 0;
        if (selectionActive)
        {
            cards.Add(CreateSelectionActionCard(
                "删除",
                $"删除选中的 {_selection.Count} 项",
                "\uE74D", // Delete
                DeleteAccent,
                DeleteSelectedAsync));
            cards.Add(CreateSelectionActionCard(
                "移动",
                $"移动选中的 {_selection.Count} 项",
                "\uE8B7", // 文件夹
                MoveAccent,
                BeginMoveFromSelectionAsync));
        }

        // 移动模式下保留「新建文件夹」；多选时让位；达到深度上限时不显示。
        if (!selectionActive && CurrentDepth < SourceFileRules.MaxDepth && !readOnly)
        {
            cards.Add(CreateNewFolderCard());
        }

        try
        {
            var directoryInfo = new DirectoryInfo(currentPath);
            var options = new EnumerationOptions { AttributesToSkip = 0 };
            foreach (var directory in directoryInfo
                         .EnumerateDirectories("*", options)
                         .OrderBy(info => info.Name, StringComparer.OrdinalIgnoreCase))
            {
                var name = directory.Name;
                if (IsArchiveFolderName(name) && !ShowArchive)
                {
                    continue;
                }

                cards.Add(CreateFolderCard(name));
            }

            foreach (var file in directoryInfo
                         .EnumerateFiles("*", options)
                         .OrderBy(info => info.Name, StringComparer.OrdinalIgnoreCase))
            {
                cards.Add(CreateFileCard(file.FullName, file.Length));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"读取源文件目录失败：{currentPath}", error);
        }

        // 换目录/换项目传 false（上一个目录滚到一半，进新目录会落在半空）；
        // 多选、移动模式、删改刷新默认保留滚动位置，点一下卡片不该把人甩回顶部。
        BrowserHost.SetCards(cards, preserveScroll: preserveScroll);
        ApplySelectionVisual();

        // 内嵌时外面那条路径栏要跟着更新（面包屑 + ←/↑ 的可用状态）。
        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>目录内容变化后作废文件夹摘要缓存与当前生成序号。</summary>
    private void InvalidateFolderSummaries()
    {
        _folderSummaryCache.Clear();
        _folderSummaryTasks.Clear();
        _folderSummaryTargets.Clear();
        _folderSummaryGeneration++;
    }

    private string GetFolderSummary(string directoryPath, out bool pending)
    {
        if (_folderSummaryCache.TryGetValue(directoryPath, out var cached))
        {
            pending = false;
            return cached;
        }

        pending = true;
        EnsureFolderSummaryTask(directoryPath);
        return "…";
    }

    private void EnsureFolderSummaryTask(string directoryPath)
    {
        if (_folderSummaryTasks.ContainsKey(directoryPath))
        {
            return;
        }

        var generation = _folderSummaryGeneration;
        var task = Task.Run(() => SourceCardFactory.BuildFolderSummary(directoryPath));
        _folderSummaryTasks[directoryPath] = task;
        _ = ApplyFolderSummaryAsync(directoryPath, task, generation);
    }

    private async Task ApplyFolderSummaryAsync(string directoryPath, Task<string> task, int generation)
    {
        string summary;
        try
        {
            summary = await task;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"读取文件夹摘要失败：{directoryPath}", error);
            summary = "—";
        }

        if (generation != _folderSummaryGeneration)
        {
            return;
        }

        _folderSummaryTasks.Remove(directoryPath);
        _folderSummaryCache[directoryPath] = summary;
        if (_folderSummaryTargets.TryGetValue(directoryPath, out var target))
        {
            target.Text = summary;
        }
    }

    private Button CreateFolderCard(string name)
    {
        var directoryPath = Path.Combine(CurrentPath, name);
        var relative = string.IsNullOrEmpty(_relativePath) ? name : $"{_relativePath}/{name}";
        var summary = GetFolderSummary(directoryPath, out var summaryPending);

        var visuals = SourceCardFactory.CreateFolderContent(
            name,
            summary,
            SourceCardFactory.GetFolderNameColor(relative),
            // 只有根目录那层是大类，才需要按二层比例渐变；二层和自建层保持单色。
            string.IsNullOrEmpty(_relativePath) ? SourceCardFactory.CreateTitleBrush(name) : null,
            SourceCardFactory.GetFormatColor(string.Empty));
        if (summaryPending && visuals.Subtitle is not null)
        {
            _folderSummaryTargets[directoryPath] = visuals.Subtitle;
        }

        // 只读归档只允许打开/定位；固定第一/二层可新建子目录；其余目录可完整操作。
        var inArchive = IsInsideArchive(relative);
        var locked = IsLockedFolder(relative);

        var card = visuals.Card;
        card.Tag = directoryPath;

        // 固定层和只读区不参与多选：骨架不该被批量删除。
        if (!locked && !inArchive)
        {
            _badges[directoryPath] = new CardBadge(
                visuals.Badge,
                visuals.BadgeText,
                visuals.AccentColor,
                visuals.FolderIcon);
        }

        card.Click += (_, _) =>
        {
            if (TryHandleSelectionClick(directoryPath))
            {
                return;
            }

            EnterFolder(name);
        };

        var openItem = GridViewItemFactory.CreateMenuItem("打开", (_, _) => EnterFolder(name));
        var revealItem = GridViewItemFactory.CreateMenuItem(
            "在资源管理器里显示",
            (_, _) => RevealInExplorer(directoryPath));

        if (inArchive)
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(openItem, revealItem);
        }
        else if (locked)
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                openItem,
                GridViewItemFactory.CreateMenuItem("新建子文件夹", async (_, _) => await NewFolderAsync(directoryPath)),
                revealItem);
        }
        else
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                openItem,
                GridViewItemFactory.CreateMenuItem("新建子文件夹", async (_, _) => await NewFolderAsync(directoryPath)),
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameFolderAsync(name, relative, directoryPath)),
                GridViewItemFactory.CreateMenuItem("移动到…", async (_, _) => await BeginMoveFromEntryAsync(directoryPath, isDirectory: true)),
                revealItem,
                GridViewItemFactory.CreateMenuItem("删除文件夹", async (_, _) => await DeleteFolderAsync(name, directoryPath)));
        }

        // 悬停只给名字：完整路径一悬停就糊住半屏。
        ToolTipService.SetToolTip(card, name);
        return card;
    }

    private Button CreateFileCard(string path, long size)
    {
        var visuals = SourceCardFactory.CreateFileContent(path, size);
        var card = visuals.Card;
        _badges[path] = new CardBadge(visuals.Badge, visuals.BadgeText, visuals.AccentColor);

        // 移动模式下文件卡不可打开；目录卡仍可进入。
        if (_moveSession is null)
        {
            card.Click += (_, _) =>
            {
                if (TryHandleSelectionClick(path))
                {
                    return;
                }

                OpenEntry(path);
            };
        }
        else
        {
            card.IsEnabled = false;
            ToolTipService.SetToolTip(card, "移动中不能打开文件。按 Esc 取消移动。");
        }

        // 只读归档里的文件只提供打开与定位。
        var inArchive = IsInsideArchive(GetRelativePath(path));
        if (inArchive)
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("打开", (_, _) => OpenEntry(path)),
                GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(path)));
        }
        else
        {
            var items = new List<MenuFlyoutItem>
            {
                GridViewItemFactory.CreateMenuItem("打开", (_, _) => OpenEntry(path))
            };

            // PSD 额外提供三种画图程序入口。
            if (IsPhotoshopDocument(path))
            {
                items.Add(GridViewItemFactory.CreateMenuItem(
                    "用画世界打开",
                    async (_, _) => await OpenWithPaintingAppAsync(PaintingApp.Huashijie, path)));
                items.Add(GridViewItemFactory.CreateMenuItem(
                    "用 PS 打开",
                    async (_, _) => await OpenWithPaintingAppAsync(PaintingApp.Photoshop, path)));
                items.Add(GridViewItemFactory.CreateMenuItem(
                    "用 SAI 打开",
                    async (_, _) => await OpenWithPaintingAppAsync(PaintingApp.Sai, path)));
            }

            items.Add(GridViewItemFactory.CreateMenuItem("移动到…", async (_, _) => await BeginMoveFromEntryAsync(path, isDirectory: false)));
            items.Add(GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(path)));
            items.Add(GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameFileAsync(path)));
            items.Add(GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteFileAsync(path)));

            card.ContextFlyout = GridViewItemFactory.CreateMenu(items.ToArray());
        }

        if (_moveSession is null)
        {
            ToolTipService.SetToolTip(card, Path.GetFileName(path));
        }

        return card;
    }

    /// <summary>「新建文件夹」入口卡：图标加文字。</summary>
    private Button CreateNewFolderCard()
    {
        var content = new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon
                {
                    Glyph = "\uE8F4", // 新建文件夹
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center
                },
                CardShell.CreateSubtitle("新建文件夹")
            }
        };

        var card = CardShell.CreateFlatCard(null, content);
        card.HorizontalContentAlignment = HorizontalAlignment.Center;
        card.VerticalContentAlignment = VerticalAlignment.Center;
        // 建完会重铺（把这张卡自己删掉），先让出这一拍再干活。
        card.Click += async (_, _) =>
        {
            await Task.Yield();
            await NewFolderAsync();
        };
        ToolTipService.SetToolTip(card, "在当前目录新建一个文件夹");
        return card;
    }
}
