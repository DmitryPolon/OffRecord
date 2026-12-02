using OffRecord.Domain;

namespace OffRecord.Application;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
    DateOnly Today { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
}

public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedText);
}

public enum DispatchOutcome
{
    Sent,
    SavedToOutbox,
    GmailDraft,
}

public sealed record DispatchResult(DispatchOutcome Outcome, string? Error);

public sealed record GmailDraftReceipt(string Account, string Folder, string? Uid, int Count, string To, string Subject);

public interface IRemovalDispatcher
{
    Task<DispatchResult> DispatchAsync(ComposedLetter letter, CancellationToken cancellationToken);

    Task<GmailDraftReceipt> PlaceGmailTestDraftAsync(CancellationToken cancellationToken);
}

public interface IUnsubscribeLog
{
    void Write(string kind, string broker, string outcome, string? error);
    IReadOnlyList<UnsubscribeLogEntry> Recent(int limit);
}

public sealed record UnsubscribeLogEntry(DateTimeOffset At, string Kind, string Broker, string Outcome, string Error);

public sealed class MailSettings
{
    public string Host { get; init; } = "";
    public int Port { get; init; } = 587;
    public string Username { get; init; } = "";
    public string From { get; init; } = "";
    public string? ProtectedPassword { get; init; }
    public bool Armed { get; init; }
    public DeliveryMode Delivery { get; init; } = DeliveryMode.Outbox;

    public bool PasswordSet => !string.IsNullOrEmpty(ProtectedPassword);

    public bool PlacesInGmail =>
        Delivery == DeliveryMode.GmailDrafts
        || (PasswordSet && !(Delivery == DeliveryMode.Smtp && Armed) && (IsGmailAddress(Username) || IsGmailAddress(From)));

    public string GmailAccount()
    {
        if (IsGmailAddress(Username))
        {
            return Username.Trim();
        }

        if (IsGmailAddress(From))
        {
            return From.Trim();
        }

        return (string.IsNullOrWhiteSpace(Username) ? From : Username).Trim();
    }

    public static bool IsGmailAddress(string? value)
    {
        var address = value?.Trim() ?? "";
        return address.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase)
            || address.EndsWith("@googlemail.com", StringComparison.OrdinalIgnoreCase);
    }
}

public interface IOffRecordDatabase
{
    void Migrate();
    string DataDirectory { get; }
    int CountBrokers();
    void ReplaceSeedBrokers(IReadOnlyList<Broker> brokers);
    void ReplaceOptOutBrokers(IReadOnlyList<Broker> brokers);
    IReadOnlyList<Broker> ListBrokers();
    Broker? FindBroker(string id);
    void AddBroker(Broker broker);

    IReadOnlyList<Person> ListPeople();
    Person? FindPerson(Guid id);
    void SavePerson(Person person);
    void DeletePerson(Guid id);

    ReRunSchedule GetSchedule(Guid personId);
    void SaveSchedule(ReRunSchedule schedule);
    IReadOnlyList<ScheduleRow> ListSchedules();

    void SaveReport(SearchReport report);
    void UpdateFinding(Guid reportId, string brokerId, FindingResult result, string detail);
    void SetRemovalRequested(Guid reportId, string brokerId, bool requested);
    SearchReport? FindReport(Guid id);
    IReadOnlyList<SearchReport> ListReports(Guid personId, string scope = "catalog");
    SearchReport? LatestReport(Guid personId, string scope = "catalog");

    void SaveRemoval(RemovalRequest request);
    RemovalRequest? FindRemoval(Guid id);
    IReadOnlyList<RemovalRequest> ListRemovals(Guid? personId, Guid? reportId);
    bool ReportHasRemovals(Guid reportId);
    void DeleteRequestedRemoval(Guid reportId, string brokerId);
    void SetRemovalOutcome(Guid id, RemovalStatus status, string? error);

    MailSettings GetMailSettings();
    void SaveMailSettings(MailSettings settings);
    string? GetSetting(string key);
    void SetSetting(string key, string value);

    IReadOnlyList<FreezeNote> GetFreezes(Guid personId);
    void SaveFreeze(Guid personId, FreezeNote note);
    IReadOnlyList<TrackedResult> ListTrackedResults(Guid personId);
    void AddTrackedResult(Guid personId, TrackedResult result);
}

public sealed record ScheduleRow(Person Person, ReRunSchedule Schedule, DateOnly? LastSlot);

public sealed class AppException : Exception
{
    public AppException(string message, int status = 400) : base(message)
    {
        Status = status;
    }

    public int Status { get; }
}
