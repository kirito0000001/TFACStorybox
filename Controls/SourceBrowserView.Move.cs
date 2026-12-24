using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

public sealed partial class SourceBrowserView : UserControl
{
    // ---------------- 移动模式 ----------------
    // 不弹目标选择框：第一张卡变成「移动到此处」，目录卡照常进入、←/↑ 导航、Esc 取消。

    /// <summary>当前仓库层数（根 = 1）。</summary>
    private int CurrentDepth =>
        string.IsNullOrEmpty(_relativePath) ? 1 : _relativePath.Split('/').Length + 1;

    /// <summary>
    /// 目录能否作为移动落点：排除根、固定第一层大类、只读归档，以及被移动目录自身或子目录。
    /// 固定二层可以放东西，因此不复用「不可改名/删除」的锁定口径。
    /// </summary>
    private bool CanDropIntoFolder(string directoryPath)
    {
        if (_moveSession is not { } session)
        {
            return false;
        }

        var relative = GetRelativePath(directoryPath);
        if (IsInsideArchive(relative))
        {
            return false;
        }

        if (string.IsNullOrEmpty(relative) ||
            (relative.IndexOf('/') < 0 && SourceFileTaxonomy.IsFixedCategory(relative)))
        {
            return false;
        }

        if (!session.HasDirectory)
        {
            return true;
        }

        foreach (var entryPath in session.EntryPaths)
        {
            if (Directory.Exists(entryPath) && SourceFileRules.IsSameOrUnder(directoryPath, entryPath))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 进入移动模式：记下要搬的东西，重铺当前目录（第一张变成「移动到此处」），
    /// 并弹一条**常驻**提示 —— 拖着东西的人不该靠记忆判断现在是不是移动模式。
    /// </summary>
    private void BeginMove(SourceMoveSession session)
    {
        _moveSession = session;
        LogUserAction($"[移动] 进入移动模式：{session.DisplayName}（{session.EntryPaths.Count} 项）");
        Fill();
        PlayLayerSlide(forward: true);

        TipToast.DismissHandle(_moveTipHandle);
        _moveTipHandle = TipToast.ShowPersistent(
            TipToastSeverity.Info,
            $"正在移动：{session.DisplayName}",
            "点「移动到此处」放到这一层；← ↑ 照常走目录，Esc 取消。",
            owner: this);
    }

    /// <summary>退出移动模式（完成或取消都走这里，幂等）。</summary>
    private void EndMove(bool refresh = true)
    {
        if (_moveSession is null && _moveTipHandle is null)
        {
            return;
        }

        _moveSession = null;
        TipToast.DismissHandle(_moveTipHandle);
        _moveTipHandle = null;

        if (refresh)
        {
            Fill();
        }
    }

    /// <summary>右键「移动到…」的入口：检查存在可用落点后进入移动模式。</summary>
    private async Task BeginMoveFromEntryAsync(string fullPath, bool isDirectory)
    {
        var name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar));

        if (!await HasMoveTargetAsync([fullPath]))
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "还没有能放的地方",
                "固定的第一、二层只读。先在某个分类下面建一个自己的文件夹，再往里移动。",
                owner: this);
            return;
        }

        BeginMove(new SourceMoveSession([fullPath], name, isDirectory));
    }

    /// <summary>多选「移动」：把选中的项一起放进移动模式。</summary>
    private async Task BeginMoveFromSelectionAsync()
    {
        if (_selection.Count == 0)
        {
            return;
        }

        var paths = _selection
            .Where(path => !IsLockedPath(path) && !IsInsideArchive(GetRelativePath(path)))
            .ToList();
        if (paths.Count == 0)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "固定的第一、二层不能移动",
                "它们是分类骨架，只能往里放东西。",
                owner: this);
            return;
        }

        var hasDirectory = paths.Any(Directory.Exists);
        var display = paths.Count == 1
            ? Path.GetFileName(paths[0].TrimEnd(Path.DirectorySeparatorChar))
            : $"{paths.Count} 项";

        if (!await HasMoveTargetAsync(paths))
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "还没有能放的地方",
                "固定的第一、二层只读。先在某个分类下面建一个自己的文件夹，再往里移动。",
                owner: this);
            return;
        }

        _selection.Clear();
        BeginMove(new SourceMoveSession(paths, display, hasDirectory));
    }

    /// <summary>
    /// 「移动到此处」卡：移动模式里摆在**第一位**的那张扁卡，代表当前这一层。
    /// </summary>
    private Button CreateMoveHereCard()
    {
        var moveTarget = _moveSession?.DisplayName ?? "这个文件";
        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        content.Children.Add(new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                CardShell.CreateTitle("移动到此处", MoveAccent, 14),
                CardShell.CreateSubtitle("就放在当前这一层")
            }
        });

        content.Children.Add(new FontIcon
        {
            Glyph = "\uE8B7", // 文件夹
            FontSize = 14,
            Opacity = 0.75,
            Foreground = new SolidColorBrush(MoveAccent),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var card = CardShell.CreateFlatCard("__move_here__", content);
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;
        // 搬完会重铺，把这张卡自己删掉 —— 先让出这一拍。
        card.Click += async (_, _) =>
        {
            await Task.Yield();
            MoveInto(CurrentPath);
        };

        ToolTipService.SetToolTip(card, $"把「{moveTarget}」移进当前这个目录");
        return card;
    }

    /// <summary>
    /// 「这一层不能放」说明卡：站在根目录/第一层大类时顶替「移动到此处」。
    /// 不做成可点的卡 —— 它只是解释为什么没有「移动到此处」，免得以为功能坏了。
    /// </summary>
    private Button CreateMoveBlockedCard()
    {
        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        content.Children.Add(new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                CardShell.CreateTitle("这一层不能放", null, 14),
                CardShell.CreateSubtitle("进到分类里面就能放")
            }
        });

        var card = CardShell.CreateFlatCard("__move_blocked__", content);
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;
        // 不挂 Click、不挂右键菜单：它就是个说明牌。
        card.IsEnabled = false;
        ToolTipService.SetToolTip(
            card,
            "「源文件」根目录和第一层大类（图像/设定…）不能直接放东西；进到分类里面就可以。");
        return card;
    }

    /// <summary>执行搬到某个目录（移动模式里点「移动到此处」）。支持一次搬多个。</summary>
    private void MoveInto(string targetDirectory)
    {
        if (_moveSession is not { } session)
        {
            return;
        }

        if (!CanDropIntoFolder(targetDirectory))
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "不能移到这里",
                session.HasDirectory ? "不能移进它自己或它的子目录。" : "这个位置不允许放东西。",
                owner: this);
            return;
        }

        var relativeTarget = GetRelativePath(targetDirectory);
        var location = string.IsNullOrEmpty(relativeTarget) ? "源文件" : $"源文件/{relativeTarget}";

        var moved = 0;
        var failures = new List<string>();

        try
        {
            Directory.CreateDirectory(targetDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"创建移动目标目录失败：{targetDirectory}", error);
            TipToast.Show(TipToastSeverity.Error, "移动失败", "目标目录建不出来。", owner: this);
            EndMove();
            return;
        }

        foreach (var entryPath in session.EntryPaths)
        {
            var name = Path.GetFileName(entryPath.TrimEnd(Path.DirectorySeparatorChar));
            var targetPath = Path.Combine(targetDirectory, name);

            if (File.Exists(targetPath) || Directory.Exists(targetPath))
            {
                failures.Add($"{name}（目标里已有同名项）");
                continue;
            }

            try
            {
                if (Directory.Exists(entryPath))
                {
                    Directory.Move(entryPath, targetPath);
                }
                else if (File.Exists(entryPath))
                {
                    File.Move(entryPath, targetPath);
                }
                else
                {
                    failures.Add($"{name}（已经不在了）");
                    continue;
                }

                moved++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{name}（{error.Message}）");
            }
        }

        if (moved > 0)
        {
            InvalidateFolderSummaries();
        }

        EndMove();

        if (moved > 0)
        {
            TipToast.Show(
                TipToastSeverity.Success,
                "已移动",
                moved == 1 ? $"{session.DisplayName} → {location}" : $"{moved} 项 → {location}",
                owner: this);
            LogUserAction($"[移动] {session.DisplayName}：{moved} 项 → {location}");
        }

        if (failures.Count > 0)
        {
            ToolboxLog.Warn($"[移动] {failures.Count} 项没搬成 —— {string.Join("；", failures)}");
            TipToast.Show(
                TipToastSeverity.Warning,
                failures.Count == session.EntryPaths.Count ? "一项都没搬成" : $"{failures.Count} 项没搬成",
                string.Join("；", failures.Take(3)),
                owner: this);
        }
    }

    // ---------------- 移动 ----------------

    /// <summary>
    /// 是否存在可移动落点：枚举源文件区所有目录，跳过
    ///   · 根和第一层大类（那是骨架，不是格子）；
    ///   · 规整前原件（只读区）；
    ///   · 被移动的这些项自己及其子目录（拖进自己会无限套娃）。
    /// </summary>
    private Task<bool> HasMoveTargetAsync(IReadOnlyList<string> movingFullPaths)
    {
        var sourceRoot = _sourceRoot;
        return Task.Run(() => HasMoveTarget(sourceRoot, movingFullPaths));
    }

    private static bool HasMoveTarget(string sourceRoot, IReadOnlyList<string> movingFullPaths)
    {
        if (string.IsNullOrEmpty(sourceRoot) || movingFullPaths.Count == 0)
        {
            return false;
        }

        var movingDirectories = movingFullPaths
            .Where(Directory.Exists)
            .ToList();

        foreach (var directory in Directory.EnumerateDirectories(
                     sourceRoot,
                     "*",
                     new EnumerationOptions
                     {
                         RecurseSubdirectories = true,
                         IgnoreInaccessible = true,
                         AttributesToSkip = 0
                     }))
        {
            var relative = SourceFileRules.GetRelativePath(sourceRoot, directory);
            var parts = relative.Split('/');
            // 根和固定的第一层大类不能放（固定二层才是装东西的格子）；归档不参与移动。
            if (IsArchiveFolderName(parts[0]) ||
                (parts.Length == 1 && SourceFileTaxonomy.IsFixedCategory(parts[0])))
            {
                continue;
            }

            if (movingDirectories.Any(moving => SourceFileRules.IsSameOrUnder(directory, moving)))
            {
                continue;
            }

            return true;
        }

        return false;
    }
}
