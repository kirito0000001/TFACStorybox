// <updatekit file="KitInfo.cs" kit="1.0.0" origin="AxTools\Tools\UpdateKit" />
using System;

namespace AxTools.UpdateKit;

/// <summary>
/// 组件的身份与同步标记。
///
/// ★ 每个项目里都**自带一份** UpdateKit（不引用外部依赖，用户不用装任何东西），
///   真源只有一处：<c>AxTools\Tools\UpdateKit</c>。
///
/// 改组件的规矩：
///   ① 只改真源，别在副本里手改 —— 手改的地方迟早会在下一次同步里被抹掉；
///   ② 改完跑 <c>AxTools\Scripts\UpdateKit\Sync-UpdateKit.ps1 -Apply</c> 复制到各仓库；
///   ③ 不确定哪份旧了就跑 <c>-Verify</c>，它逐文件比哈希并打印 kit 版本；
///   ④ 每个源文件首行的 <c>&lt;updatekit ... /&gt;</c> 标记是真源凭证：副本里哪个文件少了或改了这行，
///      一眼就能看出来（Sync 也会把它当成"漂移"报出来）。
/// </summary>
public static class KitInfo
{
    /// <summary>组件版本。改组件必改这里 —— 副本靠它判断自己是不是旧版。</summary>
    public const string KitVersion = "1.0.0";

    /// <summary>真源位置（相对 AxTools 仓库根）。</summary>
    public const string OriginRelativePath = @"Tools\UpdateKit";

    /// <summary>同步元数据文件名（各副本根目录下，由 Sync 脚本生成）。</summary>
    public const string ManifestFileName = "updatekit-manifest.json";

    /// <summary>各消费方仓库里副本所在的目录名（与工具工程同级）。</summary>
    public const string VendoredFolderName = "UpdateKit";

    /// <summary>把版本号拼成一句能直接写进日志的话。</summary>
    public static string Describe() => $"UpdateKit {KitVersion}";
}
