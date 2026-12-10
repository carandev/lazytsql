using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using LazyTsql.Core.Execution;

namespace LazyTsql.Output;

/// <summary>An Excel workbook (.xlsx) with one or more sheets: a bold, frozen header row and one row per result row.</summary>
public static class XlsxResultWriter
{
    public static void Write(Stream output, ResultSet resultSet)
    {
        using var workbook = new XlsxWorkbookWriter(output);
        var sink = workbook.AddSheet("Results");
        sink.Begin(resultSet.Columns);
        foreach (var row in resultSet.Rows) sink.Row(row);
    }

    public static void Write(Stream output, IReadOnlyList<ResultSet> resultSets)
    {
        using var workbook = new XlsxWorkbookWriter(output);
        for (var i = 0; i < resultSets.Count; i++)
        {
            var name = resultSets.Count == 1 ? "Results" : $"Result {i + 1}";
            var sink = workbook.AddSheet(name);
            sink.Begin(resultSets[i].Columns);
            foreach (var row in resultSets[i].Rows) sink.Row(row);
        }
    }
}

/// <summary>
/// Streams one or more worksheets into a single .xlsx workbook; disposing it finishes the active sheet and writes
/// the workbook metadata parts.
/// </summary>
public sealed class XlsxWorkbookWriter : IDisposable
{
    private readonly ZipArchive _zip;
    private readonly List<(int Index, string Name)> _sheets = [];
    private SheetSink? _activeSheet;
    private bool _disposed;

    public XlsxWorkbookWriter(Stream output)
    {
        _zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
    }

    /// <summary>Closes any previous sheet and opens a new worksheet entry for streaming rows.</summary>
    public IRowSink AddSheet(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _activeSheet?.Close();

        var index = _sheets.Count + 1;
        _sheets.Add((index, name));
        var entry = _zip.CreateEntry($"xl/worksheets/sheet{index}.xml", CompressionLevel.Fastest);
        _activeSheet = new SheetSink(entry.Open());
        return _activeSheet;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_sheets.Count == 0)
        {
            AddSheet("Results").Begin([]);
        }
        _activeSheet?.Close();

        WritePart("[Content_Types].xml", BuildContentTypes());
        WritePart("_rels/.rels", XlsxRowWriter.RootRelationships);
        WritePart("xl/workbook.xml", BuildWorkbook());
        WritePart("xl/_rels/workbook.xml.rels", BuildWorkbookRelationships());
        WritePart("xl/styles.xml", XlsxRowWriter.Styles);

        _zip.Dispose();
    }

    private string BuildContentTypes()
    {
        var overrides = string.Concat(_sheets.Select(s =>
            $"""<Override PartName="/xl/worksheets/sheet{s.Index}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>"""));
        return $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>{overrides}<Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>""";
    }

    private string BuildWorkbook()
    {
        var sheets = string.Concat(_sheets.Select(s =>
            $"""<sheet name="{EscapeXmlAttr(s.Name)}" sheetId="{s.Index}" r:id="rId{s.Index}"/>"""));
        return $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets>{sheets}</sheets></workbook>""";
    }

    private string BuildWorkbookRelationships()
    {
        var rels = string.Concat(_sheets.Select(s =>
            $"""<Relationship Id="rId{s.Index}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet{s.Index}.xml"/>"""));
        var stylesId = _sheets.Count + 1;
        return $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">{rels}<Relationship Id="rId{stylesId}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""";
    }

    private static string EscapeXmlAttr(string value) =>
        value.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

    private void WritePart(string name, string xml)
    {
        using var stream = _zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(xml);
    }

    private sealed class SheetSink(Stream stream) : IRowSink
    {
        private XmlWriter? _sheet;
        private string[] _columnNames = [];
        private int _rowNumber;
        private bool _closed;

        public void Begin(IReadOnlyList<ColumnInfo> columns)
        {
            if (_sheet is not null) throw new InvalidOperationException("The sheet has already begun.");
            if (columns.Count > XlsxRowWriter.MaxColumns) throw new InvalidOperationException($"Excel sheets hold at most {XlsxRowWriter.MaxColumns} columns. Export to CSV instead.");

            _columnNames = [.. Enumerable.Range(0, columns.Count).Select(XlsxRowWriter.ColumnName)];
            _sheet = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
            _sheet.WriteStartDocument(standalone: true);
            _sheet.WriteStartElement("worksheet", XlsxRowWriter.MainNamespace);
            _sheet.WriteRaw("""<sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>""");
            _sheet.WriteStartElement("sheetData", XlsxRowWriter.MainNamespace);

            _rowNumber = 1;
            StartRow();
            for (var i = 0; i < columns.Count; i++) TextCell(i, columns[i].Name, XlsxRowWriter.HeaderStyle);
            _sheet.WriteEndElement();
        }

        public void Row(object?[] values)
        {
            var sheet = _sheet ?? throw new InvalidOperationException("Begin must be called before Row.");
            if (_rowNumber > XlsxRowWriter.MaxRows) throw new InvalidOperationException($"Excel sheets hold at most {XlsxRowWriter.MaxRows} rows besides the header. Export to CSV instead.");

            _rowNumber++;
            StartRow();
            for (var i = 0; i < values.Length && i < _columnNames.Length; i++) Cell(i, values[i]);
            sheet.WriteEndElement();
        }

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            if (_sheet is null) Begin([]);
            _sheet!.WriteEndElement(); // sheetData
            _sheet.WriteEndElement(); // worksheet
            _sheet.WriteEndDocument();
            _sheet.Dispose();
            stream.Dispose();
        }

        private void StartRow()
        {
            _sheet!.WriteStartElement("row", XlsxRowWriter.MainNamespace);
            _sheet.WriteAttributeString("r", _rowNumber.ToString(CultureInfo.InvariantCulture));
        }

        private void Cell(int column, object? value)
        {
            switch (value)
            {
                case null:
                    return;
                case bool boolean:
                    RawCell(column, "b", null, boolean ? "1" : "0");
                    return;
                case byte or sbyte or short or ushort or int or uint:
                    RawCell(column, null, null, ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
                    return;
                case long or ulong or decimal or double or float when XlsxRowWriter.Number(value) is { } number:
                    RawCell(column, null, null, number);
                    return;
                case DateTime dateTime when dateTime >= XlsxRowWriter.FirstExactDate:
                    RawCell(column, null, dateTime.TimeOfDay == TimeSpan.Zero ? XlsxRowWriter.DateStyle : XlsxRowWriter.DateTimeStyle, dateTime.ToOADate().ToString("R", CultureInfo.InvariantCulture));
                    return;
                default:
                    TextCell(column, ValueFormatter.Format(value), style: null);
                    return;
            }
        }

        private void RawCell(int column, string? type, string? style, string value)
        {
            var sheet = _sheet!;
            sheet.WriteStartElement("c", XlsxRowWriter.MainNamespace);
            sheet.WriteAttributeString("r", Reference(column));
            if (type is not null) sheet.WriteAttributeString("t", type);
            if (style is not null) sheet.WriteAttributeString("s", style);
            sheet.WriteElementString("v", XlsxRowWriter.MainNamespace, value);
            sheet.WriteEndElement();
        }

        private void TextCell(int column, string text, string? style)
        {
            var sheet = _sheet!;
            sheet.WriteStartElement("c", XlsxRowWriter.MainNamespace);
            sheet.WriteAttributeString("r", Reference(column));
            sheet.WriteAttributeString("t", "inlineStr");
            if (style is not null) sheet.WriteAttributeString("s", style);
            sheet.WriteStartElement("is", XlsxRowWriter.MainNamespace);
            sheet.WriteStartElement("t", XlsxRowWriter.MainNamespace);
            sheet.WriteAttributeString("xml", "space", null, "preserve");
            sheet.WriteString(XlsxRowWriter.CellText(text));
            sheet.WriteEndElement();
            sheet.WriteEndElement();
            sheet.WriteEndElement();
        }

        private string Reference(int column) => _columnNames[column] + _rowNumber.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Writes the workbook as rows arrive, for result sets too large to hold in memory; disposing it completes the file.
/// Numbers, dates and bits become typed cells, NULL an empty cell, and everything else text, as the grid shows it.
/// </summary>
public sealed class XlsxRowWriter : IRowSink, IDisposable
{
    /// <summary>Rows a sheet holds below its header.</summary>
    public const int MaxRows = 1_048_575;

    internal const int MaxColumns = 16_384;
    private const int MaxCellText = 32_767;
    internal const string MainNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    // Excel keeps 15 significant digits; larger integers would silently change.
    private const long MaxExactInteger = 999_999_999_999_999;

    // Style indexes in styles.xml.
    internal const string HeaderStyle = "1";
    internal const string DateStyle = "2";
    internal const string DateTimeStyle = "3";

    // Excel counts 1900 as a leap year, so its serial numbers are off by one before March 1900.
    internal static readonly DateTime FirstExactDate = new(1900, 3, 1);

    private readonly XlsxWorkbookWriter _workbook;
    private readonly IRowSink _sheet;

    public XlsxRowWriter(Stream output)
    {
        _workbook = new XlsxWorkbookWriter(output);
        _sheet = _workbook.AddSheet("Results");
    }

    public void Begin(IReadOnlyList<ColumnInfo> columns) => _sheet.Begin(columns);

    public void Row(object?[] values) => _sheet.Row(values);

    public void Dispose() => _workbook.Dispose();

    /// <summary>The value as Excel would store it exactly, or null when it must stay text to keep every digit.</summary>
    internal static string? Number(object value) => value switch
    {
        long l when Math.Abs((decimal)l) <= MaxExactInteger => l.ToString(CultureInfo.InvariantCulture),
        ulong u when u <= MaxExactInteger => u.ToString(CultureInfo.InvariantCulture),
        decimal d when RoundTrips(d) => d.ToString(CultureInfo.InvariantCulture),
        double d when double.IsFinite(d) => d.ToString("R", CultureInfo.InvariantCulture),
        float f when float.IsFinite(f) => f.ToString("R", CultureInfo.InvariantCulture),
        _ => null,
    };

    private static bool RoundTrips(decimal value)
    {
        try
        {
            return (decimal)(double)value == value;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    /// <summary>Drops characters XML 1.0 cannot hold and cuts the text at the Excel cell limit.</summary>
    internal static string CellText(string text)
    {
        if (text.Length <= MaxCellText && text.All(XmlConvert.IsXmlChar) && !HasSurrogates(text)) return text;

        var builder = new StringBuilder(Math.Min(text.Length, MaxCellText));
        for (var i = 0; i < text.Length && builder.Length < MaxCellText; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                if (builder.Length + 2 > MaxCellText) break;
                builder.Append(c).Append(text[++i]);
            }
            else if (XmlConvert.IsXmlChar(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    // XmlConvert.IsXmlChar rejects each half of a surrogate pair, so text with any goes through the slow path.
    private static bool HasSurrogates(string text) => text.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF') >= 0;

    /// <summary>A, B, … Z, AA, AB, …</summary>
    internal static string ColumnName(int index)
    {
        var name = string.Empty;
        for (var n = index + 1; n > 0; n = (n - 1) / 26) name = (char)('A' + (n - 1) % 26) + name;
        return name;
    }

    internal const string RootRelationships = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>
        """;

    // Formats match the grid: yyyy-mm-dd, and yyyy-mm-dd hh:mm:ss when there is a time.
    internal const string Styles = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><numFmts count="2"><numFmt numFmtId="164" formatCode="yyyy-mm-dd"/><numFmt numFmtId="165" formatCode="yyyy-mm-dd hh:mm:ss"/></numFmts><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="4"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/><xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="165" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>
        """;
}
