using OffRecord.Domain;

namespace OffRecord.Application;

public static class Parsing
{
    public static LetterKind LetterKind(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "generic" => Domain.LetterKind.Generic,
        "gdpr" => Domain.LetterKind.Gdpr,
        "ccpa" => Domain.LetterKind.Ccpa,
        _ => throw new AppException("Letter must be generic, gdpr, or ccpa."),
    };

    public static string LetterKindName(LetterKind kind) => kind switch
    {
        Domain.LetterKind.Gdpr => "gdpr",
        Domain.LetterKind.Ccpa => "ccpa",
        _ => "generic",
    };

    public static FindingResult Finding(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "listed" => FindingResult.Listed,
        "not_listed" or "notlisted" => FindingResult.NotListed,
        "not_checked" or "notchecked" => FindingResult.NotChecked,
        _ => throw new AppException("A broker result must be listed, not_listed, or not_checked."),
    };

    public static string FindingName(FindingResult result) => result switch
    {
        FindingResult.Listed => "listed",
        FindingResult.NotListed => "not_listed",
        _ => "not_checked",
    };

    public static Frequency? Frequency(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "weekly" => Domain.Frequency.Weekly,
            "biweekly" => Domain.Frequency.Biweekly,
            "twice_a_month" or "twiceamonth" => Domain.Frequency.TwiceAMonth,
            "monthly" => Domain.Frequency.Monthly,
            "quarterly" or "every_3_months" => Domain.Frequency.Quarterly,
            _ => throw new AppException("Frequency must be weekly, biweekly, twice a month, monthly, or every 3 months."),
        };
    }

    public static string? FrequencyName(Frequency? frequency) => frequency switch
    {
        Domain.Frequency.Weekly => "weekly",
        Domain.Frequency.Biweekly => "biweekly",
        Domain.Frequency.TwiceAMonth => "twice_a_month",
        Domain.Frequency.Monthly => "monthly",
        Domain.Frequency.Quarterly => "quarterly",
        _ => null,
    };

    public static DeliveryMode Delivery(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "outbox" => DeliveryMode.Outbox,
        "smtp" => DeliveryMode.Smtp,
        "gmail" => DeliveryMode.GmailDrafts,
        _ => throw new AppException("Delivery must be outbox, gmail, or smtp."),
    };

    public static string DeliveryName(DeliveryMode mode) => mode switch
    {
        DeliveryMode.Smtp => "smtp",
        DeliveryMode.GmailDrafts => "gmail",
        _ => "outbox",
    };

    public static FreezeStatus Freeze(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "not_yet" => FreezeStatus.NotYet,
        "frozen" => FreezeStatus.Frozen,
        "checked" => FreezeStatus.Checked,
        _ => throw new AppException("Freeze status must be not_yet, frozen, or checked."),
    };

    public static string FreezeName(FreezeStatus status) => status switch
    {
        FreezeStatus.Frozen => "frozen",
        FreezeStatus.Checked => "checked",
        _ => "not_yet",
    };

    public static string ReportTriggerName(ReportTrigger trigger) =>
        trigger == ReportTrigger.Scheduled ? "scheduled" : "manual";

    public static string RemovalStatusName(RemovalStatus status) => status switch
    {
        RemovalStatus.Sent => "sent",
        RemovalStatus.SavedToOutbox => "saved_to_outbox",
        RemovalStatus.GmailDraft => "gmail_draft",
        RemovalStatus.Requested => "requested",
        RemovalStatus.Confirmed => "confirmed",
        _ => "failed",
    };
}
