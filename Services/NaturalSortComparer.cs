using System;
using System.Collections.Generic;

namespace GalExcleTools.Services;

/// <summary>
/// 代号的自然排序：数字段按**数值**比较，其余字符按 Ordinal（忽略大小写）比较。
///
/// <para>函数分支的显示顺序由代号决定（归一化每次 <c>OrderBy(Code)</c>，手动上移/下移
/// 活不过一次重载）—— 所以「M1c2 在 M1c10 前面」「M2 在 M10 前面」必须由排序规则保证，
/// 而不是要求用户把序号补零（用户 2026-12-15：代号不能经常改，补零等于每满一百个就要重设一遍）。</para>
/// </summary>
internal sealed class NaturalSortComparer : IComparer<string>
{
    public static readonly NaturalSortComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var left = 0;
        var right = 0;
        while (left < x.Length && right < y.Length)
        {
            if (char.IsDigit(x[left]) && char.IsDigit(y[right]))
            {
                var leftStart = left;
                var rightStart = right;
                while (left < x.Length && char.IsDigit(x[left]))
                {
                    left++;
                }

                while (right < y.Length && char.IsDigit(y[right]))
                {
                    right++;
                }

                // 去前导零后比位数：位数多的数值大；同位数按字符比。
                var leftDigits = x[leftStart..left].TrimStart('0');
                var rightDigits = y[rightStart..right].TrimStart('0');
                if (leftDigits.Length != rightDigits.Length)
                {
                    return leftDigits.Length < rightDigits.Length ? -1 : 1;
                }

                var digitOrder = string.CompareOrdinal(leftDigits, rightDigits);
                if (digitOrder != 0)
                {
                    return digitOrder < 0 ? -1 : 1;
                }

                continue;
            }

            var leftChar = char.ToUpperInvariant(x[left]);
            var rightChar = char.ToUpperInvariant(y[right]);
            if (leftChar != rightChar)
            {
                return leftChar < rightChar ? -1 : 1;
            }

            left++;
            right++;
        }

        // 前缀相同：短的在前；完全一样时用 Ordinal 收尾，保证与大小写一致的总序。
        if (x.Length != y.Length)
        {
            return x.Length < y.Length ? -1 : 1;
        }

        return string.CompareOrdinal(x, y);
    }
}
