using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using SocialAutomation.Api.Filters;
using SocialAutomation.Application.Common.Interfaces;
using SocialAutomation.Infrastructure.Database;

namespace SocialAutomation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/prospecting/sales")]
public sealed class ProspectingSalesController(DbConnectionFactory database, ITenantContext tenant) : ControllerBase
{
    [HttpGet]
    [RequirePermission("leads.read")]
    public async Task<IActionResult> Overview([FromQuery] Guid? campaignId, [FromQuery, Range(1, 10000)] int page = 1,
        CancellationToken ct = default)
    {
        if (tenant.TenantId == Guid.Empty) return Forbid();
        using var connection = database.CreateConnection();
        using var result = await connection.QueryMultipleAsync(new CommandDefinition(
            """
            SELECT r.cnpj AS "cnpj", r.name AS "name", r.city AS "city", r.state AS "state", c.id AS "campaignId", c.name AS "campaign",
                   r.decision AS "decision", r.commercial_status AS "status", r.contact_attempts AS "attempts",
                   r.contact_website AS "website", r.contact_email AS "email", r.contact_phone AS "phone",
                   r.contact_source AS "source", r.contact_verified_at AS "verifiedAt",
                   d.email AS "suggestedEmail", d.phone AS "suggestedPhone", d.origin AS "suggestedSource",
                   coalesce(r.seller_draft, replace(c.message_template, '{empresa}', r.name)) AS "draft",
                   (50 + CASE WHEN c.city <> '' THEN 20 ELSE 0 END
                       + CASE WHEN r.contact_verified_at IS NOT NULL THEN 30
                              WHEN coalesce(d.email, d.phone) IS NOT NULL THEN 15 ELSE 0 END) AS "score",
                   (CASE WHEN f.status = 'Pendente' THEN f.due_date END) AS "nextFollowUpAt"
            FROM prospecting_review r JOIN prospecting_campaigns c ON c.id = r.campaign_id AND c.tenant_id = r.tenant_id
            LEFT JOIN company_prospects d ON d.tenant_id = r.tenant_id AND d.cnpj = r.cnpj
            LEFT JOIN crm_tasks f ON f.id = r.follow_up_task_id AND f.tenant_id = r.tenant_id
            WHERE r.tenant_id = @TenantId AND (@CampaignId IS NULL OR c.id = @CampaignId)
              AND r.decision IS DISTINCT FROM 'Descartada'
              AND r.commercial_status NOT IN ('sold', 'refused', 'opt_out')
            ORDER BY coalesce(f.status = 'Pendente' AND f.due_date <= now(), false) DESC,
                     "score" DESC, r.created_at, r.cnpj
            LIMIT 26 OFFSET @Offset;

            SELECT c.id AS "id", c.name AS "name",
                   coalesce((SELECT sum(found) FROM prospecting_runs p WHERE p.tenant_id = c.tenant_id
                     AND p.campaign_id = c.id AND p.status = 'Concluído'), 0) AS "returned",
                   count(r.cnpj) AS "discovered",
                   count(r.contact_verified_at) AS "verified",
                   count(r.first_contact_at) AS "contacted",
                   count(r.replied_at) AS "replied",
                   count(r.meeting_at) AS "meetings",
                   count(r.sold_at) AS "sales"
            FROM prospecting_campaigns c LEFT JOIN prospecting_review r ON r.tenant_id = c.tenant_id AND r.campaign_id = c.id
            WHERE c.tenant_id = @TenantId GROUP BY c.id ORDER BY c.name, c.id
            """, new { tenant.TenantId, CampaignId = campaignId, Offset = (page - 1) * 25 }, cancellationToken: ct));
        var rows = (await result.ReadAsync()).AsList();
        return Ok(new { data = new { items = rows.Take(25), hasMore = rows.Count > 25, campaigns = await result.ReadAsync() } });
    }

    [HttpPut("{cnpj}/contact")]
    [RequirePermission("leads.update")]
    public async Task<IActionResult> VerifyContact([RegularExpression(@"^[0-9]{14}$")] string cnpj, ContactRequest request,
        CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty || tenant.UserId == Guid.Empty) return Forbid();
        var website = Clean(request.Website);
        var email = Clean(request.Email)?.ToLowerInvariant();
        var rawPhone = Clean(request.Phone);
        var phone = rawPhone is null ? null : new string(rawPhone.Where(char.IsAsciiDigit).ToArray());
        var source = Clean(request.Source);
        if ((website is not null && (!Uri.TryCreate(website, UriKind.Absolute, out var url) ||
            url.Scheme is not ("https" or "http") || url.UserInfo.Length > 0)) ||
            (email is not null && (!MailAddress.TryCreate(email, out var address) || address.Address != email)) ||
            (rawPhone is not null && (phone!.Length is < 8 or > 15 || rawPhone.Any(c => !char.IsAsciiDigit(c) && !"+ ().-".Contains(c)))) ||
            (email is null && phone is null && website is null) || source is null ||
            new[] { website, email, rawPhone, source }.Any(value => value?.Contains(char.MinValue) == true))
            return BadRequest(new { error = "Informe um canal válido e a fonte que você usou para conferi-lo." });

        await using var connection = (NpgsqlConnection)database.CreateConnection();
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            WITH verified AS (
                UPDATE prospecting_review
                SET contact_website = @Website, contact_email = @Email, contact_phone = @Phone,
                    contact_source = @Source, contact_verified_at = now(), contact_verified_by = @UserId
                WHERE tenant_id = @TenantId AND cnpj = @Cnpj AND decision IS DISTINCT FROM 'Descartada'
                RETURNING cnpj, decision
            ), linked AS (
                SELECT a.lead_id FROM lead_activities a JOIN verified v ON a.metadata->>'cnpj' = v.cnpj
                WHERE a.tenant_id = @TenantId AND a.type = 'lead_imported' AND v.decision = 'Aprovada'
                ORDER BY a.created_at LIMIT 1
            ), synced AS (
                UPDATE leads SET email = coalesce(nullif(email, ''), @Email), phone = coalesce(nullif(phone, ''), @Phone),
                    updated_at = now() WHERE tenant_id = @TenantId AND id IN (SELECT lead_id FROM linked)
            )
            SELECT count(*)::integer FROM verified
            """, new { tenant.TenantId, tenant.UserId, Cnpj = cnpj, Website = website, Email = email, Phone = phone, Source = source },
            tx, cancellationToken: ct));
        if (count == 0) return NotFound();
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE crm_tasks SET status = 'Concluida', completed_at = now(), updated_at = now()
            WHERE tenant_id = @TenantId AND status = 'Pendente' AND title = 'Validar contato comercial'
              AND starts_with(description, 'Confirme um canal corporativo antes de abordar a empresa.')
              AND lead_id = (
                  SELECT a.lead_id FROM lead_activities a
                  JOIN prospecting_review r ON r.tenant_id = a.tenant_id AND r.cnpj = @Cnpj AND r.decision = 'Aprovada'
                  WHERE a.tenant_id = @TenantId AND a.type = 'lead_imported' AND a.metadata->>'cnpj' = @Cnpj
                  ORDER BY a.created_at LIMIT 1
              )
            """, new { tenant.TenantId, Cnpj = cnpj }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return NoContent();
    }

    [HttpPut("{cnpj}/draft")]
    [RequirePermission("leads.update")]
    public async Task<IActionResult> SaveDraft([RegularExpression(@"^[0-9]{14}$")] string cnpj, DraftRequest request, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty) return Forbid();
        var draft = Clean(request.Text);
        if (draft?.Contains(char.MinValue) == true) return BadRequest();
        using var connection = database.CreateConnection();
        var count = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE prospecting_review SET seller_draft = @Draft
            WHERE tenant_id = @TenantId AND cnpj = @Cnpj AND decision IS DISTINCT FROM 'Descartada'
            """, new { tenant.TenantId, Cnpj = cnpj, Draft = draft }, cancellationToken: ct));
        return count == 1 ? NoContent() : NotFound();
    }

    [HttpPost("{cnpj}/event")]
    [RequirePermission("leads.update")]
    public async Task<IActionResult> RegisterEvent([RegularExpression(@"^[0-9]{14}$")] string cnpj,
        SalesEventRequest request, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty || tenant.UserId == Guid.Empty) return Forbid();
        var title = request.Event switch
        {
            "contacted" => "Abordagem comercial registrada",
            "replied" => "Resposta comercial recebida",
            "meeting" => "Reunião comercial marcada",
            "sold" => "Venda registrada",
            "refused" => "Prospecção recusada",
            "opt_out" => "Descadastramento registrado",
            _ => null
        };
        var notes = Clean(request.Notes);
        if (title is null || notes?.Contains(char.MinValue) == true) return BadRequest();

        await using var connection = (NpgsqlConnection)database.CreateConnection();
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        var parameters = new { tenant.TenantId, tenant.UserId, Cnpj = cnpj, request.Event, Title = title, Notes = notes };
        var current = await connection.QuerySingleOrDefaultAsync<CurrentState>(new CommandDefinition(
            """
            SELECT r.commercial_status AS Status, r.contact_attempts AS Attempts, r.contact_verified_at IS NOT NULL AS Verified,
                   r.follow_up_task_id AS TaskId, a.lead_id AS LeadId
            FROM prospecting_review r LEFT JOIN LATERAL (
                SELECT lead_id FROM lead_activities WHERE tenant_id = r.tenant_id AND type = 'lead_imported'
                    AND metadata->>'cnpj' = r.cnpj ORDER BY created_at LIMIT 1
            ) a ON true
            WHERE r.tenant_id = @TenantId AND r.cnpj = @Cnpj AND r.decision = 'Aprovada'
            FOR UPDATE OF r
            """, parameters, tx, cancellationToken: ct));
        if (current is null) return NotFound();
        if (current.LeadId is not Guid leadId) return Conflict(new { error = "O lead aprovado não está mais no CRM." });
        var contact = request.Event == "contacted";
        var allowed = request.Event switch
        {
            "contacted" => current.Verified && current.Status is ("pending" or "contacted") && current.Attempts < 3 && current.Attempts == request.ExpectedAttempts,
            "replied" => current.Status == "contacted",
            "meeting" => current.Status is "contacted" or "replied",
            "sold" => current.Status is "contacted" or "replied" or "meeting",
            "refused" or "opt_out" => current.Status is not ("sold" or "refused" or "opt_out"),
            _ => false
        };
        if (!allowed) return Conflict(new { error = "Etapa indisponível. Confira a verificação do contato, a etapa atual e o limite de três abordagens." });

        if (current.TaskId is Guid previous)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                """
                UPDATE crm_tasks SET status = CASE WHEN @Contact THEN 'Concluida' ELSE 'Cancelada' END,
                    completed_at = CASE WHEN @Contact THEN now() ELSE completed_at END, updated_at = now()
                WHERE tenant_id = @TenantId AND id = @Previous AND status = 'Pendente'
                """, new { tenant.TenantId, Previous = previous, Contact = contact }, tx, cancellationToken: ct));
        }

        Guid? taskId = null;
        if (contact && current.Attempts < 2)
        {
            taskId = await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
                """
                INSERT INTO crm_tasks (tenant_id, lead_id, assigned_user_id, title, description, due_date)
                VALUES (@TenantId, @LeadId, @UserId, 'Follow-up de prospecção',
                    'Verifique respostas e confirme o próximo contato antes de abordar novamente.', now() + interval '2 days')
                RETURNING id
                """, new { tenant.TenantId, tenant.UserId, LeadId = leadId }, tx, cancellationToken: ct));
        }

        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE prospecting_review SET commercial_status = @Event, follow_up_task_id = @TaskId,
                contact_attempts = contact_attempts + CASE WHEN @Contact THEN 1 ELSE 0 END,
                first_contact_at = CASE WHEN @Contact THEN coalesce(first_contact_at, now()) ELSE first_contact_at END,
                replied_at = CASE WHEN @Event = 'replied' THEN now() ELSE replied_at END,
                meeting_at = CASE WHEN @Event = 'meeting' THEN now() ELSE meeting_at END,
                sold_at = CASE WHEN @Event = 'sold' THEN now() ELSE sold_at END
            WHERE tenant_id = @TenantId AND cnpj = @Cnpj;

            INSERT INTO lead_activities (tenant_id, lead_id, user_id, type, title, description, metadata)
            VALUES (@TenantId, @LeadId, @UserId, 'prospecting_sales_event', @Title, @Notes,
                jsonb_build_object('cnpj', CAST(@Cnpj AS text), 'event', CAST(@Event AS text)));
            """, new { tenant.TenantId, tenant.UserId, Cnpj = cnpj, request.Event, TaskId = taskId, Contact = contact,
                LeadId = leadId, Title = title, Notes = notes }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Ok(new { data = new { status = request.Event, taskId } });
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public sealed record ContactRequest([StringLength(500)] string? Website, [StringLength(255)] string? Email,
        [StringLength(30)] string? Phone, [StringLength(500)] string Source);
    public sealed record DraftRequest([StringLength(1000)] string? Text);
    public sealed record SalesEventRequest([StringLength(20)] string Event, [StringLength(1000)] string? Notes, [Range(0, 3)] int? ExpectedAttempts = null);
    private sealed record CurrentState(string Status, int Attempts, bool Verified, Guid? TaskId, Guid? LeadId);
}
