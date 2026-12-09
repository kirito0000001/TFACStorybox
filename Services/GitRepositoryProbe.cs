using System;
using System.IO;

namespace GalExcleTools.Services;

/// <summary>
/// 只看一眼项目目录是不是 git 仓库、停在哪、连了谁。
///
/// 【为什么先不引 LibGit2Sharp】这一页现在只需要读 .git 里三个文本文件
/// （<c>HEAD</c> / <c>refs</c> / <c>config</c>）。原生库属于 P0 下一步
/// 「初始化 + 提交」，先把它引进来会让「左栏分区」这一步多一层编译与发布风险；
/// 两件事分开验证，坏了也知道是哪一层。
///
/// 【只读】本类**不创建、不修改、不删除任何文件**：读不到就返回空字段，
/// 半坏的仓库照样能进页面，只是对应行显示「—」，不猜、不修。
///
/// 【只认标准布局】`.git` 目录，或工作树/submodule 的 `.git` 文本文件
/// （内容 <c>gitdir: &lt;路径&gt;</c>）。不扫注册表、不问 git 安装位置。
/// </summary>
internal static class GitRepositoryProbe
{
    /// <summary>
    /// 探测一个项目目录。读不动或没有仓库时返回
    /// <see cref="GitRepositorySnapshot.NotInitialized"/>。
    /// </summary>
    public static GitRepositorySnapshot Inspect(string projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
        {
            return GitRepositorySnapshot.NotInitialized;
        }

        var gitDirectory = ResolveGitDirectory(projectPath);
        if (gitDirectory is null)
        {
            return GitRepositorySnapshot.NotInitialized;
        }

        var (branch, commit) = ReadHead(gitDirectory);
        return new GitRepositorySnapshot(
            IsRepository: true,
            BranchName: branch,
            HeadCommit: commit,
            RemoteUrl: ReadRemoteUrl(gitDirectory),
            GitDirectory: gitDirectory);
    }

    /// <summary>
    /// 找到真正的 git 目录。普通仓库就是项目下的 <c>.git</c>；
    /// 工作树 / submodule 的 <c>.git</c> 是一个指向别处的文本文件。
    /// </summary>
    private static string? ResolveGitDirectory(string projectPath)
    {
        var dotGit = Path.Combine(projectPath, ".git");
        if (Directory.Exists(dotGit))
        {
            return dotGit;
        }

        if (!File.Exists(dotGit))
        {
            return null;
        }

        try
        {
            foreach (var line in File.ReadLines(dotGit))
            {
                var trimmed = line.Trim();
                if (!trimmed.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var target = trimmed["gitdir:".Length..].Trim();
                if (target.Length == 0)
                {
                    return null;
                }

                return Path.GetFullPath(Path.IsPathRooted(target)
                    ? target
                    : Path.Combine(projectPath, target));
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            // .git 是文件、但内容是非法路径（手写坏的 / 别的工具留下的）。
            return null;
        }

        return null;
    }

    /// <summary>
    /// 读 HEAD：正常是 <c>ref: refs/heads/xxx</c>，游离 HEAD 是一串提交号。
    /// 分支名只取 <c>refs/heads/</c> 之后那段，和客户端显示的习惯一致。
    /// </summary>
    private static (string? Branch, string? Commit) ReadHead(string gitDirectory)
    {
        try
        {
            var headPath = Path.Combine(gitDirectory, "HEAD");
            if (!File.Exists(headPath))
            {
                return (null, null);
            }

            var head = File.ReadAllText(headPath).Trim();
            const string refPrefix = "ref:";
            if (head.StartsWith(refPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var refName = head[refPrefix.Length..].Trim();
                if (refName.Length == 0)
                {
                    return (null, null);
                }

                var branchName = refName.StartsWith("refs/heads/", StringComparison.OrdinalIgnoreCase)
                    ? refName["refs/heads/".Length..]
                    : refName;
                return (branchName, ReadRef(gitDirectory, refName));
            }

            // 游离 HEAD：HEAD 里直接是提交号。
            return (null, IsObjectId(head) ? head : null);
        }
        catch (IOException)
        {
            return (null, null);
        }
        catch (UnauthorizedAccessException)
        {
            return (null, null);
        }
    }

    /// <summary>
    /// 解析一个 ref：先看松散文件 <c>refs/heads/xxx</c>，再看
    /// <c>packed-refs</c>（打包过的仓库 ref 只在后者里）。
    /// </summary>
    private static string? ReadRef(string gitDirectory, string refName)
    {
        try
        {
            var loosePath = Path.Combine(
                gitDirectory,
                refName.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(loosePath))
            {
                var value = File.ReadAllText(loosePath).Trim();
                return IsObjectId(value) ? value : null;
            }

            var packedPath = Path.Combine(gitDirectory, "packed-refs");
            if (!File.Exists(packedPath))
            {
                return null;
            }

            foreach (var line in File.ReadLines(packedPath))
            {
                // 注释行；`^` 开头是剥开的 tag 行，和我们要的 ref 无关。
                if (line.Length == 0 || line[0] == '#' || line[0] == '^')
                {
                    continue;
                }

                var separator = line.IndexOf(' ');
                if (separator <= 0)
                {
                    continue;
                }

                if (!string.Equals(line[(separator + 1)..].Trim(), refName, StringComparison.Ordinal))
                {
                    continue;
                }

                var oid = line[..separator];
                return IsObjectId(oid) ? oid : null;
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    /// <summary>
    /// 读远端地址：优先 <c>[remote "origin"]</c>，没有 origin 就取第一个 remote。
    /// 只解析 `url =` 这一种写法，够本机看得懂了。
    /// </summary>
    private static string? ReadRemoteUrl(string gitDirectory)
    {
        try
        {
            var configPath = Path.Combine(gitDirectory, "config");
            if (!File.Exists(configPath))
            {
                return null;
            }

            string? currentSection = null;
            string? originUrl = null;
            string? firstUrl = null;

            foreach (var rawLine in File.ReadLines(configPath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';')
                {
                    continue;
                }

                if (line[0] == '[')
                {
                    var end = line.IndexOf(']');
                    currentSection = end > 0 ? line[1..end].Trim() : null;
                    continue;
                }

                if (currentSection is null ||
                    !currentSection.StartsWith("remote ", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var equal = line.IndexOf('=');
                if (equal <= 0 ||
                    !line[..equal].Trim().Equals("url", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var url = line[(equal + 1)..].Trim();
                if (url.Length == 0)
                {
                    continue;
                }

                firstUrl ??= url;
                if (currentSection.EndsWith("\"origin\"", StringComparison.OrdinalIgnoreCase))
                {
                    originUrl = url;
                }
            }

            return originUrl ?? firstUrl;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>40 位（SHA-1）或 64 位（SHA-256）的十六进制对象号。</summary>
    private static bool IsObjectId(string value)
    {
        if (value.Length is not (40 or 64))
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }
}
