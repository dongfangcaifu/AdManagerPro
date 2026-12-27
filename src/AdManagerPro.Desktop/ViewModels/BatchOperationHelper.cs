using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AdManagerPro.Desktop.ViewModels;

public class BatchProgress
{
    public int Total { get; set; }
    public int Done { get; set; }
    public int Success { get; set; }
    public int Failed { get; set; }
    public string CurrentItem { get; set; } = "";
    public bool Cancelled { get; set; }
    public string Summary => Total == 0
        ? ""
        : $"进度 {Done}/{Total}（成功 {Success}，失败 {Failed}）{(Cancelled ? " [已取消]" : "")}";
}

public class BatchFailureRecord
{
    public string Target { get; set; } = "";
    public string Reason { get; set; } = "";
}

public class BatchOperationResult
{
    public int Total { get; set; }
    public int Success { get; set; }
    public int Failed { get; set; }
    public bool Cancelled { get; set; }
    public List<BatchFailureRecord> Failures { get; } = new();
    public string BatchId { get; set; } = "";

    public string ToSummary()
    {
        var s = $"成功 {Success}，失败 {Failed}";
        if (Cancelled) s += "（已取消）";
        if (!string.IsNullOrEmpty(BatchId)) s += $" [批次: {BatchId}]";
        return s;
    }

    public void ExportFailuresCsv(string path)
    {
        using var sw = new StreamWriter(path, false, Encoding.UTF8);
        sw.WriteLine("目标,原因");
        foreach (var f in Failures)
            sw.WriteLine($"{EscapeCsv(f.Target)},{EscapeCsv(f.Reason)}");
    }

    private static string EscapeCsv(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }
}