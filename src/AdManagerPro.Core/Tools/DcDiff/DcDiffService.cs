using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Tools.DcDiff;

public sealed record DcDiffEntry(
    string ObjectDn,
    string ObjectClass,
    string Attribute,
    string? ValueOnA,
    string? ValueOnB,
    DcDiffKind Kind);

public enum DcDiffKind { OnlyOnA, OnlyOnB, ValueMismatch }

public sealed class DcDiffService
{
    private static readonly string[] DiffAttributes =
    {
        "whenChanged", "usnChanged", "userAccountControl",
        "memberOf", "lastLogonTimestamp", "pwdLastSet",
        "sAMAccountName", "distinguishedName"
    };

    public async Task<IReadOnlyList<DcDiffEntry>> CompareAsync(
        DomainProfile profile, string dcA, string dcB,
        string objectFilter, CancellationToken ct)
    {
        var a = await FetchAsync(profile, dcA, objectFilter, ct);
        var b = await FetchAsync(profile, dcB, objectFilter, ct);

        var byGuidA = a.ToDictionary(x => x.Guid, StringComparer.OrdinalIgnoreCase);
        var byGuidB = b.ToDictionary(x => x.Guid, StringComparer.OrdinalIgnoreCase);

        var diffs = new List<DcDiffEntry>();

        foreach (var (guid, entryA) in byGuidA)
        {
            if (!byGuidB.TryGetValue(guid, out var entryB))
            {
                diffs.Add(new DcDiffEntry(entryA.Dn, entryA.ObjectClass,
                    "__object__", entryA.Dn, null, DcDiffKind.OnlyOnA));
                continue;
            }
            foreach (var attr in DiffAttributes)
            {
                var va = entryA.Attributes.GetValueOrDefault(attr);
                var vb = entryB.Attributes.GetValueOrDefault(attr);
                if (!StringComparer.OrdinalIgnoreCase.Equals(va, vb))
                    diffs.Add(new DcDiffEntry(entryA.Dn, entryA.ObjectClass,
                        attr, va, vb, DcDiffKind.ValueMismatch));
            }
        }

        foreach (var (guid, entryB) in byGuidB)
            if (!byGuidA.ContainsKey(guid))
                diffs.Add(new DcDiffEntry(entryB.Dn, entryB.ObjectClass,
                    "__object__", null, entryB.Dn, DcDiffKind.OnlyOnB));

        return diffs;
    }

    private sealed record SnapshotEntry(
        string Guid, string Dn, string ObjectClass,
        Dictionary<string, string?> Attributes);

    private static async Task<List<SnapshotEntry>> FetchAsync(
        DomainProfile profile, string dcHost, string filter, CancellationToken ct)
    {
        var pwd = ProfileStore.Unprotect(profile.EncryptedPassword);
        using var conn = new LdapConnection(
            new LdapDirectoryIdentifier(dcHost, profile.Port, true, false))
        {
            AuthType = AuthType.Basic,
            Credential = new System.Net.NetworkCredential(profile.Username, pwd)
        };
        conn.SessionOptions.SecureSocketLayer = profile.UseLdaps;
        if (profile.UseLdaps) conn.SessionOptions.VerifyServerCertificate = (_, _) => true;
        conn.Bind();

        var req = new SearchRequest(profile.EffectiveBaseDn, filter,
            SearchScope.Subtree, DiffAttributes.Append("objectGUID").ToArray());
        req.Controls.Add(new PageResultRequestControl(1000));

        var list = new List<SnapshotEntry>();
        while (true)
        {
            var resp = (SearchResponse)conn.SendRequest(req);
            foreach (SearchResultEntry e in resp.Entries)
            {
                var guid = e.Attributes["objectGUID"] != null
                    ? new Guid((byte[])e.Attributes["objectGUID"][0]!).ToString()
                    : e.DistinguishedName;
                var attrs = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                foreach (var attr in DiffAttributes)
                {
                    var a = e.Attributes[attr];
                    attrs[attr] = a?.Count > 0 ? a[0]?.ToString() : null;
                }
                list.Add(new SnapshotEntry(guid, e.DistinguishedName,
                    e.Attributes["objectClass"]?[0]?.ToString() ?? "", attrs));
            }
            var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
            if (page == null || page.Cookie.Length == 0) break;
            req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
        }
        return list;
    }
}