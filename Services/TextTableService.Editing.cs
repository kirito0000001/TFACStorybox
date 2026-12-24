using System;
using System.IO;
using System.Text.Json;

namespace GalExcleTools.Services;

internal sealed partial class TextTableService
{
    /// <summary>
    /// 改一行的正文并存盘。
    /// 按 <paramref name="stableRowId"/> 定位，不按行号：行号会随插删漂移。
    /// </summary>
    /// <param name="rowIndex">改的是第几行（0 起），用来更新章节的"最后编辑到哪一行"。</param>
    public bool TryUpdateText(
        ChapterInfo chapter,
        string stableRowId,
        string newText,
        out int rowIndex,
        out string? error) =>
        TryUpdateField(chapter, stableRowId, "Tesxt", newText ?? string.Empty, "正文", out rowIndex, out error);

    /// <summary>
    /// 改一行的说话人（<c>TalkChar</c>）并存盘。
    /// 存什么由调用方决定：能对上角色卡的显示名翻成代号，对不上的名字原样存。
    /// </summary>
    public bool TryUpdateSpeaker(
        ChapterInfo chapter,
        string stableRowId,
        string newSpeaker,
        out int rowIndex,
        out string? error) =>
        TryUpdateField(chapter, stableRowId, "TalkChar", newSpeaker?.Trim() ?? string.Empty, "说话人", out rowIndex, out error);

    private bool TryUpdateField(
        ChapterInfo chapter,
        string stableRowId,
        string column,
        string value,
        string fieldLabel,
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

            document.Rows[index].Set(column, value);
            _repository.Save(chapter, document);
            rowIndex = index;
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException
                or FormatException or JsonException)
        {
            error = exception.Message;
            ToolboxLog.Warn($"[文本] 保存{fieldLabel}失败：{chapter.Code} / {stableRowId}", exception);
            return false;
        }
    }
}
