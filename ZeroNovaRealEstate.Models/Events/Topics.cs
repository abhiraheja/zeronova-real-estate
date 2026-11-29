namespace ZeroNovaRealEstate.Models.Events;

/// <summary>Pub/Sub topics this service publishes to or consumes. Another service's topic keeps its owner's names.</summary>
public static class Topics
{
    /// <summary>zeronova-utility's dispatch: a bell (and push) for a member — here, new matches for an agent.</summary>
    public static class CommunicationEvents
    {
        public const string Topic = "communication-events";
        public const string DispatchEvent = "dispatch-event";
    }

    /// <summary>zeronova-lead's: a person to find or create in the contact book — here owners, buyers and tenants.</summary>
    public static class ContactRequests
    {
        public const string Topic = "contact-requests";
        public const string UpsertRequested = "contact-upsert-requested";
    }

    /// <summary>
    /// zeronova-lead's: an enquiry to record on a lead (found or made) — here the share page's form and "Add enquiry" (D29);
    /// and <c>lead-captured-enquiry-updated</c>, the enquiry worked here (status, close, a requirement or visit linked), so
    /// its lead hears of it.
    /// </summary>
    public static class LeadCaptured
    {
        public const string Topic = "lead-captured";
        public const string Enquiry = "lead-captured-enquiry";
        public const string EnquiryUpdated = "lead-captured-enquiry-updated";
    }

    /// <summary>zeronova-lead's lead events; this service reads <c>lead-enquiry-received</c> (D28).</summary>
    public static class LeadLifecycle
    {
        public const string Topic = "lead-lifecycle";
        public const string EnquiryReceived = "lead-enquiry-received";

        /// <summary>The subscription (prefixed with <c>Messaging:Source</c>: <c>zeronova-real-estate.lead-enquiry-sub</c>).</summary>
        public const string EnquirySubscription = "lead-enquiry-sub";
    }

    /// <summary>
    /// zeronova-social's send requests: <c>whatsapp-first-touch-requested</c> sends the company's own approved template to a
    /// number (D33's one-click message), from its default WhatsApp line. Social checks the line and the template at send time.
    /// </summary>
    public static class WhatsAppSends
    {
        public const string Topic = "whatsapp-sends";
        public const string FirstTouchRequested = "whatsapp-first-touch-requested";
    }

    /// <summary>zeronova-social's WhatsApp events; this service reads <c>whatsapp-failed</c> for its own sends (key <c>re:…</c>).</summary>
    public static class WhatsAppLifecycle
    {
        public const string Topic = "whatsapp-lifecycle";
        public const string Failed = "whatsapp-failed";

        /// <summary>The subscription (prefixed with <c>Messaging:Source</c>: <c>zeronova-real-estate.whatsapp-failed-sub</c>).</summary>
        public const string FailedSubscription = "whatsapp-failed-sub";
    }

    /// <summary>
    /// zeronova-media's video events (D36): <c>video-ready</c> and <c>video-failed</c> of every client; this service keeps
    /// those whose <c>ClientId</c> is its own (<c>Media:ClientId</c>, <c>real-estate</c>).
    /// </summary>
    /// <summary>
    /// Core's companies: the full state after each change. This service keeps only the package limits (limits step L5:
    /// property videos), sent when a Super Admin puts a package on or takes it off. Subscriptions
    /// <c>zeronova-real-estate.company-created-sub</c> and <c>zeronova-real-estate.company-updated-sub</c>.
    /// </summary>
    public static class CompanyEvents
    {
        public const string Topic = "company-events";
        public const string CompanyCreated = "company-created";
        public const string CompanyUpdated = "company-updated";
        public const string CreatedSubscription = "company-created-sub";
        public const string UpdatedSubscription = "company-updated-sub";
    }

    public static class MediaEvents
    {
        public const string Topic = "media-events";
        public const string VideoReady = "video-ready";
        public const string VideoFailed = "video-failed";

        /// <summary>The subscriptions (prefixed with <c>Messaging:Source</c>: <c>zeronova-real-estate.video-ready-sub</c>, <c>…video-failed-sub</c>).</summary>
        public const string ReadySubscription = "video-ready-sub";

        public const string FailedSubscription = "video-failed-sub";
    }
}

/// <summary>
/// zeronova-social's <c>WhatsAppFirstTouchRequestedEvent</c>; field names are the contract. <see cref="Parameters"/> fill
/// the template's body <c>{{1}}…</c> in order. <see cref="IdempotencyKey"/> is claimed once (a redelivery sends nothing) and
/// comes back on <c>whatsapp-sent</c> / <c>whatsapp-failed</c>; this service's keys start <c>re:</c>. No line given = the
/// company's default WhatsApp line.
/// </summary>
public sealed record WhatsAppFirstTouchRequestedEvent(
    string CompanyId, string IdempotencyKey, string To, string TemplateName, string? Language = null,
    IReadOnlyList<string>? Parameters = null, IReadOnlyDictionary<string, string>? Variables = null,
    string? PhoneNumberId = null, string? BusinessPhoneNumber = null, string? ContactName = null, string? RequestedBy = null,
    string? LeadId = null);

/// <summary>
/// zeronova-lead's <c>LeadEnquiryCapturedNotification</c> (<c>lead-captured-enquiry</c>); field names are the contract.
/// <see cref="LeadSource"/> and <see cref="Channel"/> are zeronova-lead's enum names (<see cref="LeadSources"/>,
/// <see cref="ActivityChannels"/>). <see cref="ExternalRef"/> is the dedup key and comes back on
/// <c>lead-enquiry-received</c>. Only <see cref="CompanyId"/> and one of <see cref="LeadId"/> / <see cref="Phone"/> /
/// <see cref="Email"/> are needed.
/// </summary>
public sealed record LeadCapturedEnquiryEvent(
    string CompanyId, string LeadSource, string Channel, string? Name, string? Phone, string? Email, string? Message,
    IReadOnlyDictionary<string, string> Metadata, string? SourceUrl, string ExternalRef, DateTimeOffset CapturedAt, string? AssignTo, string? AssignToName,
    string? LeadId);

/// <summary>
/// zeronova-lead's <c>LeadEnquiryUpdatedNotification</c> (<c>lead-captured-enquiry-updated</c>); field names are the contract.
/// Statuses and reasons are this service's enum names (<see cref="Enquiries.EnquiryStatus"/>, <see cref="Enquiries.EnquiryCloseReason"/>).
/// zeronova-lead puts each change on the lead's timeline (a close note or what was wanted also as a note) and moves the
/// lead forward where the meaning is plain: contacted → Contacted, a requirement or visit → Interested, closed as not
/// interested → Lost — the last only when <see cref="CustomerStillActive"/> is false (D31: an enquiry is one listing,
/// the lead is the customer). <see cref="UpdateId"/> is the dedup key of the change.
/// </summary>
public sealed record LeadEnquiryUpdatedEvent(
    string CompanyId, string LeadId, string? ContactId, string EnquiryId, string EnquiryCode, string EnquiryRef, string? Subject,
    string PreviousStatus, string Status, string? CloseReason, string? CloseNote, string? Wanted, string? RequirementId, string? VisitId,
    string? AgentId, string? AgentName, bool CustomerStillActive, string? UpdatedBy, DateTimeOffset UpdatedAt, string UpdateId);

/// <summary>zeronova-lead's <c>LeadSource</c> names this service sends.</summary>
public static class LeadSources
{
    public const string Website = "Website";
    public const string ManualCall = "ManualCall";
    public const string Manual = "Manual";
    public const string WhatsApp = "WhatsApp";
}

/// <summary>zeronova-lead's <c>ActivityChannel</c> names this service sends.</summary>
public static class ActivityChannels
{
    public const string Website = "Website";
    public const string Call = "Call";
    public const string WhatsApp = "WhatsApp";
    public const string Internal = "Internal";
}

/// <summary>
/// The capture metadata keys this service writes (and reads back on <c>lead-enquiry-received</c>). zeronova-lead passes
/// them on untouched; zeronova-cms's website forms send <c>form</c>, <c>product</c>, <c>propertyId</c>, <c>projectId</c>.
/// </summary>
public static class EnquiryMetadata
{
    public const string Product = "product";

    /// <summary>"1" on every enquiry this service captured itself.</summary>
    public const string Estate = "estate";

    public const string Form = "form";
    public const string PropertyId = "propertyId";
    public const string ProjectId = "projectId";
    public const string UnitTypeId = "unitTypeId";
    public const string ShareToken = "shareToken";
    public const string RequirementId = "requirementId";

    /// <summary>Our own captures: the <c>EnquirySource</c> name (Call, WalkIn, WhatsApp, Other; AiOffice from C6).</summary>
    public const string Source = "estateSource";

    /// <summary>Our own captures: the agent who works the enquiry (wins over the lead's owner).</summary>
    public const string AgentId = "agentId";

    public const string AgentName = "agentName";

    /// <summary>zeronova-lead reads it (website host); never an extra field.</summary>
    public const string Site = "site";

    public const string ProductRealEstate = "REAL_ESTATE";
    public const string SharePageForm = "share-page";

    /// <summary>
    /// The form of a staff "Add enquiry": <c>staff-call</c>, <c>staff-walk-in</c>, <c>staff-whatsapp</c>, <c>staff-other</c>.
    /// Always sent, so zeronova-lead never falls back to the lead's first form (a share page's, say).
    /// </summary>
    public static string StaffForm(Enquiries.EnquirySource source) => source switch
    {
        Enquiries.EnquirySource.Call => "staff-call",
        Enquiries.EnquirySource.WalkIn => "staff-walk-in",
        Enquiries.EnquirySource.WhatsApp => "staff-whatsapp",
        _ => "staff-other",
    };
}

/// <summary>
/// A person for zeronova-lead's contact book, found by <paramref name="Phone"/> (digits) or <paramref name="Email"/>, or
/// created with <paramref name="Tags"/>. The same shape as zeronova-lead's <c>ContactUpsertRequestedNotification</c>.
/// </summary>
/// <param name="ExternalRef">This service's id of the person (<c>party:&lt;id&gt;</c>), for the logs.</param>
/// <param name="WonReason">Set when a deal completes: the buyer's open enquiry (or <paramref name="LeadId"/>) closes as won.</param>
public sealed record ContactUpsertRequestedEvent(
    string CompanyId, string? Name, string? Phone, string? Email, IReadOnlyList<string> Tags, string ExternalRef,
    string? WonReason = null, string? LeadId = null);

/// <summary>zeronova-utility's <c>DispatchEventMessage</c> (a bell here: no realtime target). Field names are the contract.</summary>
public sealed record DispatchEventMessage(
    string EventId, string Type, string CompanyId, string Target, object? Data, DispatchDelivery Delivery, DispatchMeta Meta,
    DispatchNotification Notification);

public sealed record DispatchDelivery(bool Realtime, bool Persist, string Push);

public sealed record DispatchMeta(string Priority, string ProducedBy, string? CorrelationId, DateTimeOffset ProducedAt);

/// <summary>
/// The bell itself (zeronova-utility's <c>NotificationPayload</c>, N2). The fields after <paramref name="Icon"/> are optional:
/// <paramref name="Link"/> the admin-app route (the same as <paramref name="Url"/>), <paramref name="Category"/>
/// (<see cref="BellCategories"/>), <paramref name="Priority"/> (<c>NORMAL</c> | <c>URGENT</c>), <paramref name="GroupKey"/>
/// (the hub coalesces one person's unread bells of the same type and key within 30 minutes), <paramref name="Product"/>,
/// <paramref name="Audience"/> (people by role, resolved by the hub; <paramref name="Recipients"/> may then be empty) and
/// <paramref name="Realtime"/> (false = no toast; null = toast).
/// </summary>
public sealed record DispatchNotification(
    string CompanyId, IReadOnlyList<string> Recipients, string Title, string? Body, string? Url, string? Icon,
    string? Link = null, string? Category = null, string? Priority = null, string? GroupKey = null, string? Product = null,
    DispatchAudience? Audience = null, bool? Realtime = null);

/// <summary>zeronova-utility's <c>NotificationAudience</c>: holders of a permission code, the company's admins.</summary>
public sealed record DispatchAudience(IReadOnlyList<string>? UserIds, IReadOnlyList<string>? PermissionCodes, bool CompanyAdmins = false);

/// <summary>zeronova-utility's notification categories (the bell's filter chips) and priorities.</summary>
public static class BellCategories
{
    public const string RealEstate = "REAL_ESTATE";
    public const string Alerts = "ALERTS";

    public const string Normal = "NORMAL";
    public const string Urgent = "URGENT";
}

/// <summary>The bell types this service sends (zeronova-utility's <c>EventTypes</c>; an unknown type is refused).</summary>
public static class BellTypes
{
    public const string NewMatches = "ESTATE_NEW_MATCHES";
    public const string RevivedMatch = "ESTATE_REVIVED_MATCH";
    public const string MessageFailed = "ESTATE_MESSAGE_FAILED";
    public const string VisitSoon = "ESTATE_VISIT_SOON";
    public const string RentDue = "ESTATE_RENT_DUE";
    public const string TenancyEnding = "ESTATE_TENANCY_ENDING";
    public const string PoliceVerification = "ESTATE_POLICE_VERIFICATION";
    public const string RentAuthorityDue = "ESTATE_RENT_AUTHORITY_DUE";
    public const string DealStageChanged = "ESTATE_DEAL_STAGE_CHANGED";
    public const string VideoFailed = "ESTATE_VIDEO_FAILED";
}
