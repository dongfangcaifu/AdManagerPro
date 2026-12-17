using System;

namespace AdManagerPro.Core.Configuration;

public enum CloudProvider { Microsoft365, GoogleWorkspace }

public sealed class CloudCredentialProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DomainProfileId { get; set; } = "";
    public CloudProvider Provider { get; set; }
    public string TenantId { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string EncryptedClientSecret { get; set; } = "";
    public string AdminEmail { get; set; } = "";
    public string EncryptedServiceAccountJson { get; set; } = "";
}