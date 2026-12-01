using ZeroNova_Packages.MediatR.Interfaces;
using ZeroNovaRealEstate.Api.Authorization;
using ZeroNovaRealEstate.Api.Graphql.Base;
using ZeroNovaRealEstate.Application.Features.Deleted;
using ZeroNovaRealEstate.Models.Deleted;
using ZeroNovaRealEstate.Models.Enquiries;
using ZeroNovaRealEstate.Models.Parties;
using ZeroNovaRealEstate.Models.Requirements;
using ZeroNovaRealEstate.Models.Visits;
using P = ZeroNovaRealEstate.Models.Constants.EstatePermissions;

namespace ZeroNovaRealEstate.Api.Graphql;

/// <summary>
/// Staff delete (PS-2.4): delete, the "Deleted" lists and restore for people (parties), requirements, visits and enquiries.
/// A deleted row leaves every list, count, match, report and message at once, waits <c>DeletePurge:Days</c> (30) under
/// "Deleted", then the daily purge removes it for good. People and requirements on a deal, tenancy or brokerage bill are
/// legal records and are refused. Each entity keeps the permission that saves it: the list and restore need the same as
/// the delete. Requirements, visits and enquiries: an agent's own, everyone's with PRQV.
/// </summary>
[ExtendObjectType(nameof(Query))]
public sealed class DeletedQuery(IMediator mediator) : QueryBase
{
    /// <summary>Deleted people, the most recently deleted first; <paramref name="search"/> by name or phone digits; <paramref name="take"/> up to 200 (50).</summary>
    [RequirePermission(P.PropertyManage, P.RequirementManage)]
    [RequirePermission(P.OwnerView)]
    [GraphQLName("ZeroNova_estateDeletedParties")]
    public Task<EstateDeletedPageDto> DeletedParties(string? search, int? skip, int? take, CancellationToken ct) =>
        mediator.Send(new GetDeletedPartiesQuery(search, skip ?? 0, take ?? 50), ct);

    [RequirePermission(P.RequirementManage)]
    [GraphQLName("ZeroNova_estateDeletedRequirements")]
    public Task<EstateDeletedPageDto> DeletedRequirements(string? search, int? skip, int? take, CancellationToken ct) =>
        mediator.Send(new GetDeletedRequirementsQuery(search, skip ?? 0, take ?? 50), ct);

    [RequirePermission(P.RequirementManage)]
    [GraphQLName("ZeroNova_estateDeletedVisits")]
    public Task<EstateDeletedPageDto> DeletedVisits(string? search, int? skip, int? take, CancellationToken ct) =>
        mediator.Send(new GetDeletedVisitsQuery(search, skip ?? 0, take ?? 50), ct);

    [RequirePermission(P.RequirementManage)]
    [GraphQLName("ZeroNova_estateDeletedEnquiries")]
    public Task<EstateDeletedPageDto> DeletedEnquiries(string? search, int? skip, int? take, CancellationToken ct) =>
        mediator.Send(new GetDeletedEnquiriesQuery(search, skip ?? 0, take ?? 50), ct);
}

[ExtendObjectType(nameof(Mutation))]
public sealed class DeletedMutation(IMediator mediator) : MutationBase
{
    /// <summary>Refused while the person is on a deal, tenancy, brokerage bill or ownership history (legal records), or owns a property.</summary>
    [RequirePermission(P.PropertyManage, P.RequirementManage)]
    [RequirePermission(P.OwnerView)]
    [GraphQLName("ZeroNova_deleteEstateParty")]
    public Task<bool> DeleteParty(string partyId, CancellationToken ct) => mediator.Send(new DeletePartyCommand(partyId), ct);

    [RequirePermission(P.PropertyManage, P.RequirementManage)]
    [RequirePermission(P.OwnerView)]
    [GraphQLName("ZeroNova_restoreEstateParty")]
    public Task<PartyDto> RestoreParty(string partyId, CancellationToken ct) => mediator.Send(new RestorePartyCommand(partyId), ct);

    /// <summary>With its matches and share links. Refused when a deal was made from it (close it instead).</summary>
    [RequirePermission(P.RequirementManage)]
    [GraphQLName("ZeroNova_deleteEstateRequirement")]
    public Task<bool> DeleteRequirement(string requirementId, CancellationToken ct) => mediator.Send(new DeleteRequirementCommand(requirementId), ct);

    /// <summary>With its matches and share links, and matched against the stock again.</summary>
    [RequirePermission(P.RequirementManage)]
    [GraphQLName("ZeroNova_restoreEstateRequirement")]
    public Task<RequirementDto> RestoreRequirement(string requirementId, CancellationToken ct) => mediator.Send(new RestoreRequirementCommand(requirementId), ct);

    [RequirePermission(P.RequirementManage)]
    [GraphQLName("ZeroNova_deleteEstateVisit")]
    public Task<bool> DeleteVisit(string visitId, CancellationToken ct) => mediator.Send(new DeleteVisitCommand(visitId), ct);

    [RequirePermission(P.RequirementManage)]
    [GraphQLName("ZeroNova_restoreEstateVisit")]
    public Task<VisitDto> RestoreVisit(string visitId, CancellationToken ct) => mediator.Send(new RestoreVisitCommand(visitId), ct);

    [RequirePermission(P.RequirementManage)]
    [GraphQLName("ZeroNova_deleteEstateEnquiry")]
    public Task<bool> DeleteEnquiry(string enquiryId, CancellationToken ct) => mediator.Send(new DeleteEnquiryCommand(enquiryId), ct);

    [RequirePermission(P.RequirementManage)]
    [GraphQLName("ZeroNova_restoreEstateEnquiry")]
    public Task<EnquiryDto> RestoreEnquiry(string enquiryId, CancellationToken ct) => mediator.Send(new RestoreEnquiryCommand(enquiryId), ct);
}
