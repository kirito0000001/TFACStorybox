using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>
/// <c>.team/roles.json</c>：平台账号 → 制作角色（admin / writer / artist / guest）。
///
/// 【为什么要它】平台角色只能说明「能不能推」，说明不了「是不是主策」。
/// 这份文件让「只有主策能同步 GitHub」这种规则跟着仓库走，换人不改客户端。
/// </summary>
internal sealed class TeamRolesFile
{
    public Dictionary<string, string> Members { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}
