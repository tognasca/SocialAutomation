using System.Security.Cryptography;
using System.Data.Common;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SocialAutomation.Infrastructure.Database;
using SocialAutomation.Infrastructure.Instagram;
using SocialAutomation.Infrastructure.Meta;

namespace SocialAutomation.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/webhooks/whatsapp")]
public sealed class WhatsAppWebhookController(IConfiguration configuration, DbConnectionFactory database, WhatsAppSecrets secrets) : ControllerBase
{
    [HttpGet]
    public IActionResult Verify([FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? token,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        var expected = configuration["Meta:WhatsApp:VerifyToken"];
        if (mode != "subscribe" || string.IsNullOrWhiteSpace(expected) || token is null ||
            string.IsNullOrEmpty(challenge) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(expected)))
            return StatusCode(403);

        return Content(challenge, "text/plain");
    }

    [HttpPost]
    [RequestSizeLimit(1024 * 1024)]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        var secret = configuration["Meta:WhatsApp:AppSecret"];
        if (string.IsNullOrWhiteSpace(secret))
            return StatusCode(503);

        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        if (!InstagramWebhookValidator.ValidateSignature(bytes, Request.Headers["X-Hub-Signature-256"].ToString(), secret))
            return Unauthorized();

        IReadOnlyList<WhatsAppWebhookEvent> events;
        try
        {
            events = WhatsAppWebhookEvent.Parse(bytes);
        }
        catch (JsonException)
        {
            return BadRequest();
        }

        var incoming = WhatsAppWebhookEvent.ParseIncoming(bytes, DateTimeOffset.UtcNow);
        if (incoming.Count > 0 && !secrets.IsConfigured)
            return StatusCode(503);

        await using var db = (DbConnection)database.CreateConnection();
        await db.OpenAsync(ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        foreach (var item in events.OrderBy(x => x.PhoneId, StringComparer.Ordinal).ThenBy(x => x.Key, StringComparer.Ordinal))
        {
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO meta_whatsapp_events(tenant_id, phone_id, event_key, kind, pricing_category, billable)
                SELECT tenant_id, phone_id, @Key, @Kind, @Category, @Billable FROM meta_whatsapp_accounts
                WHERE phone_id = @PhoneId AND waba_id = @WabaId
                ON CONFLICT (phone_id, event_key) DO UPDATE
                SET pricing_category = COALESCE(excluded.pricing_category, meta_whatsapp_events.pricing_category),
                    billable = COALESCE(excluded.billable, meta_whatsapp_events.billable)
                WHERE meta_whatsapp_events.billable IS NULL AND excluded.billable IS NOT NULL
                """, item, transaction, cancellationToken: ct));
        }

        foreach (var item in incoming.OrderBy(x => x.PhoneId, StringComparer.Ordinal).ThenBy(x => x.Contact, StringComparer.Ordinal))
        {
            var tenantId = await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
                SELECT tenant_id FROM meta_whatsapp_accounts WHERE phone_id = @PhoneId AND waba_id = @WabaId
                FOR KEY SHARE
                """, item, transaction, cancellationToken: ct));
            if (tenantId is not Guid owner)
                continue;

            await db.ExecuteAsync(new CommandDefinition("""
                WITH conversation AS (
                    INSERT INTO meta_whatsapp_conversations
                        (tenant_id, phone_id, contact_key, encrypted_contact, last_inbound_at, last_activity_at)
                    VALUES (@owner, @PhoneId, @contactKey, @encryptedContact, @ReceivedAt, @ReceivedAt)
                    ON CONFLICT (tenant_id, phone_id, contact_key) DO UPDATE SET
                        last_inbound_at = GREATEST(meta_whatsapp_conversations.last_inbound_at, excluded.last_inbound_at),
                        last_activity_at = GREATEST(meta_whatsapp_conversations.last_activity_at, excluded.last_activity_at)
                    RETURNING id
                )
                INSERT INTO meta_whatsapp_messages(tenant_id, conversation_id, request_key, encrypted_text, direction, status, created_at)
                SELECT @owner, id, @Key, @encryptedText, 'inbound', 'received', @ReceivedAt FROM conversation
                ON CONFLICT (tenant_id, conversation_id, request_key) DO NOTHING
                """, new
                {
                    owner, item.PhoneId, item.Key, item.ReceivedAt,
                    contactKey = secrets.ContactKey(owner, item.Contact),
                    encryptedContact = secrets.Protect(owner, item.Contact),
                    encryptedText = secrets.Protect(owner, item.Text)
                }, transaction, cancellationToken: ct));
        }

        await transaction.CommitAsync(ct);
        return Ok();
    }
}
