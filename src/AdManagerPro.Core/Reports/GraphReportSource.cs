using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;

namespace AdManagerPro.Core.Reports;

public sealed class GraphReportSource : IReportSource
{
    private readonly HttpClient _http;
    public string SourceName => "Microsoft 365 / Exchange Online";

    public GraphReportSource(string accessToken)
    {
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true });
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    }

    public async Task<IReadOnlyList<Dictionary<string, string>>> QueryAsync(DomainProfile profile, ReportDefinition def, CancellationToken ct)
    {
        var url = $"https://graph.microsoft.com/v1.0/{def.ObjectFilter}";
        var resp = await _http.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        var csvText = await resp.Content.ReadAsStringAsync(ct);
        return ParseCsv(csvText, def);
    }

    private static List<Dictionary<string, string>> ParseCsv(string csv, ReportDefinition def)
    {
        var rows = new List<Dictionary<string, string>>();
        using var reader = new StringReader(csv);
        var header = reader.ReadLine();
        if (header == null) return rows;

        var headers = header.Split(',').Select(h => h.Trim('"')).ToArray();
        var mapping = def.Columns.ToDictionary(c => c.Attribute, c => c.Key, StringComparer.OrdinalIgnoreCase);

        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var values = line.Split(',').Select(v => v.Trim('"')).ToArray();
            if (values.Length != headers.Length) continue;
            var row = new Dictionary<string, string>();
            for (int i = 0; i < headers.Length; i++)
            {
                var key = mapping.TryGetValue(headers[i], out var k) ? k : headers[i];
                row[key] = values[i];
            }
            rows.Add(row);
        }
        return rows;
    }
}