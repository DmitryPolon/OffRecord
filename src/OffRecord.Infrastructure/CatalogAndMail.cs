using System.Security.Cryptography;
using System.Text;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using OffRecord.Application;
using OffRecord.Domain;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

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

public sealed class BrokerFileDto
{
    public List<BrokerRowDto> Brokers { get; set; } = [];
}

public sealed class BrokerRowDto
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Email { get; set; }
    public string? Website { get; set; }

    [YamlMember(Alias = "opt_out_url")]
    public string? OptOutUrl { get; set; }

    public string? Region { get; set; }
    public string? Category { get; set; }
}

public sealed class BrokerCatalogImporter(IOffRecordDatabase database)
{
    public int ImportIfEmpty()
    {
        if (database.ListBrokers().Any(broker => !broker.Custom))
        {
            return 0;
        }

        var brokers = ReadCatalog();
        database.ReplaceSeedBrokers(brokers);
        return brokers.Count;
    }

    public static IReadOnlyList<Broker> ReadCatalog()
    {
        var assembly = typeof(BrokerCatalogImporter).Assembly;
        using var stream = assembly.GetManifestResourceStream("OffRecord.Infrastructure.brokers.yaml")
            ?? throw new InvalidOperationException("The broker catalog is missing from the app.");
        using var reader = new StreamReader(stream);
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var file = deserializer.Deserialize<BrokerFileDto>(reader) ?? new BrokerFileDto();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var brokers = new List<Broker>();
        foreach (var row in file.Brokers)
        {
            var id = row.Id?.Trim() ?? "";
            var name = row.Name?.Trim() ?? "";
            var email = row.Email?.Trim() ?? "";
            if (id.Length == 0 || name.Length == 0 || !seen.Add(id))
            {
                continue;
            }

            try
            {
                MailSafety.RequireAddress(email, "Broker email");
                MailSafety.RequireHeader(name, "Broker name");
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            brokers.Add(new Broker
            {
                Id = id,
                Name = name,
                Email = email,
                Website = MailSafety.CleanHttpUrl(row.Website),
                OptOutUrl = MailSafety.CleanHttpUrl(row.OptOutUrl),
                Region = string.IsNullOrWhiteSpace(row.Region) ? "us" : row.Region.Trim().ToLowerInvariant(),
                Category = string.IsNullOrWhiteSpace(row.Category) ? "other" : row.Category.Trim().ToLowerInvariant(),
            });
        }

        return brokers;
    }
}

public sealed class RemovalDispatcher(IOffRecordDatabase database, ISecretProtector protector) : IRemovalDispatcher
{
    public async Task<DispatchResult> DispatchAsync(ComposedLetter letter, CancellationToken cancellationToken)
    {
        var settings = database.GetMailSettings();
        if (settings.Delivery != DeliveryMode.Smtp || !settings.Armed)
        {
            await WriteOutboxAsync(letter, cancellationToken);
            return new DispatchResult(DispatchOutcome.SavedToOutbox, null);
        }

        await SendSmtpAsync(letter, settings, cancellationToken);
        return new DispatchResult(DispatchOutcome.Sent, null);
    }

    private async Task WriteOutboxAsync(ComposedLetter letter, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(database.DataDirectory, "outbox");
        Directory.CreateDirectory(directory);
        var message = BuildMessage(letter);
        var name = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}.eml";
        var path = Path.Combine(directory, name);
        await using var stream = File.Create(path);
        await message.WriteToAsync(stream, cancellationToken);
    }

    private async Task SendSmtpAsync(ComposedLetter letter, MailSettings settings, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrEmpty(settings.ProtectedPassword))
        {
            throw new InvalidOperationException("SMTP is not configured.");
        }

        var password = protector.Unprotect(settings.ProtectedPassword);
        using var message = BuildMessage(letter);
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

    private static MimeMessage BuildMessage(ComposedLetter letter)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(letter.From));
        message.To.Add(MailboxAddress.Parse(letter.To));
        message.ReplyTo.Add(MailboxAddress.Parse(letter.ReplyTo));
        message.Subject = letter.Subject;
        message.Body = new TextPart("plain") { Text = letter.Body };
        return message;
    }
}
