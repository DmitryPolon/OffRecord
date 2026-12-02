using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OffRecord.Application;
using OffRecord.Domain;

namespace OffRecord.Infrastructure;

public sealed class SqliteOffRecordDatabase : IOffRecordDatabase
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteOffRecordDatabase(string databasePath)
    {
        _path = databasePath;
        DataDirectory = Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
        Directory.CreateDirectory(DataDirectory);
    }

    public string DataDirectory { get; }

    public void Migrate() => Locked(connection =>
    {
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS people (
                id TEXT PRIMARY KEY,
                first_name TEXT NOT NULL,
                last_name TEXT NOT NULL,
                emails_json TEXT NOT NULL,
                address TEXT,
                city TEXT,
                region TEXT,
                postal_code TEXT,
                country TEXT,
                phone TEXT,
                date_of_birth TEXT,
                letter_kind TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS brokers (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                email TEXT NOT NULL,
                website TEXT,
                opt_out_url TEXT,
                search_url TEXT,
                region TEXT NOT NULL,
                category TEXT NOT NULL,
                custom INTEGER NOT NULL,
                asks_for TEXT
            );
            CREATE TABLE IF NOT EXISTS schedules (
                person_id TEXT PRIMARY KEY,
                enabled INTEGER NOT NULL,
                start_date TEXT,
                frequency TEXT
            );
            CREATE TABLE IF NOT EXISTS search_reports (
                id TEXT PRIMARY KEY,
                person_id TEXT NOT NULL,
                searched_at TEXT NOT NULL,
                slot_date TEXT,
                trigger TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS search_findings (
                report_id TEXT NOT NULL,
                broker_id TEXT NOT NULL,
                result TEXT NOT NULL,
                detail TEXT,
                checked_url TEXT,
                PRIMARY KEY (report_id, broker_id)
            );
            CREATE TABLE IF NOT EXISTS removal_requests (
                id TEXT PRIMARY KEY,
                person_id TEXT NOT NULL,
                report_id TEXT NOT NULL,
                broker_id TEXT NOT NULL,
                broker_name TEXT NOT NULL,
                created_at TEXT NOT NULL,
                to_address TEXT NOT NULL,
                from_address TEXT NOT NULL,
                reply_to TEXT NOT NULL,
                subject TEXT NOT NULL,
                body TEXT NOT NULL,
                status TEXT NOT NULL,
                error TEXT
            );
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS freezes (
                person_id TEXT NOT NULL,
                bureau TEXT NOT NULL,
                status TEXT NOT NULL,
                noted_on TEXT,
                PRIMARY KEY (person_id, bureau)
            );
            CREATE TABLE IF NOT EXISTS tracked_results (
                id TEXT PRIMARY KEY,
                person_id TEXT NOT NULL,
                url TEXT NOT NULL,
                status TEXT NOT NULL,
                noted_on TEXT NOT NULL
            );
            """);
        EnsureColumn(connection, "search_findings", "detail", "TEXT");
        EnsureColumn(connection, "search_findings", "checked_url", "TEXT");
        EnsureColumn(connection, "search_findings", "removal_requested", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "brokers", "search_url", "TEXT");
        EnsureColumn(connection, "brokers", "asks_for", "TEXT");
        EnsureColumn(connection, "brokers", "roster", "TEXT");
        EnsureColumn(connection, "people", "letter_email", "TEXT");
        EnsureColumn(connection, "search_reports", "scope", "TEXT");
    });

    public int CountBrokers() => Locked(connection => ScalarInt(connection, "SELECT COUNT(*) FROM brokers WHERE IFNULL(roster, 'catalog') = 'catalog'"));

    public void ReplaceSeedBrokers(IReadOnlyList<Broker> brokers) => Locked(connection =>
    {
        using var transaction = connection.BeginTransaction();
        Execute(connection, "DELETE FROM brokers WHERE custom = 0 AND IFNULL(roster, 'catalog') = 'catalog'");
        foreach (var broker in brokers)
        {
            InsertBroker(connection, broker);
        }

        transaction.Commit();
    });

    public void ReplaceOptOutBrokers(IReadOnlyList<Broker> brokers) => Locked(connection =>
    {
        using var transaction = connection.BeginTransaction();
        Execute(connection, "DELETE FROM brokers WHERE IFNULL(roster, 'catalog') = 'optout'");
        foreach (var broker in brokers)
        {
            InsertBroker(connection, broker);
        }

        transaction.Commit();
    });

    public IReadOnlyList<Broker> ListBrokers() => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM brokers ORDER BY name COLLATE NOCASE";
        using var reader = command.ExecuteReader();
        var list = new List<Broker>();
        while (reader.Read())
        {
            list.Add(ReadBroker(reader));
        }

        return list;
    });

    public Broker? FindBroker(string id) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM brokers WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadBroker(reader) : null;
    });

    public void AddBroker(Broker broker) => Locked(connection => InsertBroker(connection, broker));

    public IReadOnlyList<Person> ListPeople() => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM people ORDER BY last_name COLLATE NOCASE, first_name COLLATE NOCASE";
        using var reader = command.ExecuteReader();
        var list = new List<Person>();
        while (reader.Read())
        {
            list.Add(ReadPerson(reader));
        }

        return list;
    });

    public Person? FindPerson(Guid id) => Locked(connection => FindPerson(connection, id));

    public void SavePerson(Person person) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO people (id, first_name, last_name, emails_json, address, city, region, postal_code, country, phone, date_of_birth, letter_kind, letter_email)
            VALUES ($id, $first, $last, $emails, $address, $city, $region, $postal, $country, $phone, $dob, $letter, $letterEmail)
            ON CONFLICT(id) DO UPDATE SET
                first_name = excluded.first_name,
                last_name = excluded.last_name,
                emails_json = excluded.emails_json,
                address = excluded.address,
                city = excluded.city,
                region = excluded.region,
                postal_code = excluded.postal_code,
                country = excluded.country,
                phone = excluded.phone,
                date_of_birth = excluded.date_of_birth,
                letter_kind = excluded.letter_kind,
                letter_email = excluded.letter_email
            """;
        BindPerson(command, person);
        command.ExecuteNonQuery();
    });

    public void DeletePerson(Guid id) => Locked(connection =>
    {
        using var transaction = connection.BeginTransaction();
        Execute(connection, "DELETE FROM search_findings WHERE report_id IN (SELECT id FROM search_reports WHERE person_id = $id)", ("$id", id.ToString()));
        Execute(connection, "DELETE FROM removal_requests WHERE person_id = $id", ("$id", id.ToString()));
        Execute(connection, "DELETE FROM search_reports WHERE person_id = $id", ("$id", id.ToString()));
        Execute(connection, "DELETE FROM freezes WHERE person_id = $id", ("$id", id.ToString()));
        Execute(connection, "DELETE FROM tracked_results WHERE person_id = $id", ("$id", id.ToString()));
        Execute(connection, "DELETE FROM schedules WHERE person_id = $id", ("$id", id.ToString()));
        Execute(connection, "DELETE FROM people WHERE id = $id", ("$id", id.ToString()));
        transaction.Commit();
    });

    public ReRunSchedule GetSchedule(Guid personId) => Locked(connection => ReadSchedule(connection, personId));

    public void SaveSchedule(ReRunSchedule schedule) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO schedules (person_id, enabled, start_date, frequency)
            VALUES ($id, $enabled, $start, $frequency)
            ON CONFLICT(person_id) DO UPDATE SET
                enabled = excluded.enabled,
                start_date = excluded.start_date,
                frequency = excluded.frequency
            """;
        command.Parameters.AddWithValue("$id", schedule.PersonId.ToString());
        command.Parameters.AddWithValue("$enabled", schedule.Enabled ? 1 : 0);
        command.Parameters.AddWithValue("$start", schedule.StartDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$frequency", Parsing.FrequencyName(schedule.Frequency) ?? (object)DBNull.Value);
        command.ExecuteNonQuery();
    });

    public IReadOnlyList<ScheduleRow> ListSchedules() => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.*, s.enabled, s.start_date, s.frequency,
                (SELECT MAX(slot_date) FROM search_reports r WHERE r.person_id = p.id AND r.trigger = 'scheduled') AS last_slot
            FROM people p
            LEFT JOIN schedules s ON s.person_id = p.id
            ORDER BY p.last_name COLLATE NOCASE
            """;
        using var reader = command.ExecuteReader();
        var list = new List<ScheduleRow>();
        while (reader.Read())
        {
            var person = ReadPerson(reader);
            var enabled = !reader.IsDBNull(reader.GetOrdinal("enabled")) && reader.GetInt32(reader.GetOrdinal("enabled")) == 1;
            var schedule = new ReRunSchedule
            {
                PersonId = person.Id,
                Enabled = enabled,
                StartDate = ReadDate(reader, "start_date"),
                Frequency = reader.IsDBNull(reader.GetOrdinal("frequency")) ? null : Parsing.Frequency(reader.GetString(reader.GetOrdinal("frequency"))),
            };
            list.Add(new ScheduleRow(person, schedule, ReadDate(reader, "last_slot")));
        }

        return list;
    });

    public void SaveReport(SearchReport report) => Locked(connection =>
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO search_reports (id, person_id, searched_at, slot_date, trigger, scope)
            VALUES ($id, $person, $at, $slot, $trigger, $scope)
            """;
        command.Parameters.AddWithValue("$id", report.Id.ToString());
        command.Parameters.AddWithValue("$person", report.PersonId.ToString());
        command.Parameters.AddWithValue("$at", report.SearchedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$slot", report.SlotDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$trigger", Parsing.ReportTriggerName(report.Trigger));
        command.Parameters.AddWithValue("$scope", string.IsNullOrWhiteSpace(report.Scope) ? "catalog" : report.Scope);
        command.ExecuteNonQuery();
        foreach (var finding in report.Findings)
        {
            using var findingCommand = connection.CreateCommand();
            findingCommand.CommandText = """
                INSERT INTO search_findings (report_id, broker_id, result, detail, checked_url, removal_requested)
                VALUES ($report, $broker, $result, $detail, $url, $removal)
                """;
            findingCommand.Parameters.AddWithValue("$report", report.Id.ToString());
            findingCommand.Parameters.AddWithValue("$broker", finding.BrokerId);
            findingCommand.Parameters.AddWithValue("$result", Parsing.FindingName(finding.Result));
            findingCommand.Parameters.AddWithValue("$detail", (object?)finding.Detail ?? DBNull.Value);
            findingCommand.Parameters.AddWithValue("$url", (object?)finding.CheckedUrl ?? DBNull.Value);
            findingCommand.Parameters.AddWithValue("$removal", finding.RemovalRequested ? 1 : 0);
            findingCommand.ExecuteNonQuery();
        }

        transaction.Commit();
    });

    public void UpdateFinding(Guid reportId, string brokerId, FindingResult result, string detail) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE search_findings
            SET result = $result, detail = $detail
            WHERE report_id = $report AND broker_id = $broker COLLATE NOCASE
            """;
        command.Parameters.AddWithValue("$result", Parsing.FindingName(result));
        command.Parameters.AddWithValue("$detail", detail);
        command.Parameters.AddWithValue("$report", reportId.ToString());
        command.Parameters.AddWithValue("$broker", brokerId);
        if (command.ExecuteNonQuery() > 0)
        {
            return;
        }

        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO search_findings (report_id, broker_id, result, detail, checked_url, removal_requested)
            VALUES ($report, $broker, $result, $detail, NULL, 0)
            """;
        insert.Parameters.AddWithValue("$report", reportId.ToString());
        insert.Parameters.AddWithValue("$broker", brokerId);
        insert.Parameters.AddWithValue("$result", Parsing.FindingName(result));
        insert.Parameters.AddWithValue("$detail", detail);
        insert.ExecuteNonQuery();
    });

    public void SetRemovalRequested(Guid reportId, string brokerId, bool requested) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE search_findings
            SET removal_requested = $removal
            WHERE report_id = $report AND broker_id = $broker COLLATE NOCASE
            """;
        command.Parameters.AddWithValue("$removal", requested ? 1 : 0);
        command.Parameters.AddWithValue("$report", reportId.ToString());
        command.Parameters.AddWithValue("$broker", brokerId);
        if (command.ExecuteNonQuery() > 0)
        {
            return;
        }

        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO search_findings (report_id, broker_id, result, detail, checked_url, removal_requested)
            VALUES ($report, $broker, 'not_checked', $detail, NULL, $removal)
            """;
        insert.Parameters.AddWithValue("$report", reportId.ToString());
        insert.Parameters.AddWithValue("$broker", brokerId);
        insert.Parameters.AddWithValue("$detail", requested ? "Removal requested by hand." : "You marked this by hand.");
        insert.Parameters.AddWithValue("$removal", requested ? 1 : 0);
        insert.ExecuteNonQuery();
    });

    public SearchReport? FindReport(Guid id) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM search_reports WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var report = ReadReport(reader);
        reader.Close();
        return report with { Findings = LoadFindings(connection, id) };
    });

    public IReadOnlyList<SearchReport> ListReports(Guid personId, string scope = "catalog") => Locked(connection =>
    {
        var wanted = string.IsNullOrWhiteSpace(scope) ? "catalog" : scope.Trim().ToLowerInvariant();
        using var command = connection.CreateCommand();
        if (wanted == "all")
        {
            command.CommandText = "SELECT * FROM search_reports WHERE person_id = $id ORDER BY searched_at";
        }
        else
        {
            command.CommandText = "SELECT * FROM search_reports WHERE person_id = $id AND IFNULL(scope, 'catalog') = $scope ORDER BY searched_at";
            command.Parameters.AddWithValue("$scope", wanted);
        }

        command.Parameters.AddWithValue("$id", personId.ToString());
        using var reader = command.ExecuteReader();
        var reports = new List<SearchReport>();
        while (reader.Read())
        {
            reports.Add(ReadReport(reader));
        }

        reader.Close();
        return reports.Select(report => report with { Findings = LoadFindings(connection, report.Id) }).ToList();
    });

    public SearchReport? LatestReport(Guid personId, string scope = "catalog") => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM search_reports WHERE person_id = $id AND IFNULL(scope, 'catalog') = $scope ORDER BY searched_at DESC LIMIT 1";
        command.Parameters.AddWithValue("$id", personId.ToString());
        command.Parameters.AddWithValue("$scope", string.IsNullOrWhiteSpace(scope) ? "catalog" : scope);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var report = ReadReport(reader);
        reader.Close();
        return report with { Findings = LoadFindings(connection, report.Id) };
    });

    public void SaveRemoval(RemovalRequest request) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO removal_requests
                (id, person_id, report_id, broker_id, broker_name, created_at, to_address, from_address, reply_to, subject, body, status, error)
            VALUES
                ($id, $person, $report, $broker, $name, $at, $to, $from, $reply, $subject, $body, $status, $error)
            """;
        command.Parameters.AddWithValue("$id", request.Id.ToString());
        command.Parameters.AddWithValue("$person", request.PersonId.ToString());
        command.Parameters.AddWithValue("$report", request.ReportId.ToString());
        command.Parameters.AddWithValue("$broker", request.BrokerId);
        command.Parameters.AddWithValue("$name", request.BrokerName);
        command.Parameters.AddWithValue("$at", request.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$to", request.To);
        command.Parameters.AddWithValue("$from", request.From);
        command.Parameters.AddWithValue("$reply", request.ReplyTo);
        command.Parameters.AddWithValue("$subject", request.Subject);
        command.Parameters.AddWithValue("$body", request.Body);
        command.Parameters.AddWithValue("$status", Parsing.RemovalStatusName(request.Status));
        command.Parameters.AddWithValue("$error", (object?)request.Error ?? DBNull.Value);
        command.ExecuteNonQuery();
    });

    public RemovalRequest? FindRemoval(Guid id) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM removal_requests WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString());
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRemoval(reader) : null;
    });

    public IReadOnlyList<RemovalRequest> ListRemovals(Guid? personId, Guid? reportId) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT * FROM removal_requests
            WHERE ($person IS NULL OR person_id = $person)
              AND ($report IS NULL OR report_id = $report)
            ORDER BY created_at
            """;
        command.Parameters.AddWithValue("$person", personId?.ToString() ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$report", reportId?.ToString() ?? (object)DBNull.Value);
        using var reader = command.ExecuteReader();
        var list = new List<RemovalRequest>();
        while (reader.Read())
        {
            list.Add(ReadRemoval(reader));
        }

        return list;
    });

    public bool ReportHasRemovals(Guid reportId) => Locked(connection =>
        ScalarInt(connection, "SELECT COUNT(*) FROM removal_requests WHERE report_id = $id AND status != 'requested'", ("$id", reportId.ToString())) > 0);

    public void DeleteRequestedRemoval(Guid reportId, string brokerId) => Locked(connection =>
    {
        Execute(connection, """
            DELETE FROM removal_requests
            WHERE report_id = $report AND broker_id = $broker COLLATE NOCASE AND status = 'requested'
            """, ("$report", reportId.ToString()), ("$broker", brokerId));
    });

    public void SetRemovalOutcome(Guid id, RemovalStatus status, string? error) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE removal_requests
            SET status = $status, error = $error
            WHERE id = $id
            """;
        command.Parameters.AddWithValue("$status", Parsing.RemovalStatusName(status));
        command.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id.ToString());
        if (command.ExecuteNonQuery() == 0)
        {
            throw new AppException("That letter is not on file.", 404);
        }
    });

    public MailSettings GetMailSettings() => Locked(connection =>
    {
        var values = ReadSettings(connection);
        return new MailSettings
        {
            Host = values.GetValueOrDefault("mail.host") ?? "",
            Port = int.TryParse(values.GetValueOrDefault("mail.port"), out var port) ? port : 587,
            Username = values.GetValueOrDefault("mail.username") ?? "",
            From = values.GetValueOrDefault("mail.from") ?? "",
            ProtectedPassword = values.GetValueOrDefault("mail.password"),
            Armed = values.GetValueOrDefault("mail.armed") == "true",
            Delivery = Parsing.Delivery(values.GetValueOrDefault("mail.delivery")),
        };
    });

    public string? GetSetting(string key) => Locked(connection =>
    {
        var values = ReadSettings(connection);
        return values.TryGetValue(key, out var value) ? value : null;
    });

    public void SetSetting(string key, string value) => Locked(connection => UpsertSetting(connection, key, value));

    public void SaveMailSettings(MailSettings settings) => Locked(connection =>
    {
        UpsertSetting(connection, "mail.host", settings.Host);
        UpsertSetting(connection, "mail.port", settings.Port.ToString(CultureInfo.InvariantCulture));
        UpsertSetting(connection, "mail.username", settings.Username);
        UpsertSetting(connection, "mail.from", settings.From);
        UpsertSetting(connection, "mail.password", settings.ProtectedPassword ?? "");
        UpsertSetting(connection, "mail.armed", settings.Armed ? "true" : "false");
        UpsertSetting(connection, "mail.delivery", Parsing.DeliveryName(settings.Delivery));
    });

    public IReadOnlyList<FreezeNote> GetFreezes(Guid personId) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM freezes WHERE person_id = $id";
        command.Parameters.AddWithValue("$id", personId.ToString());
        using var reader = command.ExecuteReader();
        var list = new List<FreezeNote>();
        while (reader.Read())
        {
            list.Add(new FreezeNote
            {
                Bureau = reader.GetString(reader.GetOrdinal("bureau")),
                Status = Parsing.Freeze(reader.GetString(reader.GetOrdinal("status"))),
                NotedOn = ReadDate(reader, "noted_on"),
            });
        }

        return list;
    });

    public void SaveFreeze(Guid personId, FreezeNote note) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO freezes (person_id, bureau, status, noted_on)
            VALUES ($person, $bureau, $status, $noted)
            ON CONFLICT(person_id, bureau) DO UPDATE SET status = excluded.status, noted_on = excluded.noted_on
            """;
        command.Parameters.AddWithValue("$person", personId.ToString());
        command.Parameters.AddWithValue("$bureau", note.Bureau);
        command.Parameters.AddWithValue("$status", Parsing.FreezeName(note.Status));
        command.Parameters.AddWithValue("$noted", note.NotedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? (object)DBNull.Value);
        command.ExecuteNonQuery();
    });

    public IReadOnlyList<TrackedResult> ListTrackedResults(Guid personId) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM tracked_results WHERE person_id = $id ORDER BY noted_on";
        command.Parameters.AddWithValue("$id", personId.ToString());
        using var reader = command.ExecuteReader();
        var list = new List<TrackedResult>();
        while (reader.Read())
        {
            list.Add(new TrackedResult
            {
                Id = Guid.Parse(reader.GetString(reader.GetOrdinal("id"))),
                Url = reader.GetString(reader.GetOrdinal("url")),
                Status = reader.GetString(reader.GetOrdinal("status")),
                NotedOn = ReadDate(reader, "noted_on") ?? DateOnly.FromDateTime(DateTime.UtcNow),
            });
        }

        return list;
    });

    public void AddTrackedResult(Guid personId, TrackedResult result) => Locked(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO tracked_results (id, person_id, url, status, noted_on) VALUES ($id, $person, $url, $status, $noted)";
        command.Parameters.AddWithValue("$id", result.Id.ToString());
        command.Parameters.AddWithValue("$person", personId.ToString());
        command.Parameters.AddWithValue("$url", result.Url);
        command.Parameters.AddWithValue("$status", result.Status);
        command.Parameters.AddWithValue("$noted", result.NotedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    });

    private Person? FindPerson(SqliteConnection connection, Guid id)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM people WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString());
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadPerson(reader) : null;
    }

    private ReRunSchedule ReadSchedule(SqliteConnection connection, Guid personId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM schedules WHERE person_id = $id";
        command.Parameters.AddWithValue("$id", personId.ToString());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return new ReRunSchedule { PersonId = personId };
        }

        return new ReRunSchedule
        {
            PersonId = personId,
            Enabled = reader.GetInt32(reader.GetOrdinal("enabled")) == 1,
            StartDate = ReadDate(reader, "start_date"),
            Frequency = reader.IsDBNull(reader.GetOrdinal("frequency")) ? null : Parsing.Frequency(reader.GetString(reader.GetOrdinal("frequency"))),
        };
    }

    private static List<SearchFinding> LoadFindings(SqliteConnection connection, Guid reportId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT broker_id, result, detail, checked_url, removal_requested FROM search_findings WHERE report_id = $id";
        command.Parameters.AddWithValue("$id", reportId.ToString());
        using var reader = command.ExecuteReader();
        var list = new List<SearchFinding>();
        while (reader.Read())
        {
            list.Add(new SearchFinding
            {
                BrokerId = reader.GetString(0),
                Result = Parsing.Finding(reader.GetString(1)),
                Detail = reader.IsDBNull(2) ? null : reader.GetString(2),
                CheckedUrl = reader.IsDBNull(3) ? null : reader.GetString(3),
                RemovalRequested = !reader.IsDBNull(4) && reader.GetInt32(4) == 1,
            });
        }

        return list;
    }

    private static void EnsureColumn(SqliteConnection connection, string table, string column, string type)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT 1 FROM pragma_table_info('{table}') WHERE name = $name";
        command.Parameters.AddWithValue("$name", column);
        if (command.ExecuteScalar() is not null)
        {
            return;
        }

        Execute(connection, $"ALTER TABLE {table} ADD COLUMN {column} {type}");
    }

    private static void InsertBroker(SqliteConnection connection, Broker broker)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO brokers (id, name, email, website, opt_out_url, search_url, region, category, custom, asks_for, roster)
            VALUES ($id, $name, $email, $website, $opt, $search, $region, $category, $custom, $asks, $roster)
            """;
        command.Parameters.AddWithValue("$id", broker.Id);
        command.Parameters.AddWithValue("$name", broker.Name);
        command.Parameters.AddWithValue("$email", broker.Email);
        command.Parameters.AddWithValue("$website", (object?)broker.Website ?? DBNull.Value);
        command.Parameters.AddWithValue("$opt", (object?)broker.OptOutUrl ?? DBNull.Value);
        command.Parameters.AddWithValue("$search", (object?)broker.SearchUrl ?? DBNull.Value);
        command.Parameters.AddWithValue("$region", broker.Region);
        command.Parameters.AddWithValue("$category", broker.Category);
        command.Parameters.AddWithValue("$custom", broker.Custom ? 1 : 0);
        command.Parameters.AddWithValue("$asks", broker.AsksFor.Count == 0 ? DBNull.Value : string.Join(",", broker.AsksFor));
        command.Parameters.AddWithValue("$roster", string.IsNullOrWhiteSpace(broker.Roster) ? "catalog" : broker.Roster);
        command.ExecuteNonQuery();
    }

    private static void BindPerson(SqliteCommand command, Person person)
    {
        command.Parameters.AddWithValue("$id", person.Id.ToString());
        command.Parameters.AddWithValue("$first", person.FirstName);
        command.Parameters.AddWithValue("$last", person.LastName);
        command.Parameters.AddWithValue("$emails", JsonSerializer.Serialize(person.Emails));
        command.Parameters.AddWithValue("$address", (object?)person.Address ?? DBNull.Value);
        command.Parameters.AddWithValue("$city", (object?)person.City ?? DBNull.Value);
        command.Parameters.AddWithValue("$region", (object?)person.Region ?? DBNull.Value);
        command.Parameters.AddWithValue("$postal", (object?)person.PostalCode ?? DBNull.Value);
        command.Parameters.AddWithValue("$country", (object?)person.Country ?? DBNull.Value);
        command.Parameters.AddWithValue("$phone", (object?)person.Phone ?? DBNull.Value);
        command.Parameters.AddWithValue("$dob", person.DateOfBirth?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$letter", Parsing.LetterKindName(person.Letter));
        command.Parameters.AddWithValue("$letterEmail", (object?)person.LetterEmail ?? DBNull.Value);
    }

    private static Person ReadPerson(SqliteDataReader reader) => new()
    {
        Id = Guid.Parse(reader.GetString(reader.GetOrdinal("id"))),
        FirstName = reader.GetString(reader.GetOrdinal("first_name")),
        LastName = reader.GetString(reader.GetOrdinal("last_name")),
        Emails = JsonSerializer.Deserialize<List<string>>(reader.GetString(reader.GetOrdinal("emails_json"))) ?? [],
        Address = ReadString(reader, "address"),
        City = ReadString(reader, "city"),
        Region = ReadString(reader, "region"),
        PostalCode = ReadString(reader, "postal_code"),
        Country = ReadString(reader, "country"),
        Phone = ReadString(reader, "phone"),
        DateOfBirth = ReadDate(reader, "date_of_birth"),
        LetterEmail = ReadString(reader, "letter_email"),
        Letter = Parsing.LetterKind(reader.GetString(reader.GetOrdinal("letter_kind"))),
    };

    private static Broker ReadBroker(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(reader.GetOrdinal("id")),
        Name = reader.GetString(reader.GetOrdinal("name")),
        Email = reader.GetString(reader.GetOrdinal("email")),
        Website = ReadString(reader, "website"),
        OptOutUrl = ReadString(reader, "opt_out_url"),
        SearchUrl = ReadString(reader, "search_url"),
        Region = reader.GetString(reader.GetOrdinal("region")),
        Category = reader.GetString(reader.GetOrdinal("category")),
        Custom = reader.GetInt32(reader.GetOrdinal("custom")) == 1,
        Roster = ReadString(reader, "roster") ?? "catalog",
        AsksFor = ReadAsks(reader),
    };

    private static IReadOnlyList<string> ReadAsks(SqliteDataReader reader)
    {
        var raw = ReadString(reader, "asks_for");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(LetterComposer.IsIncludedField)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static SearchReport ReadReport(SqliteDataReader reader) => new()
    {
        Id = Guid.Parse(reader.GetString(reader.GetOrdinal("id"))),
        PersonId = Guid.Parse(reader.GetString(reader.GetOrdinal("person_id"))),
        SearchedAt = DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("searched_at")), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        SlotDate = ReadDate(reader, "slot_date"),
        Trigger = reader.GetString(reader.GetOrdinal("trigger")) == "scheduled" ? ReportTrigger.Scheduled : ReportTrigger.Manual,
        Scope = ReadString(reader, "scope") ?? "catalog",
        Findings = [],
    };

    private static RemovalRequest ReadRemoval(SqliteDataReader reader)
    {
        var status = reader.GetString(reader.GetOrdinal("status")) switch
        {
            "sent" => RemovalStatus.Sent,
            "saved_to_outbox" => RemovalStatus.SavedToOutbox,
            "gmail_draft" => RemovalStatus.GmailDraft,
            "requested" => RemovalStatus.Requested,
            "confirmed" => RemovalStatus.Confirmed,
            _ => RemovalStatus.Failed,
        };
        return new RemovalRequest
        {
            Id = Guid.Parse(reader.GetString(reader.GetOrdinal("id"))),
            PersonId = Guid.Parse(reader.GetString(reader.GetOrdinal("person_id"))),
            ReportId = Guid.Parse(reader.GetString(reader.GetOrdinal("report_id"))),
            BrokerId = reader.GetString(reader.GetOrdinal("broker_id")),
            BrokerName = reader.GetString(reader.GetOrdinal("broker_name")),
            CreatedAt = DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("created_at")), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            To = reader.GetString(reader.GetOrdinal("to_address")),
            From = reader.GetString(reader.GetOrdinal("from_address")),
            ReplyTo = reader.GetString(reader.GetOrdinal("reply_to")),
            Subject = reader.GetString(reader.GetOrdinal("subject")),
            Body = reader.GetString(reader.GetOrdinal("body")),
            Status = status,
            Error = ReadString(reader, "error"),
        };
    }

    private static Dictionary<string, string> ReadSettings(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM settings";
        using var reader = command.ExecuteReader();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            values[reader.GetString(0)] = reader.GetString(1);
        }

        return values;
    }

    private static void UpsertSetting(SqliteConnection connection, string key, string value)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private static string? ReadString(SqliteDataReader reader, string column) =>
        reader.IsDBNull(reader.GetOrdinal(column)) ? null : reader.GetString(reader.GetOrdinal(column));

    private static DateOnly? ReadDate(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        return DateOnly.ParseExact(reader.GetString(ordinal), "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static int ScalarInt(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private void Locked(Action<SqliteConnection> work)
    {
        _gate.Wait();
        try
        {
            using var connection = Open();
            work(connection);
        }
        finally
        {
            _gate.Release();
        }
    }

    private T Locked<T>(Func<SqliteConnection, T> work)
    {
        _gate.Wait();
        try
        {
            using var connection = Open();
            return work(connection);
        }
        finally
        {
            _gate.Release();
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        command.ExecuteNonQuery();
        return connection;
    }
}
