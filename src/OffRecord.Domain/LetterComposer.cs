namespace OffRecord.Domain;

public static class LetterComposer
{
    public static ComposedLetter Compose(Person person, Broker broker, string fromAddress)
    {
        MailSafety.RequireHeader(person.FirstName, "First name");
        MailSafety.RequireHeader(person.LastName, "Last name");
        MailSafety.RequireHeader(broker.Name, "Broker name");
        MailSafety.RequireAddress(fromAddress, "From address");
        MailSafety.RequireAddress(broker.Email, "Broker email");
        if (person.Emails.Count == 0)
        {
            throw new InvalidOperationException("At least one email address is required.");
        }

        foreach (var email in person.Emails)
        {
            MailSafety.RequireAddress(email, "Email address");
        }

        var fullName = person.FullName;
        var subject = $"Request to delete personal information for {fullName}";
        MailSafety.RequireHeader(subject, "Subject");
        var asksForEmail = broker.AsksFor.Any(field => field.Equals("email", StringComparison.OrdinalIgnoreCase));
        var replyTo = asksForEmail ? RequestedContactEmail : fromAddress.Trim();
        var body = BuildBody(person, broker, fullName);
        return new ComposedLetter(broker.Email.Trim(), fromAddress.Trim(), replyTo, subject, body);
    }

    public const string RequestedContactEmail = "DmitryPolonsky@hotmail.com";

    public static bool IsIncludedField(string field) => Included.Contains(field);

    private static readonly HashSet<string> Included = new(StringComparer.OrdinalIgnoreCase)
    {
        "first_name",
        "last_name",
        "full_name",
        "street_address",
        "address_line1",
        "city",
        "region",
        "postal_code",
        "postcode",
        "country",
        "date_of_birth",
        "email",
        "phone",
    };

    private static string BuildBody(Person person, Broker broker, string fullName)
    {
        var asked = broker.AsksFor
            .Where(IsIncludedField)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var lines = new List<string>
        {
            $"Dear {broker.Name} privacy team,",
            "",
            "Please delete the personal information you hold about me",
            "and stop selling, sharing, or publishing it.",
            "",
            Statute(person.Letter),
            "",
            asked.Count == 0
                ? "This letter gives my name only."
                : "Included below are the details your removal form asks for.",
            $"Name: {fullName}",
        };

        foreach (var field in asked)
        {
            AddAsked(lines, person, field);
        }

        if (!string.IsNullOrWhiteSpace(broker.OptOutUrl))
        {
            lines.Add("");
            lines.Add("Your removal page, if this request should also be entered there:");
            lines.Add(broker.OptOutUrl.Trim());
        }

        lines.Add("");
        lines.Add("Please confirm in writing when the deletion is complete.");
        lines.Add("");
        lines.Add("Thank you.");
        lines.Add(fullName);
        return string.Join("\n", lines);
    }

    private static void AddAsked(List<string> lines, Person person, string field)
    {
        switch (field)
        {
            case "first_name":
                Add(lines, "First name", person.FirstName, allowPhone: false);
                break;
            case "last_name":
                Add(lines, "Last name", person.LastName, allowPhone: false);
                break;
            case "full_name":
                break;
            case "street_address":
            case "address_line1":
                Add(lines, "Street address", person.Address, allowPhone: false);
                break;
            case "city":
                Add(lines, "City", person.City, allowPhone: false);
                break;
            case "region":
                Add(lines, "State or region", person.Region, allowPhone: false);
                break;
            case "postal_code":
            case "postcode":
                Add(lines, "Postal code", person.PostalCode, allowPhone: false);
                break;
            case "country":
                Add(lines, "Country", person.Country, allowPhone: false);
                break;
            case "date_of_birth" when person.DateOfBirth is not null:
                lines.Add($"Date of birth: {person.DateOfBirth.Value:yyyy-MM-dd}");
                break;
            case "email":
                lines.Add($"Email: {RequestedContactEmail}");
                break;
            case "phone":
                Add(lines, "Phone", person.Phone, allowPhone: true);
                break;
        }
    }

    private static string Statute(LetterKind letter) => letter switch
    {
        LetterKind.Gdpr =>
            "This is a request under Article 17 of the UK and EU GDPR (right to erasure), and under any other privacy law that applies.",
        LetterKind.Ccpa =>
            "This is a request under the California Consumer Privacy Act and the California Privacy Rights Act (right to delete), and under any other privacy law that applies.",
        _ =>
            "This is a request under the GDPR right to erasure, the CCPA/CPRA right to delete, and any other privacy law that applies.",
    };

    private static void Add(List<string> lines, string label, string? value, bool allowPhone)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var trimmed = value.Trim();
        if (trimmed.Contains('@') || LooksLikeSsn(trimmed) || (!allowPhone && LooksLikePhone(trimmed)))
        {
            return;
        }

        MailSafety.RequireHeader(trimmed, label);
        lines.Add($"{label}: {trimmed}");
    }

    private static bool LooksLikeSsn(string value) =>
        System.Text.RegularExpressions.Regex.IsMatch(value, @"\b\d{3}-\d{2}-\d{4}\b");

    private static bool LooksLikePhone(string value)
    {
        var digits = value.Count(char.IsDigit);
        if (digits < 7)
        {
            return false;
        }

        var compact = value.Count(character => !char.IsWhiteSpace(character));
        return digits * 2 >= compact;
    }
}

public static class MailSafety
{
    public static void RequireHeader(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"{field} is required.");
        }

        if (value.Any(character => character is '\r' or '\n' or '\0'))
        {
            throw new InvalidOperationException($"{field} cannot contain a line break.");
        }
    }

    public static string NormalizeAppPassword(string password)
    {
        var trimmed = password.Trim();
        var compact = new string(trimmed.Where(character => !char.IsWhiteSpace(character)).ToArray());
        if (compact.Length == 16 && compact.All(char.IsLetterOrDigit))
        {
            return compact;
        }

        return trimmed;
    }

    public static void RequireAddress(string value, string field)
    {
        RequireHeader(value, field);
        if (value.Contains(',') || value.Contains(';') || !value.Contains('@') || value.Contains(' '))
        {
            throw new InvalidOperationException($"{field} is not a single email address.");
        }

        var parts = value.Split('@');
        if (parts.Length != 2 || parts[0].Length == 0 || !parts[1].Contains('.'))
        {
            throw new InvalidOperationException($"{field} is not a single email address.");
        }
    }

    public static string? CleanHttpUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        return uri.ToString();
    }
}
