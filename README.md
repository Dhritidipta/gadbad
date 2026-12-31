# Gadbad (गड़बड़)

Gadbad is Hindi and Bengali for "something has gone wrong". This is a small proxy that sits between your app and your API and makes things go wrong on purpose. Then it tells you how well your app coped.

## What it is for

Most apps are only tried against an API that works. Gadbad shows what yours does when the API is slow, fails or answers nonsense, before your users find out.

![The dashboard: a train chart of requests, a list of faults, and a report on two client apps](docs/dashboard.png)

## Run it

Install the [.NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) ASP.NET Core Runtime, or the SDK, which includes it. Download `gadbad.zip` from the [latest release](https://github.com/Dhritidipta/gadbad/releases/latest), unzip it, and run this in the unzipped folder:

```
dotnet Gadbad.dll
```

To run it from this repository instead, you need the SDK:

```
dotnet run --project src/Gadbad
```

The dashboard opens at http://localhost:4100. Press **Send sample traffic** to see it work. Two small sample apps, one careful and one careless, use a demo API and run into the same faults.

## Use it with your own app

1. Type your API's address in the dashboard, for example `https://localhost:7241`. Or start with `dotnet Gadbad.dll --target https://localhost:7241`.
2. Point your app at `http://localhost:4200` instead of the API.
3. Add a fault, or choose a scene such as *Deploy in progress*.
4. Use your app, and read **How your app coped**.

If your app runs in a browser, its API calls keep the CORS headers that your API sends. Failures that Gadbad makes up carry CORS headers too, so the browser shows the real status instead of a CORS error.

## What it can do

| Fault | What your app sees |
| --- | --- |
| Delay | A slow answer. Finds missing timeouts and loading states. |
| Error status | A 4xx or 5xx, with a `Retry-After` if you want one. The API is never called. |
| Drop | A closed connection and no answer. |
| Lose the answer | The API does the work and answers, but your app only sees the connection close. Finds double orders. |
| Cut off | Half an answer, then a closed connection. |
| Slow drip | The real answer, a few bytes at a time. |
| Mangle JSON | A 200 with valid JSON that has nulls, missing fields, empty lists, or numbers as text. |

Each fault has a method, a path pattern, a chance, and an optional number of hits after which it stops. The last one lets you test recovery. Faults apply from top to bottom.

**How your app coped** looks at what followed each failure. It checks whether the app tried again, whether its pauses grew, whether it waited as long as `Retry-After` asked, and whether it repeated a `POST` without an `Idempotency-Key`. When an answer was lost, it knows for certain that the work was done twice, and it checks that your API gives one key the same answer each time. You can copy the result as Markdown for a pull request.

**What is left to try** lists every endpoint your app has used against five kinds of trouble: slow, error, no answer, answer lost and odd data. Each square shows how your app did, or a button that prepares the missing fault.

**Scenes** are sets of faults, such as *Hotel Wi-Fi*. You can keep your own faults as a scene and bring them back in one click.

**The tape** keeps the latest answer to each distinct request. Choose *Live, recording*, use your app, then choose *Tape*. Your app now works with the API switched off, and faults still apply.

**Requests** shows headers and bodies. From there you can send a request again, add a fault for it, or copy it as C#, PowerShell or curl.

## Run your tests against it

One command puts your test suite behind the proxy, plays a scene, and judges how the app coped:

```
dotnet Gadbad.dll run --target https://localhost:7241 --scene deploy --env API_URL -- dotnet test
```

Your app finds the proxy's address in the variable you name with `--env`, and in `GADBAD_URL`. Name several scenes, or `--scene all`, and the command runs once for each.

It ends with the exit code of your command if that failed, with 1 if the app coped badly or never used the proxy, and with 0 otherwise. `--fail-on shaky` is stricter, and `--fail-on never` only reports. `--report file.md` saves the report. On GitHub Actions it also appears on the page of the build.

For faults of your own, press **Save them as a file** in the dashboard, keep the file beside your code, and use `--rules faults.json` instead of a scene. A build should give the same result each time, so give those faults a chance of 100% and a number of hits. The dashboard and your own settings are left alone, so this can run beside them.

## Steer it from a test

The dashboard has a small JSON API. This sets the only fault to "the next 2 orders fail":

```csharp
using var gadbad = new HttpClient { BaseAddress = new Uri("http://localhost:4100") };
gadbad.DefaultRequestHeaders.Add("X-Gadbad-Client", "tests"); // Needed for every change.

await gadbad.PutAsJsonAsync("/api/rules", new[]
{
    new { method = "POST", path = "/orders", maxHits = 2, fault = new { kind = "status", statusCode = 503 } },
});
```

Give the rule an `id` of your own if you want to reset its count with `POST /api/rules/{id}/reset`. `GET /api/coping` returns the judgements, so a test run can fail when one of them is bad:

```csharp
var incidents = await gadbad.GetFromJsonAsync<JsonArray>("/api/coping");
Assert.DoesNotContain(incidents!, incident => (string?)incident!["verdict"] == "bad");
```

`GET /api/coverage` returns the map of what was tried, and `GET /api/report` the report as Markdown.

## Options

| Option | Meaning | Default |
| --- | --- | --- |
| `--target` | Address of your API | the last one used |
| `--port` | Dashboard port | 4100 |
| `--proxy-port` | Proxy port | 4200 |
| `--demo-port` | Demo API port | 4300 |
| `--data` | Folder for settings and the tape | `%LOCALAPPDATA%\Gadbad` |
| `--no-open` | Don't open the browser | |

## Good to know

- It listens on this computer only. It is a development tool, not for production.
- Requests are kept in memory, the last 1000 of them, and are gone when it stops. The dashboard hides `Authorization`, cookies and similar headers.
- The tape is a file, and it holds whatever your API answered. Session cookies are left out. Everything else is stored as it came.
- It asks the API for uncompressed answers, so that it can show and mangle them.
- It accepts untrusted HTTPS certificates from this computer only.
- WebSockets, SignalR and server-sent events pass through. Delays, error statuses and drops strike when a WebSocket opens, not between its messages. The other faults leave it alone, and a tape can't hold one.
- It can only see requests. If your app sends the same request twice within a minute of a failure, for example by polling, that counts as a retry.

## How it is built

One ASP.NET Core program on three ports, plus a page in plain JavaScript. There are no packages outside the framework, except for the tests.

| Folder | Holds |
| --- | --- |
| `Faults` | Rules, matching, and the JSON mangler |
| `Proxy` | Forwarding, and carrying out the faults |
| `Coping` | Grouping attempts, judging them, mapping what was tried, and the report |
| `Run` | The `run` command, for test suites and builds |
| `Traffic`, `Tape`, `Storage` | What is remembered, in memory and on disk |
| `Api`, `Demo`, `wwwroot` | The dashboard, and the sample API and apps |

`dotnet run` starts the program through `dotnet.exe` instead of building an `.exe`, because Windows Smart App Control can block a new unsigned one.

Run the tests with `dotnet test`. They start a real proxy and a real API on free ports.

## Releases

Every push to `main` runs the tests. To release, raise the version in `Directory.Build.props` in your change. When that reaches `main`, GitHub makes the release with its notes and download. A version that is already out is never replaced.

## Licence

MIT, see [LICENSE](LICENSE). The fonts Mukta and Spline Sans Mono are under the SIL Open Font License, in `src/Gadbad/wwwroot/fonts`.
