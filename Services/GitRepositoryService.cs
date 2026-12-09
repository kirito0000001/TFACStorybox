using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LibGit2Sharp;

namespace GalExcleTools.Services;

/// <summary>
/// 协作分区的本地 git 操作（P0：初始化 / 状态 / 提交 / 历史 / 单文件还原）。
///
/// 【为什么所有方法都接收 projectPath、每次新开 Repository】
/// LibGit2Sharp 的 <see cref="Repository"/> 不是线程安全的，而且会把文件句柄
/// 留到 Dispose 为止。协作页会从后台线程反复读状态，一次调用一个实例最省心；
/// 项目只有几千个文本文件，打开成本可以忽略。
///
/// 【为什么把 ignore/attributes 的内容写死在代码里】
/// 这两个文件是「仓库契约」：素材不进 git、CSV 不进 git、本机状态不进 git。
/// 放到资源文件里会让「换一台机器初始化」多一个可能丢失的依赖；
/// 写在这里改一处就生效，也方便静态检查脚本盯住。
/// </summary>
internal sealed class GitRepositoryService
{
    public const string DefaultBranchName = "main";

    /// <summary>
    /// 初始化仓库时生成的 .gitignore。
    ///
    /// 【口径来源】Docs/2026-12-09-多人协作与版本管理-设计.md §6：
    /// 文本进仓库；素材/语音走素材包；CSV 是派生；本机状态、派生目录、备份不进。
    /// 已经存在的 .gitignore 不会被覆盖（用户可能自己加过规则），只在缺失时生成。
    /// </summary>
    internal const string GitIgnoreContent = """
        # ===== 协作仓库默认忽略规则（由工具箱生成，可手工补充）=====
        # 只留下「文本 + 配置 + 素材清单」；素材本体和派生数据都不进仓库。

        # 本机状态 / 派生 / 备份
        Derived/
        Backups/
        *Backups/
        UnrealSync/
        AIStoryFillBackups/
        Tools/Atlas/
        .story-csv-export-transaction/
        Tools/last-view.json
        Tools/package-selection.json
        Tools/unreal-sync-state.json
        Tools/ai-story-import-state.json
        Tools/.asset-hash-cache.json
        Tools/.git-*
        *.tmp

        # 语音映射的历史迁移备份（正牌文件要继续跟踪）
        Tools/story.voice-map.*.json
        !Tools/story.voice-map.json

        # 素材与语音：走素材增量包，不进 git（清单在 Tools/asset-manifest.json）
        Assets/
        Voice/

        # CSV 是派生数据，每次重新生成
        Chapters/**/*.csv
        """;

    /// <summary>
    /// 初始化仓库时生成的 .gitattributes。
    ///
    /// 文本统一 LF：应用写 JSON 就是 LF，如果 checkout 成 CRLF，
    /// 每次打开都会显示「已修改」，提交时又变成整文件 diff。
    /// </summary>
    internal const string GitAttributesContent = """
        # ===== 协作仓库默认属性（由工具箱生成）=====
        * text=auto eol=lf

        # CSV 是派生且带 BOM/CRLF，不让 git 去规范它
        *.csv -text

        # 素材不进仓库；万一被手动强制加入，也按二进制处理
        *.png binary
        *.jpg binary
        *.jpeg binary
        *.webp binary
        *.psd binary
        *.clip binary
        *.ai binary
        *.wav binary
        *.mp3 binary
        *.ogg binary
        *.mp4 binary
        *.webm binary
        """;

    /// <summary>项目目录是不是一个 git 仓库（只读，不创建任何东西）。</summary>
    public bool IsRepository(string projectPath)
    {
        return !string.IsNullOrWhiteSpace(projectPath)
            && Directory.Exists(projectPath)
            && Repository.IsValid(projectPath);
    }

    /// <summary>
    /// 初始化仓库。
    ///
    /// 【为什么要自己改 HEAD】LibGit2Sharp 的 <c>Repository.Init</c> 默认分支名
    /// 取自全局 <c>init.defaultBranch</c>，没有配置时是 master；我们统一 main。
    /// 初始化之后还没有提交，HEAD 是一个还没落地的符号引用，直接写文件最稳。
    /// </summary>
    public GitInitializationResult Initialize(string projectPath, GitIdentity identity)
    {
        if (IsRepository(projectPath))
        {
            return new GitInitializationResult(false, Array.Empty<string>());
        }

        Repository.Init(projectPath);
        WriteHeadToDefaultBranch(projectPath);

        var createdFiles = new List<string>();
        if (EnsureTextFile(projectPath, ".gitignore", GitIgnoreContent))
        {
            createdFiles.Add(".gitignore");
        }

        if (EnsureTextFile(projectPath, ".gitattributes", GitAttributesContent))
        {
            createdFiles.Add(".gitattributes");
        }

        if (identity.IsComplete)
        {
            WriteIdentity(projectPath, identity);
        }

        return new GitInitializationResult(true, createdFiles);
    }

    /// <summary>
    /// 读一次完整状态：分支 / HEAD / 领先落后 / 变更列表。
    ///
    /// 变更列表里刻意**不含被忽略的文件**（Assets、Voice、CSV、本机状态）——
    /// 21 GB 的素材如果进状态扫描，每次刷新都要几十秒。
    /// </summary>
    public GitRepositoryStatus GetStatus(string projectPath)
    {
        using var repo = new Repository(projectPath);

        var changes = new List<GitChangeEntry>();
        var status = repo.RetrieveStatus(new StatusOptions
        {
            IncludeUntracked = true,
            RecurseUntrackedDirs = true,
            IncludeIgnored = false
        });

        foreach (var entry in status)
        {
            var mapped = MapStatus(entry.State);
            if (mapped is { } value)
            {
                changes.Add(new GitChangeEntry(
                    NormalizeRelativePath(entry.FilePath),
                    value.Kind,
                    value.IsStaged));
            }
        }

        changes.Sort(static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));

        var head = repo.Head;
        var isUnborn = repo.Info.IsHeadUnborn;
        int? aheadBy = null;
        int? behindBy = null;
        string? upstream = null;
        if (!isUnborn && head.IsTracking)
        {
            upstream = head.TrackedBranch?.FriendlyName;
            aheadBy = head.TrackingDetails?.AheadBy;
            behindBy = head.TrackingDetails?.BehindBy;
        }

        var branchName = string.IsNullOrWhiteSpace(head.FriendlyName)
            ? DefaultBranchName
            : head.FriendlyName;

        return new GitRepositoryStatus(
            BranchName: branchName,
            IsUnborn: isUnborn,
            HeadSha: isUnborn ? null : head.Tip?.Sha,
            HeadMessage: isUnborn ? null : head.Tip?.MessageShort,
            HeadAuthor: isUnborn ? null : head.Tip?.Author?.Name,
            HeadWhen: isUnborn ? null : head.Tip?.Author?.When,
            UpstreamBranch: upstream,
            AheadBy: aheadBy,
            BehindBy: behindBy,
            Changes: changes);
    }

    /// <summary>最近若干条提交（新→旧）。还没有提交时返回空列表。</summary>
    public IReadOnlyList<GitCommitInfo> GetHistory(string projectPath, int count)
    {
        using var repo = new Repository(projectPath);
        if (repo.Info.IsHeadUnborn || repo.Head.Tip is null)
        {
            return Array.Empty<GitCommitInfo>();
        }

        return repo.Commits
            .QueryBy(new CommitFilter { IncludeReachableFrom = repo.Head })
            .Take(Math.Max(1, count))
            .Select(commit => new GitCommitInfo(
                commit.Sha,
                commit.MessageShort,
                commit.Author?.Name ?? string.Empty,
                commit.Author?.When ?? DateTimeOffset.MinValue))
            .ToList();
    }

    /// <summary>
    /// 提交勾选的文件。
    ///
    /// 【为什么先 Reset 再 Stage】勾选是唯一口径：如果索引里还有上一次留下、
    /// 这次没勾的文件，直接 commit 会把它们悄悄带进去。先 Mixed 重置索引
    /// （只动索引、不动工作区），再按勾选重新 Stage。
    ///
    /// 【删除怎么处理】git 不会因为工作区文件没了就自动从索引删除，
    /// 所以不存在的路径要显式 <see cref="Index.Remove(string)"/>。
    /// </summary>
    public GitCommitResult Commit(
        string projectPath,
        IReadOnlyCollection<string> relativePaths,
        string message,
        GitIdentity identity)
    {
        if (!identity.IsComplete)
        {
            throw new InvalidOperationException("还没有填提交身份（名字 + 邮箱）。");
        }

        var paths = relativePaths
            .Select(NormalizeRelativePath)
            .Where(path => path.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (paths.Count == 0)
        {
            throw new InvalidOperationException("没有勾选任何文件。");
        }

        using var repo = new Repository(projectPath);
        if (!repo.Info.IsHeadUnborn && repo.Head.Tip is not null)
        {
            repo.Reset(ResetMode.Mixed, repo.Head.Tip);
        }

        var existingPaths = new List<string>();
        var deletedPaths = new List<string>();
        foreach (var path in paths)
        {
            if (File.Exists(Path.Combine(projectPath, path)))
            {
                existingPaths.Add(path);
            }
            else
            {
                deletedPaths.Add(path);
            }
        }

        if (existingPaths.Count > 0)
        {
            Commands.Stage(repo, existingPaths);
        }

        var removedAny = false;
        foreach (var path in deletedPaths)
        {
            // Index.Remove 返回 void：删除是「索引里没有这条就什么也不做」。
            repo.Index.Remove(path);
            removedAny = true;
        }

        if (removedAny)
        {
            repo.Index.Write();
        }

        var staged = repo.RetrieveStatus(new StatusOptions()).Any(entry =>
            IsIndexChange(entry.State));
        if (!staged)
        {
            throw new InvalidOperationException("选中的文件没有可提交的改动。");
        }

        var signature = new Signature(identity.Name, identity.Email, DateTimeOffset.Now);
        var commit = repo.Commit(message, signature, signature, new CommitOptions());
        return new GitCommitResult(commit.Sha, commit.MessageShort);
    }

    /// <summary>
    /// 把单个文件还原到最近一次提交的版本（未提交的改动会丢）。
    /// 只有跟踪过的文件才有历史版本；未跟踪文件不提供这个动作。
    /// </summary>
    public void RestoreFile(string projectPath, string relativePath)
    {
        using var repo = new Repository(projectPath);
        if (repo.Info.IsHeadUnborn)
        {
            throw new InvalidOperationException("还没有提交，不能还原。");
        }

        repo.CheckoutPaths(
            "HEAD",
            new[] { NormalizeRelativePath(relativePath) },
            new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
    }

    /// <summary>读仓库里配置的提交身份（没有就返回空）。</summary>
    public GitIdentity ReadIdentity(string projectPath)
    {
        if (!IsRepository(projectPath))
        {
            return GitIdentity.Empty;
        }

        using var repo = new Repository(projectPath);
        return new GitIdentity(
            repo.Config.Get<string>("user.name")?.Value ?? string.Empty,
            repo.Config.Get<string>("user.email")?.Value ?? string.Empty);
    }

    /// <summary>把身份写进当前仓库的 .git/config（只影响本机这个仓库）。</summary>
    public void WriteIdentity(string projectPath, GitIdentity identity)
    {
        using var repo = new Repository(projectPath);
        repo.Config.Set("user.name", identity.Name, ConfigurationLevel.Local);
        repo.Config.Set("user.email", identity.Email, ConfigurationLevel.Local);
    }

    /// <summary>项目相对路径统一成 <c>/</c>，和 git / 清单里的写法一致。</summary>
    internal static string NormalizeRelativePath(string path)
    {
        return (path ?? string.Empty)
            .Replace('\\', '/')
            .TrimStart('/');
    }

    private static void WriteHeadToDefaultBranch(string projectPath)
    {
        var headPath = Path.Combine(projectPath, ".git", "HEAD");
        File.WriteAllText(
            headPath,
            $"ref: refs/heads/{DefaultBranchName}\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static bool EnsureTextFile(string projectPath, string fileName, string content)
    {
        var fullPath = Path.Combine(projectPath, fileName);
        if (File.Exists(fullPath))
        {
            return false;
        }

        File.WriteAllText(fullPath, content + "\n", new UTF8Encoding(false));
        return true;
    }

    /// <summary>
    /// FileStatus 的位标志 → 页面要的「一句人话」。
    ///
    /// 判定顺序有讲究：先冲突，再「索引里的删除/新增」，最后才是工作区。
    /// 一个文件可能同时有「已暂存新增 + 工作区又改」，这时按索引那一面显示，
    /// 因为提交时以索引为准。
    /// </summary>
    private static (GitChangeKind Kind, bool IsStaged)? MapStatus(FileStatus state)
    {
        if (state.HasFlag(FileStatus.Conflicted))
        {
            return (GitChangeKind.Conflicted, false);
        }

        if (state.HasFlag(FileStatus.RenamedInIndex))
        {
            return (GitChangeKind.Renamed, true);
        }

        if (state.HasFlag(FileStatus.RenamedInWorkdir))
        {
            return (GitChangeKind.Renamed, false);
        }

        if (state.HasFlag(FileStatus.DeletedFromIndex))
        {
            return (GitChangeKind.Deleted, true);
        }

        if (state.HasFlag(FileStatus.DeletedFromWorkdir))
        {
            return (GitChangeKind.Deleted, false);
        }

        if (state.HasFlag(FileStatus.NewInIndex))
        {
            return (GitChangeKind.Added, true);
        }

        if (state.HasFlag(FileStatus.NewInWorkdir))
        {
            return (GitChangeKind.Untracked, false);
        }

        if (state.HasFlag(FileStatus.ModifiedInIndex)
            || state.HasFlag(FileStatus.TypeChangeInIndex))
        {
            return (GitChangeKind.Modified, true);
        }

        if (state.HasFlag(FileStatus.ModifiedInWorkdir)
            || state.HasFlag(FileStatus.TypeChangeInWorkdir))
        {
            return (GitChangeKind.Modified, false);
        }

        return null;
    }

    private static bool IsIndexChange(FileStatus state)
    {
        return state.HasFlag(FileStatus.NewInIndex)
            || state.HasFlag(FileStatus.ModifiedInIndex)
            || state.HasFlag(FileStatus.DeletedFromIndex)
            || state.HasFlag(FileStatus.RenamedInIndex)
            || state.HasFlag(FileStatus.TypeChangeInIndex);
    }
}
