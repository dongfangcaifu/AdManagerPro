using System;

namespace AdManagerPro.Core.Configuration;

public sealed class MailProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 587;
    public bool UseStartTls { get; set; } = true;
    public string FromAddress { get; set; } = "";
    public string FromDisplayName { get; set; } = "AD Manager Pro";
    public string Username { get; set; } = "";
    public string EncryptedPassword { get; set; } = "";
}