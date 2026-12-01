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
        var letterEmail = ContactEmail(person);
        var asksForEmail = letterEmail is not null && broker.AsksFor.Any(field => field.Equals("email", StringComparison.OrdinalIgnoreCase));
        var replyTo = asksForEmail ? letterEmail! : fromAddress.Trim();
        var body = BuildBody(person, broker, fullName);
        return new ComposedLetter(broker.Email.Trim(), fromAddress.Trim(), replyTo, subject, body);
    }

    public static bool IsIncludedField(string field) => Included.Contains(field);

    private static string? ContactEmail(Person person)
    {
        if (string.IsNullOrWhiteSpace(person.LetterEmail))
        {
            return null;
        }

        var email = person.LetterEmail.Trim();
        try
        {
            MailSafety.RequireAddress(email, "Letter email");
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        return email;
    }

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
            Statute(person, broker),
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
                if (ContactEmail(person) is string email)
                {
                    lines.Add($"Email: {email}");
                }

                break;
            case "phone":
                Add(lines, "Phone", person.Phone, allowPhone: true);
                break;
        }
    }

    private static string Statute(Person person, Broker broker)
    {
        var region = (broker.Region ?? "").Trim().ToLowerInvariant();
        if (IsUkOrEu(region))
        {
            return "This is a request under Article 17 of the UK and EU GDPR (right to erasure), and under any other privacy law that applies.";
        }

        if (region is "ca" or "canada")
        {
            return "This is a request under Canada's Personal Information Protection and Electronic Documents Act (PIPEDA), and under the privacy law of my province.";
        }

        if (region is "au" or "australia")
        {
            return "This is a request under the Australian Privacy Act 1988, and under any other privacy law that applies.";
        }

        if (region is "ch" or "switzerland")
        {
            return "This is a request under the Swiss Federal Act on Data Protection, and under any other privacy law that applies.";
        }

        if (region is "us" or "usa" or "united states" or "united states of america" or "" or "global")
        {
            return UnitedStatesStatute(person);
        }

        return "This is a request to delete the personal information you hold about me, under the privacy law that applies where you operate and where I live.";
    }

    private static string UnitedStatesStatute(Person person)
    {
        var stateLaw = StatePrivacyLaw(person.Region);
        if (stateLaw is null && person.Letter == LetterKind.Ccpa)
        {
            stateLaw = "the California Consumer Privacy Act and the California Privacy Rights Act";
        }

        return stateLaw is null
            ? "This is a request under United States privacy law, including the consumer privacy law of the state where I live, and under any other privacy law that applies."
            : $"This is a request under United States privacy law, including {stateLaw}, and under any other privacy law that applies.";
    }

    private static string? StatePrivacyLaw(string? region)
    {
        var key = (region ?? "").Trim().ToLowerInvariant().TrimEnd('.');
        return key switch
        {
            "ca" or "california" => "the California Consumer Privacy Act and the California Privacy Rights Act",
            "co" or "colorado" => "the Colorado Privacy Act",
            "ct" or "connecticut" => "the Connecticut Data Privacy Act",
            "de" or "delaware" => "the Delaware Personal Data Privacy Act",
            "fl" or "florida" => "the Florida Digital Bill of Rights",
            "ia" or "iowa" => "the Iowa Consumer Data Protection Act",
            "in" or "indiana" => "the Indiana Consumer Data Protection Act",
            "ky" or "kentucky" => "the Kentucky Consumer Data Protection Act",
            "md" or "maryland" => "the Maryland Online Data Privacy Act",
            "mn" or "minnesota" => "the Minnesota Consumer Data Privacy Act",
            "mt" or "montana" => "the Montana Consumer Data Privacy Act",
            "ne" or "nebraska" => "the Nebraska Data Privacy Act",
            "nh" or "new hampshire" => "the New Hampshire Data Privacy Act",
            "nj" or "new jersey" => "the New Jersey Data Privacy Act",
            "or" or "oregon" => "the Oregon Consumer Privacy Act",
            "ri" or "rhode island" => "the Rhode Island Data Transparency and Privacy Protection Act",
            "tn" or "tennessee" => "the Tennessee Information Protection Act",
            "tx" or "texas" => "the Texas Data Privacy and Security Act",
            "ut" or "utah" => "the Utah Consumer Privacy Act",
            "va" or "virginia" => "the Virginia Consumer Data Protection Act",
            _ => null,
        };
    }

    private static bool IsUkOrEu(string region) => region is
        "gb" or "uk" or "eu" or "eea"
        or "at" or "be" or "bg" or "hr" or "cy" or "cz" or "dk" or "ee" or "fi" or "fr" or "de"
        or "gr" or "el" or "hu" or "ie" or "it" or "lv" or "lt" or "lu" or "mt" or "nl" or "pl"
        or "pt" or "ro" or "sk" or "si" or "es" or "se" or "no" or "is" or "li";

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
