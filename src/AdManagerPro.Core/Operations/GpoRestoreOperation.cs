using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Backup;

namespace AdManagerPro.Core.Operations;

public sealed class GpoRestoreOperation : IAdOperation
{
    public string Name => "GpoRestore";

    private readonly GpoBackupService _service;

    public GpoRestoreOperation()
    {
        _service = new GpoBackupService();
    }

    public async Task<OperationResult> ExecuteAsync(
        LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (simulate)
            return OperationResult.Ok("演练：GPO 恢复（未实际执行）");

        if (!request.Parameters.TryGetValue("BackupDir", out var backupDir) || string.IsNullOrWhiteSpace(backupDir))
            return OperationResult.Fail("缺少 BackupDir 参数");

        request.Parameters.TryGetValue("DomainDns", out var domainDns);
        request.Parameters.TryGetValue("GpoName", out var gpoName);
        request.Parameters.TryGetValue("GpoId", out var gpoId);

        var all = request.Parameters.TryGetValue("All", out var allStr)
                  && bool.TryParse(allStr, out var allBool)
                  && allBool;

        try
        {
            await _service.RestoreAsync(backupDir!, all, gpoName, gpoId, domainDns, ct)
                .ConfigureAwait(false);
            var scope = all ? "全部 GPO" : (!string.IsNullOrWhiteSpace(gpoName) ? $"GPO {gpoName}" : $"GPO ID {gpoId}");
            return OperationResult.Ok($"已从 {backupDir} 恢复 {scope}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OperationResult.Fail($"GPO 恢复失败: {ex.Message}");
        }
    }
}