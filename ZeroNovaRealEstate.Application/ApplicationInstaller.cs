using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using ZeroNova_Packages.MediatR;
using ZeroNova_Packages.MediatR.Interfaces;
using ZeroNovaRealEstate.Application.Behavior;

namespace ZeroNovaRealEstate.Application;

/// <summary>Marker type so the Application assembly can be referenced cheaply for scanning.</summary>
public sealed class ApplicationAssembly;

public static class ApplicationInstaller
{
    /// <summary>
    /// MediatR (+ pipeline behaviors) and FluentValidation; handlers and validators are picked up by assembly scan.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(ApplicationAssembly).Assembly;

        services.AddValidatorsFromAssembly(assembly);
        services.AddMediator(assembly);

        // Registration order = execution order: UnhandledException wraps Validation wraps the handler.
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(UnhandledExceptionBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));

        // What the caller may see (D14, D15), and properties as members see them.
        services.AddScoped<Features.Common.EstateScope>();
        // Limits step L5: a package's property videos.
        services.AddScoped<Features.Companies.PropertyVideoLimit>();
        // Core's usage door (/internal/usage): counts only, asked with nobody signed in.
        services.AddScoped<Features.Usage.IEstateUsageSource, Features.Usage.EstateUsageService>();
        services.AddScoped<Features.Parties.PartyContacts>();
        services.AddScoped<Features.Properties.PropertyMapper>();
        // Matching (M1): one place scores a property against a requirement and keeps the matches current.
        services.AddScoped<Features.Matching.MatchEngine>();
        services.AddScoped<Features.Properties.HoldRelease>();
        // Site visits and sharing (M2).
        services.AddScoped<Features.Visits.VisitReminders>();
        services.AddScoped<Features.Visits.VisitMapper>();
        // Deals and agreements (M3).
        services.AddScoped<Features.Deals.DealMapper>();
        // C5: what the deal checks need beyond the deal (settings, the brokerages a caller may see, today).
        services.AddScoped<Features.Deals.DealCheckSource>();
        services.AddScoped<Features.Agreements.AgreementSource>();
        // Brokerage and rentals (M4).
        services.AddScoped<Features.Brokerage.BrokerageMapper>();
        services.AddScoped<Features.Brokerage.BrokerageBook>();
        services.AddScoped<Features.Rentals.TenancyMapper>();
        services.AddScoped<Features.Rentals.RentReminders>();
        // Projects (design 7): projects as members see them, and units kept in step with their type, project and price list.
        services.AddScoped<Features.Projects.ProjectMapper>();
        services.AddScoped<Features.Projects.ProjectUnitSync>();
        services.AddScoped<Features.Projects.ScheduledPriceListStep>();
        // Enquiries (C1): counts on properties, projects and unit types.
        services.AddScoped<Features.Enquiries.EnquiryCounts>();
        // An enquiry worked here reaches its lead in zeronova-lead (timeline, notes, status where plain).
        services.AddScoped<Features.Enquiries.EnquiryLeadSync>();
        // Customers (C2): the Customers list's summaries, kept on every write of a customer's rows, and the contact links.
        services.AddScoped<Features.Customers.CustomerBook>();
        // Watched demand (C3): enquiries closed as not available become watched requirements; the watch sweep.
        services.AddScoped<Features.Requirements.WatchedDemand>();
        services.AddScoped<Features.Requirements.DemandSignals>();
        // Videos (C4, D36): listings' videos in zeronova-media, kept in step by the status poll and media's events.
        services.AddScoped<Features.Videos.EstateVideoBook>();
        services.AddScoped<Features.Videos.MediaVideoEvents>();
        // Staff delete (PS-2.4): who is on a legal record (a deal, tenancy, brokerage bill, ownership history) stays.
        services.AddScoped<Features.Deleted.EstateLegalRecords>();

        return services;
    }
}
