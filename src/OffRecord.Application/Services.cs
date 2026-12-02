using OffRecord.Domain;

namespace OffRecord.Application;

public sealed record PersonInput(
    string FirstName,
    string LastName,
    IReadOnlyList<string> Emails,
    string? Address,
    string? City,
    string? Region,
    string? PostalCode,
    string? Country,
    string? Phone,
    DateOnly? DateOfBirth,
    string? Letter,
    string? LetterEmail = null);

public sealed record FindingInput(string BrokerId, string Result);

public sealed record ScheduleInput(bool Enabled, DateOnly? StartDate, string? Frequency);

public sealed record MailInput(
    string Host,
    int Port,
    string Username,
    string From,
    string? Password,
    bool Armed,
    string Delivery);

public sealed record BrokerInput(
    string Name,
    string Email,
    string? Website,
    string? OptOutUrl,
    string? Region,
    string? Category);

public sealed class PeopleService(IOffRecordDatabase database)
{
    public IReadOnlyList<Person> List() => database.ListPeople();

    public Person Get(Guid id) => database.FindPerson(id) ?? throw new AppException("That person is not on file.", 404);

    public Person Save(Guid? id, PersonInput input)
    {
        var first = Require(input.FirstName, "First name");
        var last = Require(input.LastName, "Last name");
        MailSafety.RequireHeader(first, "First name");
        MailSafety.RequireHeader(last, "Last name");
        var emails = (input.Emails ?? [])
            .Select(email => email.Trim())
            .Where(email => email.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (emails.Count == 0)
        {
            throw new AppException("Add at least one email address.");
        }

        foreach (var email in emails)
        {
            MailSafety.RequireAddress(email, "Email address");
        }

        CheckOptional(input.Address, "Street address");
        CheckOptional(input.City, "City");
        CheckOptional(input.Region, "State or region");
        CheckOptional(input.PostalCode, "Postal code");
        CheckOptional(input.Country, "Country");
        CheckOptional(input.Phone, "Phone");
        if (!string.IsNullOrWhiteSpace(input.LetterEmail))
        {
            MailSafety.RequireAddress(input.LetterEmail.Trim(), "Email named in a letter");
        }

        var person = new Person
        {
            Id = id ?? Guid.NewGuid(),
            FirstName = first,
            LastName = last,
            Emails = emails,
            Address = Blank(input.Address),
            City = Blank(input.City),
            Region = Blank(input.Region),
            PostalCode = Blank(input.PostalCode),
            Country = Blank(input.Country),
            Phone = Blank(input.Phone),
            DateOfBirth = input.DateOfBirth,
            LetterEmail = Blank(input.LetterEmail),
            Letter = Parsing.LetterKind(input.Letter),
        };
        if (id is not null && database.FindPerson(id.Value) is null)
        {
            throw new AppException("That person is not on file.", 404);
        }

        database.SavePerson(person);
        return person;
    }

    public void Delete(Guid id)
    {
        if (database.FindPerson(id) is null)
        {
            throw new AppException("That person is not on file.", 404);
        }

        database.DeletePerson(id);
    }

    private static string Require(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new AppException($"{field} is required.");
        }

        return value.Trim();
    }

    private static void CheckOptional(string? value, string field)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            MailSafety.RequireHeader(value, field);
        }
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class BrokerService(IOffRecordDatabase database)
{
    public IReadOnlyList<Broker> List() =>
        database.ListBrokers().Where(broker => !string.Equals(broker.Roster, "optout", StringComparison.OrdinalIgnoreCase)).ToList();

    public Broker Add(BrokerInput input)
    {
        var name = input.Name?.Trim() ?? "";
        MailSafety.RequireHeader(name, "Broker name");
        MailSafety.RequireAddress(input.Email?.Trim() ?? "", "Broker email");
        var id = Slug(name);
        if (database.FindBroker(id) is not null)
        {
            id = $"{id}-{Guid.NewGuid():N}"[..Math.Min(48, id.Length + 9)];
        }

        var broker = new Broker
        {
            Id = id,
            Name = name,
            Email = input.Email!.Trim(),
            Website = MailSafety.CleanHttpUrl(input.Website),
            OptOutUrl = MailSafety.CleanHttpUrl(input.OptOutUrl),
            Region = string.IsNullOrWhiteSpace(input.Region) ? "us" : input.Region.Trim().ToLowerInvariant(),
            Category = string.IsNullOrWhiteSpace(input.Category) ? "custom" : input.Category.Trim().ToLowerInvariant(),
            Custom = true,
        };
        database.AddBroker(broker);
        return broker;
    }

    private static string Slug(string name)
    {
        var chars = name.ToLowerInvariant().Select(character => char.IsLetterOrDigit(character) ? character : '-').ToArray();
        var slug = new string(chars).Trim('-');
        while (slug.Contains("--", StringComparison.Ordinal))
        {
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        }

        return string.IsNullOrEmpty(slug) ? "broker" : slug;
    }

    public IReadOnlySet<string> HiddenIds() => HiddenBrokers.Read(database);

    public void SetHidden(string brokerId, bool hidden)
    {
        var broker = database.FindBroker(brokerId.Trim()) ?? throw new AppException("That broker is not on file.", 404);
        var ids = HiddenBrokers.Read(database);
        if (hidden)
        {
            ids.Add(broker.Id);
        }
        else
        {
            ids.Remove(broker.Id);
        }

        HiddenBrokers.Write(database, ids);
    }
}

public static class HiddenBrokers
{
    public const string SettingKey = "brokers.hidden";

    public static HashSet<string> Read(IOffRecordDatabase database)
    {
        var raw = database.GetSetting(SettingKey);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var ids = System.Text.Json.JsonSerializer.Deserialize<List<string>>(raw) ?? [];
            return ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (System.Text.Json.JsonException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static void Write(IOffRecordDatabase database, IEnumerable<string> ids)
    {
        var list = ids.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        database.SetSetting(SettingKey, System.Text.Json.JsonSerializer.Serialize(list));
    }
}

public sealed class ReportService(IOffRecordDatabase database, IClock clock, IBrokerListingProbe probe)
{
    public SearchReport FileManual(Guid personId, IReadOnlyList<FindingInput> findings)
    {
        _ = database.FindPerson(personId) ?? throw new AppException("That person is not on file.", 404);
        var report = new SearchReport
        {
            Id = Guid.NewGuid(),
            PersonId = personId,
            SearchedAt = clock.UtcNow,
            SlotDate = null,
            Trigger = ReportTrigger.Manual,
            Findings = Normalize(findings),
        };
        database.SaveReport(report);
        return report;
    }

    public Task<SearchReport> CheckAsync(Guid personId, CancellationToken cancellationToken) =>
        CheckAsync(personId, ReportTrigger.Manual, null, null, cancellationToken);

    public Task<SearchReport> CheckAsync(Guid personId, ReportTrigger trigger, DateOnly? slot, CancellationToken cancellationToken) =>
        CheckAsync(personId, trigger, slot, null, cancellationToken);

    public async Task<SearchReport> CheckAsync(
        Guid personId,
        ReportTrigger trigger,
        DateOnly? slot,
        Func<Broker, SearchFinding, Task>? onChecked,
        CancellationToken cancellationToken,
        string roster = "catalog")
    {
        var person = database.FindPerson(personId) ?? throw new AppException("That person is not on file.", 404);
        var hidden = HiddenBrokers.Read(database);
        var wanted = string.IsNullOrWhiteSpace(roster) ? "catalog" : roster.Trim().ToLowerInvariant();
        var brokers = database.ListBrokers()
            .Where(broker => string.Equals(broker.Roster, wanted, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(broker.SearchUrl)
                && !hidden.Contains(broker.Id))
            .ToList();
        var findings = new SearchFinding[brokers.Count];
        await Parallel.ForEachAsync(
            brokers.Select((broker, index) => (broker, index)),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
            async (item, token) =>
            {
                var check = await probe.CheckAsync(person, item.broker, token);
                var finding = new SearchFinding
                {
                    BrokerId = item.broker.Id,
                    Result = check.Result,
                    Detail = check.Detail,
                    CheckedUrl = check.CheckedUrl,
                };
                findings[item.index] = finding;
                if (onChecked is not null)
                {
                    await onChecked(item.broker, finding);
                }
            });

        var report = new SearchReport
        {
            Id = Guid.NewGuid(),
            PersonId = personId,
            SearchedAt = clock.UtcNow,
            SlotDate = slot,
            Trigger = trigger,
            Scope = wanted,
            Findings = findings,
        };
        database.SaveReport(report);
        return report;
    }

    public SearchReport Correct(Guid reportId, string brokerId, string result)
    {
        _ = Get(reportId);
        var parsed = Parsing.Finding(result);
        if (parsed == FindingResult.NotChecked)
        {
            throw new AppException("Choose listed or not listed.");
        }

        var id = brokerId.Trim();
        _ = database.FindBroker(id) ?? throw new AppException("That broker is not on file.", 404);
        database.UpdateFinding(reportId, id, parsed, "You marked this by hand.");
        return Get(reportId);
    }

    public SearchReport Get(Guid id) => database.FindReport(id) ?? throw new AppException("That report is not on file.", 404);

    public IReadOnlyList<SearchReport> List(Guid personId, string? scope = null)
    {
        _ = database.FindPerson(personId) ?? throw new AppException("That person is not on file.", 404);
        var wanted = string.IsNullOrWhiteSpace(scope) ? "catalog" : scope.Trim().ToLowerInvariant();
        if (wanted is not ("catalog" or "optout" or "all"))
        {
            wanted = "catalog";
        }

        return database.ListReports(personId, wanted);
    }

    private IReadOnlyList<SearchFinding> Normalize(IReadOnlyList<FindingInput> findings)
    {
        var brokers = database.ListBrokers().Select(broker => broker.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<SearchFinding>();
        foreach (var finding in findings)
        {
            var id = finding.BrokerId?.Trim() ?? "";
            if (!brokers.Contains(id))
            {
                throw new AppException($"Unknown broker '{id}'.");
            }

            if (!seen.Add(id))
            {
                continue;
            }

            var result = Parsing.Finding(finding.Result);
            if (result == FindingResult.NotChecked)
            {
                continue;
            }

            list.Add(new SearchFinding { BrokerId = id, Result = result });
        }

        return list;
    }
}

public sealed record LetterPreview(string BrokerId, string BrokerName, string To, string From, string ReplyTo, string Subject, string Body);

public sealed record RemovalBatch(int Recorded, int Sent, int Outbox, int Failed, IReadOnlyList<RemovalRequest> Removals, int Gmail = 0);

public sealed class RemovalService(IOffRecordDatabase database, IRemovalDispatcher dispatcher, IUnsubscribeLog log)
{
    public const int MaxPerReport = 100;
    public TimeSpan Gap { get; init; } = TimeSpan.FromSeconds(2);

    public IReadOnlyList<LetterPreview> Preview(Guid reportId)
    {
        var (person, report, listed) = Load(reportId);
        var from = FromAddress();
        return listed.Select(broker =>
        {
            var letter = LetterComposer.Compose(person, broker, from);
            return new LetterPreview(broker.Id, broker.Name, letter.To, letter.From, letter.ReplyTo, letter.Subject, letter.Body);
        }).ToList();
    }

    public async Task<RemovalBatch> SendAsync(Guid reportId, bool again, CancellationToken cancellationToken)
    {
        RequireDeliveryReady();
        var (person, report, listed) = Load(reportId);
        var waiting = again ? listed : OpenForRemoval(report, listed);
        if (!again && waiting.Count == 0 && listed.Count > 0)
        {
            throw new AppException("These removals are already marked. Uncheck Requested removal on a broker to send that one again.");
        }

        if (waiting.Count > MaxPerReport)
        {
            throw new AppException($"This report has {waiting.Count} listed brokers. Mark at most {MaxPerReport} before sending.");
        }

        var (saved, sent, outbox, failed, gmail) = await DispatchAsync(person, report, waiting, cancellationToken);
        return new RemovalBatch(saved.Count, sent, outbox, failed, saved, gmail);
    }

    public async Task<RemovalBatch> SendListedAsync(Guid reportId, CancellationToken cancellationToken)
    {
        RequireDeliveryReady();
        var (person, report, listed) = Load(reportId);
        var ready = OpenForRemoval(report, listed)
            .Where(broker => !string.IsNullOrWhiteSpace(broker.Email))
            .ToList();
        var (saved, sent, outbox, failed, gmail) = await DispatchAsync(person, report, ready, cancellationToken);
        return new RemovalBatch(saved.Count, sent, outbox, failed, saved, gmail);
    }

    private static List<Broker> OpenForRemoval(SearchReport report, IReadOnlyList<Broker> listed)
    {
        var held = report.Findings
            .Where(finding => finding.RemovalRequested)
            .Select(finding => finding.BrokerId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return listed.Where(broker => !held.Contains(broker.Id)).ToList();
    }

    private void RequireDeliveryReady()
    {
        var settings = database.GetMailSettings();
        if (settings.Delivery == DeliveryMode.Smtp && !settings.Armed)
        {
            throw new AppException("Sending is off. Arm it on the Mail page, or switch delivery to drafts to record letters without mailing them.");
        }

        if (settings.PlacesInGmail && (!MailSettings.IsGmailAddress(settings.GmailAccount()) || string.IsNullOrEmpty(settings.ProtectedPassword)))
        {
            throw new AppException("Gmail drafts need the Gmail address and an app password on the Mail page. The account password will not work.");
        }
    }

    private async Task<(List<RemovalRequest> Saved, int Sent, int Outbox, int Failed, int Gmail)> DispatchAsync(
        Person person,
        SearchReport report,
        IReadOnlyList<Broker> brokers,
        CancellationToken cancellationToken)
    {
        var settings = database.GetMailSettings();
        var pause = settings.Delivery == DeliveryMode.Smtp && settings.Armed && Gap > TimeSpan.Zero;
        var from = FromAddress();
        var saved = new List<RemovalRequest>();
        var sent = 0;
        var outbox = 0;
        var gmail = 0;
        var failed = 0;
        for (var index = 0; index < brokers.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (index > 0 && pause)
            {
                await Task.Delay(Gap, cancellationToken);
            }

            var broker = brokers[index];
            database.SetRemovalRequested(report.Id, broker.Id, true);
            ComposedLetter letter;
            try
            {
                letter = LetterComposer.Compose(person, broker, from);
            }
            catch (InvalidOperationException exception)
            {
                var message = SafeError(exception);
                saved.Add(Store(person, report, broker, new ComposedLetter(broker.Email, from, person.Emails.FirstOrDefault() ?? from, "(not sent)", ""), RemovalStatus.Failed, message));
                log.Write("unsubscribe", broker.Name, "failed", message);
                failed++;
                continue;
            }

            try
            {
                var result = await dispatcher.DispatchAsync(letter, cancellationToken);
                var status = StatusOf(result.Outcome);
                saved.Add(Store(person, report, broker, letter, status, null));
                log.Write("unsubscribe", broker.Name, Parsing.RemovalStatusName(status), null);
                Count(status, ref sent, ref outbox, ref gmail);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var message = SafeError(exception);
                saved.Add(Store(person, report, broker, letter, RemovalStatus.Failed, message));
                log.Write("unsubscribe", broker.Name, "failed", message);
                failed++;
            }
        }

        return (saved, sent, outbox, failed, gmail);
    }

    private static RemovalStatus StatusOf(DispatchOutcome outcome) => outcome switch
    {
        DispatchOutcome.Sent => RemovalStatus.Sent,
        DispatchOutcome.GmailDraft => RemovalStatus.GmailDraft,
        _ => RemovalStatus.SavedToOutbox,
    };

    private static void Count(RemovalStatus status, ref int sent, ref int outbox, ref int gmail)
    {
        if (status == RemovalStatus.Sent)
        {
            sent++;
        }
        else if (status == RemovalStatus.GmailDraft)
        {
            gmail++;
        }
        else
        {
            outbox++;
        }
    }

    public async Task<RemovalRequest> SendOneAsync(Guid reportId, string brokerId, CancellationToken cancellationToken)
    {
        RequireDeliveryReady();
        var report = database.FindReport(reportId) ?? throw new AppException("That report is not on file.", 404);
        var person = database.FindPerson(report.PersonId) ?? throw new AppException("That person is not on file.", 404);
        var broker = database.FindBroker(brokerId.Trim()) ?? throw new AppException("That broker is not on file.", 404);
        if (string.IsNullOrWhiteSpace(broker.Email))
        {
            var message = "That broker has no removal email. Open the removal page instead.";
            log.Write("unsubscribe", broker.Name, "failed", message);
            throw new AppException(message);
        }

        var marked = report.Findings.Any(finding => finding.BrokerId.Equals(broker.Id, StringComparison.OrdinalIgnoreCase) && finding.RemovalRequested);
        var logged = database.ListRemovals(null, report.Id)
            .Any(removal => removal.BrokerId.Equals(broker.Id, StringComparison.OrdinalIgnoreCase) && removal.Status != RemovalStatus.Requested);
        if (marked && logged)
        {
            var message = "A removal for this broker is already logged. Uncheck Requested removal to send it again.";
            log.Write("unsubscribe", broker.Name, "failed", message);
            throw new AppException(message);
        }

        database.SetRemovalRequested(report.Id, broker.Id, true);

        var from = FromAddress();
        ComposedLetter letter;
        try
        {
            letter = LetterComposer.Compose(person, broker, from);
        }
        catch (InvalidOperationException exception)
        {
            var message = SafeError(exception);
            log.Write("unsubscribe", broker.Name, "failed", message);
            return Store(person, report, broker, new ComposedLetter(broker.Email, from, person.Emails.FirstOrDefault() ?? from, "(not sent)", ""), RemovalStatus.Failed, message);
        }

        try
        {
            var result = await dispatcher.DispatchAsync(letter, cancellationToken);
            var status = StatusOf(result.Outcome);
            log.Write("unsubscribe", broker.Name, Parsing.RemovalStatusName(status), null);
            return Store(person, report, broker, letter, status, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var message = SafeError(exception);
            log.Write("unsubscribe", broker.Name, "failed", message);
            return Store(person, report, broker, letter, RemovalStatus.Failed, message);
        }
    }

    public RemovalRequest Confirm(Guid id, bool confirmed, string? note)
    {
        var removal = Get(id);
        if (confirmed)
        {
            database.SetRemovalOutcome(removal.Id, RemovalStatus.Confirmed, null);
            log.Write("confirmation", removal.BrokerName, "confirmed", null);
            return Get(id);
        }

        var error = string.IsNullOrWhiteSpace(note) ? "No confirmation came back." : note.Trim();
        if (error.Length > 300)
        {
            error = error[..300];
        }

        database.SetRemovalOutcome(removal.Id, removal.Status, error);
        log.Write("confirmation", removal.BrokerName, "error", error);
        return Get(id);
    }

    public void Note(Guid reportId, string brokerId, bool requested)
    {
        var report = database.FindReport(reportId) ?? throw new AppException("That report is not on file.", 404);
        var person = database.FindPerson(report.PersonId) ?? throw new AppException("That person is not on file.", 404);
        var id = brokerId.Trim();
        var broker = database.FindBroker(id) ?? throw new AppException("That broker is not on file.", 404);
        database.SetRemovalRequested(report.Id, broker.Id, requested);

        if (!requested)
        {
            database.DeleteRequestedRemoval(report.Id, broker.Id);
            return;
        }

        var already = database.ListRemovals(null, report.Id)
            .Any(removal => removal.BrokerId.Equals(broker.Id, StringComparison.OrdinalIgnoreCase));
        if (already)
        {
            return;
        }

        var reply = person.Emails.FirstOrDefault() ?? "outbox@offrecord.local";
        database.SaveRemoval(new RemovalRequest
        {
            Id = Guid.NewGuid(),
            PersonId = person.Id,
            ReportId = report.Id,
            BrokerId = broker.Id,
            BrokerName = broker.Name,
            CreatedAt = DateTimeOffset.UtcNow,
            To = string.IsNullOrWhiteSpace(broker.Email) ? (broker.OptOutUrl ?? "opt-out page") : broker.Email,
            From = reply,
            ReplyTo = reply,
            Subject = $"Removal requested for {person.FullName}",
            Body = "Removal requested by hand. No letter was sent from OffRecord.",
            Status = RemovalStatus.Requested,
        });
    }

    public RemovalRequest Get(Guid id) => database.FindRemoval(id) ?? throw new AppException("That letter is not on file.", 404);

    public IReadOnlyList<RemovalRequest> ListForPerson(Guid personId) => database.ListRemovals(personId, null);

    public IReadOnlyList<RemovalRequest> ListForReport(Guid reportId) => database.ListRemovals(null, reportId);

    private (Person Person, SearchReport Report, IReadOnlyList<Broker> Listed) Load(Guid reportId)
    {
        var report = database.FindReport(reportId) ?? throw new AppException("That report is not on file.", 404);
        var person = database.FindPerson(report.PersonId) ?? throw new AppException("That person is not on file.", 404);
        var listedIds = report.Listed.Select(finding => finding.BrokerId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listed = database.ListBrokers().Where(broker => listedIds.Contains(broker.Id)).ToList();
        return (person, report, listed);
    }

    private string FromAddress()
    {
        var settings = database.GetMailSettings();
        var from = string.IsNullOrWhiteSpace(settings.From) ? settings.Username : settings.From;
        if (string.IsNullOrWhiteSpace(from))
        {
            from = "outbox@offrecord.local";
        }

        MailSafety.RequireAddress(from, "From address");
        return from;
    }

    private RemovalRequest Store(Person person, SearchReport report, Broker broker, ComposedLetter letter, RemovalStatus status, string? error)
    {
        var request = new RemovalRequest
        {
            Id = Guid.NewGuid(),
            PersonId = person.Id,
            ReportId = report.Id,
            BrokerId = broker.Id,
            BrokerName = broker.Name,
            CreatedAt = DateTimeOffset.UtcNow,
            To = letter.To,
            From = letter.From,
            ReplyTo = letter.ReplyTo,
            Subject = letter.Subject,
            Body = letter.Body,
            Status = status,
            Error = error,
        };
        database.SaveRemoval(request);
        return request;
    }

    private static string SafeError(Exception exception)
    {
        var message = exception.Message ?? "The message was not accepted.";
        return message.Length > 300 ? message[..300] : message;
    }
}

public sealed class ScheduleService(IOffRecordDatabase database, IClock clock, ReportService reports, RemovalService removals)
{
    public ReRunSchedule Get(Guid personId)
    {
        _ = database.FindPerson(personId) ?? throw new AppException("That person is not on file.", 404);
        return database.GetSchedule(personId);
    }

    public (ReRunSchedule Schedule, DateOnly? Next) Save(Guid personId, ScheduleInput input)
    {
        _ = database.FindPerson(personId) ?? throw new AppException("That person is not on file.", 404);
        var frequency = Parsing.Frequency(input.Frequency);
        if (input.Enabled)
        {
            if (input.StartDate is null || frequency is null)
            {
                throw new AppException("Choose a start date and a frequency before turning re-runs on.");
            }
        }

        var schedule = new ReRunSchedule
        {
            PersonId = personId,
            Enabled = input.Enabled,
            StartDate = input.StartDate,
            Frequency = frequency,
        };
        database.SaveSchedule(schedule);
        var row = database.ListSchedules().First(item => item.Person.Id == personId);
        return (schedule, ScheduleMath.NextRun(schedule, clock.Today, row.LastSlot));
    }

    public async Task<int> RunDueAsync(CancellationToken cancellationToken)
    {
        var ran = 0;
        foreach (var row in database.ListSchedules())
        {
            var due = ScheduleMath.DueSlot(row.Schedule, clock.Today, row.LastSlot);
            if (due is null)
            {
                continue;
            }

            var report = await reports.CheckAsync(row.Person.Id, ReportTrigger.Scheduled, due.Value, cancellationToken);
            var settings = database.GetMailSettings();
            if (settings.Armed && settings.Delivery == DeliveryMode.Smtp && report.Listed.Any())
            {
                await removals.SendAsync(report.Id, again: false, cancellationToken);
            }

            ran++;
        }

        return ran;
    }
}

public sealed class MailService(IOffRecordDatabase database, ISecretProtector protector)
{
    public MailSettings Get() => database.GetMailSettings();

    public MailSettings Save(MailInput input)
    {
        if (input.Port is < 1 or > 65535)
        {
            throw new AppException("Port must be between 1 and 65535.");
        }

        var current = database.GetMailSettings();
        var delivery = Parsing.Delivery(input.Delivery);
        string? protectedPassword = current.ProtectedPassword;
        if (!string.IsNullOrEmpty(input.Password))
        {
            protectedPassword = protector.Protect(MailSafety.NormalizeAppPassword(input.Password));
        }

        var from = input.From?.Trim() ?? "";
        var username = input.Username?.Trim() ?? "";
        var host = input.Host?.Trim() ?? "";
        if (from.Length > 0)
        {
            MailSafety.RequireAddress(from, "From address");
        }

        if (username.Length > 0 && username.Contains('@'))
        {
            MailSafety.RequireAddress(username, "Username");
        }

        if (delivery != DeliveryMode.Smtp && !string.IsNullOrEmpty(protectedPassword) && MailSettings.IsGmailAddress(username.Length > 0 ? username : from))
        {
            delivery = DeliveryMode.GmailDrafts;
        }

        if (input.Armed)
        {
            if (delivery != DeliveryMode.Smtp)
            {
                throw new AppException("Arm sending only when delivery is SMTP.");
            }

            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(from) || string.IsNullOrEmpty(protectedPassword))
            {
                throw new AppException("Host, username, from address, and an app password are required before sending is armed.");
            }
        }

        var settings = new MailSettings
        {
            Host = host,
            Port = input.Port,
            Username = username,
            From = from,
            ProtectedPassword = protectedPassword,
            Armed = input.Armed,
            Delivery = delivery,
        };
        database.SaveMailSettings(settings);
        return settings;
    }
}

public static class PrivacyDesk
{
    public static readonly IReadOnlyList<(string Id, string Name, string Url, string Note)> Bureaus =
    [
        ("equifax", "Equifax", "https://www.equifax.com/personal/credit-report-services/credit-freeze/", "Place or lift a security freeze."),
        ("experian", "Experian", "https://www.experian.com/freeze/center.html", "Place or lift a security freeze."),
        ("transunion", "TransUnion", "https://www.transunion.com/credit-freeze", "Place or lift a security freeze."),
        ("innovis", "Innovis", "https://www.innovis.com/securityFreeze/index", "The fourth bureau. Freeze it too."),
        ("chexsystems", "ChexSystems", "https://www.chexsystems.com/security-freeze/place-freeze", "Freeze reports used to open bank accounts."),
        ("annualcreditreport", "AnnualCreditReport.com", "https://www.annualcreditreport.com/", "The official free weekly credit reports."),
    ];

    public const string ResultsAboutYou = "https://myactivity.google.com/results-about-you";
    public const string ResultsHelp = "https://support.google.com/websearch/answer/12719076";
}

public sealed class PrivacyService(IOffRecordDatabase database, IClock clock)
{
    public IReadOnlyList<FreezeNote> Freezes(Guid personId)
    {
        _ = database.FindPerson(personId) ?? throw new AppException("That person is not on file.", 404);
        var saved = database.GetFreezes(personId).ToDictionary(note => note.Bureau, StringComparer.OrdinalIgnoreCase);
        return PrivacyDesk.Bureaus.Select(bureau => saved.TryGetValue(bureau.Id, out var note)
            ? note
            : new FreezeNote { Bureau = bureau.Id, Status = FreezeStatus.NotYet }).ToList();
    }

    public FreezeNote SaveFreeze(Guid personId, string bureau, string status, DateOnly? notedOn)
    {
        _ = database.FindPerson(personId) ?? throw new AppException("That person is not on file.", 404);
        if (PrivacyDesk.Bureaus.All(item => !item.Id.Equals(bureau, StringComparison.OrdinalIgnoreCase)))
        {
            throw new AppException("Unknown bureau.");
        }

        var note = new FreezeNote
        {
            Bureau = bureau.ToLowerInvariant(),
            Status = Parsing.Freeze(status),
            NotedOn = notedOn ?? clock.Today,
        };
        database.SaveFreeze(personId, note);
        return note;
    }

    public IReadOnlyList<TrackedResult> Results(Guid personId)
    {
        _ = database.FindPerson(personId) ?? throw new AppException("That person is not on file.", 404);
        return database.ListTrackedResults(personId);
    }

    public TrackedResult AddResult(Guid personId, string url, string status)
    {
        _ = database.FindPerson(personId) ?? throw new AppException("That person is not on file.", 404);
        var clean = MailSafety.CleanHttpUrl(url) ?? throw new AppException("Paste an http or https link.");
        var normalized = (status ?? "").Trim().ToLowerInvariant();
        if (normalized is not ("requested" or "removed"))
        {
            throw new AppException("Mark a result as requested or removed.");
        }

        var result = new TrackedResult
        {
            Id = Guid.NewGuid(),
            Url = clean,
            Status = normalized,
            NotedOn = clock.Today,
        };
        database.AddTrackedResult(personId, result);
        return result;
    }
}

public sealed record DeskPerson(
    Person Person,
    DateTimeOffset? LastReportAt,
    int ListedCount,
    bool ScheduleEnabled,
    string? Frequency,
    DateOnly? NextRun);

public sealed class DashboardService(IOffRecordDatabase database, IClock clock)
{
    public IReadOnlyList<DeskPerson> People()
    {
        return database.ListSchedules().Select(row =>
        {
            var catalog = database.LatestReport(row.Person.Id, "catalog");
            var optOut = database.LatestReport(row.Person.Id, "optout");
            var latestAt = catalog?.SearchedAt;
            if (optOut is not null && (latestAt is null || optOut.SearchedAt > latestAt))
            {
                latestAt = optOut.SearchedAt;
            }

            return new DeskPerson(
                row.Person,
                latestAt,
                (catalog?.Listed.Count() ?? 0) + (optOut?.Listed.Count() ?? 0),
                row.Schedule.Enabled,
                Parsing.FrequencyName(row.Schedule.Frequency),
                ScheduleMath.NextRun(row.Schedule, clock.Today, row.LastSlot));
        }).ToList();
    }
}

public sealed record BrokerHistory(
    Broker Broker,
    IReadOnlyList<(Guid ReportId, DateTimeOffset SearchedAt, FindingResult Result, bool RemovalRequested)> Results,
    RemovalRequest? LastRemoval);

public sealed class CaseFileService(IOffRecordDatabase database)
{
    public IReadOnlyList<BrokerHistory> History(Guid personId)
    {
        _ = database.FindPerson(personId) ?? throw new AppException("That person is not on file.", 404);
        var reports = database.ListReports(personId, "all");
        var removals = database.ListRemovals(personId, null);
        var brokers = database.ListBrokers().ToDictionary(broker => broker.Id, StringComparer.OrdinalIgnoreCase);
        var ids = reports.SelectMany(report => report.Findings.Select(finding => finding.BrokerId))
            .Concat(removals.Select(removal => removal.BrokerId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rows = new List<BrokerHistory>();
        foreach (var id in ids)
        {
            if (!brokers.TryGetValue(id, out var broker))
            {
                continue;
            }

            var results = reports
                .Select(report => (report, finding: report.Findings.FirstOrDefault(item => item.BrokerId.Equals(id, StringComparison.OrdinalIgnoreCase))))
                .Where(pair => pair.finding is not null)
                .Select(pair => (pair.report.Id, pair.report.SearchedAt, pair.finding!.Result, pair.finding.RemovalRequested))
                .ToList();
            var last = removals.Where(removal => removal.BrokerId.Equals(id, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(removal => removal.CreatedAt)
                .FirstOrDefault();
            rows.Add(new BrokerHistory(broker, results, last));
        }

        return rows.OrderBy(row => row.Broker.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
