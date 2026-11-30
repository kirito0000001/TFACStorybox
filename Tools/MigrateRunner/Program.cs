// 一次性迁移执行器（施工计划第 8 步）。
//
// 【为什么是一个临时程序而不是 UI 按钮】
// 用户 2026-11-30 定：「你手动迁移和确认」。迁移只做一次，
// 做成 UI 按钮反而要长期维护一个可能被误点的破坏性入口。
// 用控制台跑、逐项打印、人工确认，最直接也最安全。
//
// 【用法】
//   dotnet run --project Tools/MigrateRunner -c Release -- <工作区根>
//
// 【安全】它**绝不删旧素材库目录**，只复制 + 校验 + 写 meta。
// 删旧目录由人确认后手动做。
//
// 本文件不属于主工程（不在 GalExcleTools.csproj 里），
// 单独一个 csproj，跑完即可删。

using GalExcleTools.Services;

var workspaceRoot = args.Length > 0 ? args[0] : @"G:\NewData\GalExcelProject";

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine($"工作区：{workspaceRoot}");
Console.WriteLine();

var projectFolders = Directory
    .EnumerateDirectories(workspaceRoot)
    .Where(path => File.Exists(Path.Combine(path, "Tools", "project.meta.json")))
    .ToList();

if (projectFolders.Count == 0)
{
    Console.WriteLine("没找到任何项目（需要 Tools/project.meta.json）。");
    return 1;
}

var service = new ProjectSelfContainedMigrationService();
var failures = 0;

foreach (var projectPath in projectFolders)
{
    Console.WriteLine(new string('=', 70));
    Console.WriteLine($"项目：{Path.GetFileName(projectPath)}");

    // 找它关联的素材库：读 meta 里的 AssetLibraryFolderName。
    string? assetLibraryPath = null;
    var metaPath = Path.Combine(projectPath, "Tools", "project.meta.json");
    using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(metaPath)))
    {
        if (doc.RootElement.TryGetProperty("AssetLibraryFolderName", out var name) &&
            name.GetString() is { Length: > 0 } folderName)
        {
            var candidate = Path.Combine(workspaceRoot, "素材库-" + folderName);
            if (Directory.Exists(candidate))
            {
                assetLibraryPath = candidate;
            }
        }
    }

    Console.WriteLine($"素材库：{(assetLibraryPath is null ? "（无）" : Path.GetFileName(assetLibraryPath))}");

    var lastStage = (ProjectMigrationStage?)null;
    var progress = new Progress<ProjectMigrationProgress>(p =>
    {
        if (lastStage != p.Stage)
        {
            Console.WriteLine($"[{p.Stage}] {p.Message}");
            lastStage = p.Stage;
        }
    });

    try
    {
        var result = service.Migrate(projectPath, assetLibraryPath, workspaceRoot, progress);
        Console.WriteLine();
        Console.WriteLine($"完成：{result.Summary}");
        foreach (var deleted in result.DeletedPaths)
        {
            Console.WriteLine($"  已清理：{deleted}");
        }
    }
    catch (Exception error)
    {
        failures++;
        Console.WriteLine();
        Console.WriteLine($"失败：{error.Message}");
    }

    Console.WriteLine();
}

Console.WriteLine(new string('=', 70));
Console.WriteLine(failures == 0
    ? "全部迁移完成。旧素材库目录**没有删除**，确认无误后再手动删。"
    : $"{failures} 个项目迁移失败，旧目录均已保留。");

return failures == 0 ? 0 : 1;
