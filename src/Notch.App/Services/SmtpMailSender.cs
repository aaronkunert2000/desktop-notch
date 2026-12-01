using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Notch.Services;

/// <summary>Versand über Gmail-SMTP mit dem vorhandenen App-Passwort (siehe <see cref="GmailCredentials"/>).</summary>
public static class SmtpMailSender
{
    /// <summary>Meldet den Upload-Fortschritt (0..1) von 10 % bis 100 %; die ersten 10 % sind Verbindung und Anmeldung.</summary>
    private sealed class Reporter : ITransferProgress
    {
        private readonly IProgress<double> _progress;
        public Reporter(IProgress<double> progress) => _progress = progress;

        public void Report(long bytesTransferred, long totalSize)
        {
            if (totalSize > 0) _progress.Report(0.1 + 0.9 * bytesTransferred / totalSize);
        }

        public void Report(long bytesTransferred)
        {
        }
    }

    public static async Task SendAsync(IReadOnlyList<string> to, string subject, string body,
        string? attachmentPath, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var login = GmailCredentials.Load()
                    ?? throw new InvalidOperationException("Gmail nicht verbunden (Tray → Gmail verbinden)");

        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(login.User));
        foreach (var address in to) message.To.Add(MailboxAddress.Parse(address));
        message.Subject = subject;

        var builder = new BodyBuilder { TextBody = body };
        if (attachmentPath is not null) builder.Attachments.Add(attachmentPath);
        message.Body = builder.ToMessageBody();

        progress?.Report(0.02);
        using var client = new SmtpClient();
        await client.ConnectAsync("smtp.gmail.com", 465, SecureSocketOptions.SslOnConnect, ct);
        progress?.Report(0.06);
        await client.AuthenticateAsync(login.User, login.Password, ct);
        progress?.Report(0.1);

        await client.SendAsync(message, ct, progress is null ? null : new Reporter(progress));
        progress?.Report(1);
        await client.DisconnectAsync(true, ct);
        Log.Info($"Mail gesendet an {string.Join(", ", to)}");
    }
}
