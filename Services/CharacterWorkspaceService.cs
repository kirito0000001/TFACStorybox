using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services;

internal sealed class CharacterWorkspaceService
{
    private const string CharacterMetaFileName = "character.json";
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// 角色表缓存（按素材库目录）。
    ///
    /// 【为什么要缓存】剧情编辑器的热路径上，查角色是**按格子**发生的：
    /// 开一章 <c>NormalizeStoryCharacterCodes</c> 要按每个非空角色格查一遍，
    /// 每次切句（说话人显示名）、每次编辑（归一掉队图层）、每次预览刷新（每个位一位）
    /// 也各查几次。而原来的实现**每次调用**都重新
    /// <c>EnumerateDirectories</c> + 逐个角色读 <c>character.json</c> 反序列化。
    /// 实测（C#，7 个角色）：中位 0.62 ms / 次，冷盘最慢 53 ms / 次 ——
    /// 一章五百多行按格子算就是上千次，全挂在 UI 线程上。
    ///
    /// 【失效口径】只有"目录的 LastWriteTimeUtc 变了"（新建 / 改名 / 删除角色文件夹都会动它）
    /// 或本服务自己写过 character.json 时才重建；否则直接复用。
    /// </summary>
    private string? _cachedCharacterFolderPath;
    private DateTime _cachedCharacterFolderWriteTimeUtc;
    private List<CharacterInfo>? _cachedCharacters;

    public CharacterWorkspaceService(JsonSerializerOptions jsonOptions)
    {
        _jsonOptions = jsonOptions;
    }

    public List<CharacterInfo> GetCharactersByName(AssetLibraryInfo assetLibrary)
    {
        return GetCharactersCached(assetLibrary, ensureFolder: true)
            .OrderBy(character => character.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<CharacterInfo> GetCharactersByCode(AssetLibraryInfo assetLibrary)
    {
        return GetCharactersCached(assetLibrary, ensureFolder: false)
            .OrderBy(character => character.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<CharacterInfo> GetCharactersByFolderName(AssetLibraryInfo assetLibrary)
    {
        return GetCharactersCached(assetLibrary, ensureFolder: false)
            .OrderBy(character => Path.GetFileName(character.Path), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 按"显示名或英文代号"查一个角色（不区分大小写），查不到返回 <c>null</c>。
    ///
    /// 【为什么放在这儿】剧情编辑器里到处要查角色（预览、数据归一、弹窗候选），
    /// 原来是在窗口里写「拷一份角色表 → LINQ FirstOrDefault」。规则一旦有两份，
    /// 迟早会有一处忘了带 Code、或者先匹配了别的字段。现在只有这一条口径。
    /// </summary>
    public CharacterInfo? ResolveCharacter(AssetLibraryInfo assetLibrary, string nameOrCode)
    {
        var normalized = nameOrCode.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        // 直接在缓存本体上找，不再 ToList 拷一份 —— 这是编辑器最常调的一条。
        return GetCharactersCached(assetLibrary, ensureFolder: false)
            .FirstOrDefault(character =>
                string.Equals(character.Name, normalized, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(character.Code, normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>角色表本体（缓存）。调用方只读，别就地改。</summary>
    private List<CharacterInfo> GetCharactersCached(AssetLibraryInfo assetLibrary, bool ensureFolder)
    {
        var characterFolderPath = WorkspacePathUtility.GetCharacterFolderPath(assetLibrary);
        if (!Directory.Exists(characterFolderPath))
        {
            if (!ensureFolder)
            {
                return [];
            }

            Directory.CreateDirectory(characterFolderPath);
        }

        var writeTimeUtc = Directory.GetLastWriteTimeUtc(characterFolderPath);
        if (_cachedCharacters is not null &&
            string.Equals(_cachedCharacterFolderPath, characterFolderPath, StringComparison.OrdinalIgnoreCase) &&
            _cachedCharacterFolderWriteTimeUtc == writeTimeUtc)
        {
            return _cachedCharacters;
        }

        var directories = Directory.EnumerateDirectories(characterFolderPath).ToList();
        var characters = directories.Select(ReadCharacterInfo).ToList();

        // 别名要解析出"素材到底在哪个目录"，而解析得先知道全部角色（按代号找被绑定的那个）。
        // 所以放在枚举完成后做一遍，而不是塞进 ReadCharacterInfo —— 那个只看得到一个目录。
        characters = ResolveCharacterLinks(characters);
        _cachedCharacterFolderPath = characterFolderPath;
        _cachedCharacterFolderWriteTimeUtc = writeTimeUtc;
        _cachedCharacters = characters;
        return characters;
    }

    private void InvalidateCharacterCache()
    {
        _cachedCharacters = null;
        _cachedCharacterFolderPath = null;
    }

    public CharacterInfo CreateCharacter(AssetLibraryInfo assetLibrary, CharacterEditorInput input)
    {
        var characterFolderName = TextUtility.SanitizeCharacterFolderName(input.Code);
        var characterPath = Path.Combine(WorkspacePathUtility.GetCharacterFolderPath(assetLibrary), characterFolderName);
        if (Directory.Exists(characterPath))
        {
            throw new IOException($"同名英文代号已存在：{input.Code}");
        }

        Directory.CreateDirectory(characterPath);
        EnsureCharacterSubfolders(characterPath);
        WriteCharacterMeta(characterPath, input);
        return ReadCharacterInfo(characterPath);
    }

    public CharacterInfo RenameCharacter(AssetLibraryInfo assetLibrary, CharacterInfo character, CharacterEditorInput input)
    {
        if (!Directory.Exists(character.Path))
        {
            throw new DirectoryNotFoundException(character.Path);
        }

        var newFolderName = TextUtility.SanitizeCharacterFolderName(input.Code);
        var newPath = Path.Combine(WorkspacePathUtility.GetCharacterFolderPath(assetLibrary), newFolderName);
        if (!FileSystemUtility.PathsEqual(character.Path, newPath))
        {
            if (Directory.Exists(newPath))
            {
                throw new IOException($"同名英文代号已存在：{input.Code}");
            }

            Directory.Move(character.Path, newPath);
        }

        // 别名不建自己的图层子目录（素材在被绑定角色那边），
        // 只补普通角色的四层目录 + 预览目录。
        var linkedCode = ReadLinkedCodeFromMeta(newPath);
        if (string.IsNullOrWhiteSpace(linkedCode))
        {
            EnsureCharacterSubfolders(newPath);
        }

        WriteCharacterMeta(newPath, input);
        if (!string.Equals(character.Code, input.Code, StringComparison.Ordinal))
        {
            UpdateLinkedAliases(assetLibrary, character.Code, input.Code);
        }

        return GetCharactersCached(assetLibrary, ensureFolder: false)
            .FirstOrDefault(item => FileSystemUtility.PathsEqual(item.Path, newPath))
            ?? ReadCharacterInfo(newPath);
    }

    private void UpdateLinkedAliases(AssetLibraryInfo assetLibrary, string oldCode, string newCode)
    {
        var characterFolderPath = WorkspacePathUtility.GetCharacterFolderPath(assetLibrary);
        if (!Directory.Exists(characterFolderPath))
        {
            return;
        }

        var changed = false;
        foreach (var directory in Directory.EnumerateDirectories(characterFolderPath))
        {
            var meta = ReadCharacterMeta(directory);
            if (meta is null ||
                string.IsNullOrWhiteSpace(meta.LinkedToCode) ||
                !string.Equals(meta.LinkedToCode, oldCode, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            meta.LinkedToCode = newCode;
            try
            {
                WriteCharacterMetaFile(directory, meta);
                changed = true;
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"更新别名绑定失败：{directory}", error);
            }
        }

        if (changed)
        {
            InvalidateCharacterCache();
        }
    }

    /// <summary>删除整个角色目录（调用方负责先确认引用与备份清理）。</summary>
    public void DeleteCharacter(CharacterInfo character)
    {
        if (!Directory.Exists(character.Path))
        {
            throw new DirectoryNotFoundException(character.Path);
        }

        // 别名只删自己那个目录（里面只有 character.json），不碰被绑定角色的素材 ——
        // 这正是别名设计成"独立目录 + 指针"的好处。
        RecycleBinUtility.DeleteDirectory(character.Path);
        InvalidateCharacterCache();
    }

    /// <summary>
    /// 有哪些别名绑定到了这个角色。删主角色之前要问一句 ——
    /// 主角色删了，这些别名会变成孤儿（素材全空，列表里还在）。
    /// </summary>
    public List<CharacterInfo> GetLinkedAliases(AssetLibraryInfo assetLibrary, CharacterInfo character)
    {
        if (character.IsLinked)
        {
            return [];
        }

        return GetCharactersCached(assetLibrary, ensureFolder: false)
            .Where(candidate => candidate.IsLinked &&
                string.Equals(candidate.LinkedToCode, character.Code, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public void EnsureCharacterSubfolders(string characterPath)
    {
        var character = new CharacterInfo(string.Empty, string.Empty, string.Empty, characterPath);
        Directory.CreateDirectory(CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Cloth));
        Directory.CreateDirectory(CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Face));
        Directory.CreateDirectory(CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Adorn));
        Directory.CreateDirectory(CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Vfx));
        Directory.CreateDirectory(WorkspacePathUtility.GetCharacterPortraitPreviewFolderPath(character));
    }

    public CharacterInfo ReadCharacterInfo(string characterPath)
    {
        var meta = ReadCharacterMeta(characterPath);
        var metaPath = Path.Combine(characterPath, CharacterMetaFileName);
        if (meta is not null && File.Exists(metaPath))
        {
            return new CharacterInfo(
                string.IsNullOrWhiteSpace(meta.Name) ? Path.GetFileName(characterPath) : meta.Name!,
                string.IsNullOrWhiteSpace(meta.Code) ? Path.GetFileName(characterPath) : meta.Code!,
                ColorUtility.NormalizeLegacyCharacterColor(meta.ColorHex),
                characterPath);
        }

        var fallbackCode = Path.GetFileName(characterPath);
        return new CharacterInfo(fallbackCode, fallbackCode, ColorUtility.DefaultCharacterColorHex, characterPath);
    }

    public CharacterPortraitCanvasProfile? GetPortraitCanvasProfile(CharacterInfo character)
    {
        return ReadCharacterMeta(character.ResolvedAssetPath)?.PortraitCanvas;
    }

    public void SavePortraitCanvasProfile(CharacterInfo character, CharacterPortraitCanvasProfile profile)
    {
        var meta = ReadOrCreateCharacterMeta(character.ResolvedAssetPath, character);
        meta.PortraitCanvas = profile;
        WriteCharacterMetaFile(character.ResolvedAssetPath, meta);
    }

    public CharacterPortraitCheckpoint? GetPortraitCheckpoint(CharacterInfo character, string imagePath)
    {
        var meta = ReadCharacterMeta(character.ResolvedAssetPath);
        var key = GetPortraitCheckpointKey(character, imagePath);
        return meta?.PortraitCheckpoints is { } checkpoints &&
            checkpoints.TryGetValue(key, out var checkpoint)
                ? checkpoint
                : null;
    }

    public void SavePortraitCheckpoint(
        CharacterInfo character,
        string imagePath,
        CharacterPortraitCheckpoint checkpoint)
    {
        var meta = ReadOrCreateCharacterMeta(character.ResolvedAssetPath, character);
        meta.PortraitCheckpoints ??= new Dictionary<string, CharacterPortraitCheckpoint>(StringComparer.OrdinalIgnoreCase);
        meta.PortraitCheckpoints[GetPortraitCheckpointKey(character, imagePath)] = checkpoint;
        WriteCharacterMetaFile(character.ResolvedAssetPath, meta);
    }

    public void ClearPortraitCheckpoints(CharacterInfo character, IReadOnlyList<string> imagePaths)
    {
        if (imagePaths.Count == 0)
        {
            return;
        }

        var meta = ReadCharacterMeta(character.ResolvedAssetPath);
        if (meta?.PortraitCheckpoints is not { } checkpoints)
        {
            return;
        }

        var removed = false;
        foreach (var imagePath in imagePaths)
        {
            removed |= checkpoints.Remove(GetPortraitCheckpointKey(character, imagePath));
        }

        if (removed)
        {
            WriteCharacterMetaFile(character.ResolvedAssetPath, meta);
        }
    }

    /// <summary>图层重命名/重排后把未应用检查点的键按位置迁到新文件名。</summary>
    public void MigratePortraitCheckpoints(
        CharacterInfo character,
        IReadOnlyList<string> beforePaths,
        IReadOnlyList<string> afterPaths)
    {
        if (beforePaths.Count == 0 || afterPaths.Count == 0)
        {
            return;
        }

        var meta = ReadCharacterMeta(character.ResolvedAssetPath);
        if (meta?.PortraitCheckpoints is not { Count: > 0 } checkpoints)
        {
            return;
        }

        var count = Math.Min(beforePaths.Count, afterPaths.Count);
        var keyRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < count; index++)
        {
            var oldKey = GetPortraitCheckpointKey(character, beforePaths[index]);
            var newKey = GetPortraitCheckpointKey(character, afterPaths[index]);
            if (!string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase))
            {
                keyRenames[oldKey] = newKey;
            }
        }

        if (keyRenames.Count == 0)
        {
            return;
        }

        var updated = new Dictionary<string, CharacterPortraitCheckpoint>(StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var (key, checkpoint) in checkpoints)
        {
            var targetKey = keyRenames.TryGetValue(key, out var newKey) ? newKey : key;
            changed |= !string.Equals(targetKey, key, StringComparison.OrdinalIgnoreCase);
            updated[targetKey] = checkpoint;
        }

        if (!changed)
        {
            return;
        }

        meta.PortraitCheckpoints = updated;
        WriteCharacterMetaFile(character.ResolvedAssetPath, meta);
    }

    /// <summary>
    /// 读角色 meta；没有就兜一个新对象（**不落盘**，由调用方决定何时写）。
    ///
    /// 【两个参数为什么要分开】meta 文件在 <paramref name="characterPath"/>（别名是自己的目录），
    /// 而兜底对象的 Name/Code/ColorHex 要用**逻辑角色** <paramref name="character"/> 的值 ——
    /// 别名读写的是被绑定角色的那份 meta，用别名自己的目录名去填名字就错了。
    /// </summary>
    private CharacterMeta ReadOrCreateCharacterMeta(string characterPath, CharacterInfo character)
    {
        return ReadCharacterMeta(characterPath) ?? new CharacterMeta
        {
            Name = character.Name,
            Code = character.Code,
            ColorHex = character.ColorHex
        };
    }

    private static string GetPortraitCheckpointKey(CharacterInfo character, string imagePath)
    {
        // 基准必须是**素材目录**：别名角色的图层躺在被绑定角色的目录下，
        // 用 character.Path 算会得到带 ../ 的路径，检查点键就对不上了。
        var relativePath = Path.GetRelativePath(character.ResolvedAssetPath, imagePath);
        return relativePath.Replace('\\', '/');
    }

    private void WriteCharacterMetaFile(string characterPath, CharacterMeta meta)
    {
        var metaPath = Path.Combine(characterPath, CharacterMetaFileName);
        var tempPath = metaPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(meta, _jsonOptions));
            File.Move(tempPath, metaPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private CharacterMeta? ReadCharacterMeta(string characterPath)
    {
        var metaPath = Path.Combine(characterPath, CharacterMetaFileName);
        if (!File.Exists(metaPath))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<CharacterMeta>(File.ReadAllText(metaPath));
        }
        catch
        {
            return null;
        }
    }

    private void WriteCharacterMeta(string characterPath, CharacterEditorInput input)
    {
        // 改名/改色不能把已经保存的画布变换和检查点冲掉。
        var existingMeta = ReadCharacterMeta(characterPath);
        var meta = new CharacterMeta
        {
            Name = input.Name,
            Code = input.Code,
            ColorHex = input.ColorHex,
            // ⚠️ 绑定关系必须原样带过去：别名改个名不该把自己变成独立角色。
            LinkedToCode = existingMeta?.LinkedToCode,
            PortraitCanvas = existingMeta?.PortraitCanvas,
            PortraitCheckpoints = existingMeta?.PortraitCheckpoints
        };
        WriteCharacterMetaFile(characterPath, meta);
        // 名字 / 代号 / 颜色写过了 —— 目录 mtime 这一条兜不住（改的是文件不是目录），
        // 所以显式作废一次，免得界面还拿着旧的显示名。
        InvalidateCharacterCache();
    }

    // ---------------- 角色绑定（别名） ----------------

    /// <summary>
    /// 解析别名角色的素材目录。
    ///
    /// 规则：<c>LinkedToCode</c> 非空 → 在同一个素材库里按**代号**找那个角色，
    /// 把它的目录填进 <c>AssetPath</c>。找不到（被绑定的角色被删了，或旧数据里的代号没同步）
    /// 就当作未绑定处理，免得整个角色从列表里消失。正常改代号时，<see cref="RenameCharacter"/>
    /// 会同步迁移别名的 <c>LinkedToCode</c>。
    ///
    /// 【为什么按代号不按目录名】代号是角色的稳定标识（目录名由它 sanitize 而来，
    /// 改代号时目录也跟着迁）；而且界面上选的就是代号。
    /// </summary>
    private List<CharacterInfo> ResolveCharacterLinks(List<CharacterInfo> characters)
    {
        if (characters.Count == 0)
        {
            return characters;
        }

        var linkedCodes = characters
            .Select(character => (Character: character, LinkedCode: ReadLinkedCodeFromMeta(character.Path)))
            .ToList();
        if (!linkedCodes.Any(item => item.LinkedCode is not null))
        {
            return characters;
        }

        var byCode = characters
            .GroupBy(character => character.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var resolved = new List<CharacterInfo>(characters.Count);
        foreach (var (character, linkedCode) in linkedCodes)
        {
            if (string.IsNullOrWhiteSpace(linkedCode) ||
                !byCode.TryGetValue(linkedCode, out var target) ||
                FileSystemUtility.PathsEqual(target.Path, character.Path))
            {
                resolved.Add(character);
                continue;
            }

            resolved.Add(character with
            {
                LinkedToCode = linkedCode,
                AssetPath = target.Path
            });
        }

        return resolved;
    }

    /// <summary>
    /// 判断一条角色信息是不是别名（只读角色）。
    /// 判定口径只此一处，界面与编辑入口都用它。
    /// </summary>
    public static bool IsCharacterLinked(CharacterInfo character) => character.IsLinked;

    /// <summary>按代号在素材库里找角色（别名解析目标用）。</summary>
    public CharacterInfo? FindCharacterByCode(AssetLibraryInfo assetLibrary, string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        return GetCharactersCached(assetLibrary, ensureFolder: false)
            .FirstOrDefault(character => string.Equals(character.Code, code, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 创建**别名角色**：只写自己的 character.json，不建图层目录、不复制素材。
    ///
    /// 别名可以修改的只有名字 / 代号 / 代表色（用户 2026-12-03 的规矩），
    /// 其它数据全部沿用被绑定的那个角色，因此这里不碰它的素材。
    /// </summary>
    public CharacterInfo CreateLinkedCharacter(
        AssetLibraryInfo assetLibrary,
        CharacterEditorInput input,
        string linkedToCode)
    {
        if (string.IsNullOrWhiteSpace(linkedToCode))
        {
            throw new ArgumentException("绑定目标不能为空。", nameof(linkedToCode));
        }

        var target = FindCharacterByCode(assetLibrary, linkedToCode);
        if (target is null)
        {
            throw new DirectoryNotFoundException($"要绑定的角色不存在：{linkedToCode}");
        }

        if (target.IsLinked)
        {
            // 别名不能再被绑定：否则链式解析要递归，而且"改一处同步两处"的坑又回来了。
            throw new InvalidOperationException($"不能绑定到别名角色：{target.Name}（{target.Code}）");
        }

        var characterFolderName = TextUtility.SanitizeCharacterFolderName(input.Code);
        var characterPath = Path.Combine(WorkspacePathUtility.GetCharacterFolderPath(assetLibrary), characterFolderName);
        if (Directory.Exists(characterPath))
        {
            throw new IOException($"同名英文代号已存在：{input.Code}");
        }

        Directory.CreateDirectory(characterPath);
        var meta = new CharacterMeta
        {
            Name = input.Name,
            Code = input.Code,
            ColorHex = input.ColorHex,
            LinkedToCode = target.Code
        };
        WriteCharacterMetaFile(characterPath, meta);
        InvalidateCharacterCache();

        return new CharacterInfo(input.Name, input.Code, input.ColorHex, characterPath, target.Code, target.Path);
    }

    /// <summary>读出角色记的绑定代号（公开版，给界面判断用）。</summary>
    public string? GetLinkedCode(CharacterInfo character) =>
        string.IsNullOrWhiteSpace(character.LinkedToCode)
            ? ReadLinkedCodeFromMeta(character.Path)
            : character.LinkedToCode;

    /// <summary>
    /// 读角色目录里记的绑定代号。统一走 ReadCharacterMeta（同一套反序列化口径），
    /// 读坏了当作没绑定 —— 宁可多显示一个空角色，也不让它从列表里消失。
    /// </summary>
    private string? ReadLinkedCodeFromMeta(string characterPath)
    {
        var linked = ReadCharacterMeta(characterPath)?.LinkedToCode;
        return string.IsNullOrWhiteSpace(linked) ? null : linked;
    }
}
