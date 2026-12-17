using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using MailKit; // 必须引入
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace AdManagerPro.Core.Tools.Reporting;

public sealed class ReportMailSender
{
    public async Task SendExcelAsync(
        MailProfile mail, string to, string subject, string htmlBody,
        byte[] excelBytes, string attachmentName,
        IReadOnlyList<string>? cc, CancellationToken ct)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(mail.FromDisplayName, mail.FromAddress));
        message.To.Add(MailboxAddress.Parse(to));
        if (cc != null)
            foreach (var c in cc) message.Cc.Add(MailboxAddress.Parse(c));
        message.Subject = subject;

        var multipart = new Multipart("mixed");
        multipart.Add(new TextPart(MimeKit.Text.TextFormat.Html) { Text = htmlBody });

        var attachment = new MimePart(
            "application",
            "vnd.openxmlformats-officedocument.spreadsheetml.sheet")
        {
            Content = new MimeContent(new MemoryStream(excelBytes)),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            ContentTransferEncoding = ContentEncoding.Base64,
            FileName = attachmentName
        };
        multipart.Add(attachment);
        message.Body = multipart;

        using var client = new SmtpClient();
        await client.ConnectAsync(mail.SmtpHost, mail.SmtpPort,
            mail.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto, ct);
        var pwd = ProfileStore.Unprotect(mail.EncryptedPassword);
        await client.AuthenticateAsync(mail.Username, pwd, ct);
        
        // 【修复核心】使用 SendRequest 包装 MimeMessage
        await client.SendAsync(new SendRequest(message), ct); 
        
        await client.DisconnectAsync(true, ct);
    }
}