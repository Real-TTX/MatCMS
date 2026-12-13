using System.Diagnostics;
using System.Text;
using MatCMS.Data;
using MatPlatform;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace MatCMS.Services;

/// <summary>
/// Sends e-mail via the SMTP server configured under Settings → SMTP (stored in SiteSettings).
/// Uses MailKit so BOTH connection modes work: implicit SSL/TLS (SMTPS, port 465, e.g. IONOS) and
/// STARTTLS (port 587/25). The built-in System.Net.Mail.SmtpClient can't do implicit SSL, which is
/// why IONOS on 465 failed. Never throws to the caller; failures come back as (false, error) so a
/// form submission is never lost because mail is down.
/// <para>Which way a mail leaves, in this order: the cloud relay (a profile said <c>mail.transport = cloud</c>), then MatSMTP (the
/// <c>MATSMTP_*</c> variables a broker such as MatOS writes when it binds <c>mail.smtp</c>, <see cref="MatSmtpSettings"/>), then the
/// site's own <c>smtp.*</c>. Without the variables nothing changes. MatSMTP lets this app send as exactly ONE address
/// (<c>MATSMTP_FROM</c>), so the site's name goes into the sender NAME and its own sender address only into Reply-To. Every mail of
/// the site — forms, members, plugins' <c>ctx.Mail</c>, the shop — ends in <see cref="SendCoreAsync"/>, so this holds for all of them
/// at once. The values come from the environment only and are never stored: no backup and no rollout can carry or overwrite them.</para>
/// </summary>
public class EmailService
{
    private readonly AppDbContext _db;
    private readonly ILogger<EmailService> _log;
    private readonly IServiceProvider _services;
    private readonly MatSmtpSettings _matSmtp;

    // CloudService is resolved on demand rather than injected: it is only needed when a profile
    // switched this site to the relay, and taking it as a constructor dependency would tie every
    // page that sends a mail to the whole cloud stack.
    public EmailService(AppDbContext db, IServiceProvider services, ILogger<EmailService> log, MatSmtpSettings? matSmtp = null)
    {
        _db = db;
        _services = services;
        _log = log;
        _matSmtp = matSmtp ?? new MatSmtpSettings();   // null: a caller outside DI (tests) — no MatSMTP
    }

    /// <summary>MatSMTP is set (<c>MATSMTP_HOST</c>): the site's own SMTP connection is shown as fixed and not used.</summary>
    public bool UsesMatSmtp => _matSmtp.IsConfigured;

    /// <summary>The MatSMTP connection, for the fixed fields of the SMTP tab (which never show its password).</summary>
    public MatSmtpSettings MatSmtp => _matSmtp;

    /// <param name="Mode">The TLS mode when it is known exactly (MatSMTP says it); null = derived from the port and <paramref name="Ssl"/>.</param>
    /// <param name="ReplyTo">The Reply-To when the caller gives none: with MatSMTP the site's own sender address, which may not be the From.</param>
    public sealed record SmtpConfig(
        string Host, int Port, string User, string Password,
        string FromEmail, string FromName, bool Ssl, SecureSocketOptions? Mode = null, string? ReplyTo = null)
    {
        public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromEmail);
    }

    public async Task<SmtpConfig> GetConfigAsync()
    {
        var keys = SettingKeys.Smtp.Append(SettingKeys.SiteName).ToArray();
        var map = await _db.SiteSettings.AsNoTracking()
            .Where(s => keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => s.Value);

        string G(string k) => map.TryGetValue(k, out var v) ? (v ?? "") : "";
        if (!int.TryParse(G(SettingKeys.SmtpPort), out var port) || port <= 0) port = 587;
        var ssl = G(SettingKeys.SmtpSsl).Trim().ToLowerInvariant();
        // "The site's name as sender": one address for many sites (a cloud profile's), each mail still says whose it is.
        var fromName = (G(SettingKeys.SmtpFromSiteName).Trim() == "1" && G(SettingKeys.SiteName).Trim().Length > 0
            ? G(SettingKeys.SiteName) : G(SettingKeys.SmtpFromName)).Trim();

        if (_matSmtp.IsConfigured)
        {
            // MatSMTP: its host, port, relay user, TLS mode and its ONE sender address win. The NAME stays the site's (falling back
            // to the site's name, so a mail never arrives as a bare relay address), and the site's own address can only be the
            // Reply-To — MatSMTP refuses any other From for this app.
            var own = G(SettingKeys.SmtpFromEmail).Trim();
            var from = _matSmtp.FromAddress ?? own;
            return new SmtpConfig(
                _matSmtp.Host!, _matSmtp.Port, _matSmtp.Username ?? "", _matSmtp.Password ?? "",
                from,
                fromName.Length > 0 ? fromName : G(SettingKeys.SiteName).Trim(),
                _matSmtp.UseTls || _matSmtp.UseStartTls,
                _matSmtp.UseTls ? SecureSocketOptions.SslOnConnect : _matSmtp.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None,
                own.Length > 0 && !string.Equals(own, from, StringComparison.OrdinalIgnoreCase) ? own : null);
        }

        return new SmtpConfig(
            G(SettingKeys.SmtpHost).Trim(), port, G(SettingKeys.SmtpUser), G(SettingKeys.SmtpPassword),
            G(SettingKeys.SmtpFromEmail).Trim(), fromName,
            ssl is "true" or "on" or "1" or "yes");
    }

    /// <summary>Whether this site can send mail at all — by SMTP of its own or MatSMTP's, or because the cloud
    /// does it. Asked by the UI before it tells an operator that nothing will be delivered.</summary>
    public async Task<bool> IsConfiguredAsync() =>
        await UseCloudRelayAsync() || (await GetConfigAsync()).IsConfigured;

    /// <summary>
    /// Sends a plain-text mail. Returns (ok, error); never throws.
    /// <para>Which way it goes out is not the caller's business: when a profile switched this site to
    /// the cloud relay, the message is handed over there instead of being sent from here. Everything
    /// that sends mail therefore keeps working unchanged when an operator flips that switch.</para>
    /// </summary>
    public async Task<(bool ok, string? error)> SendAsync(
        IEnumerable<string> to, string subject, string body, string? replyTo = null, bool isHtml = false)
    {
        if (await UseCloudRelayAsync())
        {
            var cloud = _services.GetService<CloudService>();
            if (cloud is not null) return await cloud.SendMailAsync(to, subject, body, replyTo, isHtml);
            // Should not happen — but falling through to SMTP is better than silently sending
            // nothing, and an unconfigured SMTP will say so plainly.
            _log.LogWarning("Mail transport is 'cloud' but the cloud service is unavailable; falling back to SMTP.");
        }
        return await SendCoreAsync(await GetConfigAsync(), to, subject, body, replyTo, isHtml);
    }

    /// <summary>True when a profile told this site to hand its mail to the cloud.</summary>
    public async Task<bool> UseCloudRelayAsync()
    {
        var row = await _db.SiteSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == SettingKeys.MailTransport);
        return string.Equals(row?.Value?.Trim(), "cloud", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Sends one of the declared mails, using the site's stored template for it.
    /// <para>Returns (false, …) when the template is switched off — a caller that only wants to
    /// notify somebody treats that like any other "not sent", and the operator's switch is the one
    /// place that decides it.</para>
    /// <para>A key with no stored row falls back to the built-in text rather than sending nothing:
    /// a database that predates a new mail must not swallow it.</para>
    /// </summary>
    /// <param name="lists">Repeatable blocks: loop name → one entry per pass. A form's fields arrive
    /// this way, because which fields exist is decided by whoever built the form and a template
    /// cannot name them in advance.</param>
    public async Task<(bool ok, string? error)> SendTemplateAsync(
        string key, IEnumerable<string> to, IReadOnlyDictionary<string, string> values,
        string? replyTo = null,
        IReadOnlyDictionary<string, IReadOnlyList<MatCMS.Shared.MailTemplates.Item>>? lists = null,
        MatCMS.Shared.MailTemplates.Definition? fallback = null,
        string? locale = null)
    {
        var row = await _db.MailTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Key == key);
        if (row is not null && !row.Enabled) return (false, "Diese Benachrichtigung ist deaktiviert.");

        var def = MatCMS.Shared.MailTemplates.Find(key) ?? fallback;
        // The recipient's language: its own row (switched on), else its declared text, else the main template. The main row's switch above
        // already decided whether the mail goes at all.
        if (!string.IsNullOrWhiteSpace(locale) && locale.Length <= 10 && !locale.Contains('@'))
        {
            var lkey = MatCMS.Shared.MailTemplates.Localized(key, locale.Trim().ToLowerInvariant());
            var lrow = await _db.MailTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Key == lkey);
            var ldef = MatCMS.Shared.MailTemplates.Find(lkey);
            if (lrow is { Enabled: true }) { row = lrow; def = ldef ?? def; }
            else if (lrow is null && ldef is not null) { row = null; def = ldef; }
        }
        var subject = row?.Subject ?? def?.Subject;
        var body = row?.Body ?? def?.Body;
        var isHtml = row?.IsHtml ?? false;
        if (string.IsNullOrWhiteSpace(subject) && string.IsNullOrWhiteSpace(body))
            return (false, $"Für „{key}“ ist keine Vorlage hinterlegt.");

        // The subject is never HTML, whatever the body is — a subject line has no markup, and
        // escaping one would put &amp; in somebody's inbox.
        return await SendAsync(to,
            MatCMS.Shared.MailTemplates.Render(subject ?? "", values, lists),
            MatCMS.Shared.MailTemplates.Render(body ?? "", values, lists, isHtml),
            replyTo,
            isHtml);
    }

    /// <summary>Sends a test e-mail with an explicit (possibly unsaved) config — used by the SMTP test button.</summary>
    public async Task<(bool ok, string? error)> SendTestAsync(SmtpConfig cfg, string to)
        => await SendCoreAsync(cfg, new[] { to },
            "MatCMS – SMTP-Test",
            "Diese Test-E-Mail bestätigt, dass die SMTP-Einstellungen funktionieren.\r\n\r\n– MatCMS");

    private async Task<(bool ok, string? error)> SendCoreAsync(
        SmtpConfig cfg, IEnumerable<string> to, string subject, string body, string? replyTo = null,
        bool isHtml = false)
    {
        if (!cfg.IsConfigured) return (false, "SMTP ist nicht konfiguriert (Host und Absender-Adresse erforderlich).");

        var recipients = to.Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (recipients.Count == 0) return (false, "Keine Empfänger angegeben.");

        // Per-phase timing + a full SMTP protocol trace (secrets redacted) so a failure says WHERE it
        // hangs — connect/TLS, auth, or send — instead of a bare "operation timed out". The trace goes
        // to the container log (docker logs); the returned message names the phase + elapsed ms.
        var sw = Stopwatch.StartNew();
        var phase = "prepare";
        using var traceStream = new MemoryStream();
        try
        {
            var msg = new MimeMessage();
            msg.From.Add(new MailboxAddress(string.IsNullOrWhiteSpace(cfg.FromName) ? cfg.FromEmail : cfg.FromName, cfg.FromEmail));
            foreach (var r in recipients)
                try { msg.To.Add(MailboxAddress.Parse(r)); } catch { /* skip malformed address */ }
            if (msg.To.Count == 0) return (false, "Keine gültige Empfängeradresse.");
            // The caller's Reply-To (a form's visitor) wins; else the config's (with MatSMTP the site's own address).
            var reply = !string.IsNullOrWhiteSpace(replyTo) ? replyTo : cfg.ReplyTo;
            if (!string.IsNullOrWhiteSpace(reply))
                try { msg.ReplyTo.Add(MailboxAddress.Parse(reply)); } catch { /* ignore bad reply-to */ }
            msg.Subject = subject;
            // An HTML mail goes out as multipart/alternative with a text version derived from the
            // markup — never HTML alone. Spam filters score an HTML-only message worse, and a client
            // set to plain text would show nothing at all. The text part goes FIRST because that is
            // what the format means: least-preferred first, so a client picks the last it can render.
            msg.Body = isHtml
                ? new Multipart("alternative")
                {
                    new TextPart("plain") { Text = MatCMS.Shared.MailTemplates.HtmlToText(body) },
                    new TextPart("html") { Text = body },
                }
                : new TextPart("plain") { Text = body };

            // Pick the right TLS mode: port 465 = implicit SSL on connect; otherwise STARTTLS (opportunistic
            // when the SSL switch is off, so a plain server still works). This is what makes IONOS:465 work.
            // MatSMTP names its mode exactly ("none" on the Docker network means plain, not "STARTTLS when offered").
            var secure = cfg.Mode ?? (cfg.Port == 465
                ? SecureSocketOptions.SslOnConnect
                : cfg.Ssl ? SecureSocketOptions.StartTls : SecureSocketOptions.StartTlsWhenAvailable);

            _log.LogInformation("SMTP: connecting to {Host}:{Port} mode={Secure} user={User} ssl={Ssl}",
                cfg.Host, cfg.Port, secure, string.IsNullOrWhiteSpace(cfg.User) ? "(none)" : cfg.User, cfg.Ssl);

            // ProtocolLogger records the full C:/S: dialog; RedactSecrets hides the AUTH credentials.
            var logger = new ProtocolLogger(traceStream) { RedactSecrets = true };
            using var client = new SmtpClient(logger);
            client.Timeout = 30_000; // 30s hard cap per operation

            phase = $"connect {cfg.Host}:{cfg.Port} ({secure})";
            var t0 = sw.ElapsedMilliseconds;
            await client.ConnectAsync(cfg.Host, cfg.Port, secure);
            _log.LogInformation("SMTP: connected in {Ms} ms", sw.ElapsedMilliseconds - t0);

            if (!string.IsNullOrWhiteSpace(cfg.User))
            {
                phase = "authenticate";
                var t1 = sw.ElapsedMilliseconds;
                await client.AuthenticateAsync(cfg.User, cfg.Password);
                _log.LogInformation("SMTP: authenticated in {Ms} ms", sw.ElapsedMilliseconds - t1);
            }

            phase = "send";
            var t2 = sw.ElapsedMilliseconds;
            await client.SendAsync(msg);
            await client.DisconnectAsync(true);
            _log.LogInformation("SMTP: sent in {Ms} ms (total {Total} ms) to {Recipients}",
                sw.ElapsedMilliseconds - t2, sw.ElapsedMilliseconds, string.Join(", ", recipients));
            return (true, null);
        }
        catch (Exception ex)
        {
            var trace = ReadTrace(traceStream);
            _log.LogWarning(ex,
                "SMTP FAILED in phase '{Phase}' after {Ms} ms (host={Host} port={Port}) to {Recipients}. Protocol trace:\n{Trace}",
                phase, sw.ElapsedMilliseconds, cfg.Host, cfg.Port, string.Join(", ", recipients), trace);

            // Full exception chain (the inner exception usually carries the real cause, e.g. the socket error).
            var detail = new StringBuilder($"{ex.GetType().Name}: {ex.Message}");
            for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
                detail.Append($" ⇐ {inner.GetType().Name}: {inner.Message}");
            return (false, $"[Phase: {phase}, {sw.ElapsedMilliseconds} ms] {detail}");
        }
    }

    /// <summary>Reads the captured SMTP protocol dialog (best-effort; secrets already redacted by the logger).</summary>
    private static string ReadTrace(MemoryStream ms)
    {
        try
        {
            var s = Encoding.UTF8.GetString(ms.ToArray());
            if (string.IsNullOrWhiteSpace(s))
                return "(no protocol data — the connection was never established, i.e. connect/TLS timed out)";
            return s.Length > 6000 ? "…" + s[^6000..] : s;
        }
        catch { return "(protocol trace unavailable)"; }
    }
}
