using System.Security.Cryptography;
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
public sealed class WhatsAppWebhookController(IConfiguration configuration, DbConnectionFactory database) : ControllerBase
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

        using var db = database.CreateConnection();
        foreach (var item in events)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO meta_whatsapp_events(tenant_id, phone_id, event_key, kind, pricing_category, billable)
                SELECT tenant_id, phone_id, @Key, @Kind, @Category, @Billable FROM meta_whatsapp_accounts
                WHERE phone_id = @PhoneId AND waba_id = @WabaId
                ON CONFLICT (phone_id, event_key) DO UPDATE
                SET pricing_category = COALESCE(excluded.pricing_category, meta_whatsapp_events.pricing_category),
                    billable = COALESCE(excluded.billable, meta_whatsapp_events.billable)
                WHERE meta_whatsapp_events.billable IS NULL AND excluded.billable IS NOT NULL
                """, item, cancellationToken: ct));
        }

        return Ok();
    }
}
