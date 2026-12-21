using System.Net;
using System.Net.Mail;

namespace QuanLySanBai.Services;

public class EmailSenderService(IConfiguration config, ILogger<EmailSenderService> logger)
{
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(config["Smtp:Host"])
        && !string.IsNullOrWhiteSpace(config["Smtp:User"])
        && !string.IsNullOrWhiteSpace(config["Smtp:Password"]);

    public async Task<bool> SendAsync(string toEmail, string subject, string htmlBody)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(toEmail))
            return false;

        try
        {
            var host = config["Smtp:Host"]!.Trim();
            var port = int.TryParse(config["Smtp:Port"], out var p) && p > 0 ? p : 587;
            var enableSsl = !bool.TryParse(config["Smtp:EnableSsl"], out var ssl) || ssl;
            var user = config["Smtp:User"]!.Trim();
            var pass = config["Smtp:Password"]!;
            var fromEmail = string.IsNullOrWhiteSpace(config["Smtp:FromEmail"]) ? user : config["Smtp:FromEmail"]!.Trim();
            var fromName = string.IsNullOrWhiteSpace(config["Smtp:FromName"]) ? "Sân Bãi" : config["Smtp:FromName"]!.Trim();

            using var message = new MailMessage
            {
                From = new MailAddress(fromEmail, fromName),
                Subject = subject,
                Body = htmlBody,
                IsBodyHtml = true
            };
            message.To.Add(toEmail.Trim());

            using var client = new SmtpClient(host, port)
            {
                EnableSsl = enableSsl,
                Credentials = new NetworkCredential(user, pass),
                Timeout = 15000
            };
            await client.SendMailAsync(message);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to send email to {ToEmail}", toEmail);
            return false;
        }
    }
}
