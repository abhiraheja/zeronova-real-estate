namespace ZeroNovaRealEstate.Models.Deleted;

/// <summary>
/// One row of a "Deleted" list (PS-2.4): a party, requirement, visit or enquiry that staff deleted, with when, by whom, and
/// when the daily purge removes it for good (<see cref="PurgeAfter"/>; null for a row deleted before dates were kept,
/// which the purge never touches). <see cref="Title"/> is the person's name (or the enquiry's number); <see cref="Detail"/>
/// says what the row was.
/// </summary>
public sealed record EstateDeletedRowDto(
    string Id,
    string Title,
    string? Detail,
    string? Phone,
    string? AgentId,
    DateTimeOffset? DeletedAt,
    string? DeletedByName,
    DateTimeOffset? PurgeAfter);

/// <summary>A page of a "Deleted" list, the most recently deleted first; <see cref="Total"/> counts every match of the search.</summary>
public sealed record EstateDeletedPageDto(int Total, IReadOnlyList<EstateDeletedRowDto> Items);
