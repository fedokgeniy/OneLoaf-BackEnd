using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OneLoaf.CoreApi.Application.Auth;
using OneLoaf.Messaging;
using OneLoaf.Messaging.Contracts;
using OneLoaf.ServiceDefaults;

namespace OneLoaf.IntegrationTests.Infrastructure;

/// <summary>The Core API in-process with test configuration (set with UseSetting, so Program sees it at build time).</summary>
public sealed class CoreApiFactory(IReadOnlyDictionary<string, string?> settings) : WebApplicationFactory<Program>
{
    public const string Environment = "Testing";

    public static readonly JsonSerializerOptions Json = CreateJson();

    /// <summary>Events the API published, as well as sent to the broker: the tests read the one-time links from them.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<IntegrationEvent> Published { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environment);
        builder.UseSetting("Account:MailHost", "mail.test");
        foreach (var (key, value) in settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            var publisher = services.Last(d => d.ServiceType == typeof(IEventPublisher)).ImplementationType!;
            services.AddSingleton(publisher);
            services.AddSingleton<IEventPublisher>(sp =>
                new RecordingPublisher((IEventPublisher)sp.GetRequiredService(publisher), Published));
        });
    }

    /// <summary>Registers a new user with a unique e-mail, confirms the address by the link and returns the credentials.</summary>
    public async Task<TestUser> RegisterAsync(string? displayName = null)
    {
        var user = await RegisterUnconfirmedAsync(displayName);
        using var client = CreateClient();
        using var response = await client.PostAsJsonAsync("/api/v1/auth/confirm-email",
            new ConfirmEmailRequest(LinkFor<EmailConfirmationRequested>(user.Id, e => e.UserId, e => e.Token)), Json);
        response.EnsureSuccessStatusCode();
        return user;
    }

    /// <summary>The value of the latest one-time link the API sent to the user.</summary>
    public string LinkFor<TEvent>(Guid userId, Func<TEvent, Guid> user, Func<TEvent, string> token)
        where TEvent : IntegrationEvent =>
        token(Published.OfType<TEvent>().Last(e => user(e) == userId));

    /// <summary>Registers a new user with a unique e-mail; the address stays unconfirmed.</summary>
    public async Task<TestUser> RegisterUnconfirmedAsync(string? displayName = null)
    {
        var email = $"user-{Guid.NewGuid():N}@example.com";
        const string password = "secret-pass-1";
        using var client = CreateClient();
        using var response = await client.PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest(email, password, displayName ?? "Test baker"), Json);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<RegisterResponse>(Json);
        return new TestUser(body!.UserId, email, password);
    }

    /// <summary>Logs in and returns a client that sends the access token.</summary>
    public async Task<HttpClient> CreateAuthenticatedClientAsync(TestUser user)
    {
        var client = CreateClient();
        using var response = await client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest(user.Email, user.Password), Json);
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>(Json);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.AccessToken);
        return client;
    }

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Extensions.ConfigureJson(options);
        return options;
    }
}

public sealed record TestUser(Guid Id, string Email, string Password);

internal sealed class RecordingPublisher(
    IEventPublisher inner, System.Collections.Concurrent.ConcurrentQueue<IntegrationEvent> published) : IEventPublisher
{
    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        await inner.PublishAsync(integrationEvent, cancellationToken);
        published.Enqueue(integrationEvent);
    }
}
