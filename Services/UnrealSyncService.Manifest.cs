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
            // 资产名里会被 Unreal 换成下划线的字符。脚本按同一规则算期望包路径，
            // 否则脚本算出的路径和 Unreal 导入器实际生成的资产对不上，复扫会误报失败。
            // 规则只在 C# 维护一份，字符集随清单下发，避免两边各写一份。
            ImportNameInvalidChars = InvalidUnrealObjectNameCharacters,
            // 视频扩展名由清单带给脚本，复制到 Content/Movies 时不再另维护一份。
            VideoExtensions = VideoAssetService.Extensions,
            ProgressPath = progressPath,
            ResultPath = resultPath,
            // 资产类型清单的落点：和进度 / 结果文件同目录（Saved/GalExcleTools）。
            // 脚本会把这次涉及到的资产当时的类名写进去，供同步前检测读取。
            AssetTypesPath = Path.Combine(
                Path.GetDirectoryName(resultPath) ?? string.Empty,
                UnrealAssetTypeManifest.FileName),
            // 逐项导入明细：脚本在导入结束后写出，记录每个源文件的进组原因与结果。
            ImportDetailsPath = Path.Combine(
                Path.GetDirectoryName(resultPath) ?? string.Empty,
                ImportDetailsFileName),
            // 每个导入项的进组原因（包路径 → 中文原因），脚本写明细时带上。
            ImportReasons = changePlan.ImportGroups
                .SelectMany(group => group.Files.Select(sourcePath =>
                {
                    var objectPath = BuildAssetObjectPath(group.Destination, sourcePath);
                    return new KeyValuePair<string, string>(
                        UnrealSyncPathPolicy.GetPackagePath(objectPath),
                        group.ReasonForSourceFile(sourcePath).ToDisplayName());
                }))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase),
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
            // 两个槽位成对下发：主语言 → VoiceMaps，次级语言 → VoiceSubMaps。
            // 只有一个语种时 SubEntries 是空数组，脚本会清空次槽而不是复制主语言。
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
            // 组的 SoundClassPath 是“导入后要把 SoundClass 设成谁”（目前只有视频音轨用）。
            // 交给脚本在导入完成后设置 —— 音量分类不对，游戏里的音量就对不上。
            Imports = changePlan.ImportGroups.Select(group => new
            {
                group.Destination,
                Label = UnrealSyncPathPolicy.GetDestinationDisplayName(group.Destination),
                group.Files,
                // 键名用 SoundClass（脚本读的就是这个），源头是 SoundClassPath。
                SoundClass = group.SoundClassPath
            }),
            Deletes = changePlan.DeleteGroups
        };

        AtomicFileWriter.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, _jsonOptions));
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
