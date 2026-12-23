using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services;

internal sealed class ProjectWorkspaceService
{
    // 项目文件夹**不再加前缀**（2026-11-30）。
    //
    // 原来是「项目-xxx」配「素材库-yyy」成对出现，前缀用来区分这两类目录。
    // 项目自包含改造之后素材库这个实体没有了，前缀也就没有对照物，
    // 只剩一层噪音 —— 文件夹名直接用项目名。
    //
    // 老工作区里叫「项目-xxx」的目录**照样能用**：项目是按
    // `Tools/project.meta.json` 认的，跟目录名无关。
    private const string ProjectFolderPrefix = "";
    private const string AssetLibraryFolderPrefix = "素材库-";
    private const string ToolsFolderName = "Tools";
    // 分类文件夹名（背景图 / 道具图片 / 立绘 …）不在这里各留一份常量：
    // 唯一清单是 WorkspacePathUtility.AssetLibraryCategoryFolderNames，
    // 建目录照着它、同步读目录也照着它 —— 两边各写一份就会漂（2026-10-16 道具图片那件事）。
    private const string ProjectMetaFileName = "project.meta.json";
    private const string AssetLibraryMetaFileName = "asset-library.meta.json";
    private const string ChapterMetaFileName = "chapter.meta.json";
    private const string ChapterCoverBaseName = "cover";
    private const string ChaptersFolderName = "Chapters";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public List<ProjectInfo> GetProjects(string projectRootPath)
    {
        if (!Directory.Exists(projectRootPath))
        {
            return [];
        }

        return Directory
            .EnumerateDirectories(projectRootPath)
            .Where(path => File.Exists(Path.Combine(path, ToolsFolderName, ProjectMetaFileName)))
            .Select(ReadProjectInfo)
            .OrderByDescending(project => LastActivityAt(project))
            .ToList();
    }

    public List<AssetLibraryInfo> GetAssetLibraries(string projectRootPath)
    {
        if (!Directory.Exists(projectRootPath))
        {
            return [];
        }

        return Directory
            .EnumerateDirectories(projectRootPath)
            .Where(path => File.Exists(Path.Combine(path, ToolsFolderName, AssetLibraryMetaFileName)))
            .Select(ReadAssetLibraryInfo)
            .OrderByDescending(library => library.LastEditedAt)
            .ToList();
    }

    public ProjectInfo ReadProjectInfo(string projectPath)
    {
        var projectName = Path.GetFileName(projectPath);
        var toolsPath = Path.Combine(projectPath, ToolsFolderName);
        var metaPath = Path.Combine(toolsPath, ProjectMetaFileName);
        var metaRead = ProjectDataRecoveryService.ReadJson<ProjectMeta>(
            metaPath,
            ProjectDataRecoveryService.GetRecoveryFolderPath(projectPath),
            "项目 meta");
        if (metaRead.Warning is not null)
        {
            ToolboxLog.Warn(metaRead.Warning);
        }

        var meta = metaRead.Value ?? new ProjectMeta();
        var thumbnailPath = ResolveProjectImagePath(projectPath, meta.ThumbnailFileName);

        return new ProjectInfo(
            string.IsNullOrWhiteSpace(meta.ProjectName) ? projectName : meta.ProjectName,
            string.IsNullOrWhiteSpace(meta.ProjectCode) ? Path.GetFileName(projectPath) : meta.ProjectCode,
            Path.GetFileName(projectPath),
            projectPath,
            thumbnailPath,
            string.IsNullOrWhiteSpace(meta.AssetLibraryName) ? "未关联素材库" : meta.AssetLibraryName,
            meta.AssetLibraryFolderName,
            meta.LastEditedAt == default ? Directory.GetLastWriteTime(projectPath) : meta.LastEditedAt)
        {
            IconPath = ResolveProjectImagePath(projectPath, meta.IconFileName),
            Intro = meta.Intro,
            Credits = meta.Credits,
            Platform = meta.Platform,
            Completion = (meta.Completion ?? new ProjectCompletionSettings()).Normalize(),
            LastOpenedAt = meta.LastOpenedAt,
            MetaLoadWarning = metaRead.Warning
        };
    }

    private static DateTime LastActivityAt(ProjectInfo project)
    {
        var opened = project.LastOpenedAt ?? DateTime.MinValue;
        return opened > project.LastEditedAt ? opened : project.LastEditedAt;
    }

    /// <summary>
    /// 更换项目图片：<paramref name="isIcon"/> 为 true 换 ICON，否则换头图（大版图）。
    ///
    /// 【为什么要分开存文件名】两张图用途不同：
    /// 头图是详情页左边的大版图，ICON 是列表/标题用的小方图。
    /// 共用一个 <c>thumbnail</c> 文件名会互相覆盖。
    /// </summary>
    public ProjectInfo UpdateProjectImage(ProjectInfo project, string sourcePath, bool isIcon)
    {
        var fileName = CopyImageToProjectIcons(project, sourcePath, isIcon ? "icon" : "thumbnail");
        WriteProjectMeta(project.Path, meta =>
        {
            if (isIcon)
            {
                meta.IconFileName = fileName;
            }
            else
            {
                meta.ThumbnailFileName = fileName;
            }

            meta.LastEditedAt = DateTime.Now;
        });

        return ReadProjectInfo(project.Path);
    }

    /// <summary>改项目介绍 / 制作人员 / 平台（长文本）。空串按"清空"处理。</summary>
    public ProjectInfo UpdateProjectTexts(ProjectInfo project, string? intro, string? credits, string? platform)
    {
        WriteProjectMeta(project.Path, meta =>
        {
            meta.Intro = string.IsNullOrWhiteSpace(intro) ? null : intro.Trim();
            meta.Credits = string.IsNullOrWhiteSpace(credits) ? null : credits.Trim();
            meta.Platform = string.IsNullOrWhiteSpace(platform) ? null : platform.Trim();
            meta.LastEditedAt = DateTime.Now;
        });

        return ReadProjectInfo(project.Path);
    }

    /// <summary>保存项目平台（按“Windows / Android”形式写入 meta）。返回重读后的项目。</summary>
    public ProjectInfo UpdateProjectPlatform(ProjectInfo project, string? platform)
    {
        WriteProjectMeta(project.Path, meta =>
        {
            meta.Platform = string.IsNullOrWhiteSpace(platform) ? null : platform.Trim();
            meta.LastEditedAt = DateTime.Now;
        });

        return ReadProjectInfo(project.Path);
    }

    /// <summary>保存项目完成度设置（形态 / 来源 / 手动值 / 阶段 / 备注）。返回重读后的项目。</summary>
    public ProjectInfo UpdateProjectCompletion(ProjectInfo project, ProjectCompletionSettings settings)
    {
        WriteProjectMeta(project.Path, meta =>
        {
            meta.Completion = settings.Normalize();
            meta.LastEditedAt = DateTime.Now;
        });

        return ReadProjectInfo(project.Path);
    }

    public AssetLibraryInfo ReadAssetLibraryInfo(string assetLibraryPath)
    {
        var libraryName = Path.GetFileName(assetLibraryPath);
        var toolsPath = Path.Combine(assetLibraryPath, ToolsFolderName);
        var metaPath = Path.Combine(toolsPath, AssetLibraryMetaFileName);
        var meta = ReadJson<AssetLibraryMeta>(metaPath) ?? new AssetLibraryMeta();
        var thumbnailPath = ResolveThumbnailPath(toolsPath, meta.ThumbnailFileName);

        return new AssetLibraryInfo(
            string.IsNullOrWhiteSpace(meta.AssetLibraryName) ? libraryName : meta.AssetLibraryName,
            Path.GetFileName(assetLibraryPath),
            assetLibraryPath,
            thumbnailPath,
            meta.IsPortraitPreviewEnabled,
            meta.LastEditedAt == default ? Directory.GetLastWriteTime(assetLibraryPath) : meta.LastEditedAt);
    }

    /// <summary>
    /// 找项目关联的素材库，并**给它打上归属项目**。
    ///
    /// 【为什么在这里打标】项目自包含改造（第 3 步）之后，素材实际住在
    /// <c>&lt;项目&gt;/Assets/&lt;分类&gt;</c>，而素材库那套 getter 还是以
    /// <see cref="AssetLibraryInfo"/> 为入口。把项目路径挂在对象上，
    /// 让 getter 自己决定走新结构还是老结构 —— 调用点一个都不用改。
    ///
    /// 这里**同时支持两种布局**：
    ///   · 已迁移：项目里已经有 <c>Assets/</c>，直接用项目路径；
    ///   · 未迁移：项目里没有 <c>Assets/</c>，返回的库不带项目路径，
    ///     getter 自动回退到老的「素材库目录」行为。
    ///
    /// 这一步不搬任何文件（施工计划第 3 步），迁移留给第 8 步。
    /// </summary>
    /// <summary>
    /// 找项目关联的素材库。
    ///
    /// 【新结构优先】项目自包含之后，素材就在 <c>&lt;项目&gt;/Assets</c> 里，
    /// **不再有外部素材库目录**。这时候直接从项目合成一个
    /// <see cref="AssetLibraryInfo"/> 返回 —— 否则一旦删掉老素材库目录，
    /// 这里返回 null，整个素材页会变空（素材明明还在项目里）。
    ///
    /// 【老结构回退】项目里没有 <c>Assets/</c> 时，照旧去工作区找素材库目录。
    /// 这一步不搬任何文件（施工计划第 3 步），迁移留给第 8 步。
    /// </summary>
    public AssetLibraryInfo? ResolveProjectAssetLibrary(string projectRootPath, ProjectInfo project)
    {
        // 新结构：项目里已经有 Assets/ → 素材归项目，不需要外部库。
        if (Directory.Exists(WorkspacePathUtility.GetProjectAssetsFolderPath(project)))
        {
            return BuildSelfContainedAssetLibrary(project);
        }

        var library = GetAssetLibraries(projectRootPath)
            .FirstOrDefault(library =>
                string.Equals(library.FolderName, project.AssetLibraryFolderName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(library.Name, project.AssetLibraryName, StringComparison.OrdinalIgnoreCase));

        return library is null ? null : AttachProjectScope(library, project);
    }

    /// <summary>
    /// 从项目本身合成一个 <see cref="AssetLibraryInfo"/>（项目自包含结构）。
    ///
    /// 「素材库」这个概念在新结构里只剩一层外壳：素材页仍然以
    /// <see cref="AssetLibraryInfo"/> 为入口，所以给一个路径指向项目的实例。
    /// 各分类 getter 会认 <see cref="AssetLibraryInfo.ProjectPath"/>，
    /// 走 <c>&lt;项目&gt;/Assets/&lt;分类&gt;</c>。
    /// </summary>
    public static AssetLibraryInfo BuildSelfContainedAssetLibrary(ProjectInfo project)
    {
        var toolsPath = Path.Combine(project.Path, ToolsFolderName);
        var meta = ReadJson<ProjectMeta>(Path.Combine(toolsPath, ProjectMetaFileName)) ?? new ProjectMeta();
        var thumbnailPath = ResolveProjectImagePath(project.Path, meta.ThumbnailFileName);

        return new AssetLibraryInfo(
            // 展示名沿用项目名：新结构下没有独立的库名了。
            Name: project.Name,
            FolderName: Path.GetFileName(project.Path),
            Path: project.Path,
            ThumbnailPath: thumbnailPath,
            IsPortraitPreviewEnabled: meta.IsPortraitPreviewEnabled,
            LastEditedAt: project.LastEditedAt)
        {
            ProjectPath = project.Path
        };
    }

    /// <summary>
    /// 给素材库打上归属项目 —— **只在项目已经迁到新结构时才打**。
    ///
    /// 判据是「项目里有没有 <c>Assets/</c>」：这个目录只由迁移动作创建（第 8 步），
    /// 所以它存在 = 已迁移。这样第 3 步上线后，老工作区行为完全不变。
    /// </summary>
    public static AssetLibraryInfo AttachProjectScope(AssetLibraryInfo library, ProjectInfo project)
    {
        if (library.IsProjectScoped)
        {
            return library;
        }

        var assetsFolderPath = WorkspacePathUtility.GetProjectAssetsFolderPath(project);
        return Directory.Exists(assetsFolderPath)
            ? library with { ProjectPath = project.Path }
            : library;
    }

    public ChapterInfo ReadChapterInfo(string chapterPath)
    {
        return ReadChapterInfo(chapterPath, null);
    }

    public ChapterInfo ReadChapterInfo(string chapterPath, string? projectCode)
    {
        var metaPath = Path.Combine(chapterPath, ChapterMetaFileName);
        var meta = ReadJson<ChapterMeta>(metaPath) ?? new ChapterMeta();
        var fallbackCode = Path.GetFileName(chapterPath);
        var chapter = new ChapterInfo(
            string.IsNullOrWhiteSpace(meta.ChapterName) ? fallbackCode : meta.ChapterName,
            string.IsNullOrWhiteSpace(meta.ChapterCode) ? fallbackCode : meta.ChapterCode,
            string.IsNullOrWhiteSpace(meta.ChapterType) ? ChapterKind.MainThread : meta.ChapterType,
            chapterPath,
            meta.LastEditedAt == default ? Directory.GetLastWriteTime(chapterPath) : meta.LastEditedAt,
            Math.Max(0, meta.LastEditedRowIndex))
        {
            CoverPath = ResolveChapterCoverPath(chapterPath, meta.CoverFileName),
            CustomCode = meta.CustomCode
        };

        // 旧 meta 没记住自定义代号、但代号里还带着时，从代号里补出来；
        // 代号弹窗关掉自定义代号后 meta 会保留原值，这里就不会丢。
        if (string.IsNullOrWhiteSpace(chapter.CustomCode) &&
            !string.IsNullOrWhiteSpace(projectCode) &&
            ChapterCodeService.TryParse(chapter, projectCode, out var parts))
        {
            chapter = chapter with { CustomCode = parts.CustomCode };
        }

        return chapter;
    }

    /// <summary>读项目全部章节；统一按顺序号（主线整数 / 非主线小数）升序返回。</summary>
    public List<ChapterInfo> GetChapters(ProjectInfo project)
    {
        var chaptersFolderPath = WorkspacePathUtility.GetChaptersFolderPath(project);
        if (!Directory.Exists(chaptersFolderPath))
        {
            return [];
        }

        var chapters = Directory
            .EnumerateDirectories(chaptersFolderPath)
            .Select(path => ReadChapterInfo(path, project.Code))
            .ToList();
        chapters.Sort((left, right) => ChapterCodeService.Compare(left, right, project.Code));
        return chapters;
    }

    public ChapterInfo CreateChapter(ProjectInfo project, ChapterEditorInput input)
    {
        var chapterFolderName = TextUtility.SanitizeCharacterFolderName(input.Code);
        var chapterPath = Path.Combine(WorkspacePathUtility.GetChaptersFolderPath(project), chapterFolderName);
        if (Directory.Exists(chapterPath))
        {
            throw new IOException($"同名英文代号已存在：{input.Code}");
        }

        Directory.CreateDirectory(chapterPath);
        WriteChapterMeta(chapterPath, input);
        return ReadChapterInfo(chapterPath, project.Code);
    }

    public ChapterInfo UpdateChapter(ProjectInfo project, ChapterInfo chapter, ChapterEditorInput input)
    {
        var targetPath = Path.Combine(WorkspacePathUtility.GetChaptersFolderPath(project), TextUtility.SanitizeCharacterFolderName(input.Code));
        if (!FileSystemUtility.PathsEqual(chapter.Path, targetPath) && Directory.Exists(targetPath))
        {
            throw new IOException($"同名英文代号已存在：{input.Code}");
        }

        if (!FileSystemUtility.PathsEqual(chapter.Path, targetPath))
        {
            Directory.Move(chapter.Path, targetPath);
        }

        WriteChapterMeta(targetPath, input);
        return ReadChapterInfo(targetPath, project.Code);
    }

    /// <summary>只改章节显示名称；不碰代号、类型和文件夹。</summary>
    public ChapterInfo UpdateChapterName(ChapterInfo chapter, string name)
    {
        WriteChapterMeta(chapter.Path, meta =>
        {
            meta.ChapterName = name;
            meta.LastEditedAt = DateTime.Now;
        });
        return ReadChapterInfo(chapter.Path);
    }

    /// <summary>只更新“记住的自定义代号”，不碰代号和文件夹。</summary>
    public ChapterInfo UpdateChapterCustomCodeMemory(ChapterInfo chapter, string? customCode)
    {
        WriteChapterMeta(chapter.Path, meta =>
        {
            meta.CustomCode = string.IsNullOrWhiteSpace(customCode) ? null : customCode.Trim();
        });
        return ReadChapterInfo(chapter.Path);
    }

    /// <summary>
    /// 设置 / 更换 / 清除章节海报封面。传 null 或空串 = 清除。
    ///
    /// 封面复制进章节文件夹（固定名 cover + 原扩展名），不依赖原始图片以后还在；
    /// 换格式时把上一份旧文件清掉。只动封面字段，不碰 LastEditedAt（它记的是剧情编辑）。
    /// </summary>
    public ChapterInfo UpdateChapterCover(ChapterInfo chapter, string? sourcePath)
    {
        var metaPath = Path.Combine(chapter.Path, ChapterMetaFileName);
        var oldFileName = (ReadJson<ChapterMeta>(metaPath) ?? new ChapterMeta()).CoverFileName;
        string? newFileName = null;

        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException("章节海报封面文件不存在。", sourcePath);
            }

            newFileName = $"{ChapterCoverBaseName}{Path.GetExtension(sourcePath)}";
            var targetPath = Path.Combine(chapter.Path, newFileName);
            if (!FileSystemUtility.PathsEqual(sourcePath, targetPath))
            {
                File.Copy(sourcePath, targetPath, overwrite: true);
            }
        }

        WriteChapterMeta(chapter.Path, meta => meta.CoverFileName = newFileName);

        if (!string.IsNullOrWhiteSpace(oldFileName) &&
            !string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
        {
            DeleteChapterCoverFile(chapter.Path, oldFileName);
        }

        return ReadChapterInfo(chapter.Path);
    }

    public ChapterInfo CreateImportedChapter(ProjectInfo project, ChapterEditorInput input)
    {
        return CreateChapter(project, input);
    }

    public void DeleteChapter(ChapterInfo chapter)
    {
        RecycleBinUtility.DeleteDirectory(chapter.Path);
    }

    public int UpdateChapterProjectCodePrefix(string projectPath, string oldProjectCode, string newProjectCode)
    {
        var project = ReadProjectInfo(projectPath);
        var chaptersFolderPath = WorkspacePathUtility.GetChaptersFolderPath(project);
        if (!Directory.Exists(chaptersFolderPath))
        {
            return 0;
        }

        var renamePlans = GetChapters(project)
            .Select(chapter =>
            {
                var newCode = ReplaceChapterProjectCode(chapter.Code, oldProjectCode, newProjectCode);
                var newPath = Path.Combine(chaptersFolderPath, TextUtility.SanitizeCharacterFolderName(newCode));
                return new ChapterRenamePlan(chapter, newCode, newPath);
            })
            .Where(plan => !string.Equals(plan.Chapter.Code, plan.NewCode, StringComparison.Ordinal) ||
                !FileSystemUtility.PathsEqual(plan.Chapter.Path, plan.NewPath))
            .ToList();

        var duplicateTarget = renamePlans
            .GroupBy(plan => plan.NewPath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateTarget is not null)
        {
            throw new InvalidOperationException($"章节代号同步后出现重复目录：{Path.GetFileName(duplicateTarget.Key)}");
        }

        foreach (var plan in renamePlans)
        {
            if (!FileSystemUtility.PathsEqual(plan.Chapter.Path, plan.NewPath) && Directory.Exists(plan.NewPath))
            {
                throw new InvalidOperationException($"章节代号同步目标已存在：{Path.GetFileName(plan.NewPath)}");
            }
        }

        foreach (var plan in renamePlans)
        {
            if (!FileSystemUtility.PathsEqual(plan.Chapter.Path, plan.NewPath))
            {
                Directory.Move(plan.Chapter.Path, plan.NewPath);
            }

            WriteChapterInfo(
                plan.NewPath,
                new ChapterEditorInput(plan.Chapter.Name, plan.NewCode, plan.Chapter.Type, plan.Chapter.CustomCode));
        }

        return renamePlans.Count;
    }

    public void WriteChapterInfo(string chapterPath, ChapterEditorInput input)
    {
        Directory.CreateDirectory(chapterPath);
        WriteChapterMeta(chapterPath, input);
    }

    public void SaveChapterProgress(ChapterInfo chapter, int rowIndex)
    {
        WriteChapterMeta(chapter.Path, meta =>
        {
            meta.ChapterName = string.IsNullOrWhiteSpace(meta.ChapterName) ? chapter.Name : meta.ChapterName;
            meta.ChapterCode = string.IsNullOrWhiteSpace(meta.ChapterCode) ? chapter.Code : meta.ChapterCode;
            meta.ChapterType = string.IsNullOrWhiteSpace(meta.ChapterType) ? chapter.Type : meta.ChapterType;
            meta.LastEditedAt = DateTime.Now;
            meta.LastEditedRowIndex = Math.Max(0, rowIndex);
        });
    }

    /// <summary>
    /// 建一个**空的自包含项目**（2026-12-09 起「新建/导入项目」卡直接建它）。
    ///
    /// 【为什么不挑素材库】项目自包含之后素材住在 <c>&lt;项目&gt;/Assets</c>，
    /// 项目不再绑定外部素材库（用户 2026-12-09：「这个已经是旧版底层了，完全抛弃」）。
    /// 所以只铺最小结构：<c>Tools/</c> + <c>Chapters/</c> + <c>Assets/</c>；
    /// 分类目录与默认素材留给素材页第一次打开时补（那一步本来就幂等）。
    /// </summary>
    public ProjectInfo CreateProject(string projectRootPath, string projectName, string projectCode)
    {
        ValidateFolderName(projectName, "项目名称");
        if (!string.IsNullOrWhiteSpace(projectCode))
        {
            ValidateFolderName(projectCode, "项目英文代号");
        }

        var projectPath = BuildProjectFolderPath(projectRootPath, projectName);
        if (Directory.Exists(projectPath) || File.Exists(projectPath))
        {
            throw new IOException("同名文件夹已经存在。");
        }

        Directory.CreateDirectory(projectPath);
        try
        {
            var toolsPath = Path.Combine(projectPath, ToolsFolderName);
            Directory.CreateDirectory(toolsPath);
            Directory.CreateDirectory(Path.Combine(projectPath, ChaptersFolderName));
            // Assets/ 先立起来：素材页靠它判断"素材归项目"，否则会退回去找外部素材库。
            Directory.CreateDirectory(WorkspacePathUtility.GetProjectAssetsFolderPath(projectPath));

            var meta = new ProjectMeta
            {
                ProjectName = projectName,
                ProjectCode = projectCode,
                LastEditedAt = DateTime.Now,
                LastOpenedAt = DateTime.Now
            };
            File.WriteAllText(
                Path.Combine(toolsPath, ProjectMetaFileName),
                JsonSerializer.Serialize(meta, JsonOptions));
            return ReadProjectInfo(projectPath);
        }
        catch
        {
            // 半份"看起来像个项目"的目录比没有更糟：失败就把刚铺的整个删掉。
            DeleteDirectoryQuietly(projectPath);
            throw;
        }
    }

    public AssetLibraryInfo CreateAssetLibrary(string projectRootPath, string assetLibraryName, string? thumbnailSourcePath)
    {
        ValidateFolderName(assetLibraryName, "素材库名称");
        var assetLibraryPath = BuildAssetLibraryFolderPath(projectRootPath, assetLibraryName);
        if (Directory.Exists(assetLibraryPath))
        {
            throw new IOException("同名文件夹已经存在。");
        }

        var toolsPath = Path.Combine(assetLibraryPath, ToolsFolderName);
        Directory.CreateDirectory(toolsPath);
        EnsureAssetLibraryCategoryFolders(assetLibraryPath);

        var thumbnailFileName = CopyThumbnailToTools(thumbnailSourcePath, toolsPath);
        var meta = new AssetLibraryMeta
        {
            AssetLibraryName = assetLibraryName,
            ThumbnailFileName = thumbnailFileName,
            IsPortraitPreviewEnabled = false,
            LastEditedAt = DateTime.Now
        };
        File.WriteAllText(Path.Combine(toolsPath, AssetLibraryMetaFileName), JsonSerializer.Serialize(meta, JsonOptions));
        var created = ReadAssetLibraryInfo(assetLibraryPath);
        // 随程序走的默认素材（黑白透明背景 + 两个"无声音"）建库时一次补齐。
        DefaultAssetService.EnsureDefaults(created);
        return created;
    }

    public ProjectInfo RenameProject(string projectRootPath, ProjectInfo project, string newName)
    {
        var newPath = BuildProjectFolderPath(projectRootPath, newName);
        if (!FileSystemUtility.PathsEqual(project.Path, newPath))
        {
            if (Directory.Exists(newPath))
            {
                throw new IOException("同名文件夹已经存在。");
            }

            Directory.Move(project.Path, newPath);
        }

        WriteProjectMeta(newPath, meta =>
        {
            meta.ProjectName = newName;
            meta.ProjectCode = project.Code;
            meta.LastEditedAt = DateTime.Now;
        });
        return ReadProjectInfo(newPath);
    }

    public ProjectInfo UpdateProjectInfo(string projectRootPath, ProjectInfo project, string name, string code)
    {
        var newPath = BuildProjectFolderPath(projectRootPath, name);
        if (!FileSystemUtility.PathsEqual(project.Path, newPath))
        {
            if (Directory.Exists(newPath))
            {
                throw new IOException("同名文件夹已经存在。");
            }

            Directory.Move(project.Path, newPath);
        }

        WriteProjectMeta(newPath, meta =>
        {
            meta.ProjectName = name;
            meta.ProjectCode = code;
            meta.LastEditedAt = DateTime.Now;
        });
        return ReadProjectInfo(newPath);
    }

    public AssetLibraryInfo RenameAssetLibrary(string projectRootPath, AssetLibraryInfo assetLibrary, string newName)
    {
        var newPath = BuildAssetLibraryFolderPath(projectRootPath, newName);
        if (!FileSystemUtility.PathsEqual(assetLibrary.Path, newPath))
        {
            if (Directory.Exists(newPath))
            {
                throw new IOException("同名文件夹已经存在。");
            }

            Directory.Move(assetLibrary.Path, newPath);
        }

        WriteAssetLibraryMeta(newPath, meta =>
        {
            meta.AssetLibraryName = newName;
            meta.LastEditedAt = DateTime.Now;
        });
        return ReadAssetLibraryInfo(newPath);
    }

    public void TouchProjectLastEditedAt(ProjectInfo project)
    {
        WriteProjectMeta(project.Path, meta =>
        {
            meta.ProjectName = project.Name;
            meta.ProjectCode = project.Code;
            meta.LastEditedAt = DateTime.Now;
        });
    }

    /// <summary>只更新最近打开时间；不修改「上次修改时间」，但会参与列表的最近活动排序。</summary>
    public void TouchProjectLastOpenedAt(ProjectInfo project)
    {
        if (string.IsNullOrWhiteSpace(project.Path) || !Directory.Exists(project.Path))
        {
            return;
        }

        WriteProjectMeta(project.Path, meta =>
        {
            meta.LastOpenedAt = DateTime.Now;
        });
    }

    public void TouchAssetLibraryLastEditedAt(AssetLibraryInfo assetLibrary)
    {
        WriteAssetLibraryMeta(assetLibrary.Path, meta =>
        {
            meta.AssetLibraryName = assetLibrary.Name;
            meta.LastEditedAt = DateTime.Now;
        });
    }

    public AssetLibraryInfo SetAssetLibraryPortraitPreviewEnabled(AssetLibraryInfo assetLibrary, bool isEnabled)
    {
        WriteAssetLibraryMeta(assetLibrary.Path, meta =>
        {
            meta.AssetLibraryName = assetLibrary.Name;
            meta.IsPortraitPreviewEnabled = isEnabled;
            meta.LastEditedAt = DateTime.Now;
        });
        return ReadAssetLibraryInfo(assetLibrary.Path);
    }

    public void DeleteProject(ProjectInfo project)
    {
        RecycleBinUtility.DeleteDirectory(project.Path);
    }

    public void DeleteAssetLibrary(string projectRootPath, AssetLibraryInfo assetLibrary)
    {
        ClearProjectAssetLibraryReferences(projectRootPath, assetLibrary.FolderName, assetLibrary.Name);
        RecycleBinUtility.DeleteDirectory(assetLibrary.Path);
    }

    public void SetProjectAssetLibrary(ProjectInfo project, AssetLibraryInfo assetLibrary)
    {
        WriteProjectMeta(project.Path, meta =>
        {
            meta.ProjectName = project.Name;
            meta.AssetLibraryName = assetLibrary.Name;
            meta.AssetLibraryFolderName = assetLibrary.FolderName;
            meta.LastEditedAt = DateTime.Now;
        });
    }

    public UnrealProjectBinding ReadProjectUnrealBinding(ProjectInfo project)
    {
        var metaPath = Path.Combine(project.Path, ToolsFolderName, ProjectMetaFileName);
        var meta = ReadJson<ProjectMeta>(metaPath) ?? new ProjectMeta();
        return new UnrealProjectBinding(meta.UnrealEnginePath, meta.UnrealProjectPath, meta.UnrealContentFolderPath);
    }

    public void SaveProjectUnrealBinding(
        ProjectInfo project,
        string enginePath,
        string unrealProjectPath,
        string contentFolderPath)
    {
        WriteProjectMeta(project.Path, meta =>
        {
            meta.ProjectName = string.IsNullOrWhiteSpace(meta.ProjectName) ? project.Name : meta.ProjectName;
            meta.ProjectCode = string.IsNullOrWhiteSpace(meta.ProjectCode) ? project.Code : meta.ProjectCode;
            meta.AssetLibraryName = string.IsNullOrWhiteSpace(meta.AssetLibraryName) ? project.AssetLibraryName : meta.AssetLibraryName;
            meta.AssetLibraryFolderName = string.IsNullOrWhiteSpace(meta.AssetLibraryFolderName) ? project.AssetLibraryFolderName : meta.AssetLibraryFolderName;
            meta.UnrealEnginePath = enginePath;
            meta.UnrealProjectPath = unrealProjectPath;
            meta.UnrealContentFolderPath = contentFolderPath;
            meta.LastEditedAt = DateTime.Now;
        });
    }

    public void UpdateProjectAssetLibraryReferences(
        string projectRootPath,
        string oldFolderName,
        string oldName,
        string newName,
        string newFolderName)
    {
        foreach (var project in GetProjects(projectRootPath))
        {
            UpdateProjectAssetLibraryReferenceIfMatches(
                project,
                oldFolderName,
                oldName,
                meta =>
                {
                    meta.AssetLibraryName = newName;
                    meta.AssetLibraryFolderName = newFolderName;
                });
        }
    }

    public void ClearProjectAssetLibraryReferences(string projectRootPath, string folderName, string name)
    {
        foreach (var project in GetProjects(projectRootPath))
        {
            UpdateProjectAssetLibraryReferenceIfMatches(
                project,
                folderName,
                name,
                meta =>
                {
                    meta.AssetLibraryName = null;
                    meta.AssetLibraryFolderName = null;
                });
        }
    }


    public string BuildProjectFolderPath(string projectRootPath, string projectName)
    {
        return Path.Combine(projectRootPath, TextUtility.BuildPrefixedFolderName(projectName, ProjectFolderPrefix));
    }

    public string BuildAssetLibraryFolderPath(string projectRootPath, string assetLibraryName)
    {
        return Path.Combine(projectRootPath, TextUtility.BuildPrefixedFolderName(assetLibraryName, AssetLibraryFolderPrefix));
    }

    /// <summary>只替换原本带项目代号前缀的章节代号；不带前缀的保持不带前缀。</summary>
    public static string ReplaceChapterProjectCode(string chapterCode, string oldProjectCode, string newProjectCode)
    {
        return ChapterCodeService.ReplaceProjectPrefix(chapterCode, oldProjectCode, newProjectCode);
    }

    public static void ValidateFolderName(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new IOException($"请输入{label}。");
        }

        if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new IOException($"{label}包含不能用于文件夹名称的字符。");
        }
    }

    /// <summary>
    /// 把素材库的分类文件夹补齐（缺哪个建哪个，已有的不动）。
    ///
    /// 【清单从哪来】<see cref="WorkspacePathUtility.AssetLibraryCategoryFolderNames"/> ——
    /// 原来这里**另写了一份**七个名字，于是 2026-10-14 新加的「道具图片」只加在了读的那边，
    /// 建的这边漏了：没有道具图片的素材库一同步就炸在"找不到路径 …\道具图片"上。
    /// 分类清单现在只有一处，这里只是照着建。
    /// </summary>
    public static void EnsureAssetLibraryCategoryFolders(string assetLibraryPath)
    {
        foreach (var folderPath in WorkspacePathUtility.GetAssetLibraryCategoryFolderPaths(assetLibraryPath))
        {
            Directory.CreateDirectory(folderPath);
        }
    }

    /// <summary>
    /// 同上，但**认新结构**：已归项目的素材库分类目录在
    /// <c>&lt;项目&gt;/Assets/&lt;分类&gt;</c>。
    ///
    /// 调用点如果只传 <c>assetLibrary.Path</c>，项目自包含之后那个路径是
    /// **项目根**，会在根下建出九个分类文件夹 —— 位置全错。所以一律走这个重载。
    /// </summary>
    public static void EnsureAssetLibraryCategoryFolders(AssetLibraryInfo assetLibrary)
    {
        foreach (var folderPath in WorkspacePathUtility.GetAssetLibraryCategoryFolderPaths(assetLibrary))
        {
            Directory.CreateDirectory(folderPath);
        }
    }

    private static void WriteProjectMeta(string projectPath, Action<ProjectMeta> update)
    {
        var toolsPath = Path.Combine(projectPath, ToolsFolderName);
        Directory.CreateDirectory(toolsPath);
        var metaPath = Path.Combine(toolsPath, ProjectMetaFileName);
        var metaRead = ProjectDataRecoveryService.ReadJson<ProjectMeta>(
            metaPath,
            ProjectDataRecoveryService.GetRecoveryFolderPath(projectPath),
            "项目 meta");
        if (metaRead.Warning is not null)
        {
            // 写回前先把无法解析的旧 meta 备份出来，绝不让一次保存把旧内容覆盖掉。
            ToolboxLog.Warn(metaRead.Warning);
        }

        var meta = metaRead.Value ?? new ProjectMeta();
        update(meta);
        File.WriteAllText(metaPath, JsonSerializer.Serialize(meta, JsonOptions));
    }

    private static void UpdateProjectAssetLibraryReferenceIfMatches(
        ProjectInfo project,
        string folderName,
        string name,
        Action<ProjectMeta> update)
    {
        var metaPath = Path.Combine(project.Path, ToolsFolderName, ProjectMetaFileName);
        var meta = ReadJson<ProjectMeta>(metaPath) ?? new ProjectMeta();
        if (!string.Equals(meta.AssetLibraryFolderName, folderName, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(meta.AssetLibraryName, name, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        update(meta);
        meta.LastEditedAt = DateTime.Now;
        File.WriteAllText(metaPath, JsonSerializer.Serialize(meta, JsonOptions));
    }

    private static void WriteAssetLibraryMeta(string assetLibraryPath, Action<AssetLibraryMeta> update)
    {
        var toolsPath = Path.Combine(assetLibraryPath, ToolsFolderName);
        Directory.CreateDirectory(toolsPath);
        var metaPath = Path.Combine(toolsPath, AssetLibraryMetaFileName);
        var meta = ReadJson<AssetLibraryMeta>(metaPath) ?? new AssetLibraryMeta();
        update(meta);
        File.WriteAllText(metaPath, JsonSerializer.Serialize(meta, JsonOptions));
    }

    private static void WriteChapterMeta(string chapterPath, ChapterEditorInput input)
    {
        WriteChapterMeta(chapterPath, meta =>
        {
            meta.ChapterName = input.Name;
            meta.ChapterCode = input.Code;
            meta.ChapterType = input.Type;
            meta.CustomCode = string.IsNullOrWhiteSpace(input.CustomCode) ? null : input.CustomCode.Trim();
            meta.LastEditedAt = DateTime.Now;
        });
    }

    private static void WriteChapterMeta(string chapterPath, Action<ChapterMeta> update)
    {
        var metaPath = Path.Combine(chapterPath, ChapterMetaFileName);
        var meta = ReadJson<ChapterMeta>(metaPath) ?? new ChapterMeta();
        update(meta);
        if (meta.LastEditedAt == default)
        {
            meta.LastEditedAt = DateTime.Now;
        }

        File.WriteAllText(metaPath, JsonSerializer.Serialize(meta, JsonOptions));
    }

    private static string? CopyThumbnailToTools(string? sourcePath, string toolsPath)
    {
        return CopyImageToTools(sourcePath, toolsPath, "thumbnail");
    }

    /// <summary>删一个刚建了一半的目录；失败只吞掉，不盖住真正的原因。</summary>
    private static void DeleteDirectoryQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // 清不掉就算了：报错信息里已经带上真正的原因，别用一个清理异常把它盖掉。
        }
    }

    /// <summary>
    /// 项目头图 / ICON 的落盘位置：<c>&lt;项目&gt;/Assets/项目图标</c>。
    ///
    /// 【为什么不在 Tools 下】用户 2026-11-30：「这个也算是项目的素材」——
    /// 它们要进游戏、要跟着导出走、要能在素材页看见，所以是素材，不是工具私有数据。
    ///
    /// 【不做旧位置兜底】用户明确：别做兼容。老项目里 <c>Tools/thumbnail.*</c>
    /// 不再被读取，需要的话重新选一次图即可。
    /// </summary>
    private static string? CopyImageToProjectIcons(ProjectInfo project, string? sourcePath, string baseName)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return null;
        }

        var iconFolder = WorkspacePathUtility.GetProjectIconFolderPath(project);
        Directory.CreateDirectory(iconFolder);

        var extension = Path.GetExtension(sourcePath);
        var fileName = $"{baseName}{extension}";
        File.Copy(sourcePath, Path.Combine(iconFolder, fileName), overwrite: true);
        return fileName;
    }

    /// <summary>在 <c>Assets/项目图标</c> 里找头图 / ICON；不存在返回 null。</summary>
    private static string? ResolveProjectImagePath(string projectPath, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var path = Path.Combine(projectPath, WorkspacePathUtility.AssetsFolderNamePublic, "项目图标", fileName);
        return File.Exists(path) ? path : null;
    }

    private static string? ResolveChapterCoverPath(string chapterPath, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var path = Path.Combine(chapterPath, fileName);
        return File.Exists(path) ? path : null;
    }

    private static void DeleteChapterCoverFile(string chapterPath, string fileName)
    {
        try
        {
            var path = Path.Combine(chapterPath, fileName);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 旧封面删不掉不影响新封面：meta 已经不再指向它。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// 把一张图拷进 <c>Tools/</c>，返回文件名；源路径无效时返回 null。
    ///
    /// <paramref name="baseName"/> 决定落盘名（<c>thumbnail{ext}</c> / <c>icon{ext}</c>）。
    /// 用固定名而不是原名：项目图标不需要保留用户那边的文件名，
    /// 固定名还能保证换图时直接覆盖、不留垃圾。
    /// </summary>
    private static string? CopyImageToTools(string? sourcePath, string toolsPath, string baseName)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return null;
        }

        var extension = Path.GetExtension(sourcePath);
        var fileName = $"{baseName}{extension}";
        File.Copy(sourcePath, Path.Combine(toolsPath, fileName), overwrite: true);
        return fileName;
    }

    private static string? ResolveThumbnailPath(string toolsPath, string? thumbnailFileName)
    {
        if (string.IsNullOrWhiteSpace(thumbnailFileName))
        {
            return null;
        }

        var thumbnailPath = Path.Combine(toolsPath, thumbnailFileName);
        return File.Exists(thumbnailPath) ? thumbnailPath : null;
    }

    private static T? ReadJson<T>(string path)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch
        {
            return default;
        }
    }

}
