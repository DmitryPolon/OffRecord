using System.Net;
using OffRecord.Api;
using OffRecord.Application;
using OffRecord.Domain;
using OffRecord.Infrastructure;

namespace OffRecord.Tests;

public class PathTests
{
    [Fact]
    public void Windows_keeps_the_file_under_D_Code_when_that_drive_exists()
    {
        Assert.Equal(@"D:\Code\Code\OffRecord", OffRecordPaths.ResolveHome(null, windowsDriveReady: true, fallback: @"C:\Users\ada\AppData\Local\OffRecord"));
        Assert.Equal(@"C:\Users\ada\AppData\Local\OffRecord", OffRecordPaths.ResolveHome(null, windowsDriveReady: false, fallback: @"C:\Users\ada\AppData\Local\OffRecord"));
    }

    [Fact]
    public void The_service_refuses_to_listen_beyond_localhost()
    {
        Assert.Equal("http://127.0.0.1:4747", OffRecordHost.RequireLoopback(null));
        Assert.Equal("http://localhost:4747", OffRecordHost.RequireLoopback("http://localhost:4747"));
        Assert.Throws<InvalidOperationException>(() => OffRecordHost.RequireLoopback("http://0.0.0.0:4747"));
    }
}

public class ScheduleMathTests
{
    [Fact]
    public void Weekly_run_is_due_on_the_start_date_and_not_again_the_same_day()
    {
        var start = new DateOnly(2026, 3, 1);
        var schedule = new ReRunSchedule
        {
            PersonId = Guid.NewGuid(),
            Enabled = true,
            StartDate = start,
            Frequency = Frequency.Weekly,
        };

        Assert.Equal(start, ScheduleMath.DueSlot(schedule, start, null));
        Assert.Null(ScheduleMath.DueSlot(schedule, start, start));
        Assert.Equal(start.AddDays(7), ScheduleMath.NextRun(schedule, start, start));
    }

    [Fact]
    public void Twice_a_month_steps_fifteen_days_and_a_quarter_keeps_the_anchor_day()
    {
        var start = new DateOnly(2026, 1, 31);
        Assert.Equal(new DateOnly(2026, 2, 15), ScheduleMath.Step(start, start, Frequency.TwiceAMonth));
        Assert.Equal(new DateOnly(2026, 2, 28), ScheduleMath.Step(start, start, Frequency.Monthly));
        Assert.Equal(new DateOnly(2026, 4, 30), ScheduleMath.Step(new DateOnly(2026, 1, 31), start, Frequency.Quarterly));
    }

    [Fact]
    public void A_disabled_schedule_has_no_next_run()
    {
        var schedule = new ReRunSchedule { PersonId = Guid.NewGuid(), Enabled = false, StartDate = new DateOnly(2026, 1, 1), Frequency = Frequency.Monthly };
        Assert.Null(ScheduleMath.NextRun(schedule, new DateOnly(2026, 6, 1), null));
    }
}

public class LetterTests
{
    [Fact]
    public void The_letter_uses_what_the_site_asks_for_and_leaves_out_phone_and_email()
    {
        var person = SamplePerson() with { Phone = "401-555-0199", Address = "1 Benefit Street", Region = "RI", LetterEmail = "privacy-contact@example.com" };
        var broker = new Broker
        {
            Id = "spokeo",
            Name = "Spokeo",
            Email = "privacy@spokeo.com",
            Region = "us",
            Category = "people-search",
            AsksFor = ["city", "region", "email", "phone"],
        };
        var letter = LetterComposer.Compose(person, broker, "jane@example.com");

        Assert.Contains("City: Providence", letter.Body);
        Assert.Contains("State or region: RI", letter.Body);
        Assert.Contains("401-555-0199", letter.Body);
        Assert.Contains("privacy-contact@example.com", letter.Body);
        Assert.DoesNotContain("jane.doe@example.com", letter.Body);
        Assert.DoesNotContain("other@example.com", letter.Body);
        Assert.DoesNotContain("1 Benefit Street", letter.Body);
        Assert.Equal("privacy-contact@example.com", letter.ReplyTo);

        var quiet = LetterComposer.Compose(person, broker with { AsksFor = ["city"] }, "jane@example.com");
        Assert.DoesNotContain("401-555-0199", quiet.Body);
        Assert.DoesNotContain("@", quiet.Body);
        var hidden = LetterComposer.Compose(person with { Address = "123-45-6789" }, broker with { AsksFor = ["street_address", "ssn"] }, "jane@example.com");
        Assert.DoesNotContain("123-45-6789", hidden.Body);
        Assert.Contains("delete", letter.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("United States privacy law", letter.Body);
        Assert.Contains("Rhode Island Data Transparency and Privacy Protection Act", letter.Body);
        Assert.DoesNotContain("Article 17", letter.Body);
        Assert.DoesNotContain("UK and EU", letter.Body);
        var forced = LetterComposer.Compose(person with { Letter = LetterKind.Gdpr }, broker, "jane@example.com");
        Assert.Contains("United States privacy law", forced.Body);
        Assert.DoesNotContain("Article 17", forced.Body);
        var britain = LetterComposer.Compose(person, broker with { Region = "gb" }, "jane@example.com");
        Assert.Contains("Article 17 of the UK and EU GDPR", britain.Body);
        var canada = LetterComposer.Compose(person with { Region = null }, broker with { Region = "ca" }, "jane@example.com");
        Assert.Contains("PIPEDA", canada.Body);
        Assert.DoesNotContain("United States", canada.Body);
        Assert.Equal("privacy@spokeo.com", letter.To);
        Assert.Throws<InvalidOperationException>(() => LetterComposer.Compose(person with { FirstName = "Jane\nBcc: evil@example.com" }, broker, "jane@example.com"));
    }

    [Fact]
    public void Javascript_urls_are_dropped()
    {
        Assert.Null(MailSafety.CleanHttpUrl("javascript:alert(1)"));
        Assert.Equal("https://example.com/optout", MailSafety.CleanHttpUrl("https://example.com/optout"));
    }

    private static Person SamplePerson() => new()
    {
        Id = Guid.NewGuid(),
        FirstName = "Jane",
        LastName = "Doe",
        Emails = ["jane.doe@example.com", "other@example.com"],
        City = "Providence",
        Letter = LetterKind.Generic,
    };
}

public class CatalogAndStoreTests
{
    [Fact]
    public async Task The_eraser_catalog_imports_and_a_report_keeps_the_letter()
    {
        var catalog = BrokerCatalogImporter.ReadCatalog();
        Assert.Contains(catalog, broker => broker.Id == "spokeo" && broker.Email == "privacy@spokeo.com" && broker.OptOutUrl == "https://www.spokeo.com/optout" && broker.SearchUrl == "https://www.spokeo.com/{first}-{last}/{region}/{city}");
        Assert.Contains(catalog, broker => broker.Id == "411-ca" && broker.Website == "https://www.canada411.ca/");
        Assert.Contains(catalog, broker => broker.Id == "whitepages" && broker.OptOutUrl == "https://www.whitepages.com/suppression-requests");
        Assert.Contains(catalog, broker => broker.Id == "hamza-online-services" && broker.Email == "zohandurani@hotmail.com");
        Assert.True(catalog.Count > 500);
        Assert.True(catalog.Count(broker => broker.SearchUrl is not null) > 50);

        var home = Path.Combine(Path.GetTempPath(), "offrecord-tests", Guid.NewGuid().ToString("N"));
        var database = new SqliteOffRecordDatabase(Path.Combine(home, "offrecord.db"));
        database.Migrate();
        database.ReplaceSeedBrokers(catalog);
        var protector = new FileSecretProtector(home);
        var clock = new TestClock(new DateOnly(2026, 5, 4));
        var people = new PeopleService(database);
        var reports = new ReportService(database, clock, new ScriptedProbe());
        var dispatcher = new RemovalDispatcher(database, protector);
        var removals = new RemovalService(database, dispatcher, new UnsubscribeLog(database)) { Gap = TimeSpan.Zero };
        var schedules = new ScheduleService(database, clock, reports, removals);

        var person = people.Save(null, new PersonInput("Jane", "Doe", ["jane.doe@example.com"], null, "Providence", "RI", null, "USA", null, null, "generic", "privacy-contact@example.com"));
        var report = reports.FileManual(person.Id, [new FindingInput("spokeo", "listed"), new FindingInput("whitepages", "not_listed")]);
        Assert.Single(report.Listed);

        var batch = await removals.SendAsync(report.Id, again: false, CancellationToken.None);
        Assert.Equal(1, batch.Outbox);
        Assert.Equal(0, batch.Sent);
        var stored = database.FindRemoval(batch.Removals[0].Id);
        Assert.NotNull(stored);
        Assert.Contains("Jane Doe", stored!.Body);
        Assert.Contains("privacy-contact@example.com", stored.Body);
        Assert.DoesNotContain("jane.doe@example.com", stored.Body);
        Assert.Contains("Spokeo", stored.Body);
        Assert.Contains("United States privacy law", stored.Body);
        Assert.DoesNotContain("Article 17", stored.Body);
        var draft = Directory.GetFiles(Path.Combine(home, "drafts"), "*.eml").Single();
        Assert.Contains("X-Unsent: 1", File.ReadAllText(draft));
        var noted = removals.Confirm(stored.Id, confirmed: false, note: "The mailbox rejected the address.");
        Assert.Equal("The mailbox rejected the address.", noted.Error);
        var log = File.ReadAllText(Path.Combine(home, "logs", "unsubscribe.log"));
        Assert.Contains("unsubscribe", log);
        Assert.Contains("confirmation", log);
        Assert.Contains("The mailbox rejected the address.", log);

        schedules.Save(person.Id, new ScheduleInput(true, clock.Today, "monthly"));
        var ran = await schedules.RunDueAsync(CancellationToken.None);
        Assert.Equal(1, ran);
        var second = database.ListReports(person.Id).Last();
        Assert.Equal(ReportTrigger.Scheduled, second.Trigger);
        Assert.Equal(clock.Today, second.SlotDate);
        Assert.Contains(second.Findings, finding => finding.BrokerId == "spokeo" && finding.Result == FindingResult.Listed);
        Assert.Single(database.ListRemovals(person.Id, null));

        var again = await schedules.RunDueAsync(CancellationToken.None);
        Assert.Equal(0, again);
    }

    [Fact]
    public async Task The_opt_out_list_checks_apart_from_the_broker_catalog()
    {
        var optOut = OptOutCatalogImporter.ReadCatalog();
        var spokeo = Assert.Single(optOut, broker => broker.Id == "optout-spokeo");
        Assert.Equal("optout", spokeo.Roster);
        Assert.Equal("https://www.spokeo.com/{first}-{last}/{region}/{city}", spokeo.SearchUrl);
        Assert.Equal("privacy@spokeo.com", spokeo.Email);
        Assert.Contains(optOut, broker => broker.Id == "optout-beenverified" && broker.SearchUrl is not null);
        Assert.DoesNotContain(BrokerCatalogImporter.ReadCatalog(), broker => broker.Id.StartsWith("optout-", StringComparison.Ordinal));
        Assert.Contains(BrokerCatalogImporter.ReadCatalog(), broker => broker.Id == "spokeo" && broker.Roster == "catalog");

        var home = Path.Combine(Path.GetTempPath(), "offrecord-tests", Guid.NewGuid().ToString("N"));
        var database = new SqliteOffRecordDatabase(Path.Combine(home, "offrecord.db"));
        database.Migrate();
        var catalog = BrokerCatalogImporter.ReadCatalog();
        database.ReplaceSeedBrokers(catalog);
        database.ReplaceOptOutBrokers(optOut);
        database.ReplaceSeedBrokers(catalog);
        Assert.Equal(optOut.Count, database.ListBrokers().Count(broker => broker.Roster == "optout"));
        Assert.Contains(database.ListBrokers(), broker => broker.Id == "spokeo" && broker.Roster == "catalog");

        var people = new PeopleService(database);
        var reports = new ReportService(database, new TestClock(new DateOnly(2026, 5, 4)), new ScriptedProbe());
        var person = people.Save(null, new PersonInput("Jane", "Doe", ["jane.doe@example.com"], null, "Providence", "RI", null, "USA", null, null, "generic", "privacy-contact@example.com"));
        var report = await reports.CheckAsync(person.Id, ReportTrigger.Manual, null, null, CancellationToken.None, "optout");
        Assert.Equal("optout", report.Scope);
        Assert.Contains(report.Findings, finding => finding.BrokerId == "optout-spokeo");
        Assert.DoesNotContain(report.Findings, finding => finding.BrokerId == "spokeo");
        Assert.Empty(database.ListReports(person.Id));
        Assert.Single(database.ListReports(person.Id, "optout"));
    }
}

public class BoundaryTests
{
    [Fact]
    public void The_window_does_not_reference_the_domain_or_the_database()
    {
        var root = FindRoot();
        var windows = File.ReadAllText(Path.Combine(root, "src", "OffRecord.Windows", "OffRecord.Windows.csproj"));
        var domain = File.ReadAllText(Path.Combine(root, "src", "OffRecord.Domain", "OffRecord.Domain.csproj"));
        var application = File.ReadAllText(Path.Combine(root, "src", "OffRecord.Application", "OffRecord.Application.csproj"));
        Assert.DoesNotContain("OffRecord.Domain", windows);
        Assert.DoesNotContain("OffRecord.Infrastructure", windows);
        Assert.DoesNotContain("ProjectReference", domain);
        Assert.Contains("OffRecord.Domain", application);
        Assert.DoesNotContain("OffRecord.Infrastructure", application);
        Assert.DoesNotContain("OffRecord.Api", application);

        var script = File.ReadAllText(Path.Combine(root, "web", "js", "main.js"));
        Assert.DoesNotContain("Sqlite", script);
        Assert.DoesNotContain("SmtpClient", script);
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OffRecord.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Solution folder was not found.");
    }
}

public class ListingTests
{
    [Fact]
    public void A_name_search_uses_the_name_and_not_the_email()
    {
        var person = new Person
        {
            Id = Guid.NewGuid(),
            FirstName = "Jane",
            LastName = "Doe",
            Emails = ["jane.doe@example.com"],
        };
        var spokeo = new Broker
        {
            Id = "spokeo",
            Name = "Spokeo",
            Email = "privacy@spokeo.com",
            OptOutUrl = "https://www.spokeo.com/optout",
            SearchUrl = "https://www.spokeo.com/{first}-{last}/{region}/{city}",
            Region = "us",
            Category = "people-search",
        };
        var marketing = spokeo with { Id = "acme-mail", Name = "Acme", Category = "marketing", SearchUrl = null };

        var url = BrokerLookup.SearchUrl(spokeo, person);
        Assert.Equal("https://www.spokeo.com/Jane-Doe", url);
        Assert.DoesNotContain("example.com", url);
        Assert.Null(BrokerLookup.SearchUrl(marketing, person));
        var placed = person with { City = "Providence", Region = "RI" };
        Assert.Equal("https://www.spokeo.com/Jane-Doe/RI/Providence", BrokerLookup.SearchUrl(spokeo, placed));
        var letter = LetterComposer.Compose(person, spokeo, "ada@example.com");
        Assert.Contains("https://www.spokeo.com/optout", letter.Body);
    }

    [Fact]
    public void A_search_page_is_read_as_listed_or_not()
    {
        Assert.Equal(FindingResult.NotListed, ListingPage.Read(200, "<p>We could not find any records for that name.</p>", "Doe").Result);
        Assert.Equal(FindingResult.Listed, ListingPage.Read(200, "<p>Jane Doe, 40 years old. View full profile.</p>", "Doe").Result);
        Assert.Equal(FindingResult.Listed, ListingPage.Read(200, "We've found 2 records for Ada Lovelace. Lives in: Example City. VIEW FULL ADDRESS", "Lovelace").Result);
        Assert.Equal(FindingResult.NotChecked, ListingPage.Read(200, "<p>View full profile</p>", "Lovelace").Result);
        Assert.Equal(FindingResult.NotChecked, ListingPage.Read(200, "<p>Just a moment while we confirm you are human.</p>", "Doe").Result);
        Assert.Equal(FindingResult.NotChecked, ListingPage.Read(403, "denied", "Doe").Result);
        Assert.Contains("agree", ListingPage.Read(200, "<p>I agree to the terms before I can see results.</p>", "Doe").Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_redirect_off_the_broker_site_is_not_followed()
    {
        var handler = new RedirectHandler();
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        var probe = new HttpBrokerListingProbe(client);
        var person = new Person { Id = Guid.NewGuid(), FirstName = "Jane", LastName = "Doe", Emails = ["jane.doe@example.com"] };
        var broker = new Broker
        {
            Id = "spokeo",
            Name = "Spokeo",
            Email = "privacy@spokeo.com",
            SearchUrl = "https://www.spokeo.com/{first}-{last}",
            Region = "us",
            Category = "people-search",
        };

        var check = await probe.CheckAsync(person, broker, CancellationToken.None);

        Assert.Equal(FindingResult.NotChecked, check.Result);
        Assert.Equal("https://www.spokeo.com/Jane-Doe", handler.Requested.Single().ToString());
    }

    [Fact]
    public async Task A_rendered_page_is_used_before_the_plain_download()
    {
        var handler = new RedirectHandler();
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        var pages = new FakePages(new RenderedPage(200, "Jane Doe, 40 years old. View full profile.", "https://www.spokeo.com/Jane-Doe"));
        var probe = new BrowserListingProbe(pages, new HttpBrokerListingProbe(client));
        var person = new Person { Id = Guid.NewGuid(), FirstName = "Jane", LastName = "Doe", Emails = ["jane.doe@example.com"] };
        var broker = new Broker
        {
            Id = "spokeo",
            Name = "Spokeo",
            Email = "privacy@spokeo.com",
            SearchUrl = "https://www.spokeo.com/{first}-{last}",
            Region = "us",
            Category = "people-search",
        };

        var check = await probe.CheckAsync(person, broker, CancellationToken.None);

        Assert.Equal(FindingResult.Listed, check.Result);
        Assert.Equal("https://www.spokeo.com/Jane-Doe", check.CheckedUrl);
        Assert.Empty(handler.Requested);
        Assert.Equal("playwright", probe.Engine.Mode);
    }

    [Fact]
    public async Task A_missing_browser_falls_back_to_the_plain_download()
    {
        var handler = new TextHandler("<p>We could not find any records for that name.</p>");
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        var probe = new BrowserListingProbe(new FakePages(null, unavailable: true), new HttpBrokerListingProbe(client));
        var person = new Person { Id = Guid.NewGuid(), FirstName = "Jane", LastName = "Doe", Emails = ["jane.doe@example.com"] };
        var broker = new Broker
        {
            Id = "spokeo",
            Name = "Spokeo",
            Email = "privacy@spokeo.com",
            SearchUrl = "https://www.spokeo.com/{first}-{last}",
            Region = "us",
            Category = "people-search",
        };

        var check = await probe.CheckAsync(person, broker, CancellationToken.None);

        Assert.Equal(FindingResult.NotListed, check.Result);
        Assert.Contains("not installed", check.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("http", probe.Engine.Mode);
    }

    private sealed class TextHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class FakePages(RenderedPage? page, bool unavailable = false) : IRenderedPage
    {
        public bool Unavailable { get; } = unavailable;

        public Task<RenderedPage?> OpenAsync(Uri url, CancellationToken cancellationToken) => Task.FromResult(page);
    }

    private sealed class RedirectHandler : HttpMessageHandler
    {
        public List<Uri> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.Add(request.RequestUri!);
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("http://127.0.0.1/secret");
            return Task.FromResult(response);
        }
    }
}

public class HandMarkTests
{
    [Fact]
    public void A_checkbox_records_a_removal_request_without_sending_a_letter()
    {
        var home = Path.Combine(Path.GetTempPath(), "offrecord-tests", Guid.NewGuid().ToString("N"));
        var database = new SqliteOffRecordDatabase(Path.Combine(home, "offrecord.db"));
        database.Migrate();
        database.AddBroker(new Broker
        {
            Id = "spokeo",
            Name = "Spokeo",
            Email = "privacy@spokeo.com",
            OptOutUrl = "https://www.spokeo.com/optout",
            Region = "us",
            Category = "people-search",
        });
        var person = new PeopleService(database).Save(null, new PersonInput("Jane", "Doe", ["jane.doe@example.com"], null, null, null, null, null, null, null, "generic"));
        var report = new ReportService(database, new TestClock(new DateOnly(2026, 5, 4)), new ScriptedProbe())
            .FileManual(person.Id, [new FindingInput("spokeo", "not_listed")]);
        var removals = new RemovalService(database, new RemovalDispatcher(database, new FileSecretProtector(home)), new UnsubscribeLog(database)) { Gap = TimeSpan.Zero };

        removals.Note(report.Id, "spokeo", true);
        var stored = database.ListRemovals(person.Id, report.Id);
        Assert.Equal(RemovalStatus.Requested, Assert.Single(stored).Status);
        Assert.True(database.FindReport(report.Id)!.Findings.Single(finding => finding.BrokerId == "spokeo").RemovalRequested);
        Assert.False(database.ReportHasRemovals(report.Id));

        removals.Note(report.Id, "spokeo", false);
        Assert.Empty(database.ListRemovals(person.Id, report.Id));
        Assert.False(database.FindReport(report.Id)!.Findings.Single(finding => finding.BrokerId == "spokeo").RemovalRequested);
    }

    [Fact]
    public async Task A_mark_on_a_broker_that_was_not_checked_is_kept()
    {
        var home = Path.Combine(Path.GetTempPath(), "offrecord-tests", Guid.NewGuid().ToString("N"));
        var database = new SqliteOffRecordDatabase(Path.Combine(home, "offrecord.db"));
        database.Migrate();
        database.AddBroker(new Broker
        {
            Id = "spokeo",
            Name = "Spokeo",
            Email = "privacy@spokeo.com",
            OptOutUrl = "https://www.spokeo.com/optout",
            Region = "us",
            Category = "people-search",
        });
        database.AddBroker(new Broker
        {
            Id = "33across",
            Name = "33Across Inc.",
            Email = "privacy@33across.com",
            Region = "us",
            Category = "marketing",
        });
        var people = new PeopleService(database);
        var person = people.Save(null, new PersonInput("Jane", "Doe", ["jane.doe@example.com"], null, null, null, null, null, null, null, "generic"));
        var reports = new ReportService(database, new TestClock(new DateOnly(2026, 5, 4)), new ScriptedProbe());
        var report = reports.FileManual(person.Id, [new FindingInput("spokeo", "not_listed")]);
        var removals = new RemovalService(database, new RemovalDispatcher(database, new FileSecretProtector(home)), new UnsubscribeLog(database)) { Gap = TimeSpan.Zero };

        var corrected = reports.Correct(report.Id, "33across", "listed");
        Assert.Equal(FindingResult.Listed, corrected.Findings.Single(finding => finding.BrokerId == "33across").Result);

        var saved = await removals.SendOneAsync(report.Id, "33across", CancellationToken.None);
        Assert.Equal(RemovalStatus.SavedToOutbox, saved.Status);
        Assert.True(database.FindReport(report.Id)!.Findings.Single(finding => finding.BrokerId == "33across").RemovalRequested);

        var blocked = await Assert.ThrowsAsync<AppException>(() => removals.SendOneAsync(report.Id, "33across", CancellationToken.None));
        Assert.Contains("Uncheck Requested removal", blocked.Message);
        var skipped = await removals.SendListedAsync(report.Id, CancellationToken.None);
        Assert.Equal(0, skipped.Recorded);

        removals.Note(report.Id, "33across", false);
        Assert.False(database.FindReport(report.Id)!.Findings.Single(finding => finding.BrokerId == "33across").RemovalRequested);
        var again = await removals.SendListedAsync(report.Id, CancellationToken.None);
        Assert.Equal(1, again.Recorded);
        Assert.Equal(2, database.ListRemovals(person.Id, report.Id).Count);
        Assert.True(database.FindReport(report.Id)!.Findings.Single(finding => finding.BrokerId == "33across").RemovalRequested);
    }
}

public class GmailDraftTests
{
    [Fact]
    public async Task Gmail_drafts_stop_before_login_when_the_app_password_is_missing()
    {
        var home = Path.Combine(Path.GetTempPath(), "offrecord-tests", Guid.NewGuid().ToString("N"));
        var database = new SqliteOffRecordDatabase(Path.Combine(home, "offrecord.db"));
        database.Migrate();
        var protector = new FileSecretProtector(home);
        new MailService(database, protector).Save(new MailInput("", 587, "sender@gmail.com", "sender@gmail.com", null, false, "gmail"));
        Assert.Equal(DeliveryMode.GmailDrafts, database.GetMailSettings().Delivery);
        database.AddBroker(new Broker
        {
            Id = "sample",
            Name = "Sample",
            Email = "reader@hotmail.com",
            Region = "us",
            Category = "custom",
            Custom = true,
        });
        var person = new PeopleService(database).Save(null, new PersonInput("Ada", "Lovelace", ["ada@example.com"], null, null, null, null, null, null, null, "generic"));
        var report = new ReportService(database, new TestClock(new DateOnly(2026, 5, 4)), new ScriptedProbe())
            .FileManual(person.Id, [new FindingInput("sample", "listed")]);
        var removals = new RemovalService(database, new RemovalDispatcher(database, protector), new UnsubscribeLog(database)) { Gap = TimeSpan.Zero };

        var error = await Assert.ThrowsAsync<AppException>(() => removals.SendAsync(report.Id, false, CancellationToken.None));

        Assert.Contains("app password", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(home, "drafts")));

        var draftError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RemovalDispatcher(database, protector).PlaceGmailTestDraftAsync(CancellationToken.None));
        Assert.Contains("app password", draftError.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_saved_gmail_password_sends_drafts_to_gmail_instead_of_the_computer_folder()
    {
        var home = Path.Combine(Path.GetTempPath(), "offrecord-tests", Guid.NewGuid().ToString("N"));
        var database = new SqliteOffRecordDatabase(Path.Combine(home, "offrecord.db"));
        database.Migrate();
        var protector = new FileSecretProtector(home);
        var saved = new MailService(database, protector).Save(new MailInput("smtp.gmail.com", 587, "sender@gmail.com", "sender@gmail.com", "abcdabcdabcdabcd", false, "outbox"));

        Assert.Equal(DeliveryMode.GmailDrafts, saved.Delivery);
        Assert.True(saved.PlacesInGmail);
        Assert.Equal("abcdefghijklmnop", MailSafety.NormalizeAppPassword("abcd efgh ijkl mnop"));
    }
}

file sealed class ScriptedProbe : IBrokerListingProbe
{
    public Task<ListingCheck> CheckAsync(Person person, Broker broker, CancellationToken cancellationToken)
    {
        var result = broker.Id switch
        {
            "spokeo" => FindingResult.Listed,
            "whitepages" => FindingResult.NotListed,
            _ => FindingResult.NotChecked,
        };
        return Task.FromResult(new ListingCheck(result, "Checked by the test.", null));
    }
}

file sealed class TestClock(DateOnly today) : IClock
{
    public DateTimeOffset UtcNow { get; } = new(today, new TimeOnly(15, 0), TimeSpan.Zero);
    public DateOnly Today => today;
}
