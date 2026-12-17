using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Backup;

public sealed class AdBackupService
{
    private readonly DomainSessionManager _sessions;
    private readonly string _backupRoot;

    public AdBackupService(DomainSessionManager sessions, string backupRoot)
    {
        _sessions = sessions;
        _backupRoot = backupRoot;
    }

    public async Task<string> FullBackupAsync(DomainProfile profile, string objectFilter, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var entries = await session.ExecuteAsync(conn =>
        {
            var req = new SearchRequest(profile.EffectiveBaseDn, objectFilter, SearchScope.Subtree, "*");
            req.Controls.Add(new PageResultRequestControl(1000));
            return ReadAllPages(conn, req);
        }, ct);

        var dir = Path.Combine(_backupRoot, profile.Id, DateTime.UtcNow.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "full.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(entries), ct);
        return file;
    }

    public async Task<string> IncrementalBackupAsync(DomainProfile profile, DateTime sinceUtc, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var since = sinceUtc.ToString("yyyyMMddHHmmss.0Z");
        var entries = await session.ExecuteAsync(conn =>
        {
            var req = new SearchRequest(profile.EffectiveBaseDn, $"(whenChanged>={since})", SearchScope.Subtree, "*");
            req.Controls.Add(new PageResultRequestControl(1000));
            return ReadAllPages(conn, req);
        }, ct);

        var dir = Path.Combine(_backupRoot, profile.Id, DateTime.UtcNow.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "incremental.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(entries), ct);
        return file;
    }

    private static List<Dictionary<string, List<string>>> ReadAllPages(LdapConnection conn, SearchRequest req)
    {
        var all = new List<Dictionary<string, List<string>>>();
        while (true)
        {
            var resp = (SearchResponse)conn.SendRequest(req);
            foreach (SearchResultEntry e in resp.Entries)
            {
                var dict = new Dictionary<string, List<string>>();
                foreach (string attr in e.Attributes.AttributeNames)
                {
                    var vals = new List<string>();
                    try
                    {
                        var attrObj = e.Attributes[attr];
                        if (attrObj.Count == 0)
                        {
                            dict[attr] = vals;
                            continue;
                        }

                        var first = attrObj[0];
                        if (first is byte[] b)
                        {
                            vals.Add(Convert.ToHexString(b));
                        }
                        else
                        {
                            foreach (object v in attrObj.GetValues(typeof(string)))
                                vals.Add(v?.ToString() ?? "");
                        }
                    }
                    catch (Exception ex)
                    {
                        vals.Add($"<读取失败:{ex.GetType().Name}:{ex.Message}>");
                    }
                    dict[attr] = vals;
                }
                dict["__dn"] = new List<string> { e.DistinguishedName };
                all.Add(dict);
            }
            var page = (PageResultResponseControl?)resp.Controls.Cast<DirectoryControl>().FirstOrDefault(c => c is PageResultResponseControl);
            if (page == null || page.Cookie.Length == 0) break;
            req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
        }
        return all;
    }
}