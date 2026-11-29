using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using ZeroNovaRealEstate.Domain.Base;
using ZeroNovaRealEstate.Domain.Helper;

namespace ZeroNovaRealEstate.Domain.Documents;

/// <summary>
/// This service's copy of a company's package limits (limits step L5), from Core's <c>company-updated</c> when a Super Admin
/// puts a package on or takes it off. One row per company (a unique index on its company). No row, or mode None, = no
/// limits, as every company was before.
/// </summary>
[DocumentName("re_company_limits")]
public sealed class CompanyLimitsDocument : CompanyDocumentBase
{
    /// <summary>When Core changed them (UTC ticks); an older event is ignored (Pub/Sub does not keep order).</summary>
    [BsonElement("limitsVersion")] public long LimitsVersion { get; set; }

    /// <summary>None, Off, Warn or Block; only Block stops anything.</summary>
    [BsonElement("mode")] public string Mode { get; set; } = "None";

    /// <summary>yyyy-MM-dd, the first day the package counts.</summary>
    [BsonElement("from")] public string? From { get; set; }

    /// <summary>yyyy-MM-dd, the last day it counts; null = until changed.</summary>
    [BsonElement("to")] public string? To { get; set; }

    /// <summary>The company's clock (IANA) when the limits came, for which day "today" is.</summary>
    [BsonElement("timeZone")] public string? TimeZone { get; set; }

    [BsonElement("items")] public List<CompanyLimitItem> Items { get; set; } = [];
}

public sealed class CompanyLimitItem
{
    [BsonElement("key")] public string Key { get; set; } = string.Empty;

    /// <summary>Null = unlimited.</summary>
    [BsonElement("total")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal? Total { get; set; }
}
