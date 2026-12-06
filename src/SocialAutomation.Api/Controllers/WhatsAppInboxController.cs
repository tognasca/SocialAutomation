using System.ComponentModel.DataAnnotations;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SocialAutomation.Api.Filters;
using SocialAutomation.Application.Common.Interfaces;
using SocialAutomation.Infrastructure.Database;
using SocialAutomation.Infrastructure.Meta;

namespace SocialAutomation.Api.Controllers;

[ApiController]
[Authorize]
[RequirePermission("conversations.read")]
[Route("api/inbox/whatsapp")]
public sealed class WhatsAppInboxController(ITenantContext tenant, DbConnectionFactory database,
    WhatsAppSecrets secrets, MetaGraph graph) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (!secrets.IsConfigured)
            return Ok(Array.Empty<object>());

        using var db = database.CreateConnection();
        var rows = await db.QueryAsync<Conversation>(new CommandDefinition("""
            SELECT id, encrypted_contact AS EncryptedContact, last_inbound_at AS LastInboundAt,
                   last_activity_at AS LastActivityAt
            FROM meta_whatsapp_conversations
            WHERE tenant_id = @TenantId AND last_inbound_at >= now() - interval '30 days'
            ORDER BY last_activity_at DESC, id LIMIT 50
            """, new { tenant.TenantId }, cancellationToken: ct));
        return Ok(rows.Select(row => new { row.Id, contact = secrets.Unprotect(tenant.TenantId, row.EncryptedContact),
            row.LastInboundAt, row.LastActivityAt }));
    }

    [HttpGet("{id:guid}/messages")]
    public async Task<IActionResult> Messages(Guid id, CancellationToken ct)
    {
        if (!secrets.IsConfigured)
            return NotFound();

        using var db = database.CreateConnection();
        var rows = await db.QueryAsync<Message>(new CommandDefinition("""
            SELECT m.id, encrypted_text AS EncryptedText, direction, status, created_at AS CreatedAt
            FROM meta_whatsapp_messages m
            WHERE m.tenant_id = @TenantId AND m.conversation_id = @id
              AND m.created_at >= now() - interval '30 days'
            ORDER BY created_at DESC, id LIMIT 100
            """, new { tenant.TenantId, id }, cancellationToken: ct));
        return Ok(rows.Reverse().Select(row => new { row.Id, text = secrets.Unprotect(tenant.TenantId, row.EncryptedText),
            row.Direction, row.Status, row.CreatedAt }));
    }

    [HttpPost("{id:guid}/messages")]
    [RequirePermission("conversations.reply")]
    public async Task<IActionResult> Reply(Guid id, ReplyRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.Text))
            return BadRequest();
        if (!secrets.IsConfigured)
            return StatusCode(503);

        using var db = database.CreateConnection();
        var account = await db.QuerySingleOrDefaultAsync<ReplyAccount>(new CommandDefinition("""
            SELECT c.phone_id AS PhoneId, c.encrypted_contact AS EncryptedContact,
                   a.encrypted_token AS EncryptedToken,
                   c.last_inbound_at >= now() - interval '24 hours'
                     AND (a.expires_at IS NULL OR a.expires_at > now())
                     AND a.token_valid IS DISTINCT FROM false AS CanReply
            FROM meta_whatsapp_conversations c
            JOIN meta_whatsapp_accounts a ON a.tenant_id = c.tenant_id AND a.phone_id = c.phone_id
            WHERE c.tenant_id = @TenantId AND c.id = @id
            """, new { tenant.TenantId, id }, cancellationToken: ct));
        if (account is null)
            return NotFound();

        var requestKey = request.RequestId.ToString("D");
        var existing = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT status FROM meta_whatsapp_messages
            WHERE tenant_id = @TenantId AND conversation_id = @id AND request_key = @requestKey
            """, new { tenant.TenantId, id, requestKey }, cancellationToken: ct));
        if (existing is not null)
            return Ok(new { status = existing });

        if (!account.CanReply)
            return Conflict(new { error = "A janela de atendimento encerrou ou o token está indisponível." });

        var recipient = secrets.Unprotect(tenant.TenantId, account.EncryptedContact);
        var token = secrets.Unprotect(tenant.TenantId, account.EncryptedToken);
        var text = request.Text.Trim();
        var inserted = await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO meta_whatsapp_messages(tenant_id, conversation_id, request_key, encrypted_text, direction, status, created_at)
            VALUES (@TenantId, @id, @requestKey, @encryptedText, 'outbound', 'pending', now())
            ON CONFLICT (tenant_id, conversation_id, request_key) DO NOTHING
            """, new { tenant.TenantId, id, requestKey, encryptedText = secrets.Protect(tenant.TenantId, text) },
            cancellationToken: ct));
        if (inserted == 0)
            return Accepted(new { status = "pending" });

        var status = "uncertain";
        try
        {
            var result = await graph.SendAsync(HttpMethod.Post, $"{account.PhoneId}/messages", token, ct,
                new { messaging_product = "whatsapp", to = recipient, type = "text", text = new { body = text } });
            if (result.TryGetProperty("messages", out var messages) && messages.ValueKind == System.Text.Json.JsonValueKind.Array &&
                messages.GetArrayLength() > 0)
                status = "sent";
        }
        catch (MetaGraphException ex) when (ex.StatusCode is >= 400 and < 500)
        {
            status = "failed";
        }
        catch (MetaGraphException)
        {
            // A rede pode falhar depois de a Meta aceitar a mensagem.
        }
        finally
        {
            using var persistenceTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await db.ExecuteAsync(new CommandDefinition("""
                WITH updated AS (
                    UPDATE meta_whatsapp_messages SET status = @status
                    WHERE tenant_id = @TenantId AND conversation_id = @id AND request_key = @requestKey
                    RETURNING created_at
                )
                UPDATE meta_whatsapp_conversations
                SET last_activity_at = GREATEST(last_activity_at, updated.created_at)
                FROM updated WHERE tenant_id = @TenantId AND id = @id
                """, new { tenant.TenantId, id, requestKey, status }, cancellationToken: persistenceTimeout.Token));
        }
        return status == "sent" ? Ok(new { status }) : StatusCode(502, new { status });
    }

    public sealed record ReplyRequest(Guid RequestId, [Required, MaxLength(4096)] string Text);
    private sealed record Conversation(Guid Id, string EncryptedContact, DateTime LastInboundAt, DateTime LastActivityAt);
    private sealed record Message(Guid Id, string EncryptedText, string Direction, string Status, DateTime CreatedAt);
    private sealed record ReplyAccount(string PhoneId, string EncryptedContact, string EncryptedToken, bool CanReply);
}
