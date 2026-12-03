using HabitTracker.Worker.Data;
using HabitTracker.Worker.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace HabitTracker.Worker.Tests;

public sealed class PendingJobsMetricsTests
{
    [Fact]
    public async Task FailedCountDoesNotPreventTheNextSample()
    {
        var counter = new TestCounter { Fail = true };
        using var sampler = new PendingJobsMetricsService(counter, new BootstrapReadiness(),
            TimeProvider.System, NullLogger<PendingJobsMetricsService>.Instance);
        await sampler.SampleAsync(CancellationToken.None);
        counter.Fail = false;
        await sampler.SampleAsync(CancellationToken.None);
        Assert.Equal(2, counter.Calls);
    }

    [Fact]
    public async Task CountThatIgnoresCancellationHasBoundedWait()
    {
        var counter = new TestCounter { Hang = true };
        using var sampler = new PendingJobsMetricsService(counter, new BootstrapReadiness(),
            TimeProvider.System, NullLogger<PendingJobsMetricsService>.Instance);
        await sampler.SampleAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(counter.Token.IsCancellationRequested);
        counter.Completion.SetResult(0);
    }

    private sealed class TestCounter : IPendingJobCounter
    {
        public bool Fail { get; set; }
        public bool Hang { get; set; }
        public int Calls { get; private set; }
        public CancellationToken Token { get; private set; }
        public TaskCompletionSource<long> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<long> CountPendingAsync(CancellationToken ct)
        {
            Calls++;
            Token = ct;
            if (Fail) throw new InvalidOperationException("count failed");
            return Hang ? Completion.Task : Task.FromResult(4L);
        }
    }
}
