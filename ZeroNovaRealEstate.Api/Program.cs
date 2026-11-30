using ZeroNova_Packages.Observability;
using ZeroNovaRealEstate.Api.Endpoints;
using ZeroNovaRealEstate.Api.Installers;
using ZeroNovaRealEstate.Application;
using ZeroNovaRealEstate.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Secrets first, so every installer below sees them. One GCP project per environment.
builder.AddGoogleSecretManager();

// Logs and traces (T00b): JSON logs for Cloud Logging, OTel traces when OTEL_EXPORTER_OTLP_ENDPOINT is set.
// Plan: zeronova-k8s docs/observability.md. Rate limiting and CI/CD stay with the owner.
builder.AddZeroNovaObservability();

builder.Services.AddInfrastructureServices(builder.Configuration);
builder.Services.AddApplication();
builder.Services.AddSupabaseAuthentication(builder.Configuration);
builder.Services.AddGraphqlApi(builder.Environment, builder.Configuration);
builder.Services.AddHealthChecks();
builder.Services.AddUsageEndpoint(builder.Configuration);
builder.Services.AddPrivacyEndpoint(builder.Configuration);

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => "zeronova-real-estate").AllowAnonymous();
app.MapHealthChecks("/health").AllowAnonymous();
app.MapUsageEndpoints();   // GET /internal/usage — Core's company insights and Usage page, gated by the usage key
app.MapPrivacyEndpoints(); // POST /internal/privacy/export — Core's privacy requests, gated by the privacy key

app.MapGraphQL();

app.Run();
