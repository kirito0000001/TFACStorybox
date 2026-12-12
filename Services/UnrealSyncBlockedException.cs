using System;

namespace GalExcleTools.Services;

/// <summary>
/// 同步被**产品规则**拦住 —— 不是故障，是"这样配不能同步"。
///
/// 【为什么要一个专门的类型】
/// 这类情况（例如项目配了三种语言、而虚幻侧只有两个语音槽位）需要**弹窗告诉用户怎么办**，
/// 而不是当成普通异常丢进日志。上层靠类型区分：是它就弹说明框、不继续；
/// 其它异常仍然走"同步准备失败"那条通用路径。
/// </summary>
internal sealed class UnrealSyncBlockedException : Exception
{
    public UnrealSyncBlockedException(string message)
        : base(message)
    {
    }
}
