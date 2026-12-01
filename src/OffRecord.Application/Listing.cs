using OffRecord.Domain;

namespace OffRecord.Application;

public sealed record ListingCheck(FindingResult Result, string Detail, string? CheckedUrl);

public sealed record ListingEngine(string Mode, string Detail);

public interface IBrokerListingProbe
{
    Task<ListingCheck> CheckAsync(Person person, Broker broker, CancellationToken cancellationToken);

    ListingEngine Engine => new("http", "Name checks download the public search page.");
}

public static class BrokerLookup
{
    public static string? SearchUrl(Broker broker, Person person)
    {
        var template = broker.SearchUrl;
        if (string.IsNullOrWhiteSpace(template))
        {
            return null;
        }

        var first = person.FirstName.Trim();
        var last = person.LastName.Trim();
        if (Letters(first).Length == 0 || Letters(last).Length == 0)
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["first"] = first,
            ["last"] = last,
            ["name"] = $"{first} {last}",
            ["city"] = person.City?.Trim() ?? "",
            ["region"] = person.Region?.Trim() ?? "",
        };
        var replaced = Token.Replace(template, match =>
        {
            var value = values[match.Groups[1].Value];
            return Uri.EscapeDataString(value);
        });
        if (replaced.Contains('{') || replaced.Contains('}') || !Uri.TryCreate(replaced, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var path = string.Join("/", uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries));
        var query = string.Join("&", (uri.Query.Length > 1 ? uri.Query[1..] : "").Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(part =>
            {
                var split = part.IndexOf('=');
                return split < 0 || split < part.Length - 1;
            }));
        var builder = new UriBuilder(uri.Scheme, uri.IdnHost, uri.IsDefaultPort ? -1 : uri.Port, path)
        {
            Query = query,
        };
        return builder.Uri.GetComponents(UriComponents.Scheme | UriComponents.Host | UriComponents.Port | UriComponents.PathAndQuery, UriFormat.UriEscaped);
    }

    public static string SkipReason(Broker broker, Person person)
    {
        if (Letters(person.FirstName).Length == 0 || Letters(person.LastName).Length == 0)
        {
            return "A first and last name are required before a broker can be checked.";
        }

        return string.IsNullOrWhiteSpace(broker.SearchUrl)
            ? "No public listing page. This catalog entry is an opt-out or unsubscribe address."
            : "This broker has no public name-search page.";
    }

    private static string Letters(string value)
    {
        var chars = value.Trim().ToLowerInvariant().Where(char.IsLetter).ToArray();
        return new string(chars);
    }

    private static readonly System.Text.RegularExpressions.Regex Token = new("\\{(first|last|name|city|region)\\}", System.Text.RegularExpressions.RegexOptions.Compiled);
}

public static class ListingPage
{
    public static (FindingResult Result, string Detail) Read(int statusCode, string body, string lastName)
    {
        if (statusCode is < 200 or >= 400)
        {
            return (FindingResult.NotChecked, $"The site refused the lookup ({statusCode}).");
        }

        var text = VisibleText(body);
        if (text.Contains("captcha", StringComparison.Ordinal)
            || text.Contains("just a moment", StringComparison.Ordinal)
            || text.Contains("attention required", StringComparison.Ordinal)
            || text.Contains("access denied", StringComparison.Ordinal)
            || text.Contains("unusual traffic", StringComparison.Ordinal)
            || text.Contains("cf-browser-verification", StringComparison.Ordinal))
        {
            return (FindingResult.NotChecked, "The site asked for a browser check, so this result is not reliable.");
        }

        var name = lastName.Trim().ToLowerInvariant();
        var mentionsName = name.Length > 1 && text.Contains(name, StringComparison.Ordinal);
        var noResult = text.Contains("no results", StringComparison.Ordinal)
            || text.Contains("no records", StringComparison.Ordinal)
            || text.Contains("could not find any", StringComparison.Ordinal)
            || text.Contains("couldn't find any", StringComparison.Ordinal)
            || text.Contains("we couldn't find", StringComparison.Ordinal)
            || text.Contains("0 results", StringComparison.Ordinal)
            || text.Contains("did not match any", StringComparison.Ordinal)
            || text.Contains("no matches", StringComparison.Ordinal);
        var listed = text.Contains("view full profile", StringComparison.Ordinal)
            || text.Contains("view full address", StringComparison.Ordinal)
            || text.Contains("possible relatives", StringComparison.Ordinal)
            || text.Contains("associated names", StringComparison.Ordinal)
            || text.Contains("years old", StringComparison.Ordinal)
            || text.Contains("lives in", StringComparison.Ordinal)
            || text.Contains("we've found", StringComparison.Ordinal)
            || text.Contains("we found", StringComparison.Ordinal)
            || text.Contains("records found", StringComparison.Ordinal)
            || text.Contains("current address", StringComparison.Ordinal);

        if (listed && mentionsName && !noResult)
        {
            return (FindingResult.Listed, "The search page showed a person record.");
        }

        if (noResult && !listed)
        {
            return (FindingResult.NotListed, "The search page reported no record.");
        }

        if (AsksToAgreeOrPay(text))
        {
            return (FindingResult.NotChecked, "The page asked you to agree, register, or pay before it would show a record. Open it and mark the result by hand.");
        }

        return (FindingResult.NotChecked, "The download did not say whether this person is listed. Open the page and mark the result by hand.");
    }

    private static bool AsksToAgreeOrPay(string text) =>
        text.Contains("i agree", StringComparison.Ordinal)
        || text.Contains("agree and continue", StringComparison.Ordinal)
        || text.Contains("i accept", StringComparison.Ordinal)
        || text.Contains("create an account", StringComparison.Ordinal)
        || text.Contains("sign up", StringComparison.Ordinal)
        || text.Contains("create account", StringComparison.Ordinal)
        || text.Contains("credit card", StringComparison.Ordinal)
        || text.Contains("payment method", StringComparison.Ordinal)
        || text.Contains("start your membership", StringComparison.Ordinal)
        || text.Contains("subscribe to see", StringComparison.Ordinal);

    private static string VisibleText(string body)
    {
        var withoutScript = ScriptPattern.Replace(body, " ");
        var withoutStyle = StylePattern.Replace(withoutScript, " ");
        var text = TagPattern.Replace(withoutStyle, " ");
        return text.ToLowerInvariant();
    }

    private static readonly System.Text.RegularExpressions.Regex ScriptPattern = new("<script[\\s\\S]*?</script>", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex StylePattern = new("<style[\\s\\S]*?</style>", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex TagPattern = new("<[^>]+>", System.Text.RegularExpressions.RegexOptions.Compiled);
}
