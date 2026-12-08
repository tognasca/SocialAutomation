using Dapper;
using SocialAutomation.Domain.Enums;
using SocialAutomation.Domain.Interfaces.Repositories;
using SocialAutomation.Domain.Interfaces.Services;
using SocialAutomation.Infrastructure.Database;

namespace SocialAutomation.Worker.Workers;

public sealed class InstagramReplyWorker(
    IServiceScopeFactory scopeFactory, DbConnectionFactory database, ILogger<InstagramReplyWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await DispatchAsync(stoppingToken))
                    continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Falha no processamento da fila de respostas Instagram ({ErrorType}).", ex.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    private async Task<bool> DispatchAsync(CancellationToken ct)
    {
        using var db = database.CreateConnection();
        await db.ExecuteAsync(new CommandDefinition("""
            WITH settled AS (
                UPDATE instagram_reply_outbox
                SET completed_at = now()
                WHERE completed_at IS NULL AND
                  ((claimed_at IS NULL AND expires_at <= now()) OR claimed_at < now() - interval '10 minutes')
                RETURNING reply_id, claimed_at
            )
            UPDATE messages m SET status = CASE WHEN settled.claimed_at IS NULL THEN 'Cancelled' ELSE 'Uncertain' END
            FROM settled WHERE m.id = settled.reply_id
            """, cancellationToken: ct));

        using var scope = scopeFactory.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IInstagramAccountRepository>();
        var instagram = scope.ServiceProvider.GetRequiredService<IInstagramClient>();
        var job = await db.QuerySingleOrDefaultAsync<ReplyJob>(new CommandDefinition("""
            WITH next AS (
                SELECT o.inbound_id FROM instagram_reply_outbox o
                WHERE o.claimed_at IS NULL AND o.completed_at IS NULL AND o.expires_at > now()
                ORDER BY o.expires_at, o.inbound_id LIMIT 1 FOR UPDATE SKIP LOCKED
            ), claimed AS (
                UPDATE instagram_reply_outbox o SET claimed_at = now()
                FROM next WHERE o.inbound_id = next.inbound_id RETURNING o.*
            )
            SELECT o.reply_id AS ReplyId, o.account_id AS AccountId, m.tenant_id AS TenantId,
                   o.recipient_id AS RecipientId, o.expires_at AS ExpiresAt, m.content,
                   COALESCE(upper(c.mode) = 'IA_ATIVA' AND c.instagram_account_id = o.account_id, false) AS AutomationEnabled
            FROM claimed o
            JOIN messages m ON m.id = o.reply_id
            JOIN conversations c ON c.id = m.conversation_id AND c.tenant_id = m.tenant_id
            """, cancellationToken: ct));
        if (job is null)
            return false;

        var account = await accounts.GetByIdAsync(job.AccountId, job.TenantId, ct);
        string? messageId = null;
        var status = "Cancelled";
        if (job.AutomationEnabled && account?.Status == InstagramAccountStatus.Active && job.ExpiresAt > DateTime.UtcNow)
        {
            // A timeout, process crash or missing Meta message ID leaves an ambiguous send.
            // Never resend a claimed job automatically.
            var result = await instagram.SendTextMessageAsync(account.PageId, account.AccessToken, job.RecipientId, job.Content, ct);
            messageId = result?.MessageId;
            status = string.IsNullOrWhiteSpace(messageId) ? "Uncertain" : "Sent";
        }

        await db.ExecuteAsync(new CommandDefinition("""
            WITH settled AS (
                UPDATE instagram_reply_outbox SET completed_at = now()
                WHERE reply_id = @ReplyId AND completed_at IS NULL RETURNING reply_id
            )
            UPDATE messages m SET status = @status, instagram_message_id = @messageId
            FROM settled WHERE m.id = settled.reply_id AND m.tenant_id = @TenantId
            """, new { job.ReplyId, job.TenantId, status, messageId }, cancellationToken: ct));
        return true;
    }

    private sealed record ReplyJob(Guid ReplyId, Guid AccountId, Guid TenantId, string RecipientId,
        DateTime ExpiresAt, string Content, bool AutomationEnabled);
}
