using Microsoft.Extensions.Hosting;
using OffRecord.Api;

var app = OffRecordHost.Build(args);
await app.StartAsync();
var url = app.Urls.FirstOrDefault() ?? "http://127.0.0.1:4747";
Console.WriteLine($"OffRecord is running at {url}");
Console.WriteLine("The window is a skin. Reports, letters, and the schedule live in the service behind it.");
try
{
    OpenSkin(url);
}
catch (Exception exception)
{
    Console.WriteLine($"Open {url} in a browser. ({exception.GetType().Name})");
}

await app.WaitForShutdownAsync();

static void OpenSkin(string url)
{
    if (OperatingSystem.IsWindows())
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", $"/c start {url}") { CreateNoWindow = true });
        return;
    }

    if (OperatingSystem.IsMacOS())
    {
        System.Diagnostics.Process.Start("open", url);
        return;
    }

    System.Diagnostics.Process.Start("xdg-open", url);
}
