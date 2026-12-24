using System;

namespace GalExcleTools.Services;

/// <summary>
/// 源文件分区的九大分类（设计 §8 / §9）。
///
/// 【为什么独立成类】它原来是 MainWindow 的私有字段 —— 拆窗口后第二个窗口
/// 也要用同一张表，留在 MainWindow 里就拿不到。数据跟 UI 无关，本来就该搁在外面。
///
/// 【固定结构】9 大类 + 各自的固定二层（2026-12-01 定稿）。
/// 用户：「二层也要固定好，真正可以自由发挥的只有层末尾」——
/// 固定二层等于一张"该有的东西"清单，哪格是空的就说明项目还缺它。
///
/// 【一二层锁死】用户 2026-12-01：「1层2层我们定好的不准改名和换位置，锁死」。
/// 这两层是分类体系的骨架，改了会让所有项目的目录对不上。
/// 固定层不给重命名/移动/删除，只能往里放东西（见 MainWindow.IsLockedSourceFolder）。
///
/// 【立绘为什么没有二层】用户：「立绘直接收录源文件，不需要二层，
/// 因为分层其实和素材功能重复了」—— 分层结构在素材区已经有了，
/// 源文件这边再按阶段分一遍是重复。所以立绘的文件直接放在 `立绘/` 下，
/// 用户按角色自建（真实项目里就是 `立绘/绮/动作一…`）。
///
/// 【第二项 bool = 这一格的内容会不会进游戏】（用户 2026-12-01）
/// 常驻格子按这个上色，一眼看出"这堆是素材还是资料"：
/// true → 蓝（进游戏），false → 绿（不进游戏）；
/// 用户自己建的文件夹不在表里，保持默认色。
///
/// 【为什么大类单独标、不从二层推导】影像是个反例：三个二层进游戏、`原始素材` 不进，
/// 推导出来的结论会随内容变化而摇摆。显式标一次更清楚：
/// 大类说的是"这类东西总体上算不算游戏资产"，二层说的是"这一格具体进不进"。
///
/// 【为什么没有「暂存」】2026-12-01 定稿去掉了 —— 新结构里每个分类都有自己的
/// 自由层，不确定的东西直接放进对应类的自由层即可，不需要额外的收件箱。
/// </summary>
internal static class SourceFileTaxonomy
{
    /// <summary>九大类 + 各自的固定二层；<c>FeedsGame</c> = 这一格的内容会不会进游戏。</summary>
    public static readonly (string Name, bool FeedsGame, (string Name, bool FeedsGame)[] Children)[] All =
    [
        ("图像", true,
        [
            ("背景", true),
            ("事件CG", true),
            ("道具图", true)
        ]),
        // 影像整体是游戏资产；只有「原始素材」是剪辑的输入端，成品才进游戏。
        ("影像", true,
        [
            ("片头片尾", true),
            ("演出动画", true),
            ("L2D与动效", true),
            ("原始素材", false)
        ]),
        ("音频", true,
        [
            ("BGM", true),
            ("环境音", true),
            ("音效", true),
            ("语音", true)
        ]),
        // 立绘无固定二层：用户按角色自建，分层在素材区已经做过一遍。
        ("立绘", true, []),
        ("游戏工程", true,
        [
            ("UI", true),
            ("图标", true),
            ("程序源码", true),
            ("配置与数据", true),
            ("字体", true),
            ("插件与工具", true)
        ]),
        ("周边", false,
        [
            ("实体周边", false),
            ("同人授权", false)
        ]),
        ("宣传", false,
        [
            ("PV", false),
            ("商店页", false),
            ("宣传图", false),
            ("展会", false)
        ]),
        ("文档", false,
        [
            ("企划与设计", false),
            ("剧本", false),
            ("对照表", false),
            ("合同与授权", false)
        ]),
        // 设定横跨文本与图像，所以按**对象**分而不是按媒体分：
        // 找「绮的设定」时，文字和三视图应该在同一个格子下面。
        ("设定", false,
        [
            ("角色", false),
            ("世界观", false),
            ("美术风格", false),
            ("玩法与系统", false)
        ])
    ];

    /// <summary>
    /// 这个相对路径（相对 <c>Assets/源文件</c>、<c>/</c> 分隔）是不是锁死的固定第一/二层。
    ///
    /// 【为什么收在分类表里】内嵌视图和主窗口各有一份旧实现，判断口径已经漂移过：
    /// 视图把所有第一层目录都当固定层，连用户在根目录自建的目录也不能改名/移动；
    /// 主窗口只锁分类表里列出的名字。锁不锁由分类表说了算，调用方不再各自写一套。
    /// </summary>
    public static bool IsLockedFolder(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
        {
            return false;
        }

        var parts = relativePath.Split('/');
        if (parts.Length == 1)
        {
            return IsFixedCategory(parts[0]);
        }

        return parts.Length == 2 && IsFixedSecondLevel(parts[0], parts[1]);
    }

    /// <summary>是不是分类表里定死的第一层大类。</summary>
    public static bool IsFixedCategory(string categoryName)
    {
        foreach (var entry in All)
        {
            if (string.Equals(entry.Name, categoryName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>这个「大类/二层」组合是不是分类表里定死的固定二层。</summary>
    public static bool IsFixedSecondLevel(string categoryName, string childName)
    {
        foreach (var entry in All)
        {
            if (!string.Equals(entry.Name, categoryName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var child in entry.Children)
            {
                if (string.Equals(child.Name, childName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        return false;
    }
}
