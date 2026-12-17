using System;
using System.Linq;

namespace AdManagerPro.Core.Utils;

public static class LdapPath
{
    public static string ToDn(string domainDns) =>
        string.Join(",", domainDns.Split('.', StringSplitOptions.RemoveEmptyEntries)
                                   .Select(p => "DC=" + p));
}