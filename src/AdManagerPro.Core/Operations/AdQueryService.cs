using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Operations;

public class AdUserRecord
{
    public string Dn { get; set; } = "";
    public string SamAccountName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool IsEnabled { get; set; }
    public string LastLogon { get; set; } = "";
}

public class AdComputerRecord
{
    public string Dn { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsEnabled { get; set; }
    public string Os { get; set; } = "";
    public string LastLogon { get; set; } = "";
}

public class AdQueryService
{
    private readonly DomainSessionManager _sessions;
    public AdQueryService(DomainSessionManager sessions) => _sessions = sessions;

    public async Task<List<AdUserRecord>> SearchUsersAsync(string domainProfileId, string keyword, CancellationToken ct = default)
    {
        var session = _sessions.GetOrCreate(new Configuration.DomainProfile { Id = domainProfileId, DomainDns = "iauto.com", UseLdaps = true, EncryptedPassword = Configuration.ProfileStore.Protect("") });
        // 注意：这里暂时使用外部传入的完整 Profile，实际应用中应从 ProfileStore 读取。
        // 为了快速跑通，我们在 ViewModel 里把连接会话传进来。
        
        return await Task.FromResult(new List<AdUserRecord>()); // 占位，下面会重写
    }
}