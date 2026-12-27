using System;
using System.Collections.Generic;
using AdManagerPro.Core.Utils;

namespace AdManagerPro.Core.Configuration;

public enum AuthMode { Simple, Ntlm }
public enum UsernameFormat { Upn, DownLevel, DistinguishedName }

public sealed class DomainProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string DomainDns { get; set; } = "";
    public string BaseDn { get; set; } = "";
    public AuthMode AuthMode { get; set; } = AuthMode.Ntlm;
    public bool UseLdaps { get; set; } = true;
    public bool AllowUntrustedCert { get; set; } = false;
    public string MemberPrefix { get; set; } = "";
    public string MemberSuffix { get; set; } = "";
    public int Port => UseLdaps ? 636 : 389;
    public string? SiteName { get; set; }
    public List<string> PreferredDcs { get; set; } = new();
    public string EncryptedPassword { get; set; } = "";
    public string Username { get; set; } = "";
    public UsernameFormat? LastWorkingFormat { get; set; }

    public string EffectiveBaseDn =>
        string.IsNullOrWhiteSpace(BaseDn) ? LdapPath.ToDn(DomainDns) : BaseDn;
}