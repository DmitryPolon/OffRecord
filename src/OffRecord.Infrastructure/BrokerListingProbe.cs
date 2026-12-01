using System.Net;
using System.Net.Sockets;
using OffRecord.Application;
using OffRecord.Domain;

namespace OffRecord.Infrastructure;

public sealed class HttpBrokerListingProbe(HttpClient http) : IBrokerListingProbe
{
    public async Task<ListingCheck> CheckAsync(Person person, Broker broker, CancellationToken cancellationToken)
    {
        var url = BrokerLookup.SearchUrl(broker, person);
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var start) || !IsPublicHttps(start))
        {
            return new ListingCheck(FindingResult.NotChecked, BrokerLookup.SkipReason(broker, person), null);
        }

        try
        {
            var (status, body, finalUrl) = await ReadPageAsync(start, cancellationToken);
            var read = ListingPage.Read(status, body, person.LastName);
            return new ListingCheck(read.Result, read.Detail, finalUrl.ToString());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ListingCheck(FindingResult.NotChecked, "The lookup timed out.", start.ToString());
        }
        catch (HttpRequestException)
        {
            return new ListingCheck(FindingResult.NotChecked, "The lookup did not answer.", start.ToString());
        }
    }

    private async Task<(int Status, string Body, Uri FinalUrl)> ReadPageAsync(Uri start, CancellationToken cancellationToken)
    {
        var current = start;
        for (var hop = 0; hop < 4; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308
                && response.Headers.Location is Uri location)
            {
                var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (!IsPublicHttps(next))
                {
                    return (StatusCodes.RedirectRefused, "", current);
                }

                current = next;
                continue;
            }

            var body = await ReadBodyAsync(response, cancellationToken);
            return ((int)response.StatusCode, body, current);
        }

        return (StatusCodes.RedirectRefused, "", current);
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        var buffer = new char[300_000];
        var count = await reader.ReadBlockAsync(buffer, cancellationToken);
        return new string(buffer, 0, count);
    }

    internal static bool IsPublicHttps(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var host = uri.IdnHost;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!IPAddress.TryParse(host, out var address))
        {
            return true;
        }

        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return !address.IsIPv6LinkLocal && !address.IsIPv6SiteLocal;
        }

        var bytes = address.GetAddressBytes();
        if (bytes[0] is 0 or 10 or 127)
        {
            return false;
        }

        if (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
        {
            return false;
        }

        if (bytes[0] == 192 && bytes[1] == 168)
        {
            return false;
        }

        return !(bytes[0] == 169 && bytes[1] == 254);
    }

    private static class StatusCodes
    {
        public const int RedirectRefused = 0;
    }
}
