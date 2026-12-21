using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 项目「平台」的固定选项、旧文本解析与写回格式。
///
/// <para>【存储】不另开 JSON，仍然写回 <c>ProjectMeta.Platform</c>，按
/// <c>Windows / PlayStation 5 / iOS</c> 连接；旧自由文本按斜杠、顿号、逗号、分号、换行拆开，
/// 认得的平台归位，认不得的保留成自定义平台。</para>
/// </summary>
internal static class ProjectPlatformCatalog
{
    public static readonly (string Group, string[] Platforms)[] Groups =
    [
        ("PC", new[] { "Windows", "macOS", "Linux" }),
        ("主机", new[]
        {
            "PlayStation 5", "Xbox Series X|S", "Nintendo Switch 2",
            "PlayStation 4", "Xbox One", "Nintendo Switch"
        }),
        ("移动", new[] { "iOS", "Android", "HarmonyOS（鸿蒙）" }),
        ("VR / 其他", new[] { "SteamVR", "Meta Quest", "PlayStation VR2", "Web 浏览器" })
    ];

    private static readonly char[] ListSeparators = ['/', '、', ',', '，', ';', '；', '\r', '\n'];

    private static readonly char[] NameSeparators = ['/', '、', ',', '，', ';', '；', '\r', '\n', ' ', '\t'];

    private static readonly Dictionary<string, string> KnownPlatforms = BuildKnownPlatforms();

    private static Dictionary<string, string> BuildKnownPlatforms()
    {
        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Groups)
        {
            foreach (var platform in group.Platforms)
            {
                lookup[platform] = platform;
            }
        }

        return lookup;
    }

    public static string? FindKnownPlatform(string? name)
    {
        return !string.IsNullOrWhiteSpace(name) &&
               KnownPlatforms.TryGetValue(name.Trim(), out var canonical)
            ? canonical
            : null;
    }

    public static (HashSet<string> Selected, List<string> CustomPlatforms) Parse(string? platformText)
    {
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var customPlatforms = new List<string>();
        if (string.IsNullOrWhiteSpace(platformText))
        {
            return (selected, customPlatforms);
        }

        var tokens = platformText.Split(
            ListSeparators,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            var trimmed = token.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var known = FindKnownPlatform(trimmed);
            if (known is not null)
            {
                selected.Add(known);
                continue;
            }

            var customName = NormalizeCustomName(trimmed);
            if (customName.Length == 0)
            {
                continue;
            }

            var existingCustom = customPlatforms.FirstOrDefault(existing =>
                string.Equals(existing, customName, StringComparison.OrdinalIgnoreCase));
            if (existingCustom is not null)
            {
                selected.Add(existingCustom);
            }
            else
            {
                customPlatforms.Add(customName);
                selected.Add(customName);
            }
        }

        return (selected, customPlatforms);
    }

    public static string Format(IEnumerable<string> selectedPlatforms, IEnumerable<string> customPlatforms)
    {
        var selected = new HashSet<string>(selectedPlatforms, StringComparer.OrdinalIgnoreCase);
        var parts = new List<string>();
        foreach (var group in Groups)
        {
            foreach (var platform in group.Platforms)
            {
                if (selected.Contains(platform) && !parts.Contains(platform, StringComparer.OrdinalIgnoreCase))
                {
                    parts.Add(platform);
                }
            }
        }

        foreach (var custom in customPlatforms)
        {
            if (string.IsNullOrWhiteSpace(custom))
            {
                continue;
            }

            var trimmed = custom.Trim();
            if (selected.Contains(trimmed) && !parts.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                parts.Add(trimmed);
            }
        }

        return string.Join(" / ", parts);
    }

    /// <summary>自定义平台名不能带列表分隔符，否则写回后用“ / ”分隔的字符串会拆错；空白折叠成单个空格。</summary>
    public static string NormalizeCustomName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var parts = raw.Split(
            NameSeparators,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" ", parts);
    }
}
