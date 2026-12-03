using SocialAutomation.Infrastructure.Prospecting;

namespace SocialAutomation.Worker.Workers;

public sealed class ProspectingWorker(ProspectingJob job, ILogger<ProspectingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await job.RunNext(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Worker de prospecção temporariamente indisponível: {Type}", ex.GetType().Name);
            }
        }
    }
}
