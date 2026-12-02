namespace OffRecord.Domain;

public enum LetterKind
{
    Generic,
    Gdpr,
    Ccpa,
}

public enum FindingResult
{
    NotChecked,
    Listed,
    NotListed,
}

public enum ReportTrigger
{
    Manual,
    Scheduled,
}

public enum RemovalStatus
{
    Sent,
    SavedToOutbox,
    GmailDraft,
    Failed,
    Requested,
    Confirmed,
}

public enum Frequency
{
    Weekly,
    Biweekly,
    TwiceAMonth,
    Monthly,
    Quarterly,
}

public enum DeliveryMode
{
    Outbox,
    Smtp,
    GmailDrafts,
}

public enum FreezeStatus
{
    NotYet,
    Frozen,
    Checked,
}

public sealed record Person
{
    public required Guid Id { get; init; }
    public required string FirstName { get; init; }
    public required string LastName { get; init; }
    public required IReadOnlyList<string> Emails { get; init; }
    public string? Address { get; init; }
    public string? City { get; init; }
    public string? Region { get; init; }
    public string? PostalCode { get; init; }
    public string? Country { get; init; }
    public string? Phone { get; init; }
    public DateOnly? DateOfBirth { get; init; }
    public string? LetterEmail { get; init; }
    public LetterKind Letter { get; init; } = LetterKind.Generic;

    public string FullName => $"{FirstName} {LastName}".Trim();
}

public sealed record Broker
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Email { get; init; }
    public string? Website { get; init; }
    public string? OptOutUrl { get; init; }
    public string? SearchUrl { get; init; }
    public required string Region { get; init; }
    public required string Category { get; init; }
    public bool Custom { get; init; }
    public string Roster { get; init; } = "catalog";
    public IReadOnlyList<string> AsksFor { get; init; } = [];
}

public sealed record SearchFinding
{
    public required string BrokerId { get; init; }
    public required FindingResult Result { get; init; }
    public string? Detail { get; init; }
    public string? CheckedUrl { get; init; }
    public bool RemovalRequested { get; init; }
}

public sealed record SearchReport
{
    public required Guid Id { get; init; }
    public required Guid PersonId { get; init; }
    public required DateTimeOffset SearchedAt { get; init; }
    public DateOnly? SlotDate { get; init; }
    public required ReportTrigger Trigger { get; init; }
    public string Scope { get; init; } = "catalog";
    public required IReadOnlyList<SearchFinding> Findings { get; init; }

    public IEnumerable<SearchFinding> Listed =>
        Findings.Where(finding => finding.Result == FindingResult.Listed);
}

public sealed record RemovalRequest
{
    public required Guid Id { get; init; }
    public required Guid PersonId { get; init; }
    public required Guid ReportId { get; init; }
    public required string BrokerId { get; init; }
    public required string BrokerName { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string To { get; init; }
    public required string From { get; init; }
    public required string ReplyTo { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public required RemovalStatus Status { get; init; }
    public string? Error { get; init; }
}

public sealed record ReRunSchedule
{
    public required Guid PersonId { get; init; }
    public bool Enabled { get; init; }
    public DateOnly? StartDate { get; init; }
    public Frequency? Frequency { get; init; }
}

public sealed record FreezeNote
{
    public required string Bureau { get; init; }
    public FreezeStatus Status { get; init; } = FreezeStatus.NotYet;
    public DateOnly? NotedOn { get; init; }
}

public sealed record TrackedResult
{
    public required Guid Id { get; init; }
    public required string Url { get; init; }
    public required string Status { get; init; }
    public required DateOnly NotedOn { get; init; }
}

public sealed record ComposedLetter(string To, string From, string ReplyTo, string Subject, string Body);
