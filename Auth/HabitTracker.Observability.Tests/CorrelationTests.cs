using HabitTracker.Observability;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Serilog;
using System.Text.Json;

public class CorrelationTests
{
    [Theory]
    [InlineData("4cef6512-b773-4476-922e-b919c4de0486")]
    [InlineData("bad")]
    [InlineData(null)]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task ResponseAndScopeUseOneValidId(string? header)
    {
        var http = new DefaultHttpContext();
        if (header != null) http.Request.Headers["X-Correlation-ID"] = header;
        string? during = null;
        var middleware = new CorrelationMiddleware(ctx => { during = CorrelationMiddleware.GetOrCreate(ctx).ToString(); return Task.CompletedTask; }, NullLogger<CorrelationMiddleware>.Instance);
        await middleware.InvokeAsync(http);
        var actual = http.Response.Headers["X-Correlation-ID"].ToString();
        Assert.True(Guid.TryParse(actual, out var id)); Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(actual, during);
        if (Guid.TryParse(header, out var expected) && expected != Guid.Empty) Assert.Equal(expected, id);
    }
    [Fact]
    public void MultipleHeadersAreRejected()
    {
        var http = new DefaultHttpContext(); var one = Guid.NewGuid();
        http.Request.Headers["X-Correlation-ID"] = new StringValues(new[] { one.ToString(), Guid.NewGuid().ToString() });
        Assert.NotEqual(one, CorrelationMiddleware.GetOrCreate(http));
    }
    [Fact]
    public void JsonOmitsSecretsFromPropertiesAndExceptions()
    {
        var output = new StringWriter();
        using (var log = new LoggerConfiguration().WriteTo.Sink(new TestSink(output)).CreateLogger())
            log.ForContext("Authorization", "SECRET_MARKER").ForContext("correlationId", Guid.NewGuid()).Error(new Exception("SECRET_MARKER"), "Failed {Password}", "SECRET_MARKER");
        Assert.DoesNotContain("SECRET_MARKER", output.ToString());
        using var json = JsonDocument.Parse(output.ToString());
        Assert.Equal("Error", json.RootElement.GetProperty("level").GetString());
    }
}

file sealed class TestSink(TextWriter output) : Serilog.Core.ILogEventSink { public void Emit(Serilog.Events.LogEvent evt) => new SafeJsonFormatter().Format(evt, output); }
