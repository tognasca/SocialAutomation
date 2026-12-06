using Dapper;
using SocialAutomation.Infrastructure.Database;

namespace SocialAutomation.Worker.Workers;

public sealed class WhatsAppRetentionWorker(DbConnectionFactory database, ILogger<WhatsAppRetentionWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            try
            {
                using var db = database.CreateConnection();
                await db.ExecuteAsync(new CommandDefinition("""
                    DELETE FROM meta_whatsapp_messages WHERE created_at < now() - interval '30 days';
                    DELETE FROM meta_whatsapp_conversations WHERE last_activity_at < now() - interval '30 days';
                    DELETE FROM meta_whatsapp_events WHERE received_at < now() - interval '90 days';
                    DELETE FROM meta_whatsapp_signup_sessions WHERE expires_at <= now();
                    """, cancellationToken: stoppingToken));
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Falha na limpeza de registros WhatsApp ({ErrorType}).", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
