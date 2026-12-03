using System.ComponentModel.DataAnnotations;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SocialAutomation.Api.Filters;
using SocialAutomation.Application.Common.Interfaces;
using SocialAutomation.Infrastructure.Database;
using SocialAutomation.Infrastructure.Prospecting;

namespace SocialAutomation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/prospecting/automation")]
public sealed class ProspectingAutomationController(DbConnectionFactory database, ITenantContext tenant,
    ProspectingSecrets secrets) : ControllerBase
{
    [HttpPut("integration")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> SetIntegration(IntegrationRequest request, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty) return Forbid();
        if (!secrets.IsConfigured)
            return Conflict(new { error = "Configure a chave de criptografia no servidor antes de salvar a integração." });
        if (request.Key.Any(character => character < '!' || character > '~'))
            return BadRequest(new { error = "Informe a chave de API sem espaços." });

        using var connection = database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO prospecting_integrations (tenant_id, protected_key) VALUES (@TenantId, @Key)
            ON CONFLICT (tenant_id) DO UPDATE SET protected_key = excluded.protected_key
            """, new { tenant.TenantId, Key = secrets.Protect(tenant.TenantId, request.Key) }, cancellationToken: ct));
        return NoContent();
    }

    [HttpGet]
    [RequirePermission("leads.read")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty) return Forbid();
        using var connection = database.CreateConnection();
        using var results = await connection.QueryMultipleAsync(new CommandDefinition(
            """
            SELECT EXISTS(SELECT 1 FROM prospecting_integrations WHERE tenant_id = @TenantId);
            SELECT id, name, state, city, cnae, daily_limit AS DailyLimit, active, next_run_at AS NextRunAt
            FROM prospecting_campaigns WHERE tenant_id = @TenantId ORDER BY name, id LIMIT 50;
            SELECT run.id, c.name, run.started_at AS StartedAt, run.status, run.found, run.queued, run.error
            FROM prospecting_runs run JOIN prospecting_campaigns c ON c.id = run.campaign_id AND c.tenant_id = run.tenant_id
            WHERE run.tenant_id = @TenantId ORDER BY run.started_at DESC LIMIT 30;
            SELECT r.cnpj, r.name, r.city, r.state, c.name AS Campaign, c.cnae,
                   replace(c.message_template, '{empresa}', r.name) AS Draft
            FROM prospecting_review r JOIN prospecting_campaigns c ON c.id = r.campaign_id AND c.tenant_id = r.tenant_id
            WHERE r.tenant_id = @TenantId AND r.reviewed_at IS NULL ORDER BY r.created_at, r.cnpj LIMIT 50;
            """, new { tenant.TenantId }, cancellationToken: ct));
        var connected = await results.ReadSingleAsync<bool>();
        var campaigns = await results.ReadAsync<CampaignRow>();
        var runs = await results.ReadAsync<RunRow>();
        var review = await results.ReadAsync<ReviewRow>();
        return Ok(new { data = new { connected, encryptionConfigured = secrets.IsConfigured, campaigns, runs, review } });
    }

    [HttpPost("campaigns")]
    [RequirePermission("leads.create")]
    public async Task<IActionResult> Create(CampaignRequest request, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty) return Forbid();
        if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest(new { error = "Informe um nome." });
        using var connection = database.CreateConnection();
        // Start paused. Daily execution starts on activation or on the requested first date.
        var id = await connection.QuerySingleOrDefaultAsync<Guid>(new CommandDefinition(
            """
            WITH configuration AS (
                SELECT tenant_id FROM prospecting_integrations WHERE tenant_id = @TenantId FOR UPDATE
            )
            INSERT INTO prospecting_campaigns (tenant_id, name, state, city, cnae, headquarters, daily_limit, next_run_at, message_template)
            SELECT tenant_id, @Name, @State, @City, @Cnae, @Headquarters, @DailyLimit, greatest(now(), @FirstRunAt), @MessageTemplate
            FROM configuration WHERE (SELECT count(*) FROM prospecting_campaigns WHERE tenant_id = @TenantId) < 50
            RETURNING id
            """, new { tenant.TenantId, Name = request.Name.Trim(), State = request.State.ToUpperInvariant(),
                City = request.City?.Trim() ?? "", request.Cnae, request.Headquarters, request.DailyLimit,
                FirstRunAt = request.FirstRunAt?.UtcDateTime, MessageTemplate = request.MessageTemplate?.Trim().Replace("\0", "") }, cancellationToken: ct));
        return id == Guid.Empty ? Conflict(new { error = "Configure a integração ou verifique o limite de 50 campanhas." })
            : Ok(new { data = new { id } });
    }

    [HttpPut("campaigns/{id:guid}/state")]
    [RequirePermission("leads.create")]
    public async Task<IActionResult> SetState(Guid id, StateRequest request, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty) return Forbid();
        using var connection = database.CreateConnection();
        var updated = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE prospecting_campaigns SET active = @Active
            WHERE tenant_id = @TenantId AND id = @Id
            """, new { tenant.TenantId, Id = id, request.Active }, cancellationToken: ct));
        return updated == 1 ? NoContent() : NotFound();
    }

    [HttpPost("campaigns/{id:guid}/run")]
    [RequirePermission("leads.create")]
    public async Task<IActionResult> RunNow(Guid id, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty) return Forbid();
        if (!secrets.IsConfigured) return Conflict(new { error = "A criptografia da integração está indisponível." });
        using var connection = database.CreateConnection();
        var updated = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE prospecting_campaigns c SET next_run_at = now()
            WHERE c.tenant_id = @TenantId AND c.id = @Id AND c.active
              AND (last_run_at IS NULL OR last_run_at <= now() - interval '24 hours')
            """, new { tenant.TenantId, Id = id }, cancellationToken: ct));
        return updated == 1 ? Accepted() : Conflict(new { error = "Ative a campanha e respeite o intervalo de 24 horas entre consultas." });
    }

    [HttpPost("review/{cnpj}/decision")]
    [RequirePermission("leads.create")]
    public async Task<IActionResult> Review([RegularExpression(@"^[0-9]{14}$")] string cnpj, ReviewRequest request, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty || tenant.UserId == Guid.Empty) return Forbid();
        if (request.Approve && request.LegalBasis is not ("consentimento" or "legitimo_interesse" or "contrato"))
            return BadRequest(new { error = "Informe a base legal declarada." });

        await using var connection = (Npgsql.NpgsqlConnection)database.CreateConnection();
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock(hashtextextended('lead-import:' || CAST(@TenantId AS text), 0))",
            new { tenant.TenantId }, transaction, cancellationToken: ct));
        var reviewed = await connection.QuerySingleAsync<string?>(new CommandDefinition(
            """
            WITH review AS (
                UPDATE prospecting_review SET reviewed_at = now(), decision = CASE WHEN @Approve THEN 'Aprovada' ELSE 'Descartada' END
                WHERE tenant_id = @TenantId AND cnpj = @Cnpj AND reviewed_at IS NULL
                RETURNING *
            ), existing AS (
                SELECT a.lead_id FROM lead_activities a JOIN review r
                  ON r.tenant_id = a.tenant_id AND a.metadata->>'cnpj' = r.cnpj
                WHERE a.type = 'lead_imported' ORDER BY a.created_at LIMIT 1
            ), added AS (
                INSERT INTO leads (tenant_id, name, company, source, email, phone)
                SELECT tenant_id, name, name, 'Prospecção B2B', contact_email, contact_phone FROM review
                WHERE @Approve AND NOT EXISTS (SELECT 1 FROM existing)
                RETURNING id, tenant_id
            ), activity AS (
                INSERT INTO lead_activities (tenant_id, lead_id, user_id, type, title, description, metadata)
                SELECT a.tenant_id, a.id, @UserId, 'lead_imported', 'Empresa revisada', 'Casa dos Dados',
                    jsonb_build_object('cnpj', r.cnpj, 'declaredLegalBasis', CAST(@LegalBasis AS text), 'campaignId', r.campaign_id)
                FROM added a JOIN review r ON r.tenant_id = a.tenant_id
            ), task AS (
                INSERT INTO crm_tasks (tenant_id, lead_id, assigned_user_id, title, description, due_date)
                SELECT a.tenant_id, a.id, @UserId, 'Validar contato comercial',
                    concat_ws(E'\n\n', 'Confirme um canal corporativo antes de abordar a empresa.',
                        replace(nullif(c.message_template, ''), '{empresa}', r.name)), now()
                FROM added a JOIN review r ON r.tenant_id = a.tenant_id
                JOIN prospecting_campaigns c ON c.id = r.campaign_id AND c.tenant_id = r.tenant_id
                WHERE r.contact_verified_at IS NULL
            )
            SELECT (SELECT decision FROM review)
            """, new { tenant.TenantId, tenant.UserId, Cnpj = cnpj, request.Approve, request.LegalBasis }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return reviewed is not null ? Ok(new { data = new { decision = reviewed } }) : NotFound();
    }

    public sealed record IntegrationRequest([StringLength(256, MinimumLength = 8)] string Key);
    public sealed record CampaignRequest([StringLength(120)] string Name, [RegularExpression(@"^[a-zA-Z]{2}$")] string State,
        [StringLength(120)] string? City, [RegularExpression(@"^[0-9]{7}$")] string Cnae, bool Headquarters,
        [Range(1, 20)] int DailyLimit, DateTimeOffset? FirstRunAt, [StringLength(600)] string? MessageTemplate = null);
    public sealed record StateRequest(bool Active);
    public sealed record ReviewRequest(bool Approve, [StringLength(40)] string? LegalBasis);
    private sealed record CampaignRow(Guid Id, string Name, string State, string City, string Cnae, int DailyLimit, bool Active, DateTime NextRunAt);
    private sealed record RunRow(Guid Id, string Name, DateTime StartedAt, string Status, int Found, int Queued, string? Error);
    private sealed record ReviewRow(string Cnpj, string Name, string City, string State, string Campaign, string Cnae, string? Draft);
}
