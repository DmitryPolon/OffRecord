# OffRecord - no-go abandoned project

OffRecord keeps a private record of data-broker searches and the removal letters you send. The broker list, the reports, and the mailbox password stay in a file on that computer.

A report checks the name-search pages in [cvs0/data-brokers-list](https://github.com/cvs0/data-brokers-list) `data/v4/brokers.json`, checked on 23 November 2026. The file imported here is `data/catalog.json`, which keeps each broker's removal page and removal email from that file. A sample of the broker list, the unsubscribe addresses that appear in [digisamroc/eraser](https://github.com/digisamroc/eraser) `data/brokers.yaml`, is kept as well. You run the first report yourself, the letter you send is saved word for word, and you can turn on a later re-run.

The Opt-out page is a separate list, [Yael Writes's Big Ass Data Broker Opt-Out List](https://github.com/yaelwrites/big-ass-data-broker-opt-out-list). It uses the same name check, the same checkboxes, and the same removal letters. Those sites are not mixed into the broker catalog, and a check of that list does not replace the catalog report.

You do not need to install or run the Go version to use this.

This repository does not contain a mailbox password, an encryption key, a database, or a person's report. Those stay in the data folder on the computer that runs the app. The service listens only on localhost.

## What a report is

A report is a date plus one result for every broker that publishes a name-search page. The service opens that page in Chromium, through Playwright, with the person's first and last name, and the city and state when the page asks for them, and records **listed**, **not listed**, or **not checked**. Email, phone, street address, and date of birth are not sent. A page that asks for a captcha, an account, or a payment stays **not checked**. If Chromium is not installed, the same check falls back to a plain download of the page. Brokers that only publish a removal or unsubscribe address stay on the broker list and are not part of the name check. The saved letter includes that removal page when the catalog has one. If a line is wrong, correct it on the report before recording a letter.

When you record a removal request, the database stores the broker, the time, and the full letter: who it was to, the subject, and the body. A later report sits beside that letter, so you can see whether the broker was still listing the person.

## Re-runs

You run the first check yourself. After that, each person has a schedule:

- **Re-run automatically**, on or off.
- **Start date**, the first day a re-run is allowed.
- **Interval**: weekly, every 2 weeks, twice a month (every 15 days), monthly, or every 3 months.

A re-run checks the people-search pages again and files a new report. It sends email only when sending is armed and delivery is SMTP. If a re-run for that date already finished, opening the app again does not send it twice.

The schedule is part of the service, not the screen. The Windows shell and a later JavaScript app on Azure call the same HTTP API.

## What else is on the file

- **Email.** Addresses you enter stay on this computer. A removal letter names an email address only when that site asks for one, and then only the address in **Email named in a letter**. A button opens a Google search for an address in your browser. The search is not sent through OffRecord.
- **Results about you.** A link to [Google's tool](https://myactivity.google.com/results-about-you). You sign in there yourself. Paste result links back here and mark them requested or removed. There is no field for a Social Security number, passport, or driver's license.
- **Credit freezes.** Links for Equifax, Experian, TransUnion, Innovis, ChexSystems, and AnnualCreditReport.com, plus the date you note. OffRecord does not pull a credit report and does not ask for a Social Security number.

## Run it

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). On Windows PowerShell:

```powershell
winget install Microsoft.DotNet.SDK.8
```

Close that window and open a new one. Open `OffRecord.sln`, or run this from the project folder:

```bash
dotnet run --project src/OffRecord.Windows
```

The shell starts the service on `http://127.0.0.1:4747` and opens it. The pages are the skin. Reports, letters, and the schedule run in the service behind them.

## Playwright

A name check opens each people-search page in headless Chromium through [Playwright for .NET](https://playwright.dev/dotnet/docs/intro). The page URL is built from the person's first name, last name, and, when that page asks for them, city and state. Email, phone, street address, and date of birth are not put in the URL. Chromium is not part of the git repository. You install it once on the computer that runs the checks.

Build first, so `playwright.ps1` is copied next to the app:

```powershell
dotnet build src/OffRecord.Windows
```

Then install only Chromium. On Windows PowerShell:

```powershell
powershell -File src\OffRecord.Windows\bin\Debug\net8.0\playwright.ps1 install chromium
```

On Linux or macOS, from the project folder:

```bash
pwsh src/OffRecord.Windows/bin/Debug/net8.0/playwright.ps1 install chromium
```

`pwsh` is PowerShell 7. On Windows, the `powershell` command above is enough. The download goes to Playwright's browser folder for your user account, not into this repository. A Release build uses `bin\Release\net8.0\playwright.ps1` instead of `Debug`. The same script is also in `src/OffRecord.Api/bin/Debug/net8.0/` after an API build.

If that Chromium is missing, the check uses Chromium, Chrome, or Edge already installed on the computer. It does not use the window you browse in. It opens a separate headless window. If none of those can start, the check downloads the page without a browser, and the report says that it did. A site often answers 403 to that download. Install Playwright's Chromium, restart OffRecord, and run the check again when you want the rendered page.

The browser is only allowed to open public `https` pages. A request that leaves that, including a redirect to this computer, is dropped and the broker stays **not checked**.

On Windows, when `D:\` is available, the database, the mailbox key, the drafts folder, and `logs/unsubscribe.log` are created at `D:\Code\Code\OffRecord`. A draft is an `.eml` file marked unsent. Open it in your mail program and send it yourself. Unsubscribe failures and confirmation errors are appended to that log and listed on the Mail page. The app creates that folder on first launch. If `D:\` is missing, it uses `%LOCALAPPDATA%\OffRecord`. On Linux it uses `~/.local/share/OffRecord`. Set `OFFRECORD_HOME` to choose a different folder. The mailbox password is encrypted with a key in that same folder. It is not written into the letter log.

## Try it without mailing a broker

The Go project is not part of this test.

```bash
dotnet test
```

That builds a temporary database, imports the catalog, files a report, and checks that a saved letter names the letter email only when the site asks for one. Nothing is sent to a mail server.

Then run the app:

1. Add a person with a made-up name.
2. Run a report and mark one broker as listed.
3. On Mail, leave delivery on **Outbox**.
4. Record the removal request and open the letter.
5. The same text is in the database and as an unsent `.eml` draft in the drafts folder. Open that file in your mail program and send it.

To prove a real mailbox, add a broker whose address is your own inbox, switch delivery to SMTP, arm sending, and record one request. Brokers in the catalog are not written to until you mark them listed and arm sending.

Gmail needs an app password, not the normal account password. On Mail, choose Gmail drafts and paste that app password. Remove then places the letter in the Gmail Drafts folder and does not send it. Port 465 uses implicit TLS. Other ports use STARTTLS. A connection that cannot use TLS is refused.

## How the code is split

| Project | Job |
| --- | --- |
| `OffRecord.Domain` | People, reports, letters, and the schedule rule. No database and no web framework. |
| `OffRecord.Application` | The actions: file a report, record a letter, decide whether a re-run is due. |
| `OffRecord.Infrastructure` | The SQLite file, the catalog import, and SMTP. This is the part you would replace on Azure. |
| `OffRecord.Api` | HTTP only. It checks the request and calls an action. |
| `web/` | The JavaScript screens. They talk to the API and do not open the database. |
| `OffRecord.Windows` | Starts the service and opens the skin. It does not reference the domain or the database project. |

A test fails the build if the window project starts referencing the domain or the database, or if the domain project takes a dependency on them.

On Azure later, publish `OffRecord.Api`, point this same `web/` folder at it, and replace the file-database classes with Azure SQL classes that implement the same interface. The schedule rule stays where it is, so the two screens cannot grow two different versions of it.

SQLite ships inside the program. You do not install it, and you do not run SQL Server.

## Credit

The idea for OffRecord did not come from another project. A sample of the broker list did. Unsubscribe and removal addresses that appear in [digisamroc/eraser](https://github.com/digisamroc/eraser) `data/brokers.yaml` are included. The name-search pages and the rest of the removal pages come from [cvs0/data-brokers-list](https://github.com/cvs0/data-brokers-list) `data/v4/brokers.json`. That repository is MIT-licensed. Its sources keep their own terms: PersProtect is CC BY 4.0, The Markup / CalMatters data is Apache 2.0, and the California Privacy Protection Agency broker registry keeps its own terms. Thank you to digisamroc and to cvs0 for publishing the lists.

The Opt-out page uses [Yael Writes's Big Ass Data Broker Opt-Out List](https://github.com/yaelwrites/big-ass-data-broker-opt-out-list), last updated 31 October 2026. That list is CC BY-NC-SA 4.0. Thank you to Yael Writes for publishing it.
