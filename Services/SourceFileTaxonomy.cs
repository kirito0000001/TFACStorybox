using System;

namespace GalExcleTools.Services;

/// <summary>
/// 源文件分区的固定目录分类：9 个第一层及其固定二层。
/// <c>FeedsGame</c> 表示该层内容是否进入游戏，用于标题染色；立绘没有固定二层。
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
        // 影像中的「原始素材」不进入游戏，其余二层进入游戏。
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
        // 立绘不设固定二层，按角色自建。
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
        // 设定按对象分组，文字与图像放在同一格。
        ("设定", false,
        [
            ("角色", false),
            ("世界观", false),
            ("美术风格", false),
            ("玩法与系统", false)
        ])
    ];

    /// <summary>相对 <c>Assets/源文件</c> 的路径是否为固定的第一/二层。</summary>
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
