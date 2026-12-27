using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using AdManagerPro.Core.Configuration;

namespace AdManagerPro.Core.Domain;

public static class SiteResolver
{
    public static HashSet<string> ResolveSiteDcs(DomainProfile p)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(p.SiteName)) return set;
        try
        {
            using var conn = new LdapConnection(new LdapDirectoryIdentifier(p.PreferredDcs.First()));
            conn.SessionOptions.SecureSocketLayer = p.UseLdaps;
            conn.Bind();
            var configNc = GetConfigNc(conn);
            var baseDn = $"CN=Servers,CN={p.SiteName},CN=Sites,{configNc}";
            var req = new SearchRequest(baseDn, "(objectClass=server)",
                SearchScope.OneLevel, "dNSHostName");
            var resp = (SearchResponse)conn.SendRequest(req);
            foreach (SearchResultEntry e in resp.Entries)
                if (e.Attributes["dNSHostName"]?.GetValues(typeof(string)) is { Length: > 0 } v)
                    set.Add(((string)v[0]).ToLowerInvariant());
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "解析站点域控制器失败");
        }
        return set;
    }

    private static string GetConfigNc(LdapConnection conn)
    {
        var req = new SearchRequest("", "(objectClass=*)", SearchScope.Base,
            "configurationNamingContext");
        var resp = (SearchResponse)conn.SendRequest(req);
        return (string)resp.Entries[0].Attributes["configurationNamingContext"]
            .GetValues(typeof(string))[0];
    }
}