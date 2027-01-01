using System;
using System.Collections.Generic;
using System.IO;
using GalExcleTools;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>语音命令共用的作用域、JSON 基础字段与口径。</summary>
internal static class CliVoiceSupport
{
    public static VoiceLoudnessPreset Preset => VoiceLoudnessPreset.GameDialogue;

    public static CliVoiceScope LoadScope(CliInvocation invocation)
    {
        var project = CliProject.Load(invocation.RequireProject());
        var chapter = project.ResolveChapter(invocation.RequireChapter());
        var language = project.ResolveLanguage(chapter.Code, invocation.RequireLanguage());
        return new CliVoiceScope(project, chapter, language);
    }

    public static Dictionary<string, object?> BaseData(CliVoiceScope scope)
    {
        return new Dictionary<string, object?>
        {
            ["project"] = scope.Project.RootPath,
            ["projectName"] = scope.Project.Info.Name,
            ["projectCode"] = scope.Project.Info.Code,
            ["chapter"] = scope.Chapter.Code,
            ["chapterName"] = scope.Chapter.Name,
            ["language"] = scope.Language,
            ["voiceFolder"] = scope.FolderPath,
            ["voiceFolderExists"] = Directory.Exists(scope.FolderPath)
        };
    }

    public static object PresetData()
    {
        return new
        {
            Name = Preset.DisplayName,
            TargetLufs = Preset.TargetLufs,
            ToleranceLu = Preset.ToleranceLu,
            PeakCeilingDbtp = Preset.PeakCeilingDbtp,
            Summary = Preset.Summary
        };
    }
}
