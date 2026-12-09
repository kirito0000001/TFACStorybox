using System;
using System.IO;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 读 <c>.team/roles.json</c>（提交进仓库的团队角色表）。
///
/// 【没有文件时怎么办】一律按「非管理员」处理：宁可少推一次镜像，
/// 也不要让任何一个能打开项目的人误以为自己是主策。
/// </summary>
internal sealed class TeamRoleService
{
    public const string RelativePath = ".team/roles.json";

    public string GetRolesPath(string projectPath) =>
        Path.Combine(projectPath, ".team", "roles.json");

    public TeamRolesFile Read(string projectPath)
    {
        var path = GetRolesPath(projectPath);
        if (!File.Exists(path))
        {
            return new TeamRolesFile();
        }

        try
        {
            return JsonSerializer.Deserialize<TeamRolesFile>(File.ReadAllText(path))
                ?? new TeamRolesFile();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return new TeamRolesFile();
        }
    }

    /// <summary>账号在角色表里是不是 admin（兼容中文「主策」）。</summary>
    public bool IsAdmin(string projectPath, string login)
    {
        if (string.IsNullOrWhiteSpace(login))
        {
            return false;
        }

        var roles = Read(projectPath);
        return roles.Members.TryGetValue(login.Trim(), out var role)
            && (string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(role, "主策", StringComparison.OrdinalIgnoreCase));
    }
}
