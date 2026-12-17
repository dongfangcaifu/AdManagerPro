using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Tools.BitLocker;

public sealed record BitLockerKey(string ComputerDn, string ComputerName, string RecoveryGuid, string RecoveryPassword);

public sealed class BitLockerKeyExporter
{
    private readonly DomainSessionManager _sessions;
    public BitLockerKeyExporter(DomainSessionManager sessions) => _sessions = sessions;

    public async Task<(List<BitLockerKey> Keys, bool PermissionSuspected)> ExportAsync(DomainProfile profile, string? searchBaseDn, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var baseDn = string.IsNullOrWhiteSpace(searchBaseDn) ? profile.EffectiveBaseDn : searchBaseDn;

        return await session.ExecuteAsync(conn =>
        {
            var req = new SearchRequest(baseDn, "(objectClass=msFVE-RecoveryInformation)", SearchScope.Subtree, "distinguishedName", "msFVE-RecoveryGuid", "msFVE-RecoveryPassword", "msFVE-VolumeGuid");
            req.Controls.Add(new PageResultRequestControl(500));

            var keys = new List<BitLockerKey>();
            var entriesSeen = 0;

            while (true)
            {
                var resp = (SearchResponse)conn.SendRequest(req);
                entriesSeen += resp.Entries.Count;

                foreach (SearchResultEntry e in resp.Entries)
                {
                    var pwd = e.Attributes["msFVE-RecoveryPassword"]?[0]?.ToString();
                    if (string.IsNullOrEmpty(pwd)) continue;
                    var parts = e.DistinguishedName.Split(',');
                    var computerCn = parts.Length > 1 ? parts[1] : "";
                    var computerName = computerCn.StartsWith("CN=", StringComparison.OrdinalIgnoreCase) ? computerCn[3..] : computerCn;

                    keys.Add(new BitLockerKey(e.DistinguishedName, computerName, e.Attributes["msFVE-RecoveryGuid"]?[0]?.ToString() ?? "", pwd));
                }
                var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                if (page == null || page.Cookie.Length == 0) break;
                req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
            }
            return (keys, entriesSeen > 0 && keys.Count == 0);
        }, ct);
    }
}