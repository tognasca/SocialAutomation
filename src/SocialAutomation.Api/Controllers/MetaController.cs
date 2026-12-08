using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using System.Text.Json;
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
[RequirePermission("settings.manage")]
[Route("api/meta")]
public sealed class MetaController(
    IConfiguration configuration, ITenantContext tenant, DbConnectionFactory database,
    MetaGraph graph, WhatsAppSecrets secrets, WhatsAppTokenHealth tokenHealth) : ControllerBase
{
    private string? Setting(string key) => configuration[$"Meta:WhatsApp:{key}"];

    [HttpGet]
    public async Task<IActionResult> Diagnose(CancellationToken ct)
    {
        using var db = database.CreateConnection();
        var accounts = await db.QueryAsync(new CommandDefinition("""
            SELECT a.phone_id AS "phoneId", a.waba_id AS "wabaId", a.expires_at AS "expiresAt",
                   a.scopes, a.subscribed, a.token_valid AS "tokenValid", a.token_checked_at AS "tokenCheckedAt",
                   COALESCE(a.expires_at <= now() + interval '7 days', false) AS "expiresSoon",
                   (SELECT max(received_at) FROM meta_whatsapp_events e
                    WHERE e.tenant_id = a.tenant_id AND e.phone_id = a.phone_id) AS "lastWebhookAt"
            FROM meta_whatsapp_accounts a WHERE a.tenant_id = @TenantId ORDER BY a.phone_id
            """, new { tenant.TenantId }, cancellationToken: ct));
        var usage = await db.QueryAsync(new CommandDefinition("""
            SELECT e.pricing_category AS category, count(*) AS count,
                   r.currency, sum(r.unit_price) AS "estimatedCost"
            FROM meta_whatsapp_events e
            LEFT JOIN LATERAL (
                SELECT currency, unit_price FROM meta_whatsapp_rate_history
                WHERE tenant_id = e.tenant_id AND category = e.pricing_category
                  AND effective_from <= e.received_at
                ORDER BY effective_from DESC, id DESC LIMIT 1
            ) r ON true
            WHERE e.tenant_id = @TenantId AND e.billable = true AND e.received_at >= now() - interval '30 days'
            GROUP BY e.pricing_category, r.currency ORDER BY e.pricing_category, r.currency
            """, new { tenant.TenantId }, cancellationToken: ct));
        var templates = await db.QueryAsync(new CommandDefinition("""
            SELECT phone_id AS "phoneId", name, language, status, category
            FROM meta_whatsapp_templates WHERE tenant_id = @TenantId ORDER BY name, language
            """, new { tenant.TenantId }, cancellationToken: ct));
        var instagramFailures = await db.QueryAsync(new CommandDefinition("""
            SELECT e.id, e.created_at AS "createdAt", e.replay_count AS "replayCount"
            FROM instagram_webhook_events e
            JOIN instagram_accounts a ON a.id = e.instagram_account_id AND a.tenant_id = e.tenant_id
            WHERE e.tenant_id = @TenantId AND e.status = 4 AND a.status = 1
              AND e.created_at >= now() - interval '7 days'
            ORDER BY e.created_at DESC LIMIT 30
            """, new { tenant.TenantId }, cancellationToken: ct));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return Ok(new
        {
            instagramFailures,
            graphVersion = MetaGraph.GetVersion(configuration),
            whatsappGraph = MetaGraph.GetVersionInfo(configuration, instagram: false, today),
            instagramGraph = MetaGraph.GetVersionInfo(configuration, instagram: true, today),
            signupConfigured = SignupConfigured,
            webhookConfigured = !string.IsNullOrWhiteSpace(Setting("VerifyToken")),
            accounts, usage, templates
        });
    }

    [HttpPost("instagram/webhooks/{id:guid}/retry")]
    [RequirePermission("instagram.manage")]
    public async Task<IActionResult> RetryInstagram(Guid id, CancellationToken ct)
    {
        using var db = database.CreateConnection();
        var updated = await db.ExecuteAsync(new CommandDefinition("""
            UPDATE instagram_webhook_events e SET status = 1, processed_at = NULL,
                processing_started_at = NULL, error_message = NULL, replay_count = replay_count + 1
            WHERE e.id = @id AND e.tenant_id = @TenantId AND e.status = 4 AND e.replay_count < 3
              AND e.created_at >= now() - interval '7 days'
              AND EXISTS (SELECT 1 FROM instagram_accounts a
                 WHERE a.id = e.instagram_account_id AND a.tenant_id = e.tenant_id AND a.status = 1)
            """, new { id, tenant.TenantId }, cancellationToken: ct));
        return updated == 1 ? Accepted() : NotFound();
    }

    private bool SignupConfigured => tokenHealth.IsConfigured && MetaGraph.IsAssetId(Setting("ConfigId"));

    [HttpPut("whatsapp/rates/{category}")]
    public async Task<IActionResult> SetRate(string category, Rate rate, CancellationToken ct)
    {
        if (category is not ("utility" or "marketing" or "authentication" or "authentication_international" or "service"))
            return BadRequest();

        using var db = database.CreateConnection();
        await db.ExecuteAsync(new CommandDefinition("""
            WITH current_rate AS (
                INSERT INTO meta_whatsapp_rates(tenant_id, category, currency, unit_price)
                VALUES (@TenantId, @category, @Currency, @UnitPrice)
                ON CONFLICT (tenant_id, category) DO UPDATE
                SET currency = excluded.currency, unit_price = excluded.unit_price
                RETURNING tenant_id, category, currency, unit_price
            )
            INSERT INTO meta_whatsapp_rate_history (tenant_id, category, currency, unit_price, changed_by)
            SELECT tenant_id, category, currency, unit_price, @UserId FROM current_rate
            """, new { tenant.TenantId, tenant.UserId, category, rate.Currency, rate.UnitPrice }, cancellationToken: ct));
        return NoContent();
    }

    [HttpPost("whatsapp/signup")]
    public async Task<IActionResult> BeginSignup(CancellationToken ct)
    {
        if (!SignupConfigured)
            return StatusCode(503);

        var nonce = Guid.NewGuid();
        using var db = database.CreateConnection();
        await db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM meta_whatsapp_signup_sessions WHERE expires_at <= now();
            INSERT INTO meta_whatsapp_signup_sessions(nonce, tenant_id, user_id, expires_at)
            VALUES (@nonce, @TenantId, @UserId, now() + interval '10 minutes');
            """, new { nonce, tenant.TenantId, tenant.UserId }, cancellationToken: ct));
        return Ok(new { nonce, appId = Setting("AppId"), configId = Setting("ConfigId"), version = MetaGraph.GetVersion(configuration) });
    }

    [HttpPost("whatsapp/signup/complete")]
    public async Task<IActionResult> CompleteSignup(SignupResult result, CancellationToken ct)
    {
        if (!SignupConfigured)
            return StatusCode(503);
        if (!MetaGraph.IsAssetId(result.WabaId) || !MetaGraph.IsAssetId(result.PhoneId))
            return BadRequest();

        using var db = database.CreateConnection();
        var consumed = await db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM meta_whatsapp_signup_sessions
            WHERE nonce = @Nonce AND tenant_id = @TenantId AND user_id = @UserId AND expires_at > now()
            """, new { result.Nonce, tenant.TenantId, tenant.UserId }, cancellationToken: ct));
        if (consumed == 0)
            return BadRequest("Sessão de cadastro inválida ou expirada.");

        try
        {
            var appId = Setting("AppId");
            var appSecret = Setting("AppSecret");
            var credentials = $"client_id={appId}&client_secret={Uri.EscapeDataString(appSecret!)}&code={Uri.EscapeDataString(result.Code)}";
            var exchange = await graph.SendAsync(HttpMethod.Get, $"oauth/access_token?{credentials}", null, ct);
            var token = exchange.GetProperty("access_token").GetString();
            if (string.IsNullOrWhiteSpace(token))
                return StatusCode(502);

            var tokenStatus = await tokenHealth.InspectAsync(token, ct);
            if (!tokenStatus.Valid)
                return UnprocessableEntity("Escopos ou token Meta inválidos.");

            var phoneFound = false;
            await foreach (var phone in ListAssetsAsync(result.WabaId, "phone_numbers", "id", token, ct))
            {
                if (phone.GetProperty("id").GetString() != result.PhoneId)
                    continue;

                phoneFound = true;
                break;
            }
            if (!phoneFound)
                return UnprocessableEntity("Número indisponível na conta WhatsApp.");

            var expiresAt = tokenStatus.ExpiresAt;
            var scopes = tokenStatus.Scopes;
            var saved = await db.ExecuteAsync(new CommandDefinition("""
                WITH owner AS (
                    INSERT INTO meta_whatsapp_business_accounts(waba_id, tenant_id)
                    VALUES (@WabaId, @TenantId)
                    ON CONFLICT (waba_id) DO UPDATE SET tenant_id = excluded.tenant_id
                    WHERE meta_whatsapp_business_accounts.tenant_id = excluded.tenant_id
                    RETURNING waba_id, tenant_id
                )
                INSERT INTO meta_whatsapp_accounts(phone_id, tenant_id, waba_id, encrypted_token, expires_at, scopes,
                    token_valid, token_checked_at)
                SELECT @PhoneId, tenant_id, waba_id, @encrypted, @expiresAt, @scopes, true, now() FROM owner
                ON CONFLICT (phone_id) DO UPDATE SET encrypted_token = excluded.encrypted_token,
                     expires_at = excluded.expires_at, scopes = excluded.scopes, updated_at = now(),
                     token_valid = true, token_checked_at = now()
                WHERE meta_whatsapp_accounts.tenant_id = excluded.tenant_id
                  AND meta_whatsapp_accounts.waba_id = excluded.waba_id
                """, new { result.PhoneId, result.WabaId, tenant.TenantId, encrypted = secrets.Protect(tenant.TenantId, token), expiresAt, scopes },
                cancellationToken: ct));
            if (saved == 0)
                return Conflict("Número já vinculado.");

            return await Subscribe(result.PhoneId, ct);
        }
        catch (MetaGraphException)
        {
            return StatusCode(502, "Falha na validação da Meta.");
        }
    }

    [HttpPost("whatsapp/{phoneId}/check-token")]
    public async Task<IActionResult> CheckToken(string phoneId, CancellationToken ct)
    {
        if (!tokenHealth.IsConfigured)
            return StatusCode(503);

        try
        {
            var result = await tokenHealth.CheckAsync(tenant.TenantId, phoneId, ct);
            return result is null ? NotFound() : Ok(result);
        }
        catch (MetaGraphException)
        {
            return StatusCode(502, "Não foi possível verificar o token na Meta.");
        }
    }

    [HttpPost("whatsapp/{phoneId}/subscribe")]
    public async Task<IActionResult> Subscribe(string phoneId, CancellationToken ct)
    {
        var account = await FindAccountAsync(phoneId, ct);
        if (account is null)
            return NotFound();

        try
        {
            var response = await graph.SendAsync(HttpMethod.Post, $"{account.WabaId}/subscribed_apps",
                secrets.Unprotect(tenant.TenantId, account.EncryptedToken), ct);
            if (!response.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
                return StatusCode(502);

            using var db = database.CreateConnection();
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE meta_whatsapp_accounts SET subscribed = true
                WHERE tenant_id = @TenantId AND phone_id = @phoneId
                """, new { tenant.TenantId, phoneId }, cancellationToken: ct));
            return Ok();
        }
        catch (MetaGraphException)
        {
            return StatusCode(502, "Falha na inscrição do webhook Meta.");
        }
    }

    [HttpPost("whatsapp/{phoneId}/templates/sync")]
    public async Task<IActionResult> SyncTemplates(string phoneId, CancellationToken ct)
    {
        var account = await FindAccountAsync(phoneId, ct);
        if (account is null)
            return NotFound();

        try
        {
            var items = new Dictionary<string, Template>();
            await foreach (var item in ListAssetsAsync(account.WabaId, "message_templates",
                "id,name,language,status,category", secrets.Unprotect(tenant.TenantId, account.EncryptedToken), ct))
            {
                var id = item.GetProperty("id").GetString()!;
                items[id] = new Template(tenant.TenantId, phoneId, id, item.GetProperty("name").GetString()!,
                    item.GetProperty("language").GetString()!, item.GetProperty("status").GetString()!,
                    item.GetProperty("category").GetString()!);
            }

            await using var db = (DbConnection)database.CreateConnection();
            await db.OpenAsync(ct);
            await using var transaction = await db.BeginTransactionAsync(ct);
            var locked = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
                SELECT phone_id FROM meta_whatsapp_accounts
                WHERE tenant_id = @TenantId AND phone_id = @phoneId FOR UPDATE
                """, new { tenant.TenantId, phoneId }, transaction, cancellationToken: ct));
            if (locked is null)
                return NotFound();

            await db.ExecuteAsync(new CommandDefinition("""
                DELETE FROM meta_whatsapp_templates WHERE tenant_id = @TenantId AND phone_id = @phoneId
                """, new { tenant.TenantId, phoneId }, transaction, cancellationToken: ct));
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO meta_whatsapp_templates(tenant_id, phone_id, template_id, name, language, status, category)
                VALUES (@TenantId, @PhoneId, @Id, @Name, @Language, @Status, @Category)
                """, items.Values, transaction, cancellationToken: ct));
            await transaction.CommitAsync(ct);
            return Ok(new { count = items.Count });
        }
        catch (MetaGraphException)
        {
            return StatusCode(502, "Falha na sincronização dos templates Meta.");
        }
    }

    [HttpPost("whatsapp/{phoneId}/register")]
    public async Task<IActionResult> Register(string phoneId, Registration registration, CancellationToken ct)
    {
        var account = await FindAccountAsync(phoneId, ct);
        if (account is null)
            return NotFound();

        try
        {
            var result = await graph.SendAsync(HttpMethod.Post, $"{phoneId}/register",
                secrets.Unprotect(tenant.TenantId, account.EncryptedToken), ct,
                new { messaging_product = "whatsapp", pin = registration.Pin });
            return result.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True
                ? Ok() : StatusCode(502);
        }
        catch (MetaGraphException)
        {
            return StatusCode(502, "Falha ao registrar o número na Meta.");
        }
    }

    [HttpPost("whatsapp/{phoneId}/messages/template")]
    [RequirePermission("conversations.reply")]
    public async Task<IActionResult> SendTemplate(string phoneId, TemplateMessage message, CancellationToken ct)
    {
        using var db = database.CreateConnection();
        var token = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT a.encrypted_token FROM meta_whatsapp_accounts a
            WHERE a.tenant_id = @TenantId AND a.phone_id = @phoneId
              AND a.token_valid IS DISTINCT FROM false
              AND (a.expires_at IS NULL OR a.expires_at > now())
              AND EXISTS (SELECT 1 FROM meta_whatsapp_templates t WHERE t.tenant_id = a.tenant_id
                AND t.phone_id = a.phone_id AND t.name = @Name AND t.language = @Language AND t.status = 'APPROVED')
            """, new { tenant.TenantId, phoneId, message.Name, message.Language }, cancellationToken: ct));
        if (token is null)
            return NotFound("Conta ou template aprovado indisponível.");

        try
        {
            var result = await graph.SendAsync(HttpMethod.Post, $"{phoneId}/messages",
                secrets.Unprotect(tenant.TenantId, token), ct,
                new
                {
                    messaging_product = "whatsapp",
                    to = message.Recipient,
                    type = "template",
                    template = new { name = message.Name, language = new { code = message.Language }, components = message.Components }
                });
            return Ok(new { id = result.GetProperty("messages")[0].GetProperty("id").GetString() });
        }
        catch (MetaGraphException)
        {
            return StatusCode(502, "Falha no envio do template Meta.");
        }
    }

    [HttpDelete("whatsapp/{phoneId}")]
    public async Task<IActionResult> Disconnect(string phoneId, CancellationToken ct)
    {
        using var db = database.CreateConnection();
        await db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM meta_whatsapp_accounts WHERE tenant_id = @TenantId AND phone_id = @phoneId
            """, new { tenant.TenantId, phoneId }, cancellationToken: ct));
        return NoContent();
    }

    private async Task<Account?> FindAccountAsync(string phoneId, CancellationToken ct)
    {
        using var db = database.CreateConnection();
        return await db.QuerySingleOrDefaultAsync<Account>(new CommandDefinition("""
            SELECT waba_id AS WabaId, encrypted_token AS EncryptedToken FROM meta_whatsapp_accounts
            WHERE tenant_id = @TenantId AND phone_id = @phoneId AND token_valid IS DISTINCT FROM false
            """, new { tenant.TenantId, phoneId }, cancellationToken: ct));
    }

    private async IAsyncEnumerable<JsonElement> ListAssetsAsync(string id, string edge, string fields, string token,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var cursors = new HashSet<string>();
        var resource = $"{id}/{edge}?fields={fields}&limit=100";
        var url = resource;
        while (true)
        {
            var result = await graph.SendAsync(HttpMethod.Get, url, token, ct);
            foreach (var item in result.GetProperty("data").EnumerateArray())
                yield return item;

            if (!result.TryGetProperty("paging", out var paging) || !paging.TryGetProperty("next", out _))
                yield break;

            var cursor = paging.GetProperty("cursors").GetProperty("after").GetString();
            if (string.IsNullOrEmpty(cursor) || !cursors.Add(cursor) || cursors.Count >= 100)
                throw new MetaGraphException(502);

            url = $"{resource}&after={Uri.EscapeDataString(cursor)}";
        }
    }

    public sealed record SignupResult(Guid Nonce, [Required, MaxLength(4096)] string Code,
        [Required] string WabaId, [Required] string PhoneId);
    public sealed record Rate([Required, RegularExpression(@"\A[A-Z]{3}\z")] string Currency,
        [Range(typeof(decimal), "0", "99999999.999999")] decimal UnitPrice);
    public sealed record Registration([Required, RegularExpression(@"\A[0-9]{6}\z")] string Pin);
    public sealed record TemplateMessage([Required, RegularExpression(@"\A[1-9][0-9]{5,14}\z")] string Recipient,
        [Required, MaxLength(512)] string Name, [Required, MaxLength(20)] string Language, JsonElement[]? Components);
    private sealed record Account(string WabaId, string EncryptedToken);
    private sealed record Template(Guid TenantId, string PhoneId, string Id, string Name, string Language,
        string Status, string Category);
}
