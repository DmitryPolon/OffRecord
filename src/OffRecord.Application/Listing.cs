using OffRecord.Domain;

namespace OffRecord.Application;

public sealed record ListingCheck(FindingResult Result, string Detail, string? CheckedUrl);

public interface IBrokerListingProbe
{
    Task<ListingCheck> CheckAsync(Person person, Broker broker, CancellationToken cancellationToken);
}

public static class BrokerLookup
{
    public static string? SearchUrl(Broker broker, Person person)
    {
        var first = Letters(person.FirstName);
        var last = Letters(person.LastName);
        if (first.Length == 0 || last.Length == 0)
        {
            return null;
        }

        var firstQuery = Uri.EscapeDataString(person.FirstName.Trim());
        var lastQuery = Uri.EscapeDataString(person.LastName.Trim());
        var titled = $"{Title(first)}-{Title(last)}";
        var dashed = $"{first}-{last}";
        return broker.Id switch
        {
            "spokeo" => $"https://www.spokeo.com/{titled}",
            "truepeoplesearch" => $"https://www.truepeoplesearch.com/results?name={firstQuery}%20{lastQuery}",
            "fastpeoplesearch" => $"https://www.fastpeoplesearch.com/name/{dashed}",
            "thatsthem" => $"https://thatsthem.com/name/{titled}",
            "familytreenow" => $"https://www.familytreenow.com/search/genealogy/results?first={firstQuery}&last={lastQuery}",
            "searchpeoplefree" => $"https://www.searchpeoplefree.com/find/{dashed}",
            "zabasearch" => $"https://www.zabasearch.com/people/{first}+{last}/",
            "whitepages" => $"https://www.whitepages.com/name/{titled}",
            "usphonebook" => $"https://www.usphonebook.com/{dashed}",
            "nuwber" => $"https://nuwber.com/search?name={firstQuery}%20{lastQuery}",
            "addresses" => $"https://www.addresses.com/people/{first}+{last}",
            "advancedbackgroundchecks" => $"https://www.advancedbackgroundchecks.com/{dashed}",
            "beenverified" => $"https://www.beenverified.com/people/{dashed}/",
            "intelius" => $"https://www.intelius.com/people-search/{dashed}/",
            "instantcheckmate" => $"https://www.instantcheckmate.com/people/{dashed}/",
            "truthfinder" => $"https://www.truthfinder.com/people-search/{dashed}/",
            "mylife" => $"https://www.mylife.com/{dashed}/",
            "pipl" => $"https://pipl.com/search/?q={firstQuery}+{lastQuery}",
            "neighborwho" => $"https://neighborwho.com/search?name={firstQuery}%20{lastQuery}",
            "idtrue" => $"https://www.idtrue.com/people/{dashed}",
            "publicrecordsnow" => $"https://www.publicrecordsnow.com/name/{dashed}",
            _ => null,
        };
    }

    public static string SkipReason(Broker broker, Person person)
    {
        if (Letters(person.FirstName).Length == 0 || Letters(person.LastName).Length == 0)
        {
            return "A first and last name are required before a broker can be checked.";
        }

        return broker.Category is "people-search" or "background-check"
            ? "This broker has no public name-search page."
            : "No public listing page. This catalog entry is an opt-out address.";
    }

    private static string Letters(string value)
    {
        var chars = value.Trim().ToLowerInvariant().Where(char.IsLetter).ToArray();
        return new string(chars);
    }

    private static string Title(string slug) =>
        slug.Length == 0 ? slug : char.ToUpperInvariant(slug[0]) + slug[1..];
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

        return (FindingResult.NotChecked, "The page did not say whether this person is listed.");
    }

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
