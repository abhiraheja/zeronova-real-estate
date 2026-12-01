using ZeroNova_Packages.Observability;
using ZeroNova_Packages.Observability.Edge;
using ZeroNovaRealEstate.Api.Endpoints;
using ZeroNovaRealEstate.Api.Installers;
using ZeroNovaRealEstate.Application;
using ZeroNovaRealEstate.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Secrets first, so every installer below sees them. One GCP project per environment.
builder.AddGoogleSecretManager();

// Logs and traces (T00b): JSON logs for Cloud Logging, OTel traces when OTEL_EXPORTER_OTLP_ENDPOINT is set.
// Plan: zeronova-k8s docs/observability.md. CI/CD stays with the owner; the share page's enquiry limit is PS-5.8 (below).
builder.AddZeroNovaObservability();

builder.Services.AddInfrastructureServices(builder.Configuration);
builder.Services.AddApplication();
builder.Services.AddSupabaseAuthentication(builder.Configuration);
builder.Services.AddGraphqlApi(builder.Environment, builder.Configuration);
// PS-5.8: per-address limit on the anonymous share-page enquiry, on top of its per-link limit. Off unless PublicWriteLimits:Enabled.
builder.Services.AddPublicWriteLimits(builder.Configuration);
builder.Services.AddHealthChecks();
builder.Services.AddUsageEndpoint(builder.Configuration);
builder.Services.AddPrivacyEndpoint(builder.Configuration);

var app = builder.Build();

// The machine doors (/internal/usage, /internal/privacy/export, /erase and /erase-company) answer only on the network's own name (http://zeronova-real-estate:8080), never on a public
// host such as realestate-dev.zrnova.com: there they are a 404 (PS-1.4, ZeroNovaPackages InternalPaths).
app.UseInternalPathsOnInternalHostsOnly();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => "zeronova-real-estate").AllowAnonymous();
app.MapHealthChecks("/health").AllowAnonymous();
app.MapUsageEndpoints();   // GET /internal/usage — Core's company insights and Usage page, gated by the usage key
app.MapPrivacyEndpoints(); // POST /internal/privacy/export, /erase and /erase-company — Core's privacy requests, gated by the privacy key

app.MapGraphQL();

app.Run();
