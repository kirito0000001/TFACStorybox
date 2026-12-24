using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Services.Atlas;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private UnrealSyncValidation ValidateUnrealSync()
        {
            var enginePath = SyncPanel.EnginePath.Trim();
            var unrealProjectPath = SyncPanel.ProjectPath.Trim();
            // 目标落点（<工程>/Content/AssetMaterial）下面从 .uproject 推，
            // 界面不再显示它 —— 检测层里那条「素材总目录」已经写着同一个磁盘路径。
            var contentFolderPath = string.Empty;

            var planItems = new List<string>();
            var warnings = new List<string>();
            var errors = new List<string>();

            // 编辑器可执行文件就是**配置里那个路径**说了算。
            // 曾经想加"配置不行就按工程引擎兜底"，但那会让"填错了"变成
            // "悄悄用了别的引擎" —— 更难查，不划算。
            // 配置里存的是引擎文件夹（检测层那一行选的就是文件夹），
            // exe 由 ResolveEditorExecutable 推导；老绑定里直接写 exe 的也照样认。
            var editorPath = UnrealSyncService.ResolveEditorExecutable(enginePath);
            if (editorPath is null)
            {
                errors.Add("请选择有效的虚幻引擎文件夹（Engine/Binaries/Win64 下要有 UnrealEditor-Cmd.exe 或 UnrealEditor.exe）。");
            }
            else
            {
                planItems.Add($"引擎执行器：{editorPath}");
            }

            if (string.IsNullOrWhiteSpace(unrealProjectPath) || !File.Exists(unrealProjectPath) || !unrealProjectPath.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("请选择有效的 .uproject 文件。");
            }

            // 同步台只跟当前打开的工作台项目走 —— 不再另选一个"同步台的项目"。
            // 页面本身有左栏门禁（没开项目进不来），这里仍留一句错误提示，
            // 免得以后有人绕过门禁调进来时只得到一句"请选择有效的工作台项目"。
            var project = _currentProject;
            if (project is null)
            {
                errors.Add("请先在工作台打开一个项目。");
            }

            AssetLibraryInfo? assetLibrary = null;
            if (project is not null)
            {
                assetLibrary = ResolveProjectAssetLibrary(project);
                if (assetLibrary is null)
                {
                    errors.Add($"工作台项目 {project.Name} 没有关联可用素材库。");
                }
                else
                {
                    planItems.Add($"工作台项目：{project.Name} / {project.Code}，素材库：{assetLibrary.Name}");
                }
            }

            // 绑定失效的别名：同步仍会跑（别名行照写，只是贴图数组为空），
            // 但必须提前说清楚，否则用户只会看到"同步完这个角色没图了"。
            if (assetLibrary is not null)
            {
                AppendBrokenAliasWarnings(assetLibrary, warnings);
            }

            // 目标内容夹不再由用户手选 —— 固定是 <工程>/Content/AssetMaterial，由 .uproject 推导。
            //
            // 老方案是「手选一个夹 + 硬性要求它叫 Narrative」，那条校验的注释原话是
            // 「避免素材同步到错误目录」。新落点跨了 /Game 下三个顶层目录
            // （AssetMaterial / BaseC / UIWidget），选一个"目标夹"已经没有意义，
            // 所以选择项与那条校验一起退休（2026-10-12 定）。
            //
            // ⚠️ 下面这一对**必须成对**：
            //     TargetAssetRoot        = /Game/AssetMaterial
            //     TargetContentFolderPath = <工程>/Content/AssetMaterial
            // 服务里的 AssetObjectPathToFilePath 是「剥掉 /Game/AssetMaterial 再拼磁盘路径」，
            // 两者对不上，所有磁盘路径都会整体错位。
            string? contentRootPath = null;
            string? targetAssetRoot = null;
            if (!string.IsNullOrWhiteSpace(unrealProjectPath) && File.Exists(unrealProjectPath))
            {
                contentRootPath = UnrealSyncPathPolicy.ResolveContentFolderPath(unrealProjectPath);
                if (!Directory.Exists(contentRootPath))
                {
                    errors.Add("虚幻项目缺少 Content 文件夹。");
                }
                else
                {
                    // 目标内容夹 = <工程>/Content/AssetMaterial，推导收口在 policy 里 ——
                    // 它必须和 AssetMaterialRoot 成对，两处各写一遍迟早走歪。
                    contentFolderPath = UnrealSyncPathPolicy.ResolveTargetContentFolderPath(unrealProjectPath);
                    targetAssetRoot = UnrealSyncPathPolicy.AssetMaterialRoot;
                    planItems.Add($"目标内容路径：{targetAssetRoot}");

                    var missingFolders = UnrealSyncPathPolicy.ExpectedContentFolders
                        .Where(relative => !Directory.Exists(Path.Combine(
                            contentRootPath,
                            relative.Replace('/', Path.DirectorySeparatorChar))))
                        .ToList();
                    if (missingFolders.Count > 0)
                    {
                        // 提示里两个都写：中文名让人一眼知道缺的是哪一类，
                        // 相对路径是"去内容浏览器里建在哪"的答案。
                        var described = string.Join(
                            "、",
                            missingFolders.Select(relative =>
                                $"{UnrealSyncPathPolicy.GetDestinationDisplayName(relative)}（{relative}）"));
                        warnings.Add($"目标工程缺少参考结构：{described}。请在 Unreal 内容浏览器里先建好，工具不会替你创建。");
                    }
                }
            }

            if (contentFolderPath.Length > 0 && Directory.Exists(contentFolderPath) && assetLibrary is not null && project is not null)
            {
                planItems.AddRange(CreateUnrealSyncPlanItems(project, assetLibrary, contentFolderPath));
                if (assetLibrary.IsPortraitPreviewEnabled)
                {
                    var missingPortraitPreviewNames = GetMissingPortraitPreviewLayerNames(assetLibrary);
                    if (missingPortraitPreviewNames.Count > 0)
                    {
                        warnings.Add($"小预览已启用，但有 {missingPortraitPreviewNames.Count} 个立绘素材未设置预览：{string.Join(", ", missingPortraitPreviewNames.Take(8))}{(missingPortraitPreviewNames.Count > 8 ? "..." : string.Empty)}");
                    }
                }
            }

            var canSync = errors.Count == 0 && editorPath is not null && project is not null && assetLibrary is not null && targetAssetRoot is not null;
            var severity = errors.Count > 0
                ? InfoBarSeverity.Error
                : warnings.Count > 0
                    ? InfoBarSeverity.Warning
                    : InfoBarSeverity.Success;
            var title = errors.Count > 0
                ? "关联不完整"
                : warnings.Count > 0
                    ? "可以同步，但需要确认"
                    : "关联一致，可以同步";
            var message = errors.Count > 0
                ? string.Join(" ", errors)
                : warnings.Count > 0
                    ? string.Join(" ", warnings)
                    : "工具箱项目、素材库和虚幻目标目录已通过基础验证。";
            var summary = project is null
                ? "等待打开工作台项目。"
                : assetLibrary is null
                    ? "等待关联素材库。"
                    : CreateUnrealSyncSummary(project, assetLibrary);

            var context = canSync
                // 形态从**设置**读、不从界面控件读：这条路径在界面还没铺好时也会跑到
                // （进页面、换项目都会刷新检测），读控件会撞上空引用。
                // 用户在面板上切换时已经先写进设置，两边一致。
                ? new UnrealSyncContext(
                    editorPath!,
                    unrealProjectPath,
                    contentFolderPath,
                    targetAssetRoot!,
                    project!,
                    assetLibrary!,
                    LustrationSyncModeExtensions.Parse(_appSettings.LustrationSyncMode))
                : null;
            return new UnrealSyncValidation(severity, title, message, summary, canSync, context, planItems);
        }

        private List<string> CreateUnrealSyncPlanItems(ProjectInfo project, AssetLibraryInfo assetLibrary, string contentFolderPath)
        {
            var backgroundCount = ImageSetService.GetFilePaths(GetBackgroundFolderPath(assetLibrary)).Count;
            var musicCount = AudioAssetService.GetFilePaths(GetMusicFolderPath(assetLibrary)).Count;
            var sceneCount = AudioAssetService.GetFilePaths(GetAmbientSoundFolderPath(assetLibrary)).Count;
            var soundEffectCount = AudioAssetService.GetFilePaths(GetSoundEffectFolderPath(assetLibrary)).Count;
            var voiceCount = ProjectVoiceAssetService.GetVoiceFilePaths(project).Count;
            var csvCount = GetProjectStoryCsvPaths(project).Count;
            var characterLayerCount = GetProjectCharacterLayerImportPaths(assetLibrary).Count;
            var portraitPreviewCount = GetProjectPortraitPreviewImportPaths(assetLibrary).Count;
            var missingPortraitPreviewCount = assetLibrary.IsPortraitPreviewEnabled
                ? GetMissingPortraitPreviewLayerNames(assetLibrary).Count
                : 0;
            var allCharacters = GetCharactersForAssetLibrary(assetLibrary);
            var lustrationRowCount = allCharacters.Count;
            // 别名只影响"数据行 vs 文件清单"的口径，值得在同步前说清楚：
            // 行要保留（游戏里按别名代号查得到），文件不重复导入（贴图指到本体）。
            var aliasCount = allCharacters.Count(character => character.IsLinked);
            // ⚠️ 这里的目录必须跟着 UnrealSyncPathPolicy 的落点走。
            //
            // 2026-10-12 落点整体搬到 Content/AssetMaterial 之后，这段还在数
            // "BackGround / BGM / Scene_Effect / Voice" 这些**旧布局**的名字 ——
            // 它们在新落点下根本不存在，于是四个"引擎内已有 N 个 .uasset"恒为 0。
            // 数字本身不拦路，但它会让人以为"引擎里一个都没有、这次是全量导入"，
            // 而实际上增量同步只补了少数几个 —— 这是**假信息**，比不显示更糟。
            //
            // 所以路径一律从 Policy 的常量换算，别再在这边手拼目录名：
            // 以后落点再挪，改 Policy 一处就够了。
            var existingBackgroundCount = UnrealSyncService.CountAssets(
                ResolveTargetFolderOnDisk(contentFolderPath, UnrealSyncPathPolicy.BackgroundFolder));
            var existingMusicCount = UnrealSyncService.CountAssets(
                ResolveTargetFolderOnDisk(contentFolderPath, UnrealSyncPathPolicy.BgmFolder));
            var existingSceneCount = UnrealSyncService.CountAssets(
                ResolveTargetFolderOnDisk(contentFolderPath, UnrealSyncPathPolicy.SceneEffectFolder));
            var existingVoiceCount = UnrealSyncService.CountAssetsRecursive(
                ResolveTargetFolderOnDisk(contentFolderPath, UnrealSyncPathPolicy.VoiceFolder));

            return
            [
                $"背景图：源文件 {backgroundCount} 个，引擎内已有 {existingBackgroundCount} 个 .uasset。",
                $"音乐：源文件 {musicCount} 个，引擎内已有 {existingMusicCount} 个 .uasset。",
                $"环境音/特殊音效：源文件 {sceneCount + soundEffectCount} 个，引擎内已有 {existingSceneCount} 个 .uasset。",
                $"文本语音：源文件 {voiceCount} 个，引擎内已有 {existingVoiceCount} 个 .uasset；同步后会按剧情行号刷新 MusicPlayer 语音映射。",
                $"变量列表：背景 {backgroundCount}、BGM {musicCount}、环境音 {sceneCount} —— 直接写进 UI_Story.BGMaps 与 MusicActor 的 BGMaps / BGMapsLoopStart / SceneMaps，不再走索引表。",
                // ExsIndexMap 那张表 2026-12-05 已随 SPSceneMaps 上线而删除（见 UnrealSyncPathPolicy）。
                // 这一行原来还写着「仍同步到 ExcelTexts/ExsIndexMap」，是同步台上一条会误导人的旧文案。
                $"特殊音效：{soundEffectCount} 个 —— 和环境音共用场景音效目录，写成 MusicActor 的 SPSceneMaps 列表。",
                $"CSV 表格：{csvCount} 个，将导入到 ExcelTexts。",
                $"立绘图层：{characterLayerCount} 个，落在 Lustration_Image/角色/图层（DN_Cloths、FC_Face、AD_Adorn）。",
                // 形态直接决定"这些图在引擎里会长什么样"，所以要在检测页说清楚 ——
                // 不然用户看到"图层 138 个"会以为引擎里会有 138 张贴图。
                LustrationSyncModeExtensions.Parse(_appSettings.LustrationSyncMode) == LustrationSyncMode.Atlas
                    ? "立绘形态：图集 —— 合集打成图集、成员在引擎里是精灵（Atlas/Frames）；单张素材仍是贴图。"
                    : "立绘形态：纯图片 —— 一张立绘一张贴图。",
                assetLibrary.IsPortraitPreviewEnabled
                    ? $"小预览：源文件 {portraitPreviewCount} 个，缺失设置 {missingPortraitPreviewCount} 个，将同步到 LustrationPreview_Image 与 DA_LustrationPreviewInfor。"
                    : "小预览：当前素材库未启用。",
                aliasCount > 0
                    ? $"别名角色：{aliasCount} 个 —— 立绘信息表里各占一行（Key 用别名代号），贴图引用指到本体目录，不重复导入文件。"
                    : "别名角色：无。",
                $"立绘信息表：{lustrationRowCount} 个角色，将同步到 Lustration_Image/DA_LustrationInfor。"
            ];
        }

        /// <summary>
        /// 把 <c>/Game/...</c> 落点换成磁盘目录。
        ///
        /// <para><paramref name="targetContentFolderPath"/> 是**目标内容夹**
        /// （<c>&lt;工程&gt;/Content/AssetMaterial</c>，由 .uproject 推导），
        /// 与 <see cref="UnrealSyncPathPolicy.AssetMaterialRoot"/> 是成对的。</para>
        ///
        /// <para>背景图 / BGM / 环境音 / 语音四类都在 AssetMaterial 下，直接剥掉前缀再拼；
        /// 不在 AssetMaterial 下的落点（例如 <c>/Game/Movies</c>）按 <c>Content</c> 根换算 ——
        /// 目前没有调用点会走那条，留着是为了以后加分类时不会悄悄算成"目录不存在"。</para>
        /// </summary>
        private static string ResolveTargetFolderOnDisk(string targetContentFolderPath, string destination)
        {
            var materialRoot = UnrealSyncPathPolicy.AssetMaterialRoot;
            if (destination.StartsWith(materialRoot + "/", StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(
                    targetContentFolderPath,
                    destination[(materialRoot.Length + 1)..].Replace('/', Path.DirectorySeparatorChar));
            }

            var contentRoot = Path.GetDirectoryName(
                Path.GetFullPath(targetContentFolderPath.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar)))
                ?? targetContentFolderPath;
            var relative = destination.StartsWith(
                UnrealSyncPathPolicy.GameRoot + "/",
                StringComparison.OrdinalIgnoreCase)
                ? destination[(UnrealSyncPathPolicy.GameRoot.Length + 1)..]
                : destination.Trim('/');
            return Path.Combine(contentRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        }

        private static string CreateUnrealSyncSummary(ProjectInfo project, AssetLibraryInfo assetLibrary)
        {
            return $"当前关联：工作台项目 {project.Name} / {project.Code}，素材库 {assetLibrary.Name}。同步不会自动触发，必须点击“确认同步”。";
        }

        private async Task<UnrealSyncResult> RunUnrealSyncAsync(
            UnrealSyncContext context,
            UnrealSyncChangePlan changePlan,
            IProgress<UnrealSyncProgressUpdate>? progress = null,
            CancellationToken cancellationToken = default)
        {
            // 不再读角色滤镜表：它只服务素材库侧的立绘预览，**不进 Unreal**。
            // 这里以前会读一份塞进清单的 Filters 字段，而同步脚本从头到尾没消费过它 ——
            // 白读一次索引、白写一份载荷。真正要同步的是立绘图层的引用（ResolveEditor 段）。
            // 不再包 Task.Run：进程编排本身已经是 async 的（UnrealSyncProcessRunner）。
            return await _unrealSyncService.RunAsync(
                context,
                changePlan,
                progress,
                // 没匹配到在线编辑器时留一行痕。不留的话用户只会觉得"这次怎么又慢又报错" ——
                // 离线冷启动要多等十几到 40 秒，而且离线实例读不到某些资产。
                onUsedOffline: message => AppendLog(LogKind.Info, message),
                onOfflineFallback: message =>
                {
                    AppendLog(LogKind.Warning, "在线执行不可用，已自动退回离线执行。" + message);
                    ShowFloatingTip(
                        InfoBarSeverity.Informational,
                        "已退回离线执行",
                        "打开的编辑器暂时不能接受远程任务，本次改用离线方式执行（会慢十几秒）。");
                },
                cancellationToken: cancellationToken);
        }

        private List<UnrealStoryTableSyncEntry> BuildStoryTableSyncEntries(UnrealSyncContext context)
        {
            return _unrealSyncService.BuildStoryTableSyncEntries(context, _projectWorkspaceService.GetChapters(context.Project));
        }

        private UnrealSyncChangePlan BuildUnrealSyncChangePlan(
            UnrealSyncContext context,
            bool forceFullSync = false,
            LustrationAtlasPreparation? atlasPreparation = null)
        {
            // 读之前先把**工具箱侧**的分类目录补齐。
            //
            // 分类目录是懒建的（建库 / 导入素材时才建），所以"还没有素材的分类"根本没有目录；
            // 而下面每一个枚举都假设目录存在。2026-10-16 用户报的那条
            // 「找不到路径 …\素材库-白恋-…\道具图片」就是这么来的 —— 道具图片是新增分类，
            // 当时建目录的清单里漏了它，检测差异走到这里直接抛。
            // 放在这里是因为"检测差异"和"完整同步"两条路都从这里读素材库（各自唯一的那次）。
            // ⚠️ 传整个 AssetLibraryInfo：项目自包含之后 .Path 是项目根，
            // 传路径会在根下建出九个分类文件夹（位置全错）。
            ProjectWorkspaceService.EnsureAssetLibraryCategoryFolders(context.AssetLibrary);

            // ⚠️ 这里传**全部**角色（含别名），不要在这里过滤。
            //   · 立绘信息表要给别名建自己的行（Code/Name/Color 是别名的），
            //     否则游戏里 TalkChar = QiTwilight 查不到立绘；
            //   · 但那一行的贴图引用要指向**本体**的目录（别名目录里没有图）。
            // 两件事分开处理：行的口径在 UnrealSyncService.BuildLustrationSyncEntries，
            // 目录的口径在 UnrealSyncService.GetLustrationLayerDestinationPath（走 EffectiveAssetCode）。
            var characters = GetCharactersForAssetLibrary(context.AssetLibrary);
            var allStoryTables = BuildStoryTableSyncEntries(context);

            // 视频音轨：素材区固定是 视频/音轨 下的 wav（和视频同名）。
            // 单独一份清单，因为它的落点、导入后的 SoundClass 都和视频不一样。
            var movieAudioPaths = AudioAssetService.GetFilePaths(
                VideoAssetService.GetAudioFolderPath(GetVideoFolderPath(context.AssetLibrary)));

            // 同一次变更计划里，"小预览映射"会被服务用三处：导入组、小预览行、删除组。
            // 每调用一次都要走 CleanupPortraitPreviewMeta —— 它会扫角色的三个图层目录
            // 和 Log_Preview，必要的时候还会删文件、写 meta。同一个角色在一份只读快照里
            // 扫三遍纯属浪费，所以这里按角色码缓存：**一次计划内一个角色只扫一遍**。
            //
            // ⚠️ 缓存的生命周期只在这一个方法里，别提到字段上：素材库随时可能被别处改
            // （换图、改名、增删），拿上一轮计划的结果会把差异算错。
            // 缓存键用 **ResolvedAssetPath** 而不是 Code：别名和本体指向同一个素材目录，
            // 预览映射也完全一样（GetPortraitPreviewPathsByLayerFileName 内部读的就是
            // ResolvedAssetPath 下的 Log_Preview）。用 Code 会让同一份目录被扫两遍，
            // 还多跑一次 CleanupPortraitPreviewMeta 的 meta 清理/写盘。
            var portraitPreviewCache = new Dictionary<string, IReadOnlyDictionary<string, string>>(
                StringComparer.OrdinalIgnoreCase);
            IReadOnlyDictionary<string, string> GetCachedPortraitPreviewPaths(CharacterInfo character)
            {
                if (!portraitPreviewCache.TryGetValue(character.ResolvedAssetPath, out var previewPaths))
                {
                    previewPaths = GetPortraitPreviewPathsByLayerFileName(character);
                    portraitPreviewCache[character.ResolvedAssetPath] = previewPaths;
                }

                return previewPaths;
            }

            return _unrealSyncService.BuildChangePlan(
                context,
                forceFullSync,
                characters,
                [
                    // 剧情用图：背景图 + 道具图片。
                    // 以后再加图集分类，**就在这里加一行** —— 同步那侧的签名和循环都不用动。
                    new ImageSetSyncInput(
                        UnrealSyncPathPolicy.BackgroundFolder,
                        ImageSetPrefix.Background,
                        ImageSetService.GetFilePaths(GetBackgroundFolderPath(context.AssetLibrary))),
                    new ImageSetSyncInput(
                        UnrealSyncPathPolicy.PropImageFolder,
                        ImageSetPrefix.Prop,
                        ImageSetService.GetFilePaths(GetPropImageFolderPath(context.AssetLibrary))),
                    // 视频：导入成 FileMediaSource（/Game/Movies），源文件另由脚本复制到 Content/Movies。
                    new ImageSetSyncInput(
                        UnrealSyncPathPolicy.MoviesFolder,
                        VideoAssetService.Prefix,
                        VideoAssetService.GetFilePaths(GetVideoFolderPath(context.AssetLibrary))),
                ],
                AudioAssetService.GetFilePaths(GetMusicFolderPath(context.AssetLibrary)),
                AudioAssetService.GetFilePaths(GetAmbientSoundFolderPath(context.AssetLibrary)),
                AudioAssetService.GetFilePaths(GetSoundEffectFolderPath(context.AssetLibrary)),
                ProjectVoiceAssetService.GetVoiceFilePaths(context.Project),
                movieAudioPaths,
                _projectTextDataService.ReadVoiceMap(context.Project),
                allStoryTables,
                GetCachedPortraitPreviewPaths,
                atlasPreparation);
        }

        private List<string> GetProjectStoryCsvPaths(ProjectInfo project)
        {
            return _unrealSyncService.GetProjectStoryCsvPaths(_projectWorkspaceService.GetChapters(project));
        }

        /// <summary>
        /// **按文件**干活的角色列表：每个物理角色只出现一次。
        ///
        /// <para>⚠️ 和"给界面选角色的列表"不是一回事 —— 那个要含别名（表格里
        /// <c>TalkChar</c> 存别名代号是合法的）。这里只关心"有哪些目录里有图"，
        /// 别名目录里没有图层，所以不列。</para>
        ///
        /// <para><b>别名不进这里，但照样有自己的立绘信息行</b>：
        /// 行的内容由 <see cref="UnrealSyncService.BuildLustrationSyncEntries"/> 生成
        /// （它拿的是全量角色），贴图引用则通过 <c>EffectiveAssetCode</c> 指到本体目录。
        /// 两个口径分开，才不会要么"别名查不到立绘"、要么"同一批图导两份"。</para>
        /// </summary>
        private List<CharacterInfo> GetAssetScanCharacters(AssetLibraryInfo assetLibrary)
        {
            return StoryCharacterAvailabilityService.ForAssetScan(
                _characterWorkspaceService.GetCharactersByCode(assetLibrary));
        }

        private List<CharacterInfo> GetCharactersForAssetLibrary(AssetLibraryInfo assetLibrary)
        {
            return _characterWorkspaceService.GetCharactersByCode(assetLibrary);
        }

        /// <summary>
        /// 把"绑定失效的别名"收成一条 warning。
        ///
        /// <para>同步不会因为这条停下：别名在立绘信息表里**必须有自己的行**
        /// （游戏里 <c>TalkChar = 别名代号</c> 要查得到），只是它的贴图数组为空。
        /// 不提示的话，用户只会觉得"同步之后这个角色突然没图了"，
        /// 和"本来就没填素材"混在一起。</para>
        ///
        /// <para>提示语复用 <see cref="StoryCharacterAvailabilityService.DescribeBrokenLink"/>，
        /// 与剧情编辑器里那条保持同一句话。</para>
        /// </summary>
        private void AppendBrokenAliasWarnings(AssetLibraryInfo assetLibrary, List<string> warnings)
        {
            var characters = GetCharactersForAssetLibrary(assetLibrary);
            if (characters.Count == 0)
            {
                return;
            }

            var byCode = new Dictionary<string, CharacterInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var character in characters)
            {
                byCode[character.Code] = character;
            }

            var broken = StoryCharacterAvailabilityService.DescribeBrokenLinks(
                characters,
                code => byCode.TryGetValue(code, out var target) ? target : null);
            if (broken.Count == 0)
            {
                return;
            }

            warnings.Add(
                $"有 {broken.Count} 个别名绑定失效，同步后它们的立绘行会是空的："
                + string.Join("；", broken.Take(3))
                + (broken.Count > 3 ? $" 等 {broken.Count} 个" : string.Empty));
        }

        /// <summary>同步要导入的图层文件清单。**走过滤版**，否则别名会把同一批图再列一遍。</summary>
        private List<string> GetProjectCharacterLayerImportPaths(AssetLibraryInfo assetLibrary)
        {
            var result = new List<string>();
            foreach (var character in GetAssetScanCharacters(assetLibrary))
            {
                result.AddRange(UnrealSyncService.GetCharacterLayerImportPaths(character, CharacterLayerKind.Cloth));
                result.AddRange(UnrealSyncService.GetCharacterLayerImportPaths(character, CharacterLayerKind.Face));
                result.AddRange(UnrealSyncService.GetCharacterLayerImportPaths(character, CharacterLayerKind.Adorn));
            }

            return result;
        }

        private IReadOnlyDictionary<string, string> GetPortraitPreviewPathsByLayerFileName(CharacterInfo character)
        {
            _characterLayerAssetService.CleanupPortraitPreviewMeta(character);
            return _characterLayerAssetService.GetPortraitPreviewPathsByLayerFileName(character);
        }

        private List<string> GetProjectPortraitPreviewImportPaths(AssetLibraryInfo assetLibrary)
        {
            return GetAssetScanCharacters(assetLibrary)
                .SelectMany(character => GetPortraitPreviewPathsByLayerFileName(character).Values)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private List<string> GetMissingPortraitPreviewLayerNames(AssetLibraryInfo assetLibrary)
        {
            return GetAssetScanCharacters(assetLibrary)
                .SelectMany(character => _characterLayerAssetService
                    .GetMissingPortraitPreviewLayerNames(character)
                    .Select(fileName => $"{character.Code}/{fileName}"))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

    }
}
