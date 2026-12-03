using Dapper;
using Microsoft.Extensions.Logging;
using Npgsql;
using SocialAutomation.Infrastructure.Database;

namespace SocialAutomation.Infrastructure.Prospecting;

public sealed class ProspectingJob(DbConnectionFactory database, CasaDosDados provider,
    ProspectingSecrets secrets, ILogger<ProspectingJob> logger)
{
    public async Task RunNext(CancellationToken ct)
    {
        if (!secrets.IsConfigured) return;
        await using var connection = (NpgsqlConnection)database.CreateConnection();
        var campaign = await connection.QuerySingleOrDefaultAsync<CampaignRun>(new CommandDefinition(
            """
            WITH interrupted AS (
                UPDATE prospecting_runs SET status = 'Erro', error = 'Execução interrompida.'
                WHERE status = 'Processando' AND started_at < now() - interval '10 minutes'
            ), candidate AS (
                SELECT c.id
                FROM prospecting_campaigns c
                JOIN prospecting_integrations i USING (tenant_id)
                WHERE c.active AND c.next_run_at <= now()
                ORDER BY c.next_run_at, c.id LIMIT 1
                FOR UPDATE OF c SKIP LOCKED
            ), claimed AS (
                UPDATE prospecting_campaigns c SET last_run_at = now(), next_run_at = now() + interval '24 hours'
                FROM candidate WHERE candidate.id = c.id RETURNING c.*
            ), run AS (
                INSERT INTO prospecting_runs (tenant_id, campaign_id)
                SELECT tenant_id, id FROM claimed RETURNING id, campaign_id
            )
            SELECT c.id, c.tenant_id AS TenantId, c.state, c.city, c.cnae, c.headquarters,
                   c.daily_limit AS DailyLimit, c.page, run.id AS RunId, i.protected_key AS ProtectedKey
            FROM claimed c JOIN run ON run.campaign_id = c.id JOIN prospecting_integrations i USING (tenant_id)
            """, cancellationToken: ct));
        if (campaign is null) return;

        try
        {
            var result = await provider.Search(campaign, secrets.Unprotect(campaign.TenantId, campaign.ProtectedKey), ct);
            if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var queued = 0;
            foreach (var company in result.Companies)
            {
                queued += await connection.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO prospecting_review (tenant_id, campaign_id, cnpj, name, city, state)
                    SELECT @TenantId, @Id, @Cnpj, @Name, @City, @State
                    WHERE NOT EXISTS (
                        SELECT 1 FROM lead_activities
                        WHERE tenant_id = @TenantId AND type = 'lead_imported' AND metadata->>'cnpj' = @Cnpj
                    )
                    ON CONFLICT (tenant_id, cnpj) DO NOTHING
                    """, new { campaign.TenantId, campaign.Id, company.Cnpj, company.Name, company.City, company.State },
                    transaction, cancellationToken: ct));
            }

            var nextPage = result.Found == 0 || (long)campaign.Page * campaign.DailyLimit >= result.Total
                ? 1 : campaign.Page + 1;
            await connection.ExecuteAsync(new CommandDefinition(
                """
                UPDATE prospecting_runs SET status = 'Concluído', found = @Found, queued = @Queued WHERE id = @RunId;
                UPDATE prospecting_campaigns SET page = @NextPage WHERE id = @Id AND tenant_id = @TenantId;
                """, new { campaign.RunId, campaign.Id, campaign.TenantId, result.Found, Queued = queued, NextPage = nextPage },
                transaction, cancellationToken: ct));
            await transaction.CommitAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var error = ex is HttpRequestException { StatusCode: { } status }
                ? $"Consulta recusada pelo provedor (HTTP {(int)status})." : "Falha na consulta ou no processamento.";
            logger.LogWarning("Falha na execução de prospecção {RunId}: {ErrorType}", campaign.RunId, ex.GetType().Name);
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE prospecting_runs SET status = 'Erro', error = @Error WHERE id = @RunId",
                new { campaign.RunId, Error = error }, cancellationToken: ct));
        }
    }
}
