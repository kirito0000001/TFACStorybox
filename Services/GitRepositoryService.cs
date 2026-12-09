using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LibGit2Sharp;
using LibGit2Sharp.Handlers;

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
        Tools/.asset-sync-state.json
        Tools/.issue-cache.json
        Tools/.issue-drafts.json
        Tools/.server.json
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
    /// 把远端仓库克隆进一个已有（基本为空）的项目目录。
    ///
    /// 【为什么要绕临时目录】libgit2 的 clone 要求目标目录不存在或为空；项目目录里
    /// 已经有 Tools/ 等文件，直接 clone 会失败。先克隆到临时目录，再把工作区和 .git
    /// 搬进来；素材目录不受影响（远端本来就没有素材）。
    /// </summary>
    public void CloneToProject(
        string url,
        string projectPath,
        string login,
        string token,
        IProgress<string>? progress = null)
    {
        if (IsRepository(projectPath))
        {
            throw new InvalidOperationException("当前项目已经是 git 仓库，不再克隆。");
        }

        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "GalExcleTools",
            "Clone",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var cloneOptions = new CloneOptions(new FetchOptions
            {
                CredentialsProvider = BuildCredentials(login, token),
                OnTransferProgress = transfer =>
                {
                    progress?.Report(
                        $"克隆：接收对象 {transfer.ReceivedObjects}/{transfer.TotalObjects}");
                    return true;
                }
            });
            Repository.Clone(url, tempRoot, cloneOptions);

            CopyWorkingTree(tempRoot, projectPath);

            var sourceGit = Path.Combine(tempRoot, ".git");
            var targetGit = Path.Combine(projectPath, ".git");
            if (Directory.Exists(targetGit))
            {
                Directory.Delete(targetGit, true);
            }

            Directory.Move(sourceGit, targetGit);
            EnsureTextFile(projectPath, ".gitignore", GitIgnoreContent);
            EnsureTextFile(projectPath, ".gitattributes", GitAttributesContent);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
            catch (IOException)
            {
                // 临时目录删不掉不影响结果。
            }
        }
    }

    private static void CopyWorkingTree(string sourceRoot, string targetRoot)
    {
        var separator = Path.DirectorySeparatorChar;

        foreach (var directory in Directory.EnumerateDirectories(sourceRoot, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceRoot, directory);
            if (relative.Split(separator).Contains(".git", StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            Directory.CreateDirectory(Path.Combine(targetRoot, relative));
        }

        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceRoot, file);
            if (relative.Split(separator).Contains(".git", StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var destination = Path.Combine(targetRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    /// <summary>读一次完整状态：分支 / HEAD / 领先落后 / 变更列表。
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

    // ============================== P1/P2：远端 ==============================

    /// <summary>读远端地址（默认 origin）。没配过返回 null。</summary>
    public string? GetRemoteUrl(string projectPath, string remoteName = "origin")
    {
        if (!IsRepository(projectPath))
        {
            return null;
        }

        using var repo = new Repository(projectPath);
        return repo.Network.Remotes[remoteName]?.Url;
    }

    /// <summary>
    /// 保存远端地址（没有就新建 origin，有就改 URL）。
    ///
    /// 【为什么顺带把上游指好】没配上游时 Pull 会直接报「没有跟踪分支」，
    /// 而用户眼里只是「我连了仓库」；这里按同名分支把 upstream 指过去，
    /// 推第一次之后就能正常拉。
    /// </summary>
    public void SetRemoteUrl(
        string projectPath,
        string url,
        string remoteName = "origin",
        bool setUpstream = true)
    {
        using var repo = new Repository(projectPath);
        var existing = repo.Network.Remotes[remoteName];
        if (existing is null)
        {
            repo.Network.Remotes.Add(remoteName, url);
        }
        else if (!string.Equals(existing.Url, url, StringComparison.Ordinal))
        {
            repo.Network.Remotes.Update(remoteName, updater => updater.Url = url);
        }

        // 镜像远端（github）不能抢 origin 的上游，否则拉取会跑到镜像上去。
        if (setUpstream && !repo.Info.IsHeadUnborn)
        {
            var branch = repo.Branches[repo.Head.FriendlyName];
            if (branch is not null)
            {
                repo.Branches.Update(
                    branch,
                    updater => updater.Remote = remoteName,
                    updater => updater.UpstreamBranch = $"refs/heads/{branch.FriendlyName}");
            }
        }
    }

    /// <summary>记住上次用的账号（只存登录名，token 不落仓库）。</summary>
    public string? GetAccount(string projectPath)
    {
        if (!IsRepository(projectPath))
        {
            return null;
        }

        using var repo = new Repository(projectPath);
        return repo.Config.Get<string>("galtools.account")?.Value;
    }

    /// <summary>把账号写进仓库本地配置，换机器不会带出去。</summary>
    public void SetAccount(string projectPath, string account)
    {
        using var repo = new Repository(projectPath);
        repo.Config.Set("galtools.account", account, ConfigurationLevel.Local);
    }

    /// <summary>
    /// 测试远端：只列引用，不 clone、不写盘。返回引用数量。
    /// 失败会抛 LibGit2SharpException（认证失败 / 地址不对 / 网络不通）。
    /// </summary>
    public int TestRemote(string url, string login, string token)
    {
        return Repository
            .ListRemoteReferences(url, BuildCredentials(login, token))
            .Count();
    }

    /// <summary>fetch 一次：只更新远端跟踪分支，不动工作区。</summary>
    public void Fetch(
        string projectPath,
        string login,
        string token,
        string remoteName = "origin",
        IProgress<string>? progress = null)
    {
        using var repo = new Repository(projectPath);
        var remote = repo.Network.Remotes[remoteName]
            ?? throw new InvalidOperationException("还没有配置远端地址。");
        var refSpecs = remote.FetchRefSpecs
            .Select(spec => spec.Specification)
            .ToArray();

        Commands.Fetch(
            repo,
            remote.Name,
            refSpecs,
            new FetchOptions
            {
                CredentialsProvider = BuildCredentials(login, token),
                OnTransferProgress = transfer =>
                {
                    progress?.Report(
                        $"接收对象 {transfer.ReceivedObjects}/{transfer.TotalObjects}（{transfer.ReceivedBytes / 1024} KB）");
                    return true;
                }
            },
            logMessage: null);
    }

    /// <summary>
    /// 拉取（fetch + 快进）。
    ///
    /// 【为什么只做快进】本地和远端分叉要合并，而合并冲突的界面在 P7 才接。
    /// 这时候强行 merge 会把仓库留在冲突状态，用户反而没法继续写；
    /// 所以分叉时明确报「先在网页/命令行合并」，不假装成功。
    /// </summary>
    public GitPullResult Pull(
        string projectPath,
        GitIdentity identity,
        string login,
        string token,
        IProgress<string>? progress = null)
    {
        using var repo = new Repository(projectPath);
        if (repo.Info.IsHeadUnborn || repo.Head.Tip is null)
        {
            throw new InvalidOperationException("还没有提交，先提交一次再拉取。");
        }

        EnsureCleanWorktree(repo);

        var signature = new Signature(identity.Name, identity.Email, DateTimeOffset.Now);
        var options = new PullOptions
        {
            FetchOptions = new FetchOptions
            {
                CredentialsProvider = BuildCredentials(login, token),
                OnTransferProgress = transfer =>
                {
                    progress?.Report(
                        $"接收对象 {transfer.ReceivedObjects}/{transfer.TotalObjects}");
                    return true;
                }
            },
            // P7 接入冲突页之后允许普通合并：分叉时先自动合，合不动的文件交给冲突页。
            MergeOptions = new MergeOptions { FastForwardStrategy = FastForwardStrategy.Default }
        };

        MergeResult result;
        try
        {
            result = Commands.Pull(repo, signature, options);
        }
        catch (CheckoutConflictException)
        {
            throw new InvalidOperationException("本地有文件挡住了更新，先提交或还原那几个文件。");
        }

        return result.Status switch
        {
            MergeStatus.UpToDate => new GitPullResult("已经是最新。"),
            MergeStatus.FastForward => new GitPullResult("已快进到远端最新。"),
            MergeStatus.NonFastForward => new GitPullResult("已合并（产生了一次合并提交）。"),
            MergeStatus.Conflicts => new GitPullResult("拉下来了，但有冲突：冲突页在 P7 接入。"),
            _ => new GitPullResult("拉取完成。")
        };
    }

    /// <summary>
    /// 推送当前分支。
    ///
    /// 【没跟踪分支时怎么办】第一次推送用显式 refspec，成功后把上游指好；
    /// 之后再推就走 <c>Network.Push(branch)</c>，和命令行行为一致。
    /// </summary>
    public GitPushResult Push(
        string projectPath,
        string login,
        string token,
        string remoteName = "origin",
        IProgress<string>? progress = null)
    {
        using var repo = new Repository(projectPath);
        if (repo.Info.IsHeadUnborn || repo.Head.Tip is null)
        {
            throw new InvalidOperationException("还没有提交，先提交一次再推送。");
        }

        var branch = repo.Branches[repo.Head.FriendlyName]
            ?? throw new InvalidOperationException("当前不在任何分支上，先切回分支。");
        var remote = repo.Network.Remotes[remoteName]
            ?? throw new InvalidOperationException("还没有配置远端地址。");
        var options = new PushOptions
        {
            CredentialsProvider = BuildCredentials(login, token),
            OnPushTransferProgress = (current, total, bytes) =>
            {
                progress?.Report($"推送对象 {current}/{total}（{bytes / 1024} KB）");
                return true;
            }
        };

        try
        {
            if (branch.IsTracking)
            {
                repo.Network.Push(branch, options);
            }
            else
            {
                repo.Network.Push(
                    remote,
                    $"refs/heads/{branch.FriendlyName}:refs/heads/{branch.FriendlyName}",
                    options);
            }
        }
        catch (LibGit2SharpException error)
        {
            throw new InvalidOperationException("推送失败：" + error.Message, error);
        }

        var refreshed = repo.Branches[branch.FriendlyName];
        if (refreshed is not null)
        {
            repo.Branches.Update(
                refreshed,
                updater => updater.Remote = remoteName,
                updater => updater.UpstreamBranch = $"refs/heads/{branch.FriendlyName}");
        }

        return new GitPushResult($"已推送 {branch.FriendlyName}。");
    }

    /// <summary>当前分支名（PR 的 head 用它）。</summary>
    public string GetCurrentBranchName(string projectPath)
    {
        using var repo = new Repository(projectPath);
        return repo.Head.FriendlyName;
    }

    /// <summary>
    /// 从当前 HEAD 建一个工作分支并切过去。
    ///
    /// 【为什么要切分支】main 受保护、只接受 PR；直接改 main 再开 PR 是不成立的。
    /// 这里不做命名规范校验（界面会加 work/ 前缀），只挡重名和空名字。
    /// </summary>
    public void CreateAndCheckoutBranch(string projectPath, string branchName)
    {
        if (string.IsNullOrWhiteSpace(branchName))
        {
            throw new InvalidOperationException("分支名不能为空。");
        }

        using var repo = new Repository(projectPath);
        if (repo.Info.IsHeadUnborn || repo.Head.Tip is null)
        {
            throw new InvalidOperationException("还没有提交，先提交一次再建分支。");
        }

        if (repo.Branches[branchName] is not null)
        {
            throw new InvalidOperationException($"分支 {branchName} 已经存在。");
        }

        var branch = repo.Branches.Add(branchName, repo.Head.Tip);
        Commands.Checkout(repo, branch);
    }

    /// <summary>
    /// 两个分支之间改了哪些文件（PR 审阅列表用）。
    /// 素材文件单独标出来，界面上和文本 diff 分开展示。
    /// </summary>
    public IReadOnlyList<GitChangedFile> GetChangesBetween(
        string projectPath,
        string baseRef,
        string headRef)
    {
        using var repo = new Repository(projectPath);
        var baseCommit = repo.Branches[baseRef]?.Tip ?? repo.Lookup<Commit>(baseRef);
        var headCommit = repo.Branches[headRef]?.Tip ?? repo.Lookup<Commit>(headRef);
        if (baseCommit is null || headCommit is null)
        {
            return Array.Empty<GitChangedFile>();
        }

        var changes = repo.Diff.Compare<TreeChanges>(baseCommit.Tree, headCommit.Tree);
        var result = new List<GitChangedFile>();
        foreach (var change in changes)
        {
            var path = NormalizeRelativePath(change.Path);
            var isAsset = path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("Voice/", StringComparison.OrdinalIgnoreCase);
            result.Add(new GitChangedFile(path, change.Status.ToString(), isAsset));
        }

        result.Sort(static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
        return result;
    }

    // ============================== P7：冲突 ==============================

    /// <summary>当前索引里的冲突文件（拉取/合并停在中途时才有）。</summary>
    public IReadOnlyList<GitConflictEntry> GetConflicts(string projectPath)
    {
        using var repo = new Repository(projectPath);
        var result = new List<GitConflictEntry>();
        foreach (var conflict in repo.Index.Conflicts)
        {
            var path = ConflictPath(conflict);
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            result.Add(new GitConflictEntry(
                NormalizeRelativePath(path),
                ReadBlobText(repo, conflict.Ancestor),
                ReadBlobText(repo, conflict.Ours),
                ReadBlobText(repo, conflict.Theirs)));
        }

        result.Sort(static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
        return result;
    }

    /// <summary>用「我的」或「对方的」整份内容解决一个冲突，并把它移出冲突状态。</summary>
    public void ResolveConflictWithSide(string projectPath, string relativePath, bool useOurs)
    {
        var path = NormalizeRelativePath(relativePath);
        using var repo = new Repository(projectPath);
        var conflict = repo.Index.Conflicts.FirstOrDefault(item =>
            string.Equals(ConflictPath(item), path, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("找不到这个冲突（可能已经解决了）。");

        var entry = useOurs ? conflict.Ours : conflict.Theirs;
        if (entry is null)
        {
            throw new InvalidOperationException("这一边没有内容（有人删除了文件），不能直接选。");
        }

        var blob = repo.Lookup<Blob>(entry.Id)
            ?? throw new InvalidDataException("读不到冲突内容。");
        var target = Path.Combine(
            projectPath,
            path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using (var stream = blob.GetContentStream())
        using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.CopyTo(output);
        }

        Commands.Stage(repo, new[] { path });
        repo.Index.Write();
    }

    /// <summary>
    /// 对 <c>story.document.json</c> 做三方语义合并；成功后写盘并移出冲突。
    /// 有真冲突时**不写盘**，把冲突明细交给界面。
    /// </summary>
    public StoryMergeOutcome ResolveStoryDocumentConflict(
        string projectPath,
        GitConflictEntry conflict)
    {
        if (!conflict.IsStoryDocument)
        {
            return new StoryMergeOutcome(false, null, ["这个文件不是剧情 JSON。"], 0);
        }

        if (conflict.BaseText is null
            || conflict.OursText is null
            || conflict.TheirsText is null)
        {
            return new StoryMergeOutcome(
                false,
                null,
                ["缺少三方内容（有人删了文件），不能自动合并。"],
                0);
        }

        var outcome = StoryDocumentMerger.Merge(
            conflict.BaseText,
            conflict.OursText,
            conflict.TheirsText);
        if (!outcome.Success || outcome.MergedJson is null)
        {
            return outcome;
        }

        var target = Path.Combine(
            projectPath,
            conflict.Path.Replace('/', Path.DirectorySeparatorChar));
        AtomicFileWriter.WriteAllText(target, outcome.MergedJson);
        using var repo = new Repository(projectPath);
        Commands.Stage(repo, new[] { conflict.Path });
        repo.Index.Write();
        return outcome;
    }

    private static string? ConflictPath(Conflict conflict)
    {
        return conflict.Ours?.Path ?? conflict.Theirs?.Path ?? conflict.Ancestor?.Path;
    }

    private static string? ReadBlobText(Repository repo, IndexEntry? entry)
    {
        if (entry is null)
        {
            return null;
        }

        var blob = repo.Lookup<Blob>(entry.Id);
        if (blob is null)
        {
            return null;
        }

        using var stream = blob.GetContentStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>工作区有未提交改动时不让拉，避免 checkout 冲突把文件弄乱。</summary>
    /// <summary>
    /// 推到指定远端（GitHub 镜像用），**不改当前分支的上游**。
    /// 镜像只是备份/展示，不能把日常拉取带偏。
    /// </summary>
    public GitPushResult PushToRemote(string projectPath, string remoteName, string login, string token)
    {
        using var repo = new Repository(projectPath);
        if (repo.Info.IsHeadUnborn || repo.Head.Tip is null)
        {
            throw new InvalidOperationException("还没有提交，不能推送。");
        }

        var branch = repo.Branches[repo.Head.FriendlyName]
            ?? throw new InvalidOperationException("当前不在任何分支上。");
        var remote = repo.Network.Remotes[remoteName]
            ?? throw new InvalidOperationException($"还没有配置远端 {remoteName}。");
        var options = new PushOptions { CredentialsProvider = BuildCredentials(login, token) };

        try
        {
            repo.Network.Push(
                remote,
                $"refs/heads/{branch.FriendlyName}:refs/heads/{branch.FriendlyName}",
                options);
        }
        catch (LibGit2SharpException error)
        {
            throw new InvalidOperationException("推送镜像失败：" + error.Message, error);
        }

        return new GitPushResult($"已推送 {branch.FriendlyName} → {remoteName}。");
    }

    private static void EnsureCleanWorktree(Repository repo)
    {
        var status = repo.RetrieveStatus(new StatusOptions
        {
            IncludeUntracked = true,
            RecurseUntrackedDirs = true,
            IncludeIgnored = false
        });

        if (status.Any())
        {
            throw new InvalidOperationException("本地还有未提交的改动，先提交或还原再更新。");
        }
    }

    /// <summary>
    /// 账号 + 令牌 → libgit2 的凭据回调。
    ///
    /// Gitee / GitHub 的 HTTPS 都接受「登录名 + 私人令牌当密码」；
    /// 登录名留空时用 git（GitHub 对 token 不校验用户名）。
    /// </summary>
    private static CredentialsHandler BuildCredentials(string login, string token)
    {
        return (url, usernameFromUrl, types) => new UsernamePasswordCredentials
        {
            Username = string.IsNullOrWhiteSpace(login) ? "git" : login,
            Password = token
        };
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
