using HabitTracker.Contracts;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace HabitTracker.Messaging;

/// <summary>Единая область корреляции для обработки сообщения, включая асинхронную работу репозитория.</summary>
public sealed class CorrelationConsumeFilter<T>(ILogger<CorrelationConsumeFilter<T>> logger) : IFilter<ConsumeContext<T>>
    where T : class
{
    public async Task Send(ConsumeContext<T> context, IPipe<ConsumeContext<T>> next)
    {
        var correlationId = context.Message is IVersionedEvent message && message.CorrelationId != Guid.Empty
            ? message.CorrelationId
            : context.CorrelationId is { } id && id != Guid.Empty ? id : Guid.NewGuid();
        using var scope = logger.BeginScope(new Dictionary<string, object?> { ["correlationId"] = correlationId });
        await next.Send(context);
    }

    public void Probe(ProbeContext context) => context.CreateFilterScope("correlation");
}
