using Microsoft.Extensions.Hosting;

namespace ShellBridge.Jobs;

/// <summary>Removes expired job directories and (Windows) enforces output caps and the max-runtime backstop while the server is alive.</summary>
public sealed class JobJanitor(JobManager jobs) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCleanup = DateTime.MinValue;
        var nextDeadlineCheck = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                jobs.EnforceOutputCaps();
                if (DateTime.UtcNow >= nextDeadlineCheck)
                {
                    jobs.EnforceAllDeadlines();
                    nextDeadlineCheck = DateTime.UtcNow.AddSeconds(5);
                }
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

            try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); }
            catch (OperationCanceledException) { }
        }
    }
}
