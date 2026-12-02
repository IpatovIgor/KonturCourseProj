using HabitTracker.Messaging;
using HabitTracker.Observability;

namespace BackEnd.Services;

public sealed class RequestEventContext(IHttpContextAccessor accessor)
{
    public EventContext Capture() => EventContext.Capture(accessor.HttpContext is { } http
        ? CorrelationMiddleware.GetOrCreate(http) : Guid.NewGuid());
}
