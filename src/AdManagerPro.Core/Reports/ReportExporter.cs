// Reports/ReportExporter.cs
using ClosedXML.Excel;
using CsvHelper;

namespace AdManagerPro.Core.Reports;

public static class ReportExporter
{
    public static void ToCsv(IEnumerable<Dictionary<string, string>> rows,
        IReadOnlyList<ReportColumn> columns, string path)
    {
        using var writer = new StreamWriter(path);
        using var csv = new CsvWriter(writer, System.Globalization.CultureInfo.InvariantCulture);
        foreach (var col in columns) csv.WriteField(col.DisplayName);
        csv.NextRecord();
        foreach (var row in rows)
        {
            foreach (var col in columns) csv.WriteField(row.GetValueOrDefault(col.Key, ""));
            csv.NextRecord();
        }
    }

    public static void ToExcel(IEnumerable<Dictionary<string, string>> rows,
        IReadOnlyList<ReportColumn> columns, string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Report");
        for (int i = 0; i < columns.Count; i++)
            ws.Cell(1, i + 1).Value = columns[i].DisplayName;
        int r = 2;
        foreach (var row in rows)
        {
            for (int i = 0; i < columns.Count; i++)
                ws.Cell(r, i + 1).Value = row.GetValueOrDefault(columns[i].Key, "");
            r++;
        }
        wb.SaveAs(path);
    }
}