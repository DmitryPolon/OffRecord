using System.Text.Json;
using OffRecord.Application;
using OffRecord.Domain;
using OffRecord.Infrastructure;

namespace OffRecord.Api;

public static class ApiEndpoints
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api");
        api.MapGet("/health", () => Results.Ok(new { ok = true }));
        api.MapGet("/checks", (IBrokerListingProbe probe) => Results.Ok(probe.Engine));

        api.MapGet("/dashboard", (DashboardService desk, IOffRecordDatabase database, MailService mail) =>
        {
            var settings = mail.Get();
            return Results.Ok(new
            {
                brokerCount = database.CountBrokers(),
                armed = settings.Armed,
                delivery = settings.PlacesInGmail ? "gmail" : Parsing.DeliveryName(settings.Delivery),
                dataDirectory = database.DataDirectory,
                otherDataDirectory = desk.People().Count == 0 ? OffRecordPaths.OtherHomeWithData(database.DataDirectory) : null,
                people = desk.People().Select(PersonCard),
            });
        });

        api.MapGet("/brokers", (BrokerService brokers) =>
        {
            var hidden = brokers.HiddenIds();
            return Results.Ok(brokers.List().Select(broker => BrokerJson(broker, hidden.Contains(broker.Id))));
        });
        api.MapPost("/brokers", (BrokerBody body, BrokerService brokers) =>
        {
            var broker = brokers.Add(new BrokerInput(body.Name ?? "", body.Email ?? "", body.Website, body.OptOutUrl, body.Region, body.Category));
            return Results.Ok(BrokerJson(broker, false));
        });
        api.MapPut("/brokers/{id}/visibility", (string id, VisibilityBody body, BrokerService brokers) =>
        {
            brokers.SetHidden(id, body.Hidden);
            return Results.NoContent();
        });

        api.MapGet("/people", (PeopleService people) => Results.Ok(people.List().Select(PersonJson)));
        api.MapGet("/people/{id:guid}", (Guid id, PeopleService people) => Results.Ok(PersonJson(people.Get(id))));
        api.MapPost("/people", (PersonBody body, PeopleService people) =>
            Results.Ok(PersonJson(people.Save(null, ToInput(body)))));
        api.MapPut("/people/{id:guid}", (Guid id, PersonBody body, PeopleService people) =>
            Results.Ok(PersonJson(people.Save(id, ToInput(body)))));
        api.MapDelete("/people/{id:guid}", (Guid id, PeopleService people) =>
        {
            people.Delete(id);
            return Results.NoContent();
        });

        api.MapGet("/people/{id:guid}/schedule", (Guid id, ScheduleService schedules, IOffRecordDatabase database, IClock clock) =>
        {
            var schedule = schedules.Get(id);
            var last = database.ListSchedules().First(row => row.Person.Id == id).LastSlot;
            return Results.Ok(ScheduleJson(schedule, ScheduleMath.NextRun(schedule, clock.Today, last)));
        });
        api.MapPut("/people/{id:guid}/schedule", (Guid id, ScheduleBody body, ScheduleService schedules) =>
        {
            var (schedule, next) = schedules.Save(id, new ScheduleInput(body.Enabled, body.StartDate, body.Frequency));
            return Results.Ok(ScheduleJson(schedule, next));
        });

        api.MapGet("/people/{id:guid}/reports", (Guid id, string? scope, ReportService reports) =>
            Results.Ok(reports.List(id, scope).Select(ReportJson)));
        api.MapGet("/opt-out", (IOffRecordDatabase database) => Results.Ok(OptOutJson(database)));
        api.MapPost("/people/{id:guid}/opt-out/check", async (Guid id, HttpContext context, ReportService reports, CancellationToken cancellationToken) =>
        {
            context.Response.ContentType = "application/x-ndjson; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache";
            var write = new SemaphoreSlim(1, 1);
            var report = await reports.CheckAsync(id, ReportTrigger.Manual, null, async (broker, finding) =>
            {
                var line = JsonSerializer.Serialize(new
                {
                    brokerId = finding.BrokerId,
                    name = broker.Name,
                    result = Parsing.FindingName(finding.Result),
                    detail = finding.Detail,
                    checkedUrl = finding.CheckedUrl,
                }) + "\n";
                await write.WaitAsync(cancellationToken);
                try
                {
                    await context.Response.WriteAsync(line, cancellationToken);
                    await context.Response.Body.FlushAsync(cancellationToken);
                }
                finally
                {
                    write.Release();
                }
            }, cancellationToken, "optout");
            await context.Response.WriteAsync(JsonSerializer.Serialize(new
            {
                reportId = report.Id,
                scope = report.Scope,
                listed = report.Findings.Count(finding => finding.Result == FindingResult.Listed),
                notListed = report.Findings.Count(finding => finding.Result == FindingResult.NotListed),
                notChecked = report.Findings.Count(finding => finding.Result == FindingResult.NotChecked),
            }) + "\n", cancellationToken);
        });
        api.MapPost("/people/{id:guid}/reports", (Guid id, ReportBody body, ReportService reports) =>
            Results.Ok(ReportJson(reports.FileManual(id, (body.Findings ?? []).Select(finding => new FindingInput(finding.BrokerId ?? "", finding.Result ?? "")).ToList()))));
        api.MapPost("/people/{id:guid}/reports/check", async (Guid id, HttpContext context, ReportService reports, CancellationToken cancellationToken) =>
        {
            context.Response.ContentType = "application/x-ndjson; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache";
            var write = new SemaphoreSlim(1, 1);
            var report = await reports.CheckAsync(id, ReportTrigger.Manual, null, async (broker, finding) =>
            {
                var line = JsonSerializer.Serialize(new
                {
                    brokerId = finding.BrokerId,
                    name = broker.Name,
                    result = Parsing.FindingName(finding.Result),
                    detail = finding.Detail,
                    checkedUrl = finding.CheckedUrl,
                }) + "\n";
                await write.WaitAsync(cancellationToken);
                try
                {
                    await context.Response.WriteAsync(line, cancellationToken);
                    await context.Response.Body.FlushAsync(cancellationToken);
                }
                finally
                {
                    write.Release();
                }
            }, cancellationToken);
            await context.Response.WriteAsync(JsonSerializer.Serialize(new
            {
                reportId = report.Id,
                listed = report.Findings.Count(finding => finding.Result == FindingResult.Listed),
                notListed = report.Findings.Count(finding => finding.Result == FindingResult.NotListed),
                notChecked = report.Findings.Count(finding => finding.Result == FindingResult.NotChecked),
            }) + "\n", cancellationToken);
        });
        api.MapPut("/reports/{id:guid}/findings/{brokerId}", (Guid id, string brokerId, FindingBody body, ReportService reports) =>
            Results.Ok(ReportJson(reports.Correct(id, brokerId, body.Result ?? ""))));
        api.MapPut("/reports/{id:guid}/findings/{brokerId}/removal", (Guid id, string brokerId, RemovalNoteBody body, RemovalService removals) =>
        {
            removals.Note(id, brokerId, body.Requested);
            return Results.NoContent();
        });
        api.MapGet("/reports/{id:guid}", (Guid id, ReportService reports) => Results.Ok(ReportJson(reports.Get(id))));
        api.MapPost("/reports/{id:guid}/preview", (Guid id, RemovalService removals) =>
            Results.Ok(removals.Preview(id)));
        api.MapPost("/reports/{id:guid}/removals", (Guid id, bool? again, RemovalService removals, CancellationToken cancellationToken) =>
            Send(removals, id, again ?? false, cancellationToken));
        api.MapPost("/reports/{id:guid}/removals/listed", async (Guid id, RemovalService removals, CancellationToken cancellationToken) =>
        {
            var batch = await removals.SendListedAsync(id, cancellationToken);
            return Results.Ok(new
            {
                batch.Recorded,
                batch.Sent,
                batch.Outbox,
                batch.Gmail,
                batch.Failed,
                removals = batch.Removals.Select(item => RemovalJson(item, includeBody: false)),
            });
        });
        api.MapPost("/reports/{id:guid}/removals/{brokerId}", async (Guid id, string brokerId, RemovalService removals, CancellationToken cancellationToken) =>
        {
            var saved = await removals.SendOneAsync(id, brokerId, cancellationToken);
            return Results.Ok(RemovalJson(saved, includeBody: false));
        });
        api.MapPost("/removals/{id:guid}/confirmation", (Guid id, ConfirmationBody body, RemovalService removals) =>
            Results.Ok(RemovalJson(removals.Confirm(id, body.Confirmed, body.Note), includeBody: true)));
        api.MapGet("/logs/unsubscribe", (IUnsubscribeLog log) => Results.Ok(log.Recent(80)));
        api.MapGet("/reports/{id:guid}/removals", (Guid id, RemovalService removals) =>
            Results.Ok(removals.ListForReport(id).Select(item => RemovalJson(item, includeBody: false))));
        api.MapGet("/removals/{id:guid}", (Guid id, RemovalService removals) => Results.Ok(RemovalJson(removals.Get(id), includeBody: true)));
        api.MapGet("/removals/{id:guid}/draft", (Guid id, RemovalService removals) =>
        {
            var letter = removals.Get(id);
            if (letter.Status == RemovalStatus.Requested)
            {
                throw new AppException("That note was marked by hand. There is no draft to open.");
            }

            var bytes = RemovalDispatcher.ToUnsentDraft(new ComposedLetter(letter.To, letter.From, letter.ReplyTo, letter.Subject, letter.Body));
            var fileName = $"offrecord-{letter.BrokerId}.eml";
            return Results.File(bytes, "message/rfc822", fileName);
        });
        api.MapGet("/people/{id:guid}/removals", (Guid id, RemovalService removals) =>
            Results.Ok(removals.ListForPerson(id).Select(item => RemovalJson(item, includeBody: false))));
        api.MapGet("/people/{id:guid}/casefile", (Guid id, CaseFileService cases, ReportService reports) =>
        {
            var history = cases.History(id);
            return Results.Ok(new
            {
                reports = reports.List(id, "all").Select(ReportJson),
                brokers = history.Select(row => new
                {
                    broker = BrokerJson(row.Broker),
                    results = row.Results.Select(result => new
                    {
                        reportId = result.ReportId,
                        searchedAt = result.SearchedAt,
                        result = Parsing.FindingName(result.Result),
                        removalRequested = result.RemovalRequested,
                    }),
                    lastRemoval = row.LastRemoval is null ? null : RemovalJson(row.LastRemoval, includeBody: false),
                }),
            });
        });

        api.MapGet("/mail", (MailService mail, IOffRecordDatabase database) => MailJson(mail.Get(), database.DataDirectory));
        api.MapPut("/mail", (MailBody body, MailService mail, IOffRecordDatabase database) =>
            MailJson(mail.Save(new MailInput(body.Host ?? "", body.Port, body.Username ?? "", body.From ?? "", body.Password, body.Armed, body.Delivery ?? "outbox")), database.DataDirectory));
        api.MapPost("/mail/draft-test", async (IRemovalDispatcher dispatcher, IUnsubscribeLog log, CancellationToken cancellationToken) =>
        {
            try
            {
                var receipt = await dispatcher.PlaceGmailTestDraftAsync(cancellationToken);
                log.Write("gmail-draft", receipt.Account, "gmail_draft", $"Placed in {receipt.Folder} through imap.gmail.com:993. That folder has {receipt.Count}.");
                return Results.Ok(new
                {
                    account = receipt.Account,
                    folder = receipt.Folder,
                    uid = receipt.Uid,
                    count = receipt.Count,
                    to = receipt.To,
                    subject = receipt.Subject,
                });
            }
            catch (Exception exception) when (exception is InvalidOperationException or AppException)
            {
                log.Write("gmail-draft", "Gmail", "error", exception.Message);
                throw;
            }
        });

        api.MapGet("/people/{id:guid}/privacy", (Guid id, PrivacyService privacy) => Results.Ok(PrivacyJson(id, privacy)));
        api.MapPut("/people/{id:guid}/privacy/freezes/{bureau}", (Guid id, string bureau, FreezeBody body, PrivacyService privacy) =>
        {
            var note = privacy.SaveFreeze(id, bureau, body.Status ?? "", body.NotedOn);
            return Results.Ok(new { bureau = note.Bureau, status = Parsing.FreezeName(note.Status), notedOn = note.NotedOn });
        });
        api.MapPost("/people/{id:guid}/privacy/results", (Guid id, TrackedBody body, PrivacyService privacy) =>
        {
            var result = privacy.AddResult(id, body.Url ?? "", body.Status ?? "");
            return Results.Ok(new { result.Id, result.Url, result.Status, result.NotedOn });
        });
    }

    private static async Task<IResult> Send(RemovalService removals, Guid id, bool again, CancellationToken cancellationToken)
    {
        var batch = await removals.SendAsync(id, again, cancellationToken);
        return Results.Ok(new
        {
            batch.Recorded,
            batch.Sent,
            batch.Outbox,
            batch.Gmail,
            batch.Failed,
            removals = batch.Removals.Select(item => RemovalJson(item, includeBody: false)),
        });
    }

    private static PersonInput ToInput(PersonBody body) => new(
        body.FirstName ?? "",
        body.LastName ?? "",
        body.Emails ?? [],
        body.Address,
        body.City,
        body.Region,
        body.PostalCode,
        body.Country,
        body.Phone,
        body.DateOfBirth,
        body.Letter,
        body.LetterEmail);

    private static object PersonJson(Person person) => new
    {
        person.Id,
        person.FirstName,
        person.LastName,
        person.FullName,
        person.Emails,
        person.Address,
        person.City,
        person.Region,
        person.PostalCode,
        person.Country,
        person.Phone,
        person.DateOfBirth,
        person.LetterEmail,
        letter = Parsing.LetterKindName(person.Letter),
    };

    private static object PersonCard(DeskPerson card) => new
    {
        card.Person.Id,
        card.Person.FirstName,
        card.Person.LastName,
        card.Person.FullName,
        card.Person.Emails,
        card.LastReportAt,
        card.ListedCount,
        card.ScheduleEnabled,
        card.Frequency,
        card.NextRun,
    };

    private static object OptOutJson(IOffRecordDatabase database)
    {
        var file = OptOutCatalogImporter.ReadFile();
        var hidden = HiddenBrokers.Read(database);
        var saved = database.ListBrokers()
            .Where(broker => string.Equals(broker.Roster, "optout", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(broker => broker.Id, StringComparer.OrdinalIgnoreCase);
        var brokers = file.Brokers
            .Where(row => row.Id is not null && saved.ContainsKey(row.Id))
            .OrderBy(row => row.Rank)
            .Select(row =>
            {
                var broker = saved[row.Id!];
                return new
                {
                    broker.Id,
                    broker.Name,
                    broker.Email,
                    broker.Website,
                    broker.OptOutUrl,
                    broker.SearchUrl,
                    broker.Region,
                    broker.Category,
                    broker.Custom,
                    hidden = hidden.Contains(broker.Id),
                    row.Crucial,
                    row.High,
                    row.Phone,
                    row.IdRequired,
                    row.Paid,
                    row.Rank,
                    text = row.Text ?? "",
                    links = row.Links.Select(link => new { label = link.Label ?? link.Url, url = link.Url }),
                };
            });
        return new
        {
            file.Source,
            file.Author,
            file.Updated,
            file.License,
            file.LicenseUrl,
            brokers,
            notes = file.Notes.Select(note => new
            {
                note.Id,
                note.Title,
                text = note.Text ?? "",
                links = note.Links.Select(link => new { label = link.Label ?? link.Url, url = link.Url }),
            }),
        };
    }

    private static object BrokerJson(Broker broker, bool hidden = false) => new
    {
        broker.Id,
        broker.Name,
        broker.Email,
        broker.Website,
        broker.OptOutUrl,
        broker.SearchUrl,
        broker.Region,
        broker.Category,
        broker.Custom,
        hidden,
    };

    private static object ReportJson(SearchReport report) => new
    {
        report.Id,
        report.PersonId,
        report.SearchedAt,
        report.SlotDate,
        trigger = Parsing.ReportTriggerName(report.Trigger),
        scope = string.IsNullOrWhiteSpace(report.Scope) ? "catalog" : report.Scope,
        listed = report.Findings.Count(finding => finding.Result == FindingResult.Listed),
        notListed = report.Findings.Count(finding => finding.Result == FindingResult.NotListed),
        notChecked = report.Findings.Count(finding => finding.Result == FindingResult.NotChecked),
        findings = report.Findings.Select(finding => new
        {
            finding.BrokerId,
            result = Parsing.FindingName(finding.Result),
            finding.Detail,
            finding.CheckedUrl,
            finding.RemovalRequested,
        }),
    };

    private static object RemovalJson(RemovalRequest request, bool includeBody) => new
    {
        request.Id,
        request.PersonId,
        request.ReportId,
        request.BrokerId,
        request.BrokerName,
        request.CreatedAt,
        to = request.To,
        from = request.From,
        replyTo = request.ReplyTo,
        request.Subject,
        body = includeBody ? request.Body : null,
        status = Parsing.RemovalStatusName(request.Status),
        request.Error,
    };

    private static object ScheduleJson(ReRunSchedule schedule, DateOnly? next) => new
    {
        schedule.PersonId,
        schedule.Enabled,
        schedule.StartDate,
        frequency = Parsing.FrequencyName(schedule.Frequency),
        nextRun = next,
    };

    private static object MailJson(MailSettings settings, string dataDirectory) => new
    {
        settings.Host,
        settings.Port,
        settings.Username,
        settings.From,
        passwordSet = settings.PasswordSet,
        settings.Armed,
        delivery = settings.PlacesInGmail ? "gmail" : Parsing.DeliveryName(settings.Delivery),
        dataDirectory,
    };

    private static object PrivacyJson(Guid personId, PrivacyService privacy) => new
    {
        resultsAboutYou = PrivacyDesk.ResultsAboutYou,
        resultsHelp = PrivacyDesk.ResultsHelp,
        bureaus = PrivacyDesk.Bureaus.Select(bureau =>
        {
            var note = privacy.Freezes(personId).First(item => item.Bureau == bureau.Id);
            return new
            {
                id = bureau.Id,
                name = bureau.Name,
                url = bureau.Url,
                note = bureau.Note,
                status = Parsing.FreezeName(note.Status),
                notedOn = note.NotedOn,
            };
        }),
        results = privacy.Results(personId),
    };
}

public sealed record PersonBody(
    string? FirstName,
    string? LastName,
    List<string>? Emails,
    string? Address,
    string? City,
    string? Region,
    string? PostalCode,
    string? Country,
    string? Phone,
    DateOnly? DateOfBirth,
    string? Letter,
    string? LetterEmail);

public sealed record BrokerBody(string? Name, string? Email, string? Website, string? OptOutUrl, string? Region, string? Category);

public sealed record VisibilityBody(bool Hidden);

public sealed record RemovalNoteBody(bool Requested);

public sealed record ConfirmationBody(bool Confirmed, string? Note);
public sealed record FindingBody(string? BrokerId, string? Result);
public sealed record ReportBody(List<FindingBody>? Findings);
public sealed record ScheduleBody(bool Enabled, DateOnly? StartDate, string? Frequency);
public sealed record MailBody(string? Host, int Port, string? Username, string? From, string? Password, bool Armed, string? Delivery);
public sealed record FreezeBody(string? Status, DateOnly? NotedOn);
public sealed record TrackedBody(string? Url, string? Status);
