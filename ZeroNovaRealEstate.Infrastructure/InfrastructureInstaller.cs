using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ZeroNova_Packages.Messaging;
using ZeroNova_Packages.Security;
using ZeroNovaRealEstate.Application.Interfaces;
using ZeroNovaRealEstate.Domain;
using ZeroNovaRealEstate.Infrastructure.Context;
using ZeroNovaRealEstate.Infrastructure.Persistence;
using ZeroNovaRealEstate.Infrastructure.Repositories;
using ZeroNovaRealEstate.Models.Configuration;
using ZeroNovaRealEstate.PubSub;

namespace ZeroNovaRealEstate.Infrastructure;

public static class InfrastructureInstaller
{
    /// <summary>Everything below the Api: Mongo, BSON mapping, the request context, messaging and repositories.</summary>
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<IRequestContext, HttpRequestContext>();

        services.AddDomainInstaller();
        services.AddMongo(configuration);
        // Producers (the agents' bells, contacts and enquiries for zeronova-lead, WhatsApp templates for zeronova-social) and
        // the consumers of zeronova-lead's lead-enquiry-received and zeronova-social's whatsapp-failed and zeronova-media's video-ready / video-failed, from the PubSub assembly; the outbox, inbox and unit of work come from here.
        services.AddZeroNovaMessaging(configuration, typeof(PubSubAssembly).Assembly);

        services.AddScoped<IPropertyRepository, PropertyRepository>();
        services.AddScoped<IPartyRepository, PartyRepository>();
        services.AddScoped<IRequirementRepository, RequirementRepository>();
        services.AddScoped<IMatchRepository, MatchRepository>();
        services.AddScoped<IEstateSettingsRepository, EstateSettingsRepository>();
        services.AddScoped<ICustomFieldRepository, CustomFieldRepository>();
        services.AddScoped<ILocalityRepository, LocalityRepository>();
        services.AddScoped<ICounterRepository, CounterRepository>();
        services.AddScoped<IVisitRepository, VisitRepository>();
        services.AddScoped<IShareRepository, ShareRepository>();
        services.AddScoped<IDealRepository, DealRepository>();
        services.AddScoped<IAgreementTemplateRepository, AgreementTemplateRepository>();
        services.AddScoped<IBrokerageRepository, BrokerageRepository>();
        services.AddScoped<ITenancyRepository, TenancyRepository>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<IUnitTypeRepository, UnitTypeRepository>();
        services.AddScoped<IPriceListRepository, PriceListRepository>();
        services.AddScoped<IPaymentPlanRepository, PaymentPlanRepository>();
        services.AddScoped<IWebsiteRepository, WebsiteRepository>();
        services.AddScoped<IEnquiryRepository, EnquiryRepository>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<IDemandSignalRepository, DemandSignalRepository>();
        services.AddScoped<IEstateVideoRepository, EstateVideoRepository>();
        services.AddHostedService<IndexInitializer>();
        // After the indexes (hosted services start in order): holds that ran out go back to available.
        services.AddHostedService<HoldReleaseJob>();
        services.AddHostedService<VisitReminderJob>();
        services.AddHostedService<RentReminderJob>();
        // Daily: watched requirements (D33) whose watch ended are closed.
        services.AddHostedService<WatchExpiryJob>();
        // Daily (PS-2.4): parties, requirements, visits and enquiries deleted more than DeletePurge:Days ago go for good.
        services.AddSingleton(configuration.GetSection(DeletePurgeOptions.SectionName).Get<DeletePurgeOptions>() ?? new DeletePurgeOptions());
        services.AddScoped<Privacy.DeletedRowsPurge>();
        services.AddHostedService<DeletePurgeJob>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(configuration.GetSection(DocumentsOptions.SectionName).Get<DocumentsOptions>() ?? new DocumentsOptions());
        // The company erase (PS-4.4) deletes the company's photos and papers through document-helper's internal door.
        services.AddHttpClient<Documents.IDocumentFiles, Documents.DocumentFilesClient>(http => http.Timeout = TimeSpan.FromSeconds(60));
        services.AddSingleton(configuration.GetSection(ShareOptions.SectionName).Get<ShareOptions>() ?? new ShareOptions());
        // Limits step L5: the company's package limits, from Core's company events, and the kill switch.
        services.AddSingleton(configuration.GetSection(LimitOptions.SectionName).Get<LimitOptions>() ?? new LimitOptions());
        services.AddScoped<ICompanyLimitsRepository, CompanyLimitsRepository>();
        services.AddSingleton<ICompanyLimitsReader, CompanyLimitsReader>();
        services.AddSingleton(configuration.GetSection(RentalOptions.SectionName).Get<RentalOptions>() ?? new RentalOptions());

        // Property and project videos (D36): zeronova-media keeps and streams them (client "real-estate", account = the
        // company). A missing key keeps the service up; only the video operations are refused.
        var media = configuration.GetSection(MediaOptions.SectionName).Get<MediaOptions>() ?? new MediaOptions();
        services.AddSingleton(media);
        services.AddHttpClient<IMediaClient, Media.MediaHttpClient>(http => http.Timeout = TimeSpan.FromSeconds(20));

        // Aadhaar and PAN are sealed with Core's master key (D11). A missing or placeholder key leaves the service up.
        // PS-5.6: the whole Encryption section (Key = version 1, Keys:<N>, PrimaryVersion); only Key set = as before.
        var keys = configuration.GetSection(SecretKeyOptions.SectionName).Get<SecretKeyOptions>() ?? new SecretKeyOptions();
        services.AddSingleton<ISecretProtector>(sp => SecretProtectorOrNone(keys,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("ZeroNovaRealEstate.Encryption")));
        // The re-seal job: off unless Encryption:Reseal:Enabled, a dry run unless Encryption:Reseal:DryRun is false.
        services.AddSingleton(configuration.GetSection(SecretResealOptions.SectionName).Get<SecretResealOptions>() ?? new SecretResealOptions());
        services.AddHostedService<Security.SecretResealJob>();
        // PS-5.9: at start, a dealer's PAN saved in clear before it was sealed is sealed (idempotent; no key = left as is).
        services.AddScoped<Privacy.DealerPanSealing>();
        services.AddHostedService<Privacy.DealerPanSealingJob>();

        return services;
    }

    /// <summary>
    /// The master key, or none when it is missing or not a base64 32-byte key (a placeholder): the service still starts
    /// and only identity numbers say they cannot be saved yet.
    /// </summary>
    public static ISecretProtector SecretProtectorOrNone(string? key, ILogger logger) =>
        SecretProtectorOrNone(new SecretKeyOptions { Key = key }, logger);

    /// <summary>
    /// The master keys (PS-5.6: <c>Encryption:Key</c> = version 1, <c>Encryption:Keys:&lt;N&gt;</c>,
    /// <c>Encryption:PrimaryVersion</c>), or none when they are missing or not usable (a placeholder, a key that is not
    /// base64 32 bytes, a primary version without its key): the service still starts and only identity numbers say they
    /// cannot be saved yet.
    /// </summary>
    public static ISecretProtector SecretProtectorOrNone(SecretKeyOptions keys, ILogger logger)
    {
        try
        {
            return new AesGcmSecretProtector(keys);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            // The package's messages name the setting only, never a value.
            logger.LogError("The Encryption keys are not usable ({Reason}); Aadhaar and PAN cannot be saved until Encryption:Key is Core's master key.",
                ex is FormatException ? "a key is not base64" : ex.Message);
            return new AesGcmSecretProtector((string?)null);
        }
    }
}
