using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;

namespace GalExcleTools.Services;

internal readonly record struct XlsxCell(string? Text, double? Number)
{
    public static XlsxCell Blank => default;

    public static XlsxCell FromText(string? text) => new(text, null);

    public static XlsxCell FromNumber(double value) => new(null, value);
}

internal sealed class XlsxSheet
{
    public XlsxSheet(string name)
    {
        Name = name ?? "Sheet";
    }

    public string Name { get; set; }

    internal List<List<XlsxCell>> Rows { get; } = [];

    /// <summary>列宽（字符数），按列顺序给出；不足的列用 Excel 默认宽度。</summary>
    public List<double> ColumnWidths { get; } = [];

    /// <summary>第一行视为表头：加粗、灰底、居中、冻结并参与筛选。</summary>
    public bool FreezeHeader { get; set; } = true;

    public bool AutoFilter { get; set; } = true;

    /// <summary>
    /// 加一行。数字（byte/short/int/long/float/double/decimal）写为数值单元格，
    /// 其余写为文本；布尔值写成“是 / 否”。null 留空。
    /// </summary>
    public void AddRow(params object?[] values)
    {
        var row = new List<XlsxCell>(values.Length);
        foreach (var value in values)
        {
            if (value is null)
            {
                row.Add(XlsxCell.Blank);
            }
            else if (value is bool flag)
            {
                row.Add(XlsxCell.FromText(flag ? "是" : "否"));
            }
            else if (value is sbyte or byte or short or ushort or int or uint or long or ulong
                     or float or double or decimal)
            {
                var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                row.Add(double.IsFinite(number) ? XlsxCell.FromNumber(number) : XlsxCell.Blank);
            }
            else
            {
                row.Add(XlsxCell.FromText(Convert.ToString(value, CultureInfo.InvariantCulture)));
            }
        }

        Rows.Add(row);
    }
}

/// <summary>
/// 不依赖第三方库的最小 XLSX 写入：多工作表、表头样式、边框、自动换行、冻结首行、
/// 自动筛选和列宽。只写值，不写公式、图片或批注。
///
/// <para>项目此前没有 Excel 依赖；为了一个导出引入大包不值，所以直接按 OOXML 结构
/// 写 zip。所有工作簿都先写临时文件再替换，避免写一半把旧文件弄坏。</para>
/// </summary>
internal static class XlsxWorkbookWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly char[] InvalidSheetChars = [':', '\\', '/', '?', '*', '[', ']'];

    public static void Write(string path, IEnumerable<XlsxSheet> sheets)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(sheets);

        var sheetList = sheets.ToList();
        if (sheetList.Count == 0)
        {
            throw new ArgumentException("工作簿至少需要一个工作表。", nameof(sheets));
        }

        var names = CreateSheetNames(sheetList);
        var bytes = BuildWorkbook(sheetList, names);

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporaryPath, bytes);
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch
                {
                    // 临时文件清不掉不覆盖真正的写盘错误。
                }
            }
        }
    }

    /// <summary>
    /// 给调用方预先分配工作表名（比如要保留“香盘表”等固定名时）。先后顺序决定谁保留原名。
    /// </summary>
    internal static string CreateUniqueSheetName(string? rawName, ISet<string> usedNames)
    {
        var name = SanitizeSheetName(rawName);
        var baseName = name;
        var suffixIndex = 2;
        while (!usedNames.Add(name))
        {
            var suffix = $" ({suffixIndex++})";
            var prefixLength = Math.Max(1, 31 - suffix.Length);
            var prefix = baseName.Length > prefixLength
                ? baseName[..prefixLength].TrimEnd('\'')
                : baseName;
            if (prefix.Length == 0)
            {
                prefix = "Sheet";
            }

            name = prefix + suffix;
        }

        return name;
    }

    private static List<string> CreateSheetNames(IReadOnlyList<XlsxSheet> sheets)
    {
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(sheets.Count);
        foreach (var sheet in sheets)
        {
            result.Add(CreateUniqueSheetName(sheet.Name, usedNames));
        }

        return result;
    }

    private static string SanitizeSheetName(string? rawName)
    {
        var source = rawName ?? string.Empty;
        var builder = new StringBuilder(source.Length);
        foreach (var character in source)
        {
            if (character == '\'' || char.IsControl(character) || InvalidSheetChars.Contains(character))
            {
                builder.Append('_');
            }
            else
            {
                builder.Append(character);
            }
        }

        var name = builder.ToString().Trim();
        name = name.Trim('\'');
        if (name.Length == 0)
        {
            name = "Sheet";
        }

        if (name.Length > 31)
        {
            name = name[..31].TrimEnd('\'');
        }

        return name.Length == 0 ? "Sheet" : name;
    }

    private static byte[] BuildWorkbook(IReadOnlyList<XlsxSheet> sheets, IReadOnlyList<string> sheetNames)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddXmlEntry(archive, "[Content_Types].xml", BuildContentTypes(sheets.Count));
            AddXmlEntry(archive, "_rels/.rels", BuildRootRelationships());
            AddXmlEntry(archive, "xl/workbook.xml", BuildWorkbookXml(sheetNames));
            AddXmlEntry(archive, "xl/_rels/workbook.xml.rels", BuildWorkbookRelationships(sheets.Count));
            AddXmlEntry(archive, "xl/styles.xml", BuildStylesXml());
            for (var index = 0; index < sheets.Count; index++)
            {
                AddXmlEntry(
                    archive,
                    $"xl/worksheets/sheet{index + 1}.xml",
                    BuildWorksheetXml(sheets[index], isFirstSheet: index == 0));
            }
        }

        return stream.ToArray();
    }

    private static void AddXmlEntry(ZipArchive archive, string path, string xml)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = Utf8NoBom.GetBytes(xml);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string BuildContentTypes(int sheetCount)
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        builder.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        builder.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        builder.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        builder.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        for (var index = 1; index <= sheetCount; index++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"<Override PartName=\"/xl/worksheets/sheet{index}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
        }

        builder.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
        builder.Append("</Types>");
        return builder.ToString();
    }

    private static string BuildRootRelationships() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
        "</Relationships>";

    private static string BuildWorkbookXml(IReadOnlyList<string> sheetNames)
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        builder.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        builder.Append("<bookViews><workbookView xWindow=\"0\" yWindow=\"0\" windowWidth=\"24000\" windowHeight=\"12000\" activeTab=\"0\"/></bookViews>");
        builder.Append("<sheets>");
        for (var index = 0; index < sheetNames.Count; index++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"<sheet name=\"{XmlText(sheetNames[index])}\" sheetId=\"{index + 1}\" r:id=\"rId{index + 1}\"/>");
        }

        builder.Append("</sheets></workbook>");
        return builder.ToString();
    }

    private static string BuildWorkbookRelationships(int sheetCount)
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        builder.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (var index = 1; index <= sheetCount; index++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"<Relationship Id=\"rId{index}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{index}.xml\"/>");
        }

        builder.Append(CultureInfo.InvariantCulture, $"<Relationship Id=\"rId{sheetCount + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        builder.Append("</Relationships>");
        return builder.ToString();
    }

    private static string BuildStylesXml() =>
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
          <fonts count="2">
            <font><sz val="11"/><name val="Microsoft YaHei"/><family val="2"/></font>
            <font><b/><sz val="11"/><name val="Microsoft YaHei"/><family val="2"/></font>
          </fonts>
          <fills count="3">
            <fill><patternFill patternType="none"/></fill>
            <fill><patternFill patternType="gray125"/></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FFF2F2F2"/><bgColor indexed="64"/></patternFill></fill>
          </fills>
          <borders count="2">
            <border><left/><right/><top/><bottom/><diagonal/></border>
            <border>
              <left style="thin"><color rgb="FFD9D9D9"/></left>
              <right style="thin"><color rgb="FFD9D9D9"/></right>
              <top style="thin"><color rgb="FFD9D9D9"/></top>
              <bottom style="thin"><color rgb="FFD9D9D9"/></bottom>
              <diagonal/>
            </border>
          </borders>
          <cellStyleXfs count="1">
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0"/>
          </cellStyleXfs>
          <cellXfs count="4">
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
            <xf numFmtId="0" fontId="1" fillId="2" borderId="1" xfId="0" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1">
              <alignment horizontal="center" vertical="center" wrapText="1"/>
            </xf>
            <xf numFmtId="0" fontId="0" fillId="0" borderId="1" xfId="0" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1">
              <alignment horizontal="left" vertical="top" wrapText="1"/>
            </xf>
            <xf numFmtId="0" fontId="0" fillId="0" borderId="1" xfId="0" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1">
              <alignment horizontal="right" vertical="top"/>
            </xf>
          </cellXfs>
          <cellStyles count="1">
            <cellStyle name="Normal" xfId="0" builtinId="0"/>
          </cellStyles>
        </styleSheet>
        """;

    private static string BuildWorksheetXml(XlsxSheet sheet, bool isFirstSheet)
    {
        var rowCount = sheet.Rows.Count;
        var maxColumns = 0;
        foreach (var row in sheet.Rows)
        {
            maxColumns = Math.Max(maxColumns, row.Count);
        }

        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        builder.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
        builder.Append(CultureInfo.InvariantCulture, $"<dimension ref=\"A1:{(maxColumns > 0 && rowCount > 0 ? $"{ColumnName(maxColumns)}{rowCount}" : "A1")}\"/>");
        builder.Append("<sheetViews><sheetView");
        if (isFirstSheet)
        {
            builder.Append(" tabSelected=\"1\"");
        }

        builder.Append(" workbookViewId=\"0\">");
        if (sheet.FreezeHeader && rowCount > 0)
        {
            builder.Append("<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/>");
            builder.Append("<selection pane=\"bottomLeft\" activeCell=\"A2\" sqref=\"A2\"/>");
        }

        builder.Append("</sheetView></sheetViews>");
        builder.Append("<sheetFormatPr defaultRowHeight=\"15\"/>");

        if (sheet.ColumnWidths.Count > 0)
        {
            builder.Append("<cols>");
            for (var index = 0; index < sheet.ColumnWidths.Count; index++)
            {
                var width = sheet.ColumnWidths[index];
                if (!double.IsFinite(width) || width <= 0)
                {
                    continue;
                }

                builder.Append(CultureInfo.InvariantCulture, $"<col min=\"{index + 1}\" max=\"{index + 1}\" width=\"{width.ToString("0.##", CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
            }

            builder.Append("</cols>");
        }

        builder.Append("<sheetData>");
        for (var rowIndex = 0; rowIndex < sheet.Rows.Count; rowIndex++)
        {
            var row = sheet.Rows[rowIndex];
            var rowNumber = rowIndex + 1;
            builder.Append(CultureInfo.InvariantCulture, $"<row r=\"{rowNumber}\">");
            for (var columnIndex = 0; columnIndex < row.Count; columnIndex++)
            {
                var cell = row[columnIndex];
                var style = rowIndex == 0 ? 1 : cell.Number is not null ? 3 : 2;
                var reference = $"{ColumnName(columnIndex + 1)}{rowNumber}";
                if (cell.Text is not null)
                {
                    if (cell.Text.Length == 0)
                    {
                        continue;
                    }

                    builder.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" s=\"{style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{XmlText(cell.Text)}</t></is></c>");
                }
                else if (cell.Number is { } number && double.IsFinite(number))
                {
                    builder.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" s=\"{style}\"><v>{number.ToString("R", CultureInfo.InvariantCulture)}</v></c>");
                }
            }

            builder.Append("</row>");
        }

        builder.Append("</sheetData>");

        if (sheet.AutoFilter && rowCount > 0 && maxColumns > 0)
        {
            builder.Append(CultureInfo.InvariantCulture, $"<autoFilter ref=\"A1:{ColumnName(maxColumns)}{rowCount}\"/>");
        }

        builder.Append("<pageMargins left=\"0.7\" right=\"0.7\" top=\"0.75\" bottom=\"0.75\" header=\"0.3\" footer=\"0.3\"/>");
        builder.Append("</worksheet>");
        return builder.ToString();
    }

    private static string ColumnName(int index)
    {
        var builder = new StringBuilder();
        while (index > 0)
        {
            index--;
            builder.Insert(0, (char)('A' + index % 26));
            index /= 26;
        }

        return builder.ToString();
    }

    /// <summary>
    /// XML 文本/属性值统一出口：跳过 XML 1.0 不允许的字符和孤立代理项，保留制表换行回车；
    /// 截到 Excel 单元格上限（32767）后再转义。工作表名也走这里，所以名字里不会带坏字符。
    /// </summary>
    private static string XmlText(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(raw.Length, 32767));
        for (var index = 0; index < raw.Length; index++)
        {
            var character = raw[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 < raw.Length && char.IsLowSurrogate(raw[index + 1]))
                {
                    builder.Append(character);
                    builder.Append(raw[++index]);
                }

                continue;
            }

            if (char.IsLowSurrogate(character))
            {
                continue;
            }

            if (character == '\t' || character == '\n' || character == '\r' ||
                (character >= 0x20 && character != '\uFFFE' && character != '\uFFFF'))
            {
                builder.Append(character);
            }

            if (builder.Length >= 32767)
            {
                break;
            }
        }

        if (builder.Length > 0 && char.IsHighSurrogate(builder[^1]))
        {
            builder.Length--;
        }

        return SecurityElement.Escape(builder.ToString()) ?? string.Empty;
    }
}
