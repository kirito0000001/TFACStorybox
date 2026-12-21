using System.Text.Json;
using GalExcleTools;
using GalExcleTools.Services;

// 分区一纯逻辑自测：不启动 WinUI、不接触真实工作区。
// 覆盖：发行信息选项/自定义名规整、完成度设置归一化、勾选树默认与展开、
// 损坏 JSON 备份、导出忽略规则（恢复备份 / 导入回滚目录）。
var failures = new List<string>();
var passed = 0;

void Check(bool condition, string message)
{
    if (condition)
    {
        passed++;
        return;
    }

    failures.Add(message);
}

void CheckSequence(IEnumerable<string> actual, string[] expected, string message)
{
    Check(actual.SequenceEqual(expected, StringComparer.OrdinalIgnoreCase), message);
}

// ---------- 1. 发行信息目录 ----------
Check(ProjectReleaseCatalog.FindKnownTag(" 悬疑 ") == "悬疑", "FindKnownTag should trim and match known tag.");
Check(ProjectReleaseCatalog.FindKnownLanguage("简体中文") == "简体中文", "FindKnownLanguage should match known language.");
Check(ProjectReleaseCatalog.FindKnownContentTag("不存在的标签") is null, "Unknown content tag should not resolve.");
Check(ProjectReleaseCatalog.NormalizeCustomName("Steam/Deck，掌机\n 版") == "Steam Deck 掌机 版", "Custom names should collapse separators to spaces.");
CheckSequence(
    ProjectReleaseCatalog.FormatSelected(
        ProjectReleaseCatalog.TagGroups,
        ["多结局", "视觉小说", "我的自定义"],
        ["我的自定义", "未选自定义"]),
    ["视觉小说", "多结局", "我的自定义"],
    "Selected tags should follow group order then checked custom order.");
CheckSequence(
    ProjectReleaseCatalog.FormatSelected(
        ProjectReleaseCatalog.LanguageGroups,
        ["英语", "简体中文"],
        []),
    ["简体中文", "英语"],
    "Selected languages should follow group order.");

// ---------- 2. 完成度设置归一化 ----------
var defaults = new ProjectCompletionSettings().Normalize();
Check(defaults.Kind == ProjectCompletionKinds.Finite, "Default completion kind should be finite.");
Check(defaults.Source == ProjectCompletionSources.Auto, "Default completion source should be auto.");
Check(defaults.CurrentState == ProjectCurrentStates.Production, "Default current state should be production.");
Check(!defaults.Targets.HasAnyTarget, "Default targets should be empty.");

var settings = new ProjectCompletionSettings
{
    Kind = "unexpected",
    Source = "unexpected",
    CurrentState = "规划",
    ManualPercent = 150,
    Targets = new ProjectCompletionTargets
    {
        WordCount = 0,
        VoicePercent = 200,
        LocalizationCount = -3,
        BackgroundCount = 5
    },
    StageTargets = new Dictionary<string, ProjectCompletionTargets>
    {
        ["a"] = new() { WordCount = 10 },
        ["b"] = new() { WordCount = 0 }
    },
    StageManualPercents = new Dictionary<string, int>
    {
        ["a"] = 120
    }
};
var normalized = settings.Normalize();
Check(normalized.Kind == ProjectCompletionKinds.Finite, "Unknown kind should fall back to finite.");
Check(normalized.Source == ProjectCompletionSources.Auto, "Unknown source should fall back to auto.");
Check(normalized.CurrentState == ProjectCurrentStates.Planning, "Chinese state alias should normalize to planning.");
Check(normalized.ManualPercent == 100, "Manual percent should be clamped to 100.");
Check(normalized.Targets.WordCount is null, "Zero target should normalize to null.");
Check(normalized.Targets.VoicePercent == 100, "Voice percent target should be clamped to 100.");
Check(normalized.Targets.LocalizationCount is null, "Negative target should normalize to null.");
Check(normalized.Targets.BackgroundCount == 5, "Positive target should be kept.");
Check(normalized.StageTargets.Count == 1 && normalized.StageTargets.ContainsKey("a"), "Stage targets without any positive target should be dropped.");
Check(normalized.StageManualPercents["a"] == 100, "Stage manual percent should be clamped to 100.");

Check(new ProjectCompletionEvaluation([], 66.5).RoundedAutoPercent == 67, "RoundedAutoPercent should round half away from zero.");
Check(ProjectCompletionEvaluation.Empty.RoundedAutoPercent is null, "Empty evaluation should have no rounded auto percent.");

// ---------- 3. 勾选树状态与展开 ----------
var root = new PackageNode { Key = "root", Title = "项目包" };
var project = new PackageNode
{
    Key = "project",
    Title = "项目数据",
    OwnPaths = ["Chapters", "Tools"],
    DefaultChecked = true
};
var assets = new PackageNode { Key = "assets", Title = "素材", DefaultChecked = true };
var backgrounds = new PackageNode
{
    Key = "assets.背景图",
    Title = "背景图",
    OwnPaths = ["Assets/背景图"],
    DefaultChecked = true
};
var voice = new PackageNode
{
    Key = "voice",
    Title = "语音",
    OwnPaths = ["Voice"],
    DefaultChecked = true
};
assets.Children.Add(backgrounds);
assets.Children.Add(voice);
root.Children.Add(project);
root.Children.Add(assets);
var tree = new PackageTree(root);
var selection = new PackageSelectionState(tree);
selection.ResetToDefault();
CheckSequence(selection.ExpandPaths(), ["Chapters", "Tools", "Assets/背景图", "Voice"], "Default selection should expand project data, assets and voice.");
CheckSequence(selection.CheckedKeys(), ["project", "assets"], "Checked keys should normalize a fully checked parent to the parent key.");
selection.SetChecked(backgrounds, false);
Check(selection.StateOf(assets) == PackageNodeState.Indeterminate, "Unchecking one child should leave assets indeterminate.");
CheckSequence(selection.ExpandPaths(), ["Chapters", "Tools", "Voice"], "Half-checked assets must not include assets' own paths.");

// ---------- 4. 损坏 JSON 备份 ----------
var tempRoot = Path.Combine(Path.GetTempPath(), "GalExcleToolsLogicSelfTest", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(tempRoot, "Tools"));
try
{
    var missing = ProjectDataRecoveryService.ReadJson<ProjectReleaseDocument>(
        Path.Combine(tempRoot, "Tools", "missing.json"),
        ProjectDataRecoveryService.GetRecoveryFolderPath(tempRoot),
        "测试数据");
    Check(missing.Value is null && missing.Warning is null, "Missing JSON should return (null, null) without warning.");

    var validPath = Path.Combine(tempRoot, "Tools", "valid.json");
    File.WriteAllText(validPath, JsonSerializer.Serialize(new ProjectReleaseDocument { Tags = ["视觉小说"] }));
    var valid = ProjectDataRecoveryService.ReadJson<ProjectReleaseDocument>(
        validPath,
        ProjectDataRecoveryService.GetRecoveryFolderPath(tempRoot),
        "测试数据",
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    Check(valid.Value?.Tags.SequenceEqual(["视觉小说"]) == true && valid.Warning is null, "Valid JSON should parse without warning.");

    var corruptPath = Path.Combine(tempRoot, "Tools", "corrupt.json");
    File.WriteAllText(corruptPath, "{ not valid json");
    var corrupt = ProjectDataRecoveryService.ReadJson<ProjectReleaseDocument>(
        corruptPath,
        ProjectDataRecoveryService.GetRecoveryFolderPath(tempRoot),
        "测试数据");
    Check(corrupt.Value is null && corrupt.Warning is not null && corrupt.Warning.Contains("RecoveryBackups"), "Corrupt JSON should return a backup warning.");
    var recoveryFolder = ProjectDataRecoveryService.GetRecoveryFolderPath(tempRoot);
    var backups = Directory.Exists(recoveryFolder) ? Directory.GetFiles(recoveryFolder) : [];
    Check(backups.Length == 1, "Corrupt JSON should create exactly one recovery backup.");
    Check(backups.Length == 1 && File.ReadAllText(backups[0]) == "{ not valid json", "Recovery backup should preserve original bytes.");

    var repeat = ProjectDataRecoveryService.ReadJson<ProjectReleaseDocument>(
        corruptPath,
        recoveryFolder,
        "测试数据");
    var backupsAfterRepeat = Directory.GetFiles(recoveryFolder);
    Check(repeat.Warning is not null && backupsAfterRepeat.Length == 1, "Reading the same corrupt version again should not create duplicate backups.");
}
finally
{
    try
    {
        if (Directory.Exists(tempRoot))
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
    catch
    {
        // 测试临时目录清理失败不影响断言结果。
    }
}

// ---------- 5. 导出忽略规则 ----------
Check(ExportIgnoreRules.ShouldSkipLocalArtifact("Tools/RecoveryBackups/project.meta.json.corrupt-20261221-000000.bak"), "RecoveryBackups must not be exported.");
Check(ExportIgnoreRules.ShouldSkipLocalArtifact(".galexcle-import-rollback-abc123/overwritten/1"), "Import rollback folder must not be exported.");
Check(ExportIgnoreRules.ShouldSkipLocalArtifact("Tools/project.release.json") == false, "Project release data must stay exportable.");
Check(ExportIgnoreRules.ShouldSkipLocalArtifact("Tools/story.voice-map.json") == false, "The real voice map must stay exportable.");
Check(ExportIgnoreRules.ShouldSkipLocalArtifact("Tools/story.voice-map.20261221.json"), "Voice map migration backups must be skipped.");

if (failures.Count > 0)
{
    Console.Error.WriteLine($"Logic self-test FAILED: {failures.Count} failure(s), {passed} passed.");
    foreach (var failure in failures)
    {
        Console.Error.WriteLine("  - " + failure);
    }

    return 1;
}

Console.WriteLine($"Logic self-test passed: {passed} assertions.");
return 0;
