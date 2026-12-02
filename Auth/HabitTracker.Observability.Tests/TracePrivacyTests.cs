using System.Diagnostics;
using HabitTracker.Observability;

public class TracePrivacyTests
{
    [Fact]
    public void ErrorStatusDescriptionDoesNotExposeMessages()
    {
        using var activity = new Activity("consumer").Start();
        activity.SetStatus(ActivityStatusCode.Error, "SECRET_MARKER");
        new SafeTraceProcessor().OnEnd(activity);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.DoesNotContain("SECRET_MARKER", activity.StatusDescription ?? "");
    }
}
