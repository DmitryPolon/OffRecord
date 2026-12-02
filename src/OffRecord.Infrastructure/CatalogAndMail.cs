using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using OffRecord.Application;
using OffRecord.Domain;

namespace OffRecord.Infrastructure;

public static class OffRecordPaths
{
    public const string WindowsHome = @"D:\Code\Code\OffRecord";

    public static string ResolveHome()
    {
        return ResolveHome(
            Environment.GetEnvironmentVariable("OFFRECORD_HOME"),
            OperatingSystem.IsWindows() && Directory.Exists(@"D:\"),
            LocalFallback());
    }

    public static string ResolveHome(string? configured, bool windowsDriveReady, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured);
        }

        return windowsDriveReady ? WindowsHome : fallback;
    }

    public static string? OtherHomeWithData(string current)
    {
        var currentFull = Path.GetFullPath(current);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            WindowsHome,
            string.IsNullOrWhiteSpace(local) ? "" : Path.Combine(local, "OffRecord"),
        };
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            string full;
            try
            {
                full = Path.GetFullPath(candidate);
            }
            catch (Exception)
            {
                continue;
            }

            if (string.Equals(full, currentFull, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (File.Exists(Path.Combine(full, "offrecord.db")))
            {
                return full;
            }
        }

        return null;
    }

    private static string LocalFallback()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }

        return Path.Combine(root, "OffRecord");
    }
}

public sealed class FileSecretProtector : ISecretProtector
{
    private readonly byte[] _key;

    public FileSecretProtector(string home)
    {
        Directory.CreateDirectory(home);
        var path = Path.Combine(home, "secret.key");
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(32));
            TryRestrict(path);
        }

        _key = File.ReadAllBytes(path);
        if (_key.Length != 32)
        {
            throw new InvalidOperationException("The local encryption key is unreadable.");
        }
    }

    public string Protect(string plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(_key, tag.Length);
        aes.Encrypt(nonce, plain, cipher, tag);
        var packed = new byte[nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(nonce, 0, packed, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, packed, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, packed, nonce.Length + tag.Length, cipher.Length);
        return Convert.ToBase64String(packed);
    }

    public string Unprotect(string protectedText)
    {
        var packed = Convert.FromBase64String(protectedText);
        if (packed.Length < 12 + 16)
        {
            throw new InvalidOperationException("The stored mailbox secret is unreadable.");
        }

        var nonce = packed[..12];
        var tag = packed[12..28];
        var cipher = packed[28..];
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(_key, tag.Length);
        aes.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }

    private static void TryRestrict(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}

public sealed class CatalogFile
{
    public string? Id { get; set; }
    public string? Source { get; set; }
    public List<CatalogRow> Brokers { get; set; } = [];
}

public sealed class CatalogRow
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Email { get; set; }
    public string? Website { get; set; }
    public string? OptOutUrl { get; set; }
    public string? SearchUrl { get; set; }
    public string? Region { get; set; }
    public string? Category { get; set; }
    public List<string> AsksFor { get; set; } = [];
}

public sealed class BrokerCatalogImporter(IOffRecordDatabase database)
{
    public int ImportCurrent()
    {
        var file = ReadFile();
        var stamp = string.IsNullOrWhiteSpace(file.Id) ? "catalog" : file.Id.Trim();
        if (database.GetSetting("catalog.id") == stamp)
        {
            return 0;
        }

        var brokers = ToBrokers(file);
        database.ReplaceSeedBrokers(brokers);
        database.SetSetting("catalog.id", stamp);
        return brokers.Count;
    }

    public static IReadOnlyList<Broker> ReadCatalog() => ToBrokers(ReadFile());

    private static CatalogFile ReadFile()
    {
        var assembly = typeof(BrokerCatalogImporter).Assembly;
        using var stream = assembly.GetManifestResourceStream("OffRecord.Infrastructure.catalog.json")
            ?? throw new InvalidOperationException("The broker catalog is missing from the app.");
        return JsonSerializer.Deserialize<CatalogFile>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        }) ?? new CatalogFile();
    }

    private static IReadOnlyList<Broker> ToBrokers(CatalogFile file)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var brokers = new List<Broker>();
        foreach (var row in file.Brokers)
        {
            var id = row.Id?.Trim() ?? "";
            var name = row.Name?.Trim() ?? "";
            var email = row.Email?.Trim() ?? "";
            var optOut = MailSafety.CleanHttpUrl(row.OptOutUrl);
            if (id.Length == 0 || name.Length == 0 || !seen.Add(id) || (email.Length == 0 && optOut is null))
            {
                continue;
            }

            try
            {
                MailSafety.RequireHeader(name, "Broker name");
                if (email.Length > 0)
                {
                    MailSafety.RequireAddress(email, "Broker email");
                }
            }
            catch (InvalidOperationException)
            {
                if (optOut is null)
                {
                    continue;
                }

                email = "";
            }

            brokers.Add(new Broker
            {
                Id = id,
                Name = name,
                Email = email,
                Website = MailSafety.CleanHttpUrl(row.Website),
                OptOutUrl = optOut,
                SearchUrl = CleanSearchUrl(row.SearchUrl),
                Region = string.IsNullOrWhiteSpace(row.Region) ? "us" : row.Region.Trim().ToLowerInvariant(),
                Category = string.IsNullOrWhiteSpace(row.Category) ? "other" : row.Category.Trim().ToLowerInvariant(),
                AsksFor = (row.AsksFor ?? []).Where(LetterComposer.IsIncludedField).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            });
        }

        return brokers;
    }

    internal static string? CleanSearchUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var template = value.Trim();
        var withoutTokens = template
            .Replace("{first}", "a", StringComparison.Ordinal)
            .Replace("{last}", "b", StringComparison.Ordinal)
            .Replace("{name}", "a", StringComparison.Ordinal)
            .Replace("{city}", "c", StringComparison.Ordinal)
            .Replace("{region}", "d", StringComparison.Ordinal);
        if (withoutTokens.Contains('{') || withoutTokens.Contains('}') || !Uri.TryCreate(withoutTokens, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        return template;
    }
}

public sealed class OptOutFile
{
    public string? Id { get; set; }
    public string? Source { get; set; }
    public string? Author { get; set; }
    public string? Updated { get; set; }
    public string? License { get; set; }
    public string? LicenseUrl { get; set; }
    public List<OptOutRow> Brokers { get; set; } = [];
    public List<OptOutNote> Notes { get; set; } = [];
}

public sealed class OptOutRow
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Email { get; set; }
    public string? Website { get; set; }
    public string? OptOutUrl { get; set; }
    public string? SearchUrl { get; set; }
    public string? Region { get; set; }
    public string? Category { get; set; }
    public List<string> AsksFor { get; set; } = [];
    public bool Crucial { get; set; }
    public bool High { get; set; }
    public bool Phone { get; set; }
    public bool IdRequired { get; set; }
    public bool Paid { get; set; }
    public int Rank { get; set; }
    public string? Text { get; set; }
    public List<OptOutLink> Links { get; set; } = [];
}

public sealed class OptOutLink
{
    public string? Label { get; set; }
    public string? Url { get; set; }
}

public sealed class OptOutNote
{
    public string? Id { get; set; }
    public string? Title { get; set; }
    public string? Text { get; set; }
    public List<OptOutLink> Links { get; set; } = [];
}

public sealed class OptOutCatalogImporter(IOffRecordDatabase database)
{
    public int ImportCurrent()
    {
        var file = ReadFile();
        var stamp = string.IsNullOrWhiteSpace(file.Id) ? "optout" : file.Id.Trim();
        if (database.GetSetting("optout.id") == stamp)
        {
            return 0;
        }

        var brokers = ToBrokers(file);
        database.ReplaceOptOutBrokers(brokers);
        database.SetSetting("optout.id", stamp);
        return brokers.Count;
    }

    public static OptOutFile ReadFile()
    {
        var assembly = typeof(OptOutCatalogImporter).Assembly;
        using var stream = assembly.GetManifestResourceStream("OffRecord.Infrastructure.opt-out.json")
            ?? throw new InvalidOperationException("The opt-out list is missing from the app.");
        return JsonSerializer.Deserialize<OptOutFile>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        }) ?? new OptOutFile();
    }

    public static IReadOnlyList<Broker> ReadCatalog() => ToBrokers(ReadFile());

    private static IReadOnlyList<Broker> ToBrokers(OptOutFile file)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var brokers = new List<Broker>();
        foreach (var row in file.Brokers.OrderBy(item => item.Rank))
        {
            var id = row.Id?.Trim() ?? "";
            var name = row.Name?.Trim() ?? "";
            var email = row.Email?.Trim() ?? "";
            var optOut = MailSafety.CleanHttpUrl(row.OptOutUrl);
            if (id.Length == 0 || name.Length == 0 || !id.StartsWith("optout-", StringComparison.OrdinalIgnoreCase) || !seen.Add(id) || (email.Length == 0 && optOut is null))
            {
                continue;
            }

            try
            {
                MailSafety.RequireHeader(name, "Broker name");
                if (email.Length > 0)
                {
                    MailSafety.RequireAddress(email, "Broker email");
                }
            }
            catch (InvalidOperationException)
            {
                if (optOut is null)
                {
                    continue;
                }

                email = "";
            }

            brokers.Add(new Broker
            {
                Id = id,
                Name = name,
                Email = email,
                Website = MailSafety.CleanHttpUrl(row.Website),
                OptOutUrl = optOut,
                SearchUrl = BrokerCatalogImporter.CleanSearchUrl(row.SearchUrl),
                Region = string.IsNullOrWhiteSpace(row.Region) ? "us" : row.Region.Trim().ToLowerInvariant(),
                Category = string.IsNullOrWhiteSpace(row.Category) ? "people-search" : row.Category.Trim().ToLowerInvariant(),
                Roster = "optout",
                AsksFor = (row.AsksFor ?? []).Where(LetterComposer.IsIncludedField).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            });
        }

        return brokers;
    }
}

public sealed class UnsubscribeLog(IOffRecordDatabase database) : IUnsubscribeLog
{
    public void Write(string kind, string broker, string outcome, string? error)
    {
        try
        {
            var directory = Path.Combine(database.DataDirectory, "logs");
            Directory.CreateDirectory(directory);
            var detail = (error ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            if (detail.Length > 500)
            {
                detail = detail[..500];
            }

            var line = $"{DateTimeOffset.UtcNow:O}\t{kind}\t{broker}\t{outcome}\t{detail}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(directory, "unsubscribe.log"), line);
        }
        catch (IOException)
        {
            // The letter row still holds the error when the log file cannot be written.
        }
    }

    public IReadOnlyList<UnsubscribeLogEntry> Recent(int limit)
    {
        var path = Path.Combine(database.DataDirectory, "logs", "unsubscribe.log");
        if (!File.Exists(path))
        {
            return [];
        }

        var lines = File.ReadAllLines(path);
        var entries = new List<UnsubscribeLogEntry>();
        foreach (var line in lines.Reverse().Take(Math.Clamp(limit, 1, 200)))
        {
            var parts = line.Split('\t');
            if (parts.Length < 4 || !DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
            {
                continue;
            }

            entries.Add(new UnsubscribeLogEntry(at, parts[1], parts[2], parts[3], parts.Length > 4 ? parts[4] : ""));
        }

        return entries;
    }
}

public sealed class RemovalDispatcher(IOffRecordDatabase database, ISecretProtector protector) : IRemovalDispatcher
{
    public async Task<DispatchResult> DispatchAsync(ComposedLetter letter, CancellationToken cancellationToken)
    {
        var settings = database.GetMailSettings();
        if (settings.PlacesInGmail)
        {
            await AppendGmailDraftAsync(letter, settings, cancellationToken);
            return new DispatchResult(DispatchOutcome.GmailDraft, null);
        }

        if (settings.Delivery != DeliveryMode.Smtp || !settings.Armed)
        {
            await WriteDraftAsync(letter, cancellationToken);
            return new DispatchResult(DispatchOutcome.SavedToOutbox, null);
        }

        await SendSmtpAsync(letter, settings, cancellationToken);
        return new DispatchResult(DispatchOutcome.Sent, null);
    }

    public static byte[] ToUnsentDraft(ComposedLetter letter)
    {
        using var message = BuildMessage(letter, unsent: true);
        using var stream = new MemoryStream();
        message.WriteTo(stream);
        return stream.ToArray();
    }

    private async Task WriteDraftAsync(ComposedLetter letter, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(database.DataDirectory, "drafts");
        Directory.CreateDirectory(directory);
        var name = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}.eml";
        var path = Path.Combine(directory, name);
        var bytes = ToUnsentDraft(letter);
        await File.WriteAllBytesAsync(path, bytes, cancellationToken);
    }

    public async Task<GmailDraftReceipt> PlaceGmailTestDraftAsync(CancellationToken cancellationToken)
    {
        var settings = database.GetMailSettings();
        if (!settings.PlacesInGmail)
        {
            throw new InvalidOperationException("Save the Gmail address and an app password on the Mail page. Until then, letters stay in the drafts folder on this computer.");
        }

        var account = settings.GmailAccount();
        MailSafety.RequireAddress(account, "From address");
        var letter = new ComposedLetter(
            account,
            account,
            account,
            "OffRecord draft test",
            "This is a test draft from OffRecord. It was saved in Gmail and was not sent.\n");
        return await AppendGmailDraftAsync(letter, settings, cancellationToken);
    }

    private async Task<GmailDraftReceipt> AppendGmailDraftAsync(ComposedLetter letter, MailSettings settings, CancellationToken cancellationToken)
    {
        var account = settings.GmailAccount();
        if (!MailSettings.IsGmailAddress(account) || string.IsNullOrEmpty(settings.ProtectedPassword))
        {
            throw new InvalidOperationException("Gmail drafts need the Gmail address and an app password on the Mail page. The account password will not work.");
        }

        var password = MailSafety.NormalizeAppPassword(protector.Unprotect(settings.ProtectedPassword));
        using var message = BuildMessage(letter, unsent: false);
        using var client = new ImapClient();
        try
        {
            await client.ConnectAsync("imap.gmail.com", 993, SecureSocketOptions.SslOnConnect, cancellationToken);
            try
            {
                await client.AuthenticateAsync(account, password, cancellationToken);
            }
            catch (Exception exception) when (IsGmailLoginRefusal(exception))
            {
                throw new InvalidOperationException(ExplainGmailLogin(exception.Message), exception);
            }

            var drafts = await GmailDraftsFolderAsync(client, cancellationToken);
            await drafts.OpenAsync(FolderAccess.ReadWrite, cancellationToken);
            await drafts.StatusAsync(StatusItems.Count, cancellationToken);
            var before = drafts.Count;
            var uid = await drafts.AppendAsync(message, MessageFlags.Draft, cancellationToken);
            await drafts.StatusAsync(StatusItems.Count, cancellationToken);
            var id = uid.HasValue ? uid.Value.Id.ToString() : "";
            if (drafts.Count < before + 1 && id.Length == 0)
            {
                throw new InvalidOperationException($"Gmail signed in as {account} on imap.gmail.com:993 but did not add a message to {drafts.FullName}.");
            }

            return new GmailDraftReceipt(account, drafts.FullName, id, drafts.Count, letter.To, letter.Subject);
        }
        catch (Exception exception) when (exception is not InvalidOperationException and not OperationCanceledException)
        {
            throw new InvalidOperationException(ExplainImapFailure(exception.Message), exception);
        }
        finally
        {
            password = "";
            if (client.IsConnected)
            {
                await client.DisconnectAsync(true, CancellationToken.None);
            }
        }
    }

    private static async Task<IMailFolder> GmailDraftsFolderAsync(ImapClient client, CancellationToken cancellationToken)
    {
        try
        {
            var special = client.GetFolder(SpecialFolder.Drafts);
            if (special is not null)
            {
                return special;
            }
        }
        catch (Exception exception) when (exception is FolderNotFoundException or NotSupportedException)
        {
        }

        if (client.PersonalNamespaces.Count == 0)
        {
            throw new InvalidOperationException("Gmail did not list any mail folders. In Gmail, open Settings, Forwarding and POP/IMAP, and turn IMAP on.");
        }

        var root = client.GetFolder(client.PersonalNamespaces[0]);
        var found = await FindDraftsFolderAsync(root, cancellationToken);
        return found ?? throw new InvalidOperationException("Gmail did not show a Drafts folder. In Gmail, open Settings, Forwarding and POP/IMAP, and turn IMAP on.");
    }

    private static async Task<IMailFolder?> FindDraftsFolderAsync(IMailFolder parent, CancellationToken cancellationToken)
    {
        var children = await parent.GetSubfoldersAsync(false, cancellationToken);
        foreach (var folder in children)
        {
            if (folder.Attributes.HasFlag(FolderAttributes.Drafts) || folder.Name.Equals("Drafts", StringComparison.OrdinalIgnoreCase))
            {
                return folder;
            }
        }

        foreach (var folder in children)
        {
            var nested = await FindDraftsFolderAsync(folder, cancellationToken);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static bool IsGmailLoginRefusal(Exception exception) =>
        exception is AuthenticationException
        || exception.Message.Contains("AUTHENTICATIONFAILED", StringComparison.OrdinalIgnoreCase)
        || exception.Message.Contains("Application-specific password", StringComparison.OrdinalIgnoreCase)
        || exception.Message.Contains("Invalid credentials", StringComparison.OrdinalIgnoreCase);

    private static string ExplainGmailLogin(string? detail)
    {
        if (!string.IsNullOrWhiteSpace(detail)
            && (detail.Contains("Application-specific password", StringComparison.OrdinalIgnoreCase) || detail.Contains("534", StringComparison.Ordinal)))
        {
            return "Gmail refused the account password. Create an app password at https://myaccount.google.com/apppasswords and paste it on the Mail page.";
        }

        return "Gmail refused the login. Use an app password from https://myaccount.google.com/apppasswords on the Mail page.";
    }

    private static string ExplainImapFailure(string? detail)
    {
        if (!string.IsNullOrWhiteSpace(detail) && detail.Contains("IMAP", StringComparison.OrdinalIgnoreCase) && detail.Contains("disabled", StringComparison.OrdinalIgnoreCase))
        {
            return "Gmail has IMAP turned off. In Gmail, open Settings, Forwarding and POP/IMAP, turn IMAP on, then try again.";
        }

        var message = string.IsNullOrWhiteSpace(detail) ? "Gmail did not accept the draft." : detail.Trim();
        return message.Length > 300 ? message[..300] : message;
    }

    private async Task SendSmtpAsync(ComposedLetter letter, MailSettings settings, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrEmpty(settings.ProtectedPassword))
        {
            throw new InvalidOperationException("SMTP is not configured.");
        }

        var password = MailSafety.NormalizeAppPassword(protector.Unprotect(settings.ProtectedPassword));
        using var message = BuildMessage(letter, unsent: false);
        using var client = new SmtpClient();
        var options = settings.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        await client.ConnectAsync(settings.Host, settings.Port, options, cancellationToken);
        try
        {
            await client.AuthenticateAsync(settings.Username, password, cancellationToken);
            await IMailTransportExtensions.SendAsync(client, message, cancellationToken, null);
        }
        finally
        {
            password = "";
            if (client.IsConnected)
            {
                await client.DisconnectAsync(true, cancellationToken);
            }
        }
    }

    private static MimeMessage BuildMessage(ComposedLetter letter, bool unsent)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(letter.From));
        message.To.Add(MailboxAddress.Parse(letter.To));
        message.ReplyTo.Add(MailboxAddress.Parse(letter.ReplyTo));
        message.Subject = letter.Subject;
        message.Body = new TextPart("plain") { Text = letter.Body };
        if (unsent)
        {
            message.Headers.Add("X-Unsent", "1");
        }

        return message;
    }
}
