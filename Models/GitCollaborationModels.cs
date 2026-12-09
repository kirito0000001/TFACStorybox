using System;

namespace GalExcleTools;

/// <summary>
/// 本机 git 仓库的只读快照（协作页首屏用）。
///
/// 【为什么是 record】它只是一次探测的结果，没有行为、也不需要通知；
/// 协作页每次进来重新探一次，探到什么都直接换掉，不做增量状态。
///
/// 【为什么允许一半是空】仓库可能是半坏的：有 .git 但没有 HEAD、
/// 有 HEAD 但 ref 还没落地。那时照样要能进页面，只是对应行显示「—」，
/// 而不是整页报错。
/// </summary>
internal sealed record GitRepositorySnapshot(
    bool IsRepository,
    string? BranchName,
    string? HeadCommit,
    string? RemoteUrl,
    string? GitDirectory)
{
    /// <summary>
    /// 还没接入版本库（也用于探测失败）。
    ///
    /// 探测失败按「没有仓库」显示是有意的：这里只读，失败说明文件读不动，
    /// 这时候编一个「已初始化」出来只会让人以为能提交。
    /// </summary>
    public static readonly GitRepositorySnapshot NotInitialized =
        new(false, null, null, null, null);

    /// <summary>提交号前 7 位，和 git 客户端的习惯一致。</summary>
    public string ShortCommit => string.IsNullOrWhiteSpace(HeadCommit)
        ? string.Empty
        : HeadCommit[..Math.Min(7, HeadCommit.Length)];
}
