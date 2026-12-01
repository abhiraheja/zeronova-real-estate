using System.Net;
using System.Text.Json;
using GraphQLException = HotChocolate.GraphQLException;
using HotChocolate.Execution;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using ZeroNova_Packages.MediatR.Interfaces;
using ZeroNovaRealEstate.Api.Installers;
using ZeroNovaRealEstate.Application.Features.Enquiries;
using ZeroNovaRealEstate.Models.Configuration;
using ZeroNovaRealEstate.Models.Enquiries;

namespace ZeroNovaRealEstate.Tests;

/// <summary>
/// PS-5.8: the share page's anonymous "Enquire" is limited per client address (on top of its per-link limit), off unless
/// <c>PublicWriteLimits:Enabled</c>; over the limit it answers 429 with <c>RATE_LIMITED</c>.
/// </summary>
public sealed class PublicWriteLimitTests
{
    private static PublicWriteLimiter Limiter(bool enabled = true, int perMinute = 2, int perDay = 50) =>
        new(new PublicWriteLimitOptions { Enabled = enabled, PerMinute = perMinute, PerDay = perDay }, NullLogger<PublicWriteLimiter>.Instance);

    /// <summary>A response that keeps its "on starting" callbacks, so a test can start it.</summary>
    private sealed class StartableResponse : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> callbacks = [];

        public override void OnStarting(Func<object, Task> callback, object state) => callbacks.Add((callback, state));

        public async Task StartAsync()
        {
            foreach (var (callback, state) in callbacks)
                await callback(state);
        }
    }

    private static (DefaultHttpContext Http, StartableResponse Response) Request(string? cf = null, string? forwarded = null, string? peer = "10.8.0.5")
    {
        var http = new DefaultHttpContext();
        var response = new StartableResponse();
        http.Features.Set<IHttpResponseFeature>(response);
        if (cf is not null)
            http.Request.Headers["CF-Connecting-IP"] = cf;
        if (forwarded is not null)
            http.Request.Headers["X-Forwarded-For"] = forwarded;
        if (peer is not null)
            http.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        return (http, response);
    }

    [Fact]
    public void Off_by_default_in_code_and_in_appsettings_on_in_development()
    {
        Assert.False(new PublicWriteLimitOptions().Enabled);
        Assert.Equal((10, 50), (new PublicWriteLimitOptions().PerMinute, new PublicWriteLimitOptions().PerDay));
        var limiter = Limiter(enabled: false);
        Assert.False(limiter.Enabled);
        for (var i = 0; i < 100; i++)
            limiter.Check(Request(cf: "203.0.113.7").Http);   // never refused

        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "ZeroNovaRealEstate.Api", "Program.cs"))) dir = Path.GetDirectoryName(dir)!;
        bool EnabledIn(string file) => JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "ZeroNovaRealEstate.Api", file)))
            .RootElement.GetProperty("PublicWriteLimits").GetProperty("Enabled").GetBoolean();
        Assert.False(EnabledIn("appsettings.json"));
        Assert.True(EnabledIn("appsettings.Development.json"));
        Assert.Contains("builder.Services.AddPublicWriteLimits(builder.Configuration);", File.ReadAllText(Path.Combine(dir, "ZeroNovaRealEstate.Api", "Program.cs")));
    }

    [Fact]
    public async Task Over_the_limit_the_answer_is_429_with_retry_after_and_RATE_LIMITED()
    {
        var limiter = Limiter(perMinute: 2);
        limiter.Check(Request(cf: "203.0.113.7").Http);
        limiter.Check(Request(cf: "203.0.113.7").Http);

        var (http, response) = Request(cf: "203.0.113.7");
        var refused = Assert.Throws<GraphQLException>(() => limiter.Check(http));
        var error = Assert.Single(refused.Errors);
        Assert.Equal((PublicWriteLimiter.RejectedMessage, PublicWriteLimiter.RejectedCode), (error.Message, error.Code));

        await response.StartAsync();
        Assert.Equal(StatusCodes.Status429TooManyRequests, http.Response.StatusCode);
        Assert.True(int.Parse(http.Response.Headers.RetryAfter.ToString()) is > 0 and <= 60);
    }

    [Fact]
    public void The_day_limit_holds_too()
    {
        var limiter = Limiter(perMinute: 100, perDay: 3);
        for (var i = 0; i < 3; i++)
            limiter.Check(Request(cf: "203.0.113.7").Http);
        Assert.Throws<GraphQLException>(() => limiter.Check(Request(cf: "203.0.113.7").Http));
    }

    [Fact]
    public void Each_address_has_its_own_count_as_the_gateway_forwards_it()
    {
        var limiter = Limiter(perMinute: 1);
        limiter.Check(Request(cf: "203.0.113.7").Http);
        Assert.Throws<GraphQLException>(() => limiter.Check(Request(cf: "203.0.113.7", forwarded: "198.51.100.1").Http));
        limiter.Check(Request(cf: "203.0.113.8").Http);   // another visitor
        limiter.Check(Request(forwarded: "198.51.100.1, 172.28.2.11").Http);   // no Cloudflare header: the first X-Forwarded-For entry
        Assert.Throws<GraphQLException>(() => limiter.Check(Request(forwarded: "198.51.100.1").Http));
        limiter.Check(Request(peer: "10.8.0.9").Http);   // no header at all: the socket peer
        Assert.Throws<GraphQLException>(() => limiter.Check(Request(peer: "10.8.0.9").Http));
    }

    [Theory]
    [InlineData("203.0.113.7", "198.51.100.1, 10.0.0.1", "10.8.0.5", "203.0.113.7")]
    [InlineData(null, " 198.51.100.1 , 10.0.0.1", "10.8.0.5", "198.51.100.1")]
    [InlineData(null, null, "10.8.0.5", "10.8.0.5")]
    [InlineData(null, null, null, ClientAddress.Unknown)]
    public void The_client_address_follows_cores_rule(string? cf, string? forwarded, string? peer, string expected) =>
        Assert.Equal(expected, ClientAddress.Of(Request(cf, forwarded, peer).Http));

    // ── Through the GraphQL field ───────────────────────────────────────────────────────────────────

    private sealed class FakeMediator : IMediator
    {
        public int Enquiries;

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is not EnquireShareCommand)
                throw new InvalidOperationException("Only the enquiry is expected.");
            Interlocked.Increment(ref Enquiries);
            return Task.FromResult((TResponse)(object)new ShareEnquiryAckDto(true, "Thank you."));
        }

        public Task Send(IRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default) where TNotification : INotification =>
            Task.CompletedTask;
    }

    private sealed class Env : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Production";
    }

    [Fact]
    public async Task The_share_enquiry_field_spends_one_permit_per_enquiry()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PublicWriteLimits:Enabled"] = "true",
            ["PublicWriteLimits:PerMinute"] = "2",
        }).Build();
        var mediator = new FakeMediator();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IMediator>(mediator);
        services.AddGraphqlApi(new Env(), configuration);
        services.AddPublicWriteLimits(configuration);
        var provider = services.BuildServiceProvider();
        var (http, response) = Request(cf: "203.0.113.7");
        provider.GetRequiredService<IHttpContextAccessor>().HttpContext = http;
        var executor = await provider.GetRequiredService<IRequestExecutorProvider>().GetExecutorAsync();

        const string one = """mutation { ZeroNova_enquireEstateShare(token: "t", name: "Asha", phone: "9810000001") { __typename } }""";
        Assert.Empty((await executor.ExecuteAsync(one)).ExpectOperationResult().Errors ?? []);

        // Two enquiries in one request (aliases): the second is over the limit of 2.
        const string two = """
            mutation {
              a: ZeroNova_enquireEstateShare(token: "t", name: "Asha", phone: "9810000001") { __typename }
              b: ZeroNova_enquireEstateShare(token: "t", name: "Asha", phone: "9810000001") { __typename }
            }
            """;
        var result = (await executor.ExecuteAsync(two)).ExpectOperationResult();
        var error = Assert.Single(result.Errors ?? []);
        Assert.Equal(PublicWriteLimiter.RejectedCode, error.Code);
        Assert.Equal(PublicWriteLimiter.RejectedMessage, error.Message);
        Assert.Equal(2, mediator.Enquiries);   // the refused enquiry never reached the handler

        await response.StartAsync();
        Assert.Equal(StatusCodes.Status429TooManyRequests, http.Response.StatusCode);
    }
}
