using HabitTracker.Worker.Data;

namespace HabitTracker.Worker.Services;

// Запускаем до шины и издателя, чтобы обработка данных началась только после создания индексов.
public sealed class WorkerIndexStartup(MongoIndexInitializer indexes) : IHostedService
{
    public Task StartAsync(CancellationToken ct) => indexes.InitializeAsync(ct);
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
