using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services.Atlas;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools.Services;

internal sealed partial class UnrealSyncService
{

    public void WriteManifest(
        UnrealSyncContext context,
        UnrealSyncChangePlan changePlan,
        string manifestPath,
        string progressPath,
        string resultPath)
    {
        var manifest = new
        {
            ProtocolVersion = 1,
            // 资产名里**会被 Unreal 换成下划线**的那些字符。
            //
            // 为什么要把这条规则带进清单：脚本要按它算"这个素材该落到哪个包"，
            // 而 Unreal 的导入器也按它清洗文件名 —— 两边必须**同一条规则**，
            // 否则"我算的期望路径"和"它实际建出来的资产"对不上，
            // 复扫就会把成功的导入报成失败（假红）。
            //
            // 2026-10-13 实测：源文件名叫 Vo-012-.不要.wav，Unreal 把那个点换成了下划线
            // （Vo-012-_不要），而脚本没换 —— 55 项语音全部"验证没通过"，
            // 于是整次同步被判成"未完整完成"，连同步状态都不写，
            // 下一次检测又是"全部都有差异"。一环扣一环，起点就是这一个点。
            //
            // 规则**只在这边维护一份**（旧版就是这么做的：C# 算好名字放进清单，
            // 脚本直接照用）。这里选择把字符集带过去，而不是把成品名字一个个塞进清单，
            // 是因为清单里的结构（每组一个目录 + 一串文件）更紧凑，不值得为它改结构。
            ImportNameInvalidChars = InvalidUnrealObjectNameCharacters,
            // 视频扩展名由清单带给脚本，复制到 Content/Movies 时不再另维护一份。
            VideoExtensions = VideoAssetService.Extensions,
            ProgressPath = progressPath,
            ResultPath = resultPath,
            // 资产类型清单的落点：和进度 / 结果那几个文件同一个目录（Saved/GalExcleTools）。
            // 脚本会把这次涉及到的资产**当时的类名**写进去，给"同步前检测"用 ——
            // 类型必须是问 Unreal 要来的，不是从文件里猜的（零境也是这个路子）。
            AssetTypesPath = Path.Combine(
                Path.GetDirectoryName(resultPath) ?? string.Empty,
                UnrealAssetTypeManifest.FileName),
            GeneratedAt = DateTimeOffset.Now,
            ToolProject = new
            {
                context.Project.Name,
                context.Project.Code,
                context.Project.Path
            },
            UnrealProjectPath = context.UnrealProjectPath,
            TargetRoot = UnrealSyncPathPolicy.AssetMaterialRoot,
            LustrationInfo = new
            {
                DataAsset = UnrealSyncPathPolicy.LustrationInfoAsset,
                MapProperty = "Infor",
                ShouldUpdate = changePlan.LustrationChanged,
                Rows = changePlan.LustrationChanged ? changePlan.LustrationRows : []
            },
            // 图集精灵：只在**真打过图集**时才有内容（检测阶段没打包，这一段是空的）。
            // 脚本读不到就整段跳过 —— 不用在脚本里到处判"这次是不是图集模式"。
            LustrationAtlas = BuildLustrationAtlasManifestPayload(changePlan),
            PortraitsInfo = new
            {
                DataAsset = UnrealSyncPathPolicy.PortraitsInfoAsset,
                MapProperty = "Infor",
                ShouldUpdate = changePlan.PortraitsChanged,
                Rows = changePlan.PortraitsChanged ? changePlan.PortraitRows : []
            },
            StoryTables = changePlan.StoryTables,
            // 素材改名：脚本会对它们做 rename（**保留引用**），而不是"删旧 + 导新"。
            // 旧路径已经从 DeleteGroups 里摘掉了，所以不会出现"改名又删除"两条矛盾的行。
            Renames = changePlan.Renames.Select(entry => new
            {
                entry.SourceObjectPath,
                entry.TargetObjectPath,
                entry.DisplayName
            }),
            // 变量列表写入（背景图 / BGM / 环境音）。C# 侧只声明"写什么"，
            // 具体怎么落由脚本按每条请求的 Route 决定（见 UnrealVariableWriteRoute）。
            Variables = changePlan.VariablePlan.Requests.Select(request => new
            {
                request.TargetAssetPath,
                request.VariableName,
                Route = request.Route.ToString(),
                Kind = request.Kind.ToString(),
                request.ReferenceClassName,
                request.AssetObjectPaths,
                request.Numbers,
                ExportText = request.BuildPayloadText(),
                request.Description
            }),
            StoryBranches = new
            {
                DataTable = StoryBranchDataTableAssetPath,
                ManagedTableRoot = UnrealSyncPathPolicy.ExcelTextsRoot + "/",
                ManagedTableAssets = changePlan.AllStoryTableAssets,
                ShouldUpdate = changePlan.StoryBranchesChanged,
                Sources = changePlan.StoryBranchesChanged ? changePlan.StoryBranches : []
            },
            // ⚠️ 这一段现在只描述**一个** map：主语言 → VoiceMaps。
            // 虚幻侧 2026-12-12 加了 VoiceSubMaps（次级语音列表），结构完全相同；
            // 补全时这里要变成"两个 map 各带一份 Entries"，
            // 脚本那边也要成对写、成对清理、成对校验。详见 BuildVoiceMapSyncEntries 的注释。
            // 两个槽位成对下发：主语言 → VoiceMaps，次级语言 → VoiceSubMaps。
            // 只有一个语种时 SubEntries 是空数组 —— 脚本会把次槽里的托管表清掉（留空），
            // 而不是复制一份主语言。
            VoiceMap = new
            {
                BlueprintAsset = MusicPlayerBlueprintAssetPath,
                MapProperty = UnrealSyncPathPolicy.MusicPlayerVoiceMapVariable,
                SubMapProperty = UnrealSyncPathPolicy.MusicPlayerVoiceSubMapVariable,
                ManagedTableRoot = UnrealSyncPathPolicy.ExcelTextsRoot + "/",
                ShouldUpdate = changePlan.VoiceMapsChanged,
                Entries = changePlan.VoiceMapsChanged ? changePlan.VoiceMaps : [],
                SubEntries = changePlan.VoiceMapsChanged ? changePlan.VoiceSubMaps : []
            },
            // ⚠️ 这里原来还有一份 Filters（角色滤镜配置）。脚本从来没读过它 ——
            // 滤镜是素材库侧预览用的数据，不进 Unreal；带进清单只会让清单看起来
            // "还有一份没被消费的配置"。删掉，别留死载荷。
            // 组的 SoundClassPath 是“导入后要把 SoundClass 设成谁”（目前只有视频音轨用）。
            // 交给脚本在导入完成后设置 —— 音量分类不对，游戏里的音量就对不上。
            Imports = changePlan.ImportGroups.Select(group => new
            {
                group.Destination,
                group.Files,
                // 键名用 SoundClass（脚本读的就是这个），源头是 SoundClassPath。
                SoundClass = group.SoundClassPath
            }),
            Deletes = changePlan.DeleteGroups
        };

        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, _jsonOptions), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// 清单里的 <c>LustrationAtlas</c> 段：脚本拿它建精灵。
    ///
    /// <para>只收**这一轮真打出来的**图集：矩形是打包产物的一部分，没打包就没有矩形，
    /// 也就无从建精灵。检测阶段这个列表是空的，脚本看到空段直接跳过 ——
    /// 这正是"检测不碰 Pillow"那条决定的自然结果。</para>
    ///
    /// <para>字段名用 PascalCase，和清单里其它段一致（<c>Imports</c> / <c>Deletes</c> 都是）。</para>
    /// </summary>
    private static object BuildLustrationAtlasManifestPayload(UnrealSyncChangePlan changePlan)
    {
        var groups = changePlan.PackedAtlases
            .Select(item => new
            {
                item.Group.CharacterCode,
                Kind = item.Group.Kind.ToString(),
                item.Group.AtlasName,
                item.Group.AtlasObjectPath,
                SpriteFolder = item.Group.SpriteFolderPath,
                // 图集贴图尺寸：脚本要拿它填 source_texture_dimension。
                // 从帧表带出去，别在 Unreal 侧现问 —— Texture2D 上没有可读的尺寸属性。
                AtlasWidth = item.Result.TextureSize?.W ?? 0,
                AtlasHeight = item.Result.TextureSize?.H ?? 0,
                Frames = item.Result.FramesByOrdinal
                    .OrderBy(pair => pair.Key)
                    .Select(pair => BuildLustrationAtlasFramePayload(item.Group, pair.Key, pair.Value))
                    .ToList()
            })
            .ToList();

        return new { Groups = groups };
    }

    /// <summary>
    /// 一格精灵的载荷。
    ///
    /// <para><b>裁剪信息必须一起带</b>：图集默认会裁掉透明边，只给矩形的话每一帧都会
    /// 被贴到画布左上角，整组立绘会跳位。这几个字段和 Paper2D 精灵表导入器用的是
    /// 同一套语义（<c>spriteSourceSize</c> / <c>sourceSize</c>）。</para>
    /// </summary>
    private static object BuildLustrationAtlasFramePayload(
        LustrationAtlasGroup group,
        int ordinal,
        AtlasSequenceFrame frame)
    {
        var rect = frame.Frame ?? new AtlasRect();
        var spriteSourceSize = frame.SpriteSourceSize ?? rect;
        var sourceSize = frame.SourceSize ?? new AtlasReportSize { W = rect.W, H = rect.H };

        return new
        {
            Index = ordinal,
            // 精灵名以索引为准：清单里的名字和图集格子必须同一个来源，
            // 帧表里的 Name 只用来兜底（正常情况下两者一致）。
            Name = group.SpriteNames.TryGetValue(ordinal, out var spriteName) ? spriteName : frame.Name,
            SpriteObjectPath = group.GetSpriteObjectPath(ordinal) ?? string.Empty,
            Rect = new { rect.X, rect.Y, rect.W, rect.H },
            frame.Rotated,
            frame.Trimmed,
            SpriteSourceSize = new { spriteSourceSize.X, spriteSourceSize.Y, spriteSourceSize.W, spriteSourceSize.H },
            SourceSize = new { sourceSize.W, sourceSize.H }
        };
    }
}
