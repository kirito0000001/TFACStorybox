using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 项目「发行信息」的固定选项与自定义名称规整。
///
/// <para>选项来自商店字段调研：TapTap 的类型 / 题材 / 表现形式，Steam 的
/// 语言 / 分级 / 内容提示，以及 VNDB 的游玩时长分档。全部允许自定义补充。</para>
/// </summary>
internal static class ProjectReleaseCatalog
{
    public static readonly (string Group, string[] Items)[] TagGroups =
    [
        ("类型", new[]
        {
            "视觉小说", "文字冒险", "解谜", "恋爱", "养成", "冒险", "角色扮演", "休闲"
        }),
        ("题材", new[]
        {
            "悬疑", "推理", "恐怖", "校园", "奇幻", "科幻", "古风", "日常", "都市", "历史"
        }),
        ("风格 / 特色", new[]
        {
            "多结局", "选择分支", "剧情丰富", "群像", "二次元", "动画演出",
            "温馨治愈", "黑暗致郁", "轻松幽默"
        })
    ];

    public static readonly (string Group, string[] Items)[] LanguageGroups =
    [
        ("中文", new[] { "简体中文", "繁体中文" }),
        ("常用", new[] { "英语", "日语", "韩语" }),
        ("其他", new[]
        {
            "法语", "德语", "西班牙语", "葡萄牙语", "俄语", "意大利语",
            "泰语", "越南语", "印尼语", "土耳其语", "阿拉伯语", "波兰语"
        })
    ];

    public static readonly string[] ContentTags =
    [
        "暴力", "血腥", "恐怖", "惊吓", "性暗示", "裸露", "成人内容",
        "药物与酒精", "赌博", "自杀自残", "歧视性言论"
    ];

    public static readonly (string Group, string[] Items)[] ContentTagGroups =
    [
        ("内容提示", ContentTags)
    ];

    public static readonly string[] AgeRatings = ["全年龄", "12+", "15+", "16+", "18+"];

    public static readonly string[] BusinessModels =
    [
        "买断制", "免费", "免费 + 内购", "买断 + DLC", "订阅制", "其他"
    ];

    /// <summary>VNDB 的五档游玩时长；自定义档在下拉框里另给输入框。</summary>
    public static readonly string[] PlaytimePresets =
    [
        "很短（2 小时以内）",
        "短（2–10 小时）",
        "中（10–30 小时）",
        "长（30–50 小时）",
        "很长（50 小时以上）"
    ];

    /// <summary>下拉框里「自定义…」这一项的标记；不会写进文档。</summary>
    public const string CustomPlaytimeOption = "自定义…";

    private static readonly char[] NameSeparators =
        ['/', '、', ',', '，', ';', '；', '\r', '\n', ' ', '\t'];

    public static string? FindKnownTag(string? name) => FindKnown(TagGroups, name);

    public static string? FindKnownLanguage(string? name) => FindKnown(LanguageGroups, name);

    public static string? FindKnownContentTag(string? name) => FindKnown(ContentTagGroups, name);

    private static string? FindKnown((string Group, string[] Items)[] groups, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var trimmed = name.Trim();
        foreach (var group in groups)
        {
            foreach (var item in group.Items)
            {
                if (string.Equals(item, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return item;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 自定义名称里不能带列表分隔符：概览行用「 / 」连接，保存后重新打开也不能被拆错；
    /// 空白折叠成单个空格。
    /// </summary>
    public static string NormalizeCustomName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var parts = raw.Split(NameSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" ", parts);
    }

    /// <summary>
    /// 输出选中项：固定项按分组顺序在前，自定义选中项按添加顺序在后；
    /// 未选中的自定义项不写盘（和平台弹窗一致）。
    /// </summary>
    public static List<string> FormatSelected(
        (string Group, string[] Items)[] groups,
        IEnumerable<string> selected,
        IEnumerable<string> custom)
    {
        var selectedSet = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var group in groups)
        {
            foreach (var item in group.Items)
            {
                if (selectedSet.Contains(item) && !result.Contains(item, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(item);
                }
            }
        }

        foreach (var customItem in custom)
        {
            if (string.IsNullOrWhiteSpace(customItem))
            {
                continue;
            }

            var trimmed = customItem.Trim();
            if (selectedSet.Contains(trimmed) && !result.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }
}
