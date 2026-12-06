using SocialAutomation.Infrastructure.Meta;

namespace SocialAutomation.Worker.Workers;

public sealed class WhatsAppTokenWorker(IServiceScopeFactory scopes, ILogger<WhatsAppTokenWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var health = scope.ServiceProvider.GetRequiredService<WhatsAppTokenHealth>();
                if (!health.IsConfigured)
                    return;

                foreach (var account in await health.ListDueAsync(stoppingToken))
                {
                    try
                    {
                        await health.CheckAsync(account.TenantId, account.PhoneId, stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning("Falha na verificação de um token WhatsApp ({ErrorType}).", ex.GetType().Name);
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Falha ao buscar tokens WhatsApp para verificação ({ErrorType}).", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
