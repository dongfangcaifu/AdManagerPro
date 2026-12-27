using System;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Backup;

namespace AdManagerPro.Core.Operations;

public sealed class GpoBackupOperation : IAdOperation
{
    public string Name => "GpoBackup";

    private readonly GpoBackupService _service;

    public GpoBackupOperation()
    {
        _service = new GpoBackupService();
    }

    public async Task<OperationResult> ExecuteAsync(
        LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (simulate)
            return OperationResult.Ok("演练：GPO 备份（未实际执行）");

        if (!request.Parameters.TryGetValue("BackupDir", out var backupDir) || string.IsNullOrWhiteSpace(backupDir))
            return OperationResult.Fail("缺少 BackupDir 参数");

        request.Parameters.TryGetValue("DomainDns", out var domainDns);
        request.Parameters.TryGetValue("Comment", out var comment);

        try
        {
            var records = await _service.BackupAllAsync(domainDns ?? "", backupDir!, comment, ct)
                .ConfigureAwait(false);
            var names = string.Join(", ", records.Take(5).Select(r => r.DisplayName));
            var summary = records.Count == 0
                ? $"GPO 备份完成，未发现可备份的 GPO，目录: {backupDir}"
                : $"GPO 备份完成，共 {records.Count} 个 GPO，目录: {backupDir}；示例: {names}";
            return OperationResult.Ok(summary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OperationResult.Fail($"GPO 备份失败: {ex.Message}");
        }
    }
}