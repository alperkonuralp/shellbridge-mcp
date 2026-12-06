using Microsoft.Extensions.Hosting;

namespace ShellBridge.Jobs;

/// <summary>Removes expired job directories and (Windows) enforces max runtimes while the server is alive.</summary>
public sealed class JobJanitor(JobManager jobs) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCleanup = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                jobs.EnforceAllDeadlines();
                if (DateTime.UtcNow >= nextCleanup)
                {
                    jobs.CleanupExpired();
                    nextCleanup = DateTime.UtcNow.AddHours(1);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"shellbridge: janitor error: {ex.Message}");
            }

            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) { }
        }
    }
}
