using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace GalExcleTools.Services;

/// <summary>
/// 把变量的值拼成 **UE 的导出文本**（`FBPVariableDescription::DefaultValue` 那种形态）。
///
/// 【为什么单独抽出来】
/// 这是整条变量写入链里最容易写错、又最难在出错时看出来的地方 ——
/// 拼错了不会报错，只会静默地写进去一个 Unreal 解析不出东西的字符串。
/// 所以格式集中在这里，一处改、一处看。
///
/// 【格式依据】
/// 按 UE 对该属性类型的 DefaultValue 导出形态输出，而不是任意一种 ImportText 认得的写法：
/// 软引用数组元素是带引号的对象路径；硬引用数组元素是带双引号的 `类路径'对象路径'`。
/// 这样写进引擎的值与引擎回读出的文本一致，落盘校验才不会把规范化差异当成失败。
/// </summary>
internal static class UnrealVariableExportText
{
    /// <summary>软引用数组：<c>("/Game/.../A.A","/Game/.../B.B")</c>。</summary>
    /// <remarks>
    /// 空数组拼成 `()` 而不是空串 —— `FArrayProperty` 自己导出的空数组就是 `()`，
    /// 空串会让导入方以为"这个字段没给"，从而保留旧值。
    /// </remarks>
    public static string BuildSoftReferenceArray(IReadOnlyList<string> objectPaths) =>
        BuildArray(objectPaths, path => $"\"{path}\"");

    /// <summary>硬引用数组：<c>("/Script/MediaAssets.FileMediaSource'/Game/.../A.A'",...)</c>。</summary>
    public static string BuildHardReferenceArray(string classPath, IReadOnlyList<string> objectPaths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(classPath);
        return BuildArray(objectPaths, path => $"\"{classPath}'{path}'\"");
    }

    private static string BuildArray(IReadOnlyList<string> objectPaths, Func<string, string> format)
    {
        ArgumentNullException.ThrowIfNull(objectPaths);
        ArgumentNullException.ThrowIfNull(format);
        if (objectPaths.Count == 0)
        {
            return "()";
        }

        var builder = new StringBuilder(objectPaths.Sum(path => path.Length + 4) + 2);
        builder.Append('(');
        for (var index = 0; index < objectPaths.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append(format(objectPaths[index]));
        }

        builder.Append(')');
        return builder.ToString();
    }

    /// <summary>
    /// 浮点数组：`(0.0,0.0,0.0)`。
    /// </summary>
    /// <remarks>
    /// 每个元素写成 `0.0` 而不是 `0`，是为了跟 `FFloatProperty` 自己的导出形态一致
    /// （它走 <c>FString::SanitizeFloat</c>，整数也带小数点）。
    /// 两种写法导入端都认（`FCString::Atof`），但保持同形少一类"为什么这里不一样"的疑问。
    /// </remarks>
    public static string BuildFloatArray(IReadOnlyList<float> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return "()";
        }

        var builder = new StringBuilder(values.Count * 4 + 2);
        builder.Append('(');
        for (var index = 0; index < values.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append(values[index].ToString("0.0###", CultureInfo.InvariantCulture));
        }

        builder.Append(')');
        return builder.ToString();
    }

    // BuildZeroFloatArray 已删除：BGMapsLoopStart 现在走变量计划里的 FloatList
    // （UnrealSyncVariablePlan 用 Enumerable.Repeat(0f, count) 生成 Numbers），
    // 这条"导出文本形态"的旧助手没有任何调用点。

}
