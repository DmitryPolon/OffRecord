using System.Text.RegularExpressions;
using Microsoft.Playwright;
using OffRecord.Application;
using OffRecord.Domain;

namespace OffRecord.Infrastructure;

public sealed record RenderedPage(int Status, string Text, string FinalUrl);

public interface IRenderedPage
{
    bool Unavailable { get; }

    string? Failure => null;

    Task<RenderedPage?> OpenAsync(Uri url, CancellationToken cancellationToken);
}

public sealed class PlaywrightSession : IRenderedPage, IAsyncDisposable
{
    private readonly SemaphoreSlim launch = new(1, 1);
    private readonly SemaphoreSlim pages = new(2, 2);
    private IPlaywright? playwright;
    private IBrowser? browser;

    public bool Unavailable { get; private set; }

    public string? Failure { get; private set; }

    public async Task<RenderedPage?> OpenAsync(Uri url, CancellationToken cancellationToken)
    {
        if (Unavailable)
        {
            return null;
        }

        await pages.WaitAsync(cancellationToken);
        try
        {
            var current = await EnsureAsync(cancellationToken);
            if (current is null)
            {
                return null;
            }

            await using var context = await current.NewContextAsync(new BrowserNewContextOptions
            {
                Locale = "en-US",
                UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
                ViewportSize = new ViewportSize { Width = 1280, Height = 800 },
            });
            var page = await context.NewPageAsync();
            await page.RouteAsync("**/*", async route =>
            {
                if (!Uri.TryCreate(route.Request.Url, UriKind.Absolute, out var target) || !HttpBrokerListingProbe.IsPublicHttps(target))
                {
                    await route.AbortAsync();
                    return;
                }

                await route.ContinueAsync();
            });

            IResponse? response;
            try
            {
                response = await page.GotoAsync(url.ToString(), new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = 20_000,
                });
            }
            catch (TimeoutException)
            {
                return new RenderedPage(0, "", url.ToString());
            }
            catch (PlaywrightException)
            {
                return new RenderedPage(0, "", url.ToString());
            }

            try
            {
                await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new PageWaitForLoadStateOptions { Timeout = 4_000 });
            }
            catch (TimeoutException)
            {
                // The name is often already on the page before the last request finishes.
            }

            await DismissCookieBannerAsync(page);
            var text = await page.InnerTextAsync("body", new PageInnerTextOptions { Timeout = 5_000 });
            if (text.Length > 300_000)
            {
                text = text[..300_000];
            }

            var finalUrl = page.Url.Length > 0 ? page.Url : url.ToString();
            return new RenderedPage(response?.Status ?? 0, text, finalUrl);
        }
        catch (PlaywrightException)
        {
            return new RenderedPage(0, "", url.ToString());
        }
        finally
        {
            pages.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (browser is not null)
        {
            await browser.DisposeAsync();
        }

        playwright?.Dispose();
        launch.Dispose();
        pages.Dispose();
    }

    private async Task<IBrowser?> EnsureAsync(CancellationToken cancellationToken)
    {
        if (browser is not null)
        {
            return browser;
        }

        await launch.WaitAsync(cancellationToken);
        try
        {
            if (browser is not null || Unavailable)
            {
                return browser;
            }

            try
            {
                playwright = await Playwright.CreateAsync();
            }
            catch (PlaywrightException exception)
            {
                Unavailable = true;
                Failure = $"Playwright could not start ({Trim(exception.Message)}).";
                Console.WriteLine($"{Failure} Name checks will use a plain download.");
                return null;
            }

            PlaywrightException? last = null;
            foreach (var (channel, executable, label) in BrowserCandidates())
            {
                try
                {
                    var options = new BrowserTypeLaunchOptions { Headless = true };
                    if (channel is not null)
                    {
                        options.Channel = channel;
                    }

                    if (executable is not null)
                    {
                        options.ExecutablePath = executable;
                    }

                    browser = await playwright.Chromium.LaunchAsync(options);
                    Console.WriteLine($"Name checks are using {label}.");
                    return browser;
                }
                catch (PlaywrightException exception)
                {
                    last = exception;
                }
            }

            Unavailable = true;
            Failure = $"No browser could be launched ({Trim(last?.Message ?? "it is not installed")}). Close OffRecord, run powershell -File playwright.ps1 install chromium from the build folder, and start it again.";
            Console.WriteLine($"{Failure} Name checks will use a plain download.");
            return null;
        }
        finally
        {
            launch.Release();
        }
    }

    private static async Task DismissCookieBannerAsync(IPage page)
    {
        try
        {
            var button = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions
            {
                NameRegex = CookieButton,
            });
            if (await button.CountAsync() == 0)
            {
                return;
            }

            await button.First.ClickAsync(new LocatorClickOptions { Timeout = 1_500 });
        }
        catch (TimeoutException)
        {
        }
        catch (PlaywrightException)
        {
        }
    }

    private static string Trim(string message)
    {
        var flat = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return flat.Length <= 180 ? flat : flat[..180];
    }

    private static readonly Regex CookieButton = new("^(accept all|accept cookies|allow all|allow cookies|got it)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static IEnumerable<(string? Channel, string? Executable, string Label)> BrowserCandidates()
    {
        yield return (null, null, "Playwright's Chromium");
        yield return ("chromium", null, "the Chromium installed on this computer");
        yield return ("chrome", null, "the Chrome installed on this computer");
        yield return ("msedge", null, "the Edge installed on this computer");
        if (!OperatingSystem.IsWindows())
        {
            yield break;
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var paths = new[]
        {
            Path.Combine(local, "Chromium", "Application", "chrome.exe"),
            Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        };
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                yield return (null, path, path);
            }
        }
    }
}

public sealed class BrowserListingProbe(IRenderedPage pages, HttpBrokerListingProbe http) : IBrokerListingProbe
{
    public ListingEngine Engine => pages.Unavailable
        ? new ListingEngine("http", pages.Failure ?? "Playwright Chromium is not installed, so name checks use a plain download. From the build folder run: pwsh playwright.ps1 install chromium")
        : new ListingEngine("playwright", "Name-search pages open in Chromium. A site that asks for a captcha, an account, or a payment stays not checked.");

    public async Task<ListingCheck> CheckAsync(Person person, Broker broker, CancellationToken cancellationToken)
    {
        var url = BrokerLookup.SearchUrl(broker, person);
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var start) || !HttpBrokerListingProbe.IsPublicHttps(start))
        {
            return new ListingCheck(FindingResult.NotChecked, BrokerLookup.SkipReason(broker, person), null);
        }

        var rendered = await pages.OpenAsync(start, cancellationToken);
        if (rendered is null)
        {
            var plain = await http.CheckAsync(person, broker, cancellationToken);
            var detail = pages.Unavailable
                ? $"{pages.Failure ?? "Playwright Chromium is not installed"}, so this was a plain download. {plain.Detail}"
                : plain.Detail;
            return new ListingCheck(plain.Result, detail, plain.CheckedUrl);
        }

        if (!Uri.TryCreate(rendered.FinalUrl, UriKind.Absolute, out var final) || !HttpBrokerListingProbe.IsPublicHttps(final))
        {
            return new ListingCheck(FindingResult.NotChecked, "The page left the public site, so the result was not kept.", start.ToString());
        }

        if (rendered.Status == 0 && string.IsNullOrWhiteSpace(rendered.Text))
        {
            return new ListingCheck(FindingResult.NotChecked, "The browser lookup did not finish. Open the page and mark the result by hand.", final.ToString());
        }

        var status = rendered.Status == 0 ? 200 : rendered.Status;
        var read = ListingPage.Read(status, rendered.Text, person.LastName);
        return new ListingCheck(read.Result, read.Detail, final.ToString());
    }
}
