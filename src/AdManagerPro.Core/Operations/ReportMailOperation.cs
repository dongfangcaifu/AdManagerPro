using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Reports;
using AdManagerPro.Core.Tools.Reporting;

namespace AdManagerPro.Core.Operations;

public sealed class ReportMailOperation : IAdOperation
{
    public string Name => "ReportMail";

    private readonly ReportMailSender _sender;

    public ReportMailOperation(ReportMailSender sender)
    {
        _sender = sender;
    }

    public async Task<OperationResult> ExecuteAsync(
        LdapConnection conn,
        OperationRequest request,
        bool simulate,
        CancellationToken ct)
    {
        if (simulate)
            return OperationResult.Ok("演练：发送报表邮件（未实际发送）");

        if (!request.Parameters.TryGetValue("MailProfileJson", out var mailJson) || string.IsNullOrEmpty(mailJson))
            return OperationResult.Fail("缺少 MailProfileJson 参数");

        MailProfile? mail;
        try { mail = JsonSerializer.Deserialize<MailProfile>(mailJson); }
        catch (Exception ex) { return OperationResult.Fail($"MailProfileJson 解析失败: {ex.Message}"); }
        if (mail == null) return OperationResult.Fail("MailProfile 反序列化为 null");

        if (!request.Parameters.TryGetValue("To", out var to) || string.IsNullOrEmpty(to))
            return OperationResult.Fail("缺少 To 参数");
        if (!request.Parameters.TryGetValue("Subject", out var subject) || string.IsNullOrEmpty(subject))
            return OperationResult.Fail("缺少 Subject 参数");

        request.Parameters.TryGetValue("HtmlBody", out var htmlBody);
        if (htmlBody == null) htmlBody = "";
        request.Parameters.TryGetValue("AttachmentName", out var attachmentName);
        if (string.IsNullOrEmpty(attachmentName)) attachmentName = "Report.xlsx";
        request.Parameters.TryGetValue("Cc", out var ccStr);
        var cc = string.IsNullOrWhiteSpace(ccStr)
            ? null
            : ccStr.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).ToList();

        if (!request.Parameters.TryGetValue("ColumnsJson", out var columnsJson) || string.IsNullOrEmpty(columnsJson))
            return OperationResult.Fail("缺少 ColumnsJson 参数");

        List<ReportColumn>? columns;
        try { columns = JsonSerializer.Deserialize<List<ReportColumn>>(columnsJson); }
        catch (Exception ex) { return OperationResult.Fail($"ColumnsJson 解析失败: {ex.Message}"); }
        if (columns == null || columns.Count == 0)
            return OperationResult.Fail("ColumnsJson 为空");

        var rows = new List<Dictionary<string, string>>();

        // 模式 2：直接传入 rows，跳过 AD 查询
        if (request.Parameters.TryGetValue("ReportRowsJson", out var rowsJson) && !string.IsNullOrEmpty(rowsJson))
        {
            try { rows = JsonSerializer.Deserialize<List<Dictionary<string, string>>>(rowsJson) ?? new(); }
            catch (Exception ex) { return OperationResult.Fail($"ReportRowsJson 解析失败: {ex.Message}"); }
        }
        else
        {
            // 模式 1：Operation 内部查询 AD
            if (!request.Parameters.TryGetValue("Filter", out var filter) || string.IsNullOrEmpty(filter))
                return OperationResult.Fail("缺少 Filter 参数（或提供 ReportRowsJson）");
            if (!request.Parameters.TryGetValue("BaseDn", out var baseDn) || string.IsNullOrEmpty(baseDn))
                return OperationResult.Fail("缺少 BaseDn 参数");

            var attrSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in columns)
            {
                var attrName = string.IsNullOrWhiteSpace(c.Attribute) ? c.Key : c.Attribute;
                if (!string.IsNullOrWhiteSpace(attrName)) attrSet.Add(attrName);
            }
            if (request.Parameters.TryGetValue("Attributes", out var extraAttrs) && !string.IsNullOrEmpty(extraAttrs))
                foreach (var a in extraAttrs.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    attrSet.Add(a.Trim());
            if (attrSet.Count == 0)
                return OperationResult.Fail("没有可查询的属性（ColumnsJson/Attributes 均为空）");

            var attrs = attrSet.ToArray();
            try
            {
                var searchReq = new SearchRequest(baseDn, filter, SearchScope.Subtree, attrs);
                searchReq.Controls.Add(new PageResultRequestControl(1000));

                while (true)
                {
                    var resp = (SearchResponse)conn.SendRequest(searchReq);
                    foreach (SearchResultEntry entry in resp.Entries)
                    {
                        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var col in columns)
                        {
                            var attrName = string.IsNullOrWhiteSpace(col.Attribute) ? col.Key : col.Attribute;
                            string val = "";
                            if (!string.IsNullOrWhiteSpace(attrName))
                            {
                                var attrObj = entry.Attributes[attrName];
                                if (attrObj != null && attrObj.Count > 0)
                                {
                                    if (attrObj[0] is byte[] b)
                                    {
                                        val = Convert.ToHexString(b);
                                    }
                                    else
                                    {
                                        try
                                        {
                                            var vals = attrObj.GetValues(typeof(string)).Cast<string>().Where(s => s != null).ToArray();
                                            val = string.Join(" | ", vals);
                                        }
                                        catch { val = ""; }
                                    }
                                }
                            }
                            row[col.Key] = val;
                        }
                        rows.Add(row);
                    }
                    var page = (PageResultResponseControl?)resp.Controls
                        .Cast<DirectoryControl>()
                        .FirstOrDefault(c => c is PageResultResponseControl);
                    if (page == null || page.Cookie.Length == 0) break;
                    searchReq.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
                }
            }
            catch (Exception ex)
            {
                return OperationResult.Fail($"查询 AD 失败: {ex.Message}");
            }
        }

        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            ReportExporter.ToExcel(rows, columns, tempFile);
            var excelBytes = await File.ReadAllBytesAsync(tempFile, ct);
            await _sender.SendExcelAsync(mail, to, subject, htmlBody, excelBytes, attachmentName, cc, ct);
            return OperationResult.Ok($"报表邮件已发送给 {to}，共 {rows.Count} 条数据");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail($"发送失败: {ex.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "删除报表临时附件失败 file={File}", tempFile);
            }
        }
    }
}