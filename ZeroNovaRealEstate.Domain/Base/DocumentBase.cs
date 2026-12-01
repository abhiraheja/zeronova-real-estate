using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using ZeroNovaRealEstate.Domain.Common;

namespace ZeroNovaRealEstate.Domain.Base;

/// <summary>
/// Base for every ZeroNova document. Platform-global documents extend this directly; tenant-owned
/// documents extend <see cref="CompanyDocumentBase"/>.
/// </summary>
public abstract class DocumentBase : IDocumentBase
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public required string Id { get; set; }

    [BsonElement("createdBy")]
    public ChangedByModel? CreatedBy { get; set; }

    [BsonElement("updatedBy")]
    public ChangedByModel? UpdatedBy { get; set; }

    [BsonElement("isDeleted")]
    public bool IsDeleted { get; set; }

    /// <summary>
    /// When staff deleted the row (PS-2.4 of the privacy baseline): it then waits under "Deleted" for its restore, and the
    /// daily purge removes it for good once <c>DeletePurge:Days</c> have passed. Null on a live row, and on one deleted
    /// before dates were kept — the purge never touches those.
    /// </summary>
    [BsonElement("deletedAt")]
    [BsonIgnoreIfNull]
    public DateTime? DeletedAt { get; set; }

    /// <summary>Who deleted the row (with <see cref="DeletedAt"/>).</summary>
    [BsonElement("deletedBy")]
    [BsonIgnoreIfNull]
    public ChangedByModel? DeletedBy { get; set; }

    /// <summary>
    /// Optimistic-concurrency stamp. <c>UpdateAsync</c> only replaces the document if the stored
    /// version is still the one it was read at, then writes the next one — so two concurrent edits
    /// cannot silently overwrite each other (a whole-document <c>ReplaceOne</c> otherwise would).
    /// </summary>
    [BsonElement("version")]
    public long Version { get; set; }
}
