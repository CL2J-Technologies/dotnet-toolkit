using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using cl2j.Tooling.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace cl2j.Tooling.Email
{
    public class EmailService(IOptions<SmtpSettings> smtpSettings, ILogger<EmailService> logger) : IEmailService
    {
        private readonly SmtpSettings smtpSettings = smtpSettings.Value;

        public async Task<EmailResult> SendEmailAsync(string subject, string body, string toEmail, bool isBodyHtml = false)
        {
            if (smtpSettings.From == null)
                throw new ValidationException("'From' Smtp configuration is missing");

            return await SendEmailAsync(smtpSettings.From, subject, body, toEmail, isBodyHtml);
        }

        public Task<EmailResult> SendEmailAsync(string from, string subject, string body, string toEmail, bool isBodyHtml = false)
        {
            return SendEmailAsync(from, subject, body, toEmail, null, isBodyHtml);
        }

        public async Task<EmailResult> SendEmailAsync(string from, string subject, string body, string toEmail, string? replyTo, bool isBodyHtml = false)
        {
            try
            {
                var message = CreateMailMessage(from, subject, body, toEmail, isBodyHtml, replyTo);
                var client = CreateSmtpClient(smtpSettings);
                await client.SendMailAsync(message);

                //Never the recipient: an address is personal data, and a log outlives the message.
                if (logger.IsEnabled(LogLevel.Information))
                    logger.LogInformation("Email sent (from={From})", from);
                return EmailResult.Success();
            }
            //Only what a delivery attempt can legitimately produce: the server refusing or being
            //unreachable, and an address that is not one. Those are conditions, not defects, and
            //`false` is the right answer for them.
            //
            //This used to be `catch (Exception)`, which made a NullReferenceException in this class
            //indistinguishable from the server being down — both became `false`, and the defect
            //survived in a log line nobody reads. See issue #33.
            catch (Exception ex) when (ex is SmtpException or FormatException or IOException or SocketException or OperationCanceledException)
            {
                logger.LogError(ex, "Unexpected error while sending an email");
                return EmailResult.Failed(ex);
            }
        }

        public async Task<EmailResult> SendSystemAsync(string subject, string details, bool isBodyHtml = false)
        {
            if (smtpSettings.From == null)
                throw new ValidationException("'From' Smtp configuration is missing");
            if (smtpSettings.SystemTo == null)
                throw new ValidationException("'SystemTo' Smtp configuration is missing");

            return await SendEmailAsync(smtpSettings.From, subject, details, smtpSettings.SystemTo, isBodyHtml);
        }

        public async Task<EmailResult> SendErrorAsync(Exception ex, string subject, string details, bool isBodyHtml = false)
        {
            if (smtpSettings.From == null)
                throw new ValidationException("'From' Smtp configuration is missing");
            if (smtpSettings.ErrorTo == null)
                throw new ValidationException("'ErrorTo' Smtp configuration is missing");

            if (logger.IsEnabled(LogLevel.Error))
                logger.LogError(ex, $"{subject} : {details}");
            return await SendEmailAsync(smtpSettings.From, subject, details + Environment.NewLine + ex.Message, smtpSettings.ErrorTo, isBodyHtml);
        }

        /// <summary>
        ///     Builds the client that sends every message. It is private on purpose: it is not an
        ///     extension point, so a test cannot swap it for a client that writes <c>.eml</c> files to a
        ///     pickup directory.
        ///
        ///     <para>
        ///     Known limitation: the successful send path is therefore not exercised, because it needs
        ///     a server. What happens to the message before the send is covered one level up, through
        ///     <see cref="CreateMailMessage"/>, including a comma-separated list of recipients with or
        ///     without a space after the comma.
        ///     </para>
        /// </summary>
        private static SmtpClient CreateSmtpClient(SmtpSettings smtpSettings)
        {
            return new SmtpClient(smtpSettings.Server)
            {
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(smtpSettings.User, smtpSettings.Password),
                Port = smtpSettings.Port,
                EnableSsl = smtpSettings.EnableSsl
            };
        }

        internal static MailMessage CreateMailMessage(string from, string subject, string body, string to, bool isBodyHtml, string? replyTo = null)
        {
            var mailMessage = new MailMessage
            {
                From = new MailAddress(from, from),
                Subject = subject,
                Body = body,
                IsBodyHtml = isBodyHtml
            };
            foreach (var address in to.Split(","))
                mailMessage.To.Add(address);
            //An address that is not one throws FormatException, which the caller turns into a failed result.
            if (!string.IsNullOrWhiteSpace(replyTo))
                mailMessage.ReplyToList.Add(replyTo);
            return mailMessage;
        }
    }
}