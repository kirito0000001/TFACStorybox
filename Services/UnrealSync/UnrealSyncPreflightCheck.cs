using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 同步前检测：**只读磁盘，不跑 Unreal**。
///
/// 【为什么要单独一步】
/// 同步一旦开始就要动 Unreal 工程，而最常见的失败是"目标目录根本不在这儿"——
/// 那种情况应该在点同步之前就说清楚，而不是跑一半再报。
/// 因为只读磁盘，它很便宜，可以进页面就跑一次。
///
/// 【为什么不止查"在不在"】
/// 光知道文件在是不够的：把 UI_Story 建成了普通 Blueprint、把 DA_LustrationInfor
/// 建成了 DataTable —— 文件都在、同步也"成功"，但游戏侧取不到东西。
/// 所以资产那几项要连**类型**一起查（类型从 .uasset 里读，见 <see cref="UnrealAssetTypeProbe"/>）。
///
/// 【一条从零境学来的规矩：读不到 ≠ 不对】
/// 它有一句注释原话：「拿"没读到"当成"父类不对"，会把角色 Item 永久判成不合规 ——
/// 那是**假红**」。所以这里凡是"读不出来"的情况一律**不判失败**，
/// 宁可少报一条，也不要报一条假的 —— 假红会让人不再信这张表。
/// </summary>
internal static class UnrealSyncPreflightCheck
{
    public static UnrealSyncPreflightResult Run(
        string? unrealProjectPath,
        string? enginePath)
    {
        var items = new List<UnrealSyncCheckItem>();

        // ── 1. 关联：引擎与工程（两项都可「更换」：点整行重选文件）──────
        var projectCheck = CheckProjectFile(unrealProjectPath);
        items.Add(CheckEngine(enginePath));
        items.Add(projectCheck);

        // 只有**工程**找不到才提前收工：下面所有路径都是按 .uproject 拼出来的，
        // 工程不对的话它们全是假的，硬凑只会刷一屏假红。
        //
        // ⚠️ 引擎不对**不能**提前收工。这两件事互不相干 ——
        // 引擎选错了，照样该告诉你"目录都在、资产类型对不对"。
        // 2026-10-12：我重写这一段时把条件写成了 items.Any(不合规)，
        // 于是引擎一红后面十几项全不出现 —— 那个"只剩两项"的老毛病又犯了一遍。
        // 它不是"没删干净"，是把判据写宽了：判据必须是**这一条**（工程），
        // 而不是"有没有任何一条不合规"。
        if (!projectCheck.IsCompliant)
        {
            return BuildResult(items);
        }

        // Content 目录不再单列一项：工程选对了它必然存在（用户 2026-12-24 定）。
        // 真缺了也不用早退 —— 下面每个目录 / 资产都会如实报"不存在"，比"只剩两条全绿"诚实。
        var contentPath = UnrealSyncPathPolicy.ResolveContentFolderPath(unrealProjectPath!);

        // ── 2. 落点目录：逐个点名 ────────────────────────────────────
        // 这是这一步的主要价值：把"素材要去的每一个目录"列出来，缺哪个说哪个。
        // 显示名就用相对路径 —— 用户在 Unreal 内容浏览器里看到的正是这一段。
        foreach (var relative in UnrealSyncPathPolicy.ExpectedContentFolders)
        {
            items.Add(CheckFolder(contentPath, relative));
        }

        // ── 3. 要写进去的目标资产：连类型一起查 ──────────────────────
        //
        // 类型**优先问清单**（同步脚本在 Unreal 里写的那份，权威），
        // 没有清单才退回落文件头扫（粗，但不用跑引擎）。
        // 这跟零境一样：它的 assetClass 也是读清单读来的，不是猜的。
        var assetTypes = UnrealAssetTypeManifest.Read(unrealProjectPath!);
        items.Add(CheckAsset(
            contentPath,
            assetTypes,
            UnrealSyncPathPolicy.StoryWidgetAsset,
            "剧情UI蓝图（需要配置专属变量）",
            "WidgetBlueprint",
            typeLabelOverride: "蓝图"));
        items.Add(CheckAsset(
            contentPath,
            assetTypes,
            UnrealSyncPathPolicy.MusicPlayerAsset,
            "MusicActor音乐播放器（需要配置专属C++）",
            "Blueprint",
            typeLabelOverride: "蓝图"));
        // ⚠️ 期望类型写的是 **Unreal 会报的那个类名**，不是"它逻辑上是什么"。
        // 数据资产那一项尤其容易写错：DA_LustrationInfor 是**蓝图化的数据资产**
        // （父类 PDA_LustrationData 是个蓝图），Unreal 对它报的 asset_class 就是
        // /Script/Engine.Blueprint —— 所以这里期望 "Blueprint" 而不是 "DataAsset"。
        // 2026-10-12：我原来写 "DataAsset"，结果两项正确资产被判成「类型不对」——
        // 那是**假红**，比不查更糟。
        items.Add(CheckAsset(
            contentPath,
            assetTypes,
            UnrealSyncPathPolicy.LustrationInfoAsset,
            "立绘信息数据资产（蓝图化，所以类名是 Blueprint）",
            "Blueprint"));
        items.Add(CheckAsset(
            contentPath,
            assetTypes,
            UnrealSyncPathPolicy.PortraitsInfoAsset,
            "小预览数据资产（蓝图化，所以类名是 Blueprint）",
            "Blueprint",
            UnrealSyncCheckSeverity.Warning));
        // 特殊音效索引表（ExsIndexMap）2026-12-05 已停用：特殊音效改写成
        // MusicActor 的 SPSceneMaps 列表，表本身也从工程里删了 —— 这里不再检查它，
        // 否则每次预检都会报一条"找不到 ExsIndexMap"的假警告。
        items.Add(CheckAsset(
            contentPath,
            assetTypes,
            UnrealSyncPathPolicy.StoryBranchTableAsset,
            "剧情选项分支表",
            "DataTable",
            UnrealSyncCheckSeverity.Warning));

        // git 仓库、Python 远程执行、素材库目录都不在这里查了（用户 2026-12-24 定）：
        // 它们要么能从工程 / 工作台直接推断，要么不该占一行检测项。
        // 同步前的本地提交与在线执行各自在跑的时候自己确认。

        return BuildResult(items);
    }

    // ── 各类检查 ──────────────────────────────────────────────────────

    /// <summary>
    /// 引擎那一项。**只看配置里那个路径** —— 那一行选的是**引擎文件夹**
    /// （也认老的 <c>UnrealEditor.exe</c> / <c>UnrealEditor-Cmd.exe</c> 写法），填错就该报错，
    /// 而不是悄悄换一个引擎去用（那样更难查）。
    ///
    /// 文件夹里推 <c>Engine/Binaries/Win64/UnrealEditor-Cmd.exe</c> 的逻辑在
    /// <see cref="UnrealSyncService.ResolveEditorExecutable"/>：选文件夹即可，不用挑到 exe。
    ///
    /// ⚠️ 右侧显示的是**你选的那个路径**（引擎文件夹 / 老的 exe）；实际用的可执行文件
    /// 写在悬停提示里 —— 选文件夹时它和选中的路径不是同一个字符串，
    /// 不写出来就没人知道"它到底跑了哪个 exe"。
    ///
    /// 失败原因分三种说：还没选 / 路径不存在 / 路径不对（文件夹里找不到引擎、或文件不是那两个 exe）。
    /// </summary>
    private static UnrealSyncCheckItem CheckEngine(string? enginePath)
    {
        var configured = enginePath ?? string.Empty;
        var executable = UnrealSyncService.ResolveEditorExecutable(configured);
        var found = executable is not null;

        var problem = found
            ? string.Empty
            : string.IsNullOrWhiteSpace(configured)
                ? "还没有选择引擎"
                : Directory.Exists(configured)
                    // 解析器同时认这两个名字（优先 Cmd），提示里就都写上，别让人只去补 Cmd。
                    ? "这个文件夹里没有 Engine/Binaries/Win64 下的 UnrealEditor-Cmd.exe 或 UnrealEditor.exe"
                    : File.Exists(configured)
                        ? "这不是 UnrealEditor.exe 或 UnrealEditor-Cmd.exe"
                        : "这个路径不存在";

        // 解析出来和你选的不是同一个时，说一句 —— 否则"我选的是引擎文件夹 / UnrealEditor.exe，
        // 它却用了 UnrealEditor-Cmd.exe"这件事没人知道。
        var note = !found
            ? problem
            : string.Equals(executable, configured, StringComparison.OrdinalIgnoreCase)
                ? "已找到。"
                : $"已找到。实际使用：{executable}（离线执行走它）。";

        return new UnrealSyncCheckItem(
            "UNREAL虚幻引擎（任意版本，选择引擎文件夹即可）",
            // 右侧显示**你选的那个绑定位置**（引擎文件夹）；实际 exe 在悬停提示里。
            configured,
            found ? executable! : string.Empty,
            found,
            found ? string.Empty : problem,
            Severity: UnrealSyncCheckSeverity.Error,
            ReplaceTarget: UnrealSyncCheckReplaceTarget.Engine,
            Kind: UnrealSyncCheckKind.File,
            DetailOverride: note,
            TypeLabelOverride: "EXE");
    }

    private static UnrealSyncCheckItem CheckProjectFile(string? unrealProjectPath)
    {
        var configured = unrealProjectPath ?? string.Empty;
        var exists = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured);
        // 和 ValidateUnrealSync 的口径对齐：光有文件还不够，必须真的是 .uproject。
        // 以前这里只看文件存在，于是把一个随便什么文件写进 project.meta.json 时，
        // 配置层显示“合规”、同步区却报“请选择有效的 .uproject 文件”，两张表自相矛盾。
        var hasUprojectExtension = exists &&
            configured.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase);
        var compliant = exists && hasUprojectExtension;
        var problem = !exists
            ? "找不到 .uproject 文件"
            : hasUprojectExtension
                ? string.Empty
                : "这不是 .uproject 文件";

        return new UnrealSyncCheckItem(
            "项目工程（选择uproject）",
            configured,
            // 文件在、只是后缀不对时也把实际路径给出来：ToolTip 会写「当前位于」，
            // 比只留一句「找不到 .uproject 文件」更容易定位。
            exists ? configured : string.Empty,
            compliant,
            problem,
            Severity: UnrealSyncCheckSeverity.Error,
            ReplaceTarget: UnrealSyncCheckReplaceTarget.Project,
            Kind: UnrealSyncCheckKind.File,
            TypeLabelOverride: "uproject");
    }

    /// <summary>
    /// 查一个落点目录在不在。
    ///
    /// 【这一项的三段信息去哪了】
    /// 标题：**中文名**（「背景图」「道具图片」…）—— 原来直接把英文相对路径当标题，
    ///       十几项排下来是一屏 ASCII，看不出哪项是哪项。
    /// 整行按钮的右侧值：**完整磁盘路径**（`D:\...\Content\AssetMaterial\...`）——
    ///       横向空间够，直接给完整路径；相对路径在 ExpectedPath / 悬停提示里。
    /// 第二行（类型标识）由 <see cref="UnrealSyncCheckItem.TypeLabel"/> 给「文件夹」；
    /// **磁盘实况**（`目录已经存在：D:\...`）还在 DetailText 里，现在挂在悬停提示上。
    /// </summary>
    private static UnrealSyncCheckItem CheckFolder(string contentPath, string relative)
    {
        var diskPath = Path.Combine(contentPath, relative.Replace('/', Path.DirectorySeparatorChar));
        var exists = Directory.Exists(diskPath);
        return new UnrealSyncCheckItem(
            UnrealSyncPathPolicy.GetDestinationDisplayName(relative),
            relative,
            exists ? diskPath : string.Empty,
            exists,
            exists ? string.Empty : "目录不存在",
            Kind: UnrealSyncCheckKind.Directory,
            DetailOverride: exists ? $"目录已经存在：{diskPath}" : $"没有这个目录：{diskPath}",
            FullPath: diskPath);
    }

    /// <summary>
    /// 查一个资产：在不在 + **类型对不对**。
    ///
    /// 类型从哪来，按可信度排：
    /// 1. **清单**（同步脚本在 Unreal 里问出来的，权威）—— 有就用它；
    /// 2. 清单里没有，就**扫文件头**（<see cref="UnrealAssetTypeProbe"/>，粗但不用跑引擎）；
    /// 3. 两条都拿不到 → 空串 → <see cref="UnrealAssetTypeProbe.Matches"/> 当"不判"。
    ///
    /// 类型对不上才算错；**读不到类型当"不判"**（见类注释里那条"读不到 ≠ 不对"）。
    /// </summary>
    private static UnrealSyncCheckItem CheckAsset(
        string contentPath,
        IReadOnlyDictionary<string, string> assetTypes,
        string assetObjectPath,
        string displayName,
        string expectedType,
        UnrealSyncCheckSeverity severity = UnrealSyncCheckSeverity.Error,
        string typeLabelOverride = "")
    {
        var diskPath = ResolveAssetDiskPath(contentPath, assetObjectPath);
        var exists = File.Exists(diskPath);
        var actualType = ResolveActualType(assetTypes, assetObjectPath, diskPath, exists);
        var typeMatches = UnrealAssetTypeProbe.Matches(expectedType, actualType);
        var compliant = exists && typeMatches;

        var problem = !exists
            ? "资产不存在"
            : typeMatches
                ? string.Empty
                : "类型不对";

        return new UnrealSyncCheckItem(
            displayName,
            assetObjectPath,
            exists ? diskPath : string.Empty,
            compliant,
            problem,
            expectedType,
            actualType,
            severity,
            UnrealSyncCheckReplaceTarget.None,
            UnrealSyncCheckKind.Asset,
            FullPath: diskPath,
            TypeLabelOverride: typeLabelOverride);
    }

    private static string ResolveActualType(
        IReadOnlyDictionary<string, string> assetTypes,
        string assetObjectPath,
        string diskPath,
        bool exists)
    {
        if (assetTypes.TryGetValue(assetObjectPath, out var fromManifest) &&
            !string.IsNullOrWhiteSpace(fromManifest))
        {
            return fromManifest;
        }

        return exists ? UnrealAssetTypeProbe.Detect(diskPath) : string.Empty;
    }

    // ── 汇总 ──────────────────────────────────────────────────────────

    private static UnrealSyncPreflightResult BuildResult(IReadOnlyList<UnrealSyncCheckItem> items)
    {
        var blockers = items.Count(item => !item.IsCompliant && item.Severity == UnrealSyncCheckSeverity.Error);

        // 提醒不拦路，所以"能不能同步"只看 Error 那几项 ——
        // 把 Warning 也算进拦路，就会出现"只是提醒却同步不了"。
        // 第二行文案（共 x 项 / 合规 y 项）由界面的 VM 自己按条数拼，模型不再另算一句。
        return new UnrealSyncPreflightResult(blockers == 0, items);
    }

    /// <summary>对象路径 → 磁盘 <c>.uasset</c> 路径。资产名那段（<c>.C</c>）是包内名字，不进路径。</summary>
    internal static string ResolveAssetDiskPath(string contentFolderPath, string assetObjectPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentFolderPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(assetObjectPath);

        var relative = assetObjectPath;
        if (relative.StartsWith(UnrealSyncPathPolicy.GameRoot + "/", StringComparison.Ordinal))
        {
            relative = relative[(UnrealSyncPathPolicy.GameRoot.Length + 1)..];
        }

        var dotIndex = relative.IndexOf('.', StringComparison.Ordinal);
        if (dotIndex > 0)
        {
            relative = relative[..dotIndex];
        }

        return Path.Combine(
            contentFolderPath,
            relative.Replace('/', Path.DirectorySeparatorChar) + ".uasset");
    }
}
