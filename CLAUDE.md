# zeronova-real-estate — orientation (read first)

The **Real Estate industry** of ZeroNova (Core T18, product `REAL_ESTATE`): the property dealer's stock, owners,
customers' requirements and the matching between them — later site visits, deals, owner transfers, agreements in Word,
brokerage and rentals. Built fresh for ZeroNova (not ported from Saarvix). Product overview: `../zeronova-core/CLAUDE.md`.

Design, decisions (D1–D16) and build order (M1–M5): [docs/real-estate-design.md](docs/real-estate-design.md). What is
built and its API: [docs/real-estate-service.md](docs/real-estate-service.md). Research behind it:
`../zeronova-app/reports/Property dealer apps research.md`.

## Stack

.NET 10 · HotChocolate 16 · MongoDB · the ZeroNova packages (MediatR, messaging/outbox, security). Same skeleton as
zeronova-study.

## Layout

```
ZeroNovaRealEstate.Api/            Program, Supabase auth, [RequirePermission], GraphQL (Graphql/EstateResolvers.cs)
ZeroNovaRealEstate.Application/    Features/{Properties,Parties,Requirements,Matching,Enquiries,Customers,Videos,Settings,Deleted,Common}, interfaces
ZeroNovaRealEstate.Domain/         Documents (re_* collections)
ZeroNovaRealEstate.Infrastructure/ repositories, indexes, the hold sweep, the delete purge, the privacy map, installers
ZeroNovaRealEstate.Models/         DTOs, inputs, enums, permissions (EstatePermissions), options, events
ZeroNovaRealEstate.PubSub/         producers (agents' bells, contacts and enquiries for zeronova-lead), the lead-enquiry consumer
ZeroNovaRealEstate.Tests/          xUnit + Mongo2Go, the real handlers
```

## Rules

- **Every field needs the Real Estate industry** (`products` claim has `REAL_ESTATE`) and a `P…` permission
  (`EstatePermissions`). Owners' details only with `POWV`; requirements and matches are an agent's own unless `PRQV`.
- **Customers stay in zeronova-lead.** A requirement points at the lead; never copy the CRM here.
- **Company-scoped repositories.** The `companyId` overloads only for jobs with no caller; a cross-tenant read only in a
  named repository method (`HoldsEndedAsync`).
- **Matching lives in `MatchEngine`** and runs on every property or requirement save, confirm and hold release. A
  match shown, interested or rejected is history and is never offered again.
- **Aadhaar and PAN are sealed** with the shared `Encryption:Key`; only the last four are kept in clear. A missing or
  placeholder key keeps the service up and refuses only the identity numbers. They are shown and printed masked
  (`IdentityMask`: `XXXX XXXX 9012`, `XXXXXX234F`); an agreement prints them in full only with `fullIdentityNumbers`
  and POWV, logged with ids (PS-5.9). The dealer's own PAN is sealed too; the GSTIN stays in clear (design §11).
  Key versions (PS-5.6): `Encryption:Key` is version 1, `Encryption:Keys:<N>` / `Encryption:PrimaryVersion` add more;
  the re-seal job (`Encryption:Reseal:*`, off by default, a dry run by default) moves every element in
  `EstateSecretTargets` to the primary key — a new sealed element goes on that list in the same change.
- **Videos live in zeronova-media** (client `real-estate`, D36): never store or return a playable URL; a grant is asked
  per play. A missing `Media:ClientKey` keeps the service up and refuses only the video operations.
- **Staff delete is soft, with a day** (PS-2.4, design §9): `SoftDeleteAsync` sets `deletedAt` / `deletedBy`; the daily
  purge removes rows older than `DeletePurge:Days`. A person or requirement on a deal, tenancy or brokerage bill is a
  legal record and is never deleted (`EstateLegalRecords`).
- **Company exit** (PS-4.4, design §12): `POST /internal/privacy/erase-company` deletes every row of the company in every
  collection, legal records too, after its photos and papers in zeronova-document-helper (`Documents:InternalUrl`).
- Money and sizes are `Decimal128` in Mongo (range queries). Sizes keep their unit and a sq ft value.
- Logs and traces (T00b): `builder.AddZeroNovaObservability()` from `ZeroNova_Packages.Observability` — JSON logs for
  Cloud Logging, redacted; OTel traces when `OTEL_EXPORTER_OTLP_ENDPOINT` is set (zeronova-k8s `docs/observability.md`).
  Log ids, never a phone, email, token, OTP or body. CI/CD stays with the owner. The anonymous share-page enquiry is
  limited per client address (`PublicWriteLimits`, off by default, on in Development; PS-5.8, design §11).
- Reply to the owner in Hinglish; write code, docs and commit messages in English.

## Run locally

```bash
dotnet test ZeroNovaRealEstate.slnx
dotnet run --project ZeroNovaRealEstate.Api
```
