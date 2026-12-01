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
        var replyTo = person.Emails[0].Trim();
        var body = BuildBody(person, broker, fullName);
        return new ComposedLetter(broker.Email.Trim(), fromAddress.Trim(), replyTo, subject, body);
    }

    private static string BuildBody(Person person, Broker broker, string fullName)
    {
        var lines = new List<string>
        {
            $"Dear {broker.Name} privacy team,",
            "",
            "I am writing to ask you to delete all personal information you hold about me,",
            "and to stop selling, sharing, or publishing it. That includes public listings,",
            "people-search profiles, marketing lists, and any copy of my email addresses.",
            "",
            Statute(person.Letter),
            "",
            "Please delete the following, and any other record that matches me:",
            $"Name: {fullName}",
        };

        var index = 1;
        foreach (var email in person.Emails)
        {
            lines.Add($"Email {index}: {email.Trim()}");
            index++;
        }

        Add(lines, "Street address", person.Address);
        Add(lines, "City", person.City);
        Add(lines, "State or region", person.Region);
        Add(lines, "Postal code", person.PostalCode);
        Add(lines, "Country", person.Country);
        Add(lines, "Phone", person.Phone);
        if (person.DateOfBirth is not null)
        {
            lines.Add($"Date of birth: {person.DateOfBirth.Value:yyyy-MM-dd}");
        }

        if (!string.IsNullOrWhiteSpace(broker.OptOutUrl))
        {
            lines.Add("");
            lines.Add("Your removal page, if this request should also be entered there:");
            lines.Add(broker.OptOutUrl.Trim());
        }

        lines.Add("");
        lines.Add("Please confirm in writing when the deletion is complete, including removal");
        lines.Add("from public search results and from any downstream buyers you can reach.");
        lines.Add("");
        lines.Add("Thank you.");
        lines.Add(fullName);
        lines.Add(person.Emails[0].Trim());
        return string.Join("\n", lines);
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

    private static void Add(List<string> lines, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            MailSafety.RequireHeader(value, label);
            lines.Add($"{label}: {value.Trim()}");
        }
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
