using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

internal sealed partial class TextTableService
{
    /// <summary>
    /// 改一行的正文并存盘。
    ///
    /// 【为什么按 <paramref name="stableRowId"/> 找，不按行号】行号会随着插删漂移，
    /// 而 <see cref="StoryRow.StableId"/> 不会 —— 项目里 TODO 备注就是因为按行号定位
    /// 贴错过句子，那次之后统一改成认 id。
    /// </summary>
    /// <param name="rowIndex">改的是第几行（0 起），用来更新章节的"最后编辑到哪一行"。</param>
    public bool TryUpdateText(
        ChapterInfo chapter,
        string stableRowId,
        string newText,
        out int rowIndex,
        out string? error)
    {
        rowIndex = -1;
        error = null;

        try
        {
            if (!_repository.Exists(chapter))
            {
                error = "章节文件不存在。";
                return false;
            }

            var document = _repository.Load(chapter);
            var index = document.Rows.FindIndex(row =>
                string.Equals(row.StableId, stableRowId, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                error = "这一句已经不在章节里了（可能刚被删掉）。";
                return false;
            }

            document.Rows[index].Set("Tesxt", newText ?? string.Empty);
            _repository.Save(chapter, document);
            rowIndex = index;
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException
                or FormatException or JsonException)
        {
            error = exception.Message;
            ToolboxLog.Warn($"[文本] 保存正文失败：{chapter.Code} / {stableRowId}", exception);
            return false;
        }
    }

    /// <summary>
    /// 改一行的说话人（<c>TalkChar</c>）并存盘。
    ///
    /// 定位口径和改正文完全一样：认 <see cref="StoryRow.StableId"/>，不认行号 ——
    /// 行号会随着插删漂移，按行号找会改错人。
    ///
    /// 存什么由调用方决定：文本分区那边会把"能对上角色卡的中文名"翻成代号再交进来
    ///（和剧情编辑器 <c>ResolveStorageValue</c> 的口径一致），对不上的名字原样存。
    /// </summary>
    public bool TryUpdateSpeaker(
        ChapterInfo chapter,
        string stableRowId,
        string newSpeaker,
        out int rowIndex,
        out string? error)
    {
        rowIndex = -1;
        error = null;

        try
        {
            if (!_repository.Exists(chapter))
            {
                error = "章节文件不存在。";
                return false;
            }

            var document = _repository.Load(chapter);
            var index = document.Rows.FindIndex(row =>
                string.Equals(row.StableId, stableRowId, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                error = "这一句已经不在章节里了（可能刚被删掉）。";
                return false;
            }

            document.Rows[index].Set("TalkChar", newSpeaker?.Trim() ?? string.Empty);
            _repository.Save(chapter, document);
            rowIndex = index;
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException
                or FormatException or JsonException)
        {
            error = exception.Message;
            ToolboxLog.Warn($"[文本] 保存说话人失败：{chapter.Code} / {stableRowId}", exception);
            return false;
        }
    }
}
