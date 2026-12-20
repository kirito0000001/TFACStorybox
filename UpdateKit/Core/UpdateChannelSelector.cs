// <updatekit file="Core/UpdateChannelSelector.cs" kit="1.0.0" origin="AxTools\Tools\UpdateKit" />
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AxTools.UpdateKit;

/// <summary>
/// 从 Release 列表里挑出这一次要用的那一条（设计 §7.1）。
///
/// 纯逻辑：没有网络、没有文件、没有时间依赖——喂一个列表就能断言。
/// 已不再区分正式版/测试版：按版本号取最高的一条，`prerelease` 标记不再参与筛选或排序。
/// 参数 <paramref name="channel"/> 只为兼容旧调用保留，不改变结果。
/// </summary>
internal static class UpdateChannelSelector
{
    /// <summary>
    /// 排序：版本降序 → 平手比 <c>created_at</c> 降序。
    /// </summary>
    public static GiteeReleaseDto? SelectRelease(IEnumerable<GiteeReleaseDto>? releases, UpdateChannel channel)
    {
        if (releases is null)
        {
            return null;
        }

        _ = channel;
        return releases.Where(release => release is not null)
            .OrderBy(release => release, GiteeReleaseComparer.Instance)
            .FirstOrDefault();
    }
}

/// <summary>
/// Release 的排序规则（设计 §7.1）。
///
/// 版本读不懂的 tag 会与所有版本「平手」（<see cref="UpdateVersion.CompareSemantic"/> 解析失败返回 0），
/// 于是交给后面的规则决定顺序——不会因为一条脏 tag 把整个列表打乱。
/// </summary>
internal sealed class GiteeReleaseComparer : IComparer<GiteeReleaseDto>
{
    public static GiteeReleaseComparer Instance { get; } = new();

    public int Compare(GiteeReleaseDto? x, GiteeReleaseDto? y)
    {
        var versionOrder = UpdateVersion.CompareSemantic(y?.TagName, x?.TagName);
        if (versionOrder != 0)
        {
            return versionOrder;
        }

        return CompareCreatedAt(x?.CreatedAt, y?.CreatedAt);
    }

    /// <summary>时间晚的排前面；有日期的排在没日期的前面。</summary>
    private static int CompareCreatedAt(string? left, string? right)
    {
        var hasLeft = TryParseCreatedAt(left, out var leftValue);
        var hasRight = TryParseCreatedAt(right, out var rightValue);

        if (hasLeft && hasRight)
        {
            return rightValue.CompareTo(leftValue);
        }

        if (hasLeft)
        {
            return -1;
        }

        return hasRight ? 1 : 0;
    }

    private static bool TryParseCreatedAt(string? text, out DateTimeOffset value) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
}
