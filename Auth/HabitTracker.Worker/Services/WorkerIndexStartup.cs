using HabitTracker.Worker.Data;

namespace HabitTracker.Worker.Services;

// Индексы должны быть готовы до запуска шины и издателя.
public sealed class WorkerIndexStartup(MongoIndexInitializer indexes) : IHostedService
{
    public Task StartAsync(CancellationToken ct) => indexes.InitializeAsync(ct);
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
