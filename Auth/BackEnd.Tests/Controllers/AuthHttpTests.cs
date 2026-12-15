using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using BackEnd.Controllers;
using BackEnd.Data;
using BackEnd.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
using Moq;

namespace BackEnd.Tests.Controllers;

public sealed class AuthHttpTests
{
    public static IEnumerable<object[]> InvalidRequests()
    {
        foreach (var route in new[] { "register", "login" })
        {
            yield return [route, new Dictionary<string, string?>()];
            foreach (var field in new[] { "email", "password" })
            {
                foreach (var value in new string?[] { null, "", "   " })
                    yield return [route, Request(field, value)];
            }
            yield return [route, Request("email", "invalid-address")];
            yield return [route, Request("email", new string('a', 243) + "@example.com")];
            yield return [route, Request("password", new string('a', 73))];
            yield return [route, Request("password", new string('я', 37))];
        }
        foreach (var value in new string?[] { null, "", "   ", new string('a', 101) })
            yield return ["register", Request("nickName", value)];
        var missingNickname = Request();
        missingNickname.Remove("nickName");
        yield return ["register", missingNickname];
    }

    private static Dictionary<string, string?> Request(string? field = null, string? value = null)
    {
        var request = new Dictionary<string, string?>
        {
            ["nickName"] = "Test",
            ["email"] = "auth@example.test",
            ["password"] = "test-password"
        };
        if (field is not null) request[field] = value;
        return request;
    }

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task InvalidInputReturns400BeforeAccessingRepository(string route, Dictionary<string, string?> request)
    {
        using var app = new AuthApplication();
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/" + route, request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        app.Users.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("яяяяяяяяяяяяяяяяяяяяяяяяяяяяяяяяяяяя")]
    [InlineData(" password with spaces ")]
    public async Task ValidPasswordIsSavedWithoutTrimmingAndCanLogIn(string password)
    {
        using var app = new AuthApplication();
        User? saved = null;
        app.Users.Setup(x => x.CreateAsync(It.IsAny<User>())).Callback<User>(user =>
        {
            user.Id = ObjectId.GenerateNewId().ToString();
            saved = user;
        }).Returns(Task.CompletedTask);
        app.Users.Setup(x => x.GetByEmailAsync("auth@example.test")).ReturnsAsync(() => saved);
        app.Users.Setup(x => x.UpdateAsync(It.IsAny<User>())).Returns(Task.CompletedTask);
        using var client = app.CreateClient();
        using var registration = await client.PostAsJsonAsync("/api/auth/register", Request("password", password));
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        Assert.NotNull(saved);
        Assert.NotEqual(password, saved.PasswordHash);
        Assert.True(BCrypt.Net.BCrypt.Verify(password, saved.PasswordHash));
        using var login = await client.PostAsJsonAsync("/api/auth/login", Request("password", password));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task ConcurrentRegistrationReturnsOne201AndOne400()
    {
        using var app = new AuthApplication();
        var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var writes = 0;
        app.Users.Setup(x => x.GetByEmailAsync("auth@example.test")).Returns(async () =>
        {
            if (Interlocked.Increment(ref reads) == 2) bothRead.SetResult();
            await bothRead.Task.WaitAsync(TimeSpan.FromSeconds(15));
            return (User?)null;
        });
        app.Users.Setup(x => x.CreateAsync(It.IsAny<User>())).Returns(() =>
            Interlocked.Increment(ref writes) == 1 ? Task.CompletedTask
                : Task.FromException(WriteException(ServerErrorCategory.DuplicateKey, 11000)));
        using var client = app.CreateClient();
        var responses = await Task.WhenAll(
            client.PostAsJsonAsync("/api/auth/register", Request()),
            client.PostAsJsonAsync("/api/auth/register", Request()));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
            var duplicate = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.BadRequest);
            Assert.Contains("Пользователь с таким email уже существует",
                (await duplicate.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["message"]);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }

    [Fact]
    public async Task OtherDatabaseWriteErrorsAreNotReportedAsDuplicateEmail()
    {
        using var app = new AuthApplication();
        app.Users.Setup(x => x.GetByEmailAsync(It.IsAny<string>())).ReturnsAsync((User?)null);
        app.Users.Setup(x => x.CreateAsync(It.IsAny<User>()))
            .ThrowsAsync(WriteException(ServerErrorCategory.Uncategorized, 121));
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/register", Request());
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    private static MongoWriteException WriteException(ServerErrorCategory category, int code)
    {
        // Драйвер возвращает WriteError в исключениях, но его конструктор закрыт; для имитации ошибки используем рефлексию.
        var error = (WriteError)Activator.CreateInstance(typeof(WriteError),
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            [category, code, "Test write failure", new BsonDocument()], null)!;
        var connection = new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017)));
        return new MongoWriteException(connection, error, null, null);
    }

    private sealed class AuthApplication : WebApplicationFactory<AuthController>
    {
        public Mock<IUserRepository> Users { get; } = new(MockBehavior.Strict);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JwtSettings:Secret"] = "auth-http-tests-private-key-12345678901234567890",
                ["RabbitMq:Host"] = ""
            }));
            builder.ConfigureServices(services =>
            {
                // Проверяем MVC и обработку HTTP с подставным репозиторием; фоновые сервисы не должны обращаться к БД и брокеру.
                services.RemoveAll<IHostedService>();
                services.RemoveAll<IUserRepository>();
                services.AddSingleton(Users.Object);
            });
        }
    }
}
