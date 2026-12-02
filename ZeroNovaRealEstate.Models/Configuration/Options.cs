namespace ZeroNovaRealEstate.Models.Configuration;

/// <summary>
/// Config section <c>"GoogleSecretManager"</c> — where secrets come from. One GCP project per environment (dev =
/// <c>wealthgrow-qa</c>); a secret named <c>{Prefix}--Mongo--ConnectionString</c> becomes config key
/// <c>Mongo:ConnectionString</c>. The prefix keeps this service's secrets apart from Core's in the same project.
/// </summary>
public sealed class GoogleSecretManagerOptions
{
    public const string SectionName = "GoogleSecretManager";

    /// <summary>GCP project id. Empty = Secret Manager is not used (no secrets are loaded).</summary>
    public string ProjectId { get; set; } = string.Empty;

    public string Prefix { get; set; } = "zeronovarealestate";

    /// <summary>
    /// Other services' secrets this one uses as they are — full ids, e.g. <c>zeronovacore--Mongo--ConnectionString</c> →
    /// config <c>Mongo:ConnectionString</c>. The Mongo connection is Core's: one value, one place.
    /// </summary>
    public List<string> SharedSecrets { get; set; } = [];

    /// <summary>
    /// Shared secrets of features that may not be set up in an environment yet — Core's usage key. Missing, empty or not
    /// readable by this service → the setting stays empty and that feature is off; the service still starts.
    /// </summary>
    public List<string> OptionalSharedSecrets { get; set; } = [];
}

/// <summary>
/// Config section <c>"Usage"</c> — Core's usage door, <c>GET /internal/usage</c> (zeronova-portal docs/company-insights.md):
/// the key Core sends in <c>X-Usage-Key</c>, Core's secret <c>zeronovacore--Usage--ServiceKey</c> read through
/// <see cref="GoogleSecretManagerOptions.OptionalSharedSecrets"/>. Empty = the route is off (404).
/// </summary>
/// <summary>
/// Config section <c>"Limits"</c> (limits step L5). <see cref="Enforce"/> false turns every package block off at once (the
/// kill switch); true still stops nothing unless the company's package (from Core's company-updated) is in mode Block.
/// </summary>
public sealed class LimitOptions
{
    public const string SectionName = "Limits";

    public bool Enforce { get; set; } = true;
}

public sealed class UsageOptions
{
    public const string SectionName = "Usage";

    public string ServiceKey { get; set; } = string.Empty;
}

/// <summary>
/// Config section <c>"Privacy"</c>: the privacy doors <c>POST /internal/privacy/export</c>, <c>/erase</c> and <c>/erase-company</c> that ZeroNovaCore's privacy
/// requests hub calls (zeronova-core docs/privacy-requests.md). The key is Core's shared secret
/// <c>zeronovacore--Privacy--ServiceKey</c>, read through <see cref="GoogleSecretManagerOptions.OptionalSharedSecrets"/>.
/// It is not the usage key, because this door hands out personal data. Empty = the door is off (404).
/// </summary>
public sealed class PrivacyOptions
{
    public const string SectionName = "Privacy";

    public string ServiceKey { get; set; } = string.Empty;
}

/// <summary>
/// Config section <c>"Mongo"</c>. Core's cluster, this service's own database (<see cref="DatabaseName"/>, database per
/// service).
/// </summary>
public sealed class MongoOptions
{
    public const string SectionName = "Mongo";

    /// <summary>Secret — Core's <c>zeronovacore--Mongo--ConnectionString</c>, read as a shared secret.</summary>
    public string ConnectionString { get; set; } = string.Empty;

    public string DatabaseName { get; set; } = string.Empty;
}

/// <summary>Config section <c>"Supabase"</c> — validates the same access tokens Core does (same project, same claims).</summary>
public sealed class SupabaseOptions
{
    public const string SectionName = "Supabase";

    public string Url { get; set; } = string.Empty;

    public string Audience { get; set; } = "authenticated";

    public string Issuer => $"{Url.TrimEnd('/')}/auth/v1";
}

/// <summary>Config section <c>"Graphql"</c>.</summary>
public sealed class GraphqlOptions
{
    public const string SectionName = "Graphql";

    /// <summary>Schema introspection outside Development (needed by the gateway). Off by default.</summary>
    public bool AllowIntrospection { get; set; }

    public bool IncludeExceptionDetails { get; set; }

    /// <summary>Per-operation execution timeout. 0 keeps HotChocolate's default (30s).</summary>
    public int ExecutionTimeoutSeconds { get; set; }
}

/// <summary>
/// Config section <c>"Documents"</c> — zeronova-document-helper through its service door: this service's key
/// (<see cref="ServiceKey"/>, secret <c>zeronovarealestate--Documents--ServiceKey</c>, the same value as
/// <c>zeronovadocs--ServiceKeys--realestate</c>) and the company it works for. Property photos and papers live there.
/// <para>
/// The company erase (PS-4.4) deletes the company's files through document-helper's internal door
/// <c>POST /internal/documents/delete</c>, which answers only on the network's own name, never on the public
/// <see cref="Url"/>: so it uses <see cref="InternalUrl"/> (<c>http://zeronova-document-helper:8080</c>). Without it (or
/// without the key) a real company erase that finds files is refused and nothing is erased.
/// </para>
/// </summary>
public sealed class DocumentsOptions
{
    public const string SectionName = "Documents";

    public string Url { get; set; } = string.Empty;

    /// <summary>document-helper on the network's own name, for its internal doors. Plain config, no secret.</summary>
    public string InternalUrl { get; set; } = string.Empty;

    public string ServiceKey { get; set; } = string.Empty;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Url) && !string.IsNullOrWhiteSpace(ServiceKey);

    /// <summary>The company erase can delete files: <see cref="InternalUrl"/> and <see cref="ServiceKey"/> are set.</summary>
    public bool CanDeleteFiles => !string.IsNullOrWhiteSpace(InternalUrl) && !string.IsNullOrWhiteSpace(ServiceKey);
}

/// <summary>
/// Config section <c>"Encryption:Reseal"</c> — the re-seal job (PS-5.6). The keys themselves are the rest of the
/// <c>"Encryption"</c> section, bound as the package's <c>SecretKeyOptions</c>: <c>Key</c> (version 1, the master key from
/// Secret Manager: owners' and buyers' Aadhaar and PAN and the dealer's PAN are sealed with it, D11 / PS-5.9),
/// <c>Keys:&lt;N&gt;</c> (more versions) and <c>PrimaryVersion</c> (default 1). A missing or placeholder key leaves them
/// unsaved, never the service down.
/// <para>
/// The job runs once when the service starts, only with <see cref="Enabled"/>. It moves every sealed value of this
/// service (<c>EstateSecretTargets</c>) to the primary key version; with <see cref="DryRun"/> it only counts.
/// </para>
/// </summary>
public sealed class SecretResealOptions
{
    public const string SectionName = "Encryption:Reseal";

    /// <summary>Default false: nothing runs.</summary>
    public bool Enabled { get; set; }

    /// <summary>Default true: count only, write nothing. A real run needs <c>false</c> set on purpose.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Rows read per batch (1–10 000). Default 200.</summary>
    public int BatchSize { get; set; } = 200;
}

/// <summary>Config section <c>"Share"</c> — the app's public address; a share link is <c>{BaseUrl}/p/{token}</c>.</summary>
public sealed class ShareOptions
{
    public const string SectionName = "Share";

    public string BaseUrl { get; set; } = "https://app.zeronova.in";

    /// <summary>
    /// The share page's "Enquire" form: at most this many enquiries per link in any hour (a plain count on the share, not
    /// rate limiting — that is the owner's T00b).
    /// </summary>
    public int EnquiriesPerHour { get; set; } = 5;
}

/// <summary>
/// Config section <c>"PublicWriteLimits"</c> (privacy baseline PS-5.8): a per-address limit on the anonymous writes — the
/// share page's "Enquire" (<c>ZeroNova_enquireEstateShare</c>), on top of <see cref="ShareOptions.EnquiriesPerHour"/> per
/// link. <see cref="PerMinute"/> in a fixed minute and <see cref="PerDay"/> in a sliding 24 hours, per client address.
/// Off unless <see cref="Enabled"/> (false in code and in appsettings.json, true in Development).
/// </summary>
public sealed class PublicWriteLimitOptions
{
    public const string SectionName = "PublicWriteLimits";

    public bool Enabled { get; set; }

    public int PerMinute { get; set; } = 10;

    public int PerDay { get; set; } = 50;
}

/// <summary>
/// Config section <c>"Rentals"</c>. <see cref="ComplianceBellsFrom"/>: the C5 paperwork bells (police verification, Chandigarh's
/// Rent Authority) ring only for tenancies that start on or after this India day, or were created on or after it — so the
/// tenancies kept before C5 do not all ring at once on its first run. The default is C5's release, 2026-11-11 (IST); a
/// test environment may move it.
/// </summary>
public sealed class RentalOptions
{
    public const string SectionName = "Rentals";

    /// <summary>The C5 release (India day, yyyy-MM-dd).</summary>
    public const string C5Release = "2026-11-11";

    public string ComplianceBellsFrom { get; set; } = C5Release;
}

/// <summary>
/// Config section <c>"Media"</c> — zeronova-media, the video service (D36): its address and this service's key there as
/// client <see cref="ClientId"/> (<c>real-estate</c>). The key is a secret, <c>zeronovarealestate--Media--ClientKey</c>, the
/// same value as media's <c>zeronovamedia--Clients--real-estate--Key</c>. The account is always the company. A missing (or
/// short, placeholder) key keeps the service up: only the video operations say video is not set up yet.
/// </summary>
public sealed class MediaOptions
{
    public const string SectionName = "Media";

    /// <summary>zeronova-media's address: prod <c>http://zeronova-media:8080</c> (in the cluster), dev <c>https://media-dev.zrnova.com</c>.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>This service's client id at zeronova-media; events of any other client are dropped.</summary>
    public string ClientId { get; set; } = "real-estate";

    /// <summary>Secret.</summary>
    public string ClientKey { get; set; } = string.Empty;

    /// <summary>How long a playback grant lives (seconds, 60–900).</summary>
    public int GrantSeconds { get; set; } = 600;

    /// <summary>zeronova-media refuses keys shorter than 24 characters: such a value is a placeholder.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && ClientKey.Trim().Length >= 24;
}

/// <summary>
/// Config section <c>"DeletePurge"</c> (PS-2.4 of the privacy baseline): parties, requirements, visits and enquiries that
/// staff deleted wait <see cref="Days"/> under "Deleted" for a restore; then the daily purge removes them for good, with
/// the rows that hang off them (a requirement's matches and share links). Rows deleted before dates were kept (no
/// <c>deletedAt</c>) are only counted, never touched. <see cref="Enabled"/> false stops the purge (deleted rows then stay).
/// <see cref="ReportOnly"/> true keeps the daily run but removes nothing: it logs how many rows would go.
/// </summary>
public sealed class DeletePurgeOptions
{
    public const string SectionName = "DeletePurge";

    public bool Enabled { get; set; } = true;

    /// <summary>Days a deleted row waits before the purge removes it (90, the owner's choice; at least 1).</summary>
    public int Days { get; set; } = 90;

    /// <summary>
    /// True: the daily run removes nothing and logs one counts-only line — the rows per collection past <see cref="Days"/>
    /// that would be removed, and the undated rows (env <c>DeletePurge__ReportOnly</c>). False (the default) purges.
    /// </summary>
    public bool ReportOnly { get; set; }

    /// <summary><see cref="Days"/>, never below one day.</summary>
    public int KeepDays => Math.Max(1, Days);
}
