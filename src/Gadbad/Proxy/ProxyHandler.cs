using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Gadbad.Faults;
using Gadbad.Storage;
using Gadbad.Tape;
using Gadbad.Traffic;
using Microsoft.AspNetCore.Http.Features;

namespace Gadbad.Proxy;

/// <summary>Takes a client's request through its planned faults, to the real API or the tape, and back.</summary>
public sealed class ProxyHandler(
    SettingsStore settings, FaultPlanner planner, JsonMangler mangler, ApiClient api, TapeRecorder tape, TrafficLog traffic, TimeProvider clock)
{
    /// <summary>Marks an answer that Gadbad has touched, so it is easy to tell in the browser's developer tools.</summary>
    public const string MarkerHeader = "X-Gadbad";

    /// <summary>
    /// Aborting a connection also throws away what the client has not read yet. A short wait lets the first
    /// half of a cut off answer arrive.
    /// </summary>
    private static readonly TimeSpan TimeToReadHalf = TimeSpan.FromMilliseconds(100);

    /// <summary>How long the API may take to finish an answer that is going to be lost. Some answers never end.</summary>
    private static readonly TimeSpan TimeToFinishLostAnswer = TimeSpan.FromSeconds(2);

    public async Task HandleAsync(HttpContext context)
    {
        var current = settings.Current;
        var visit = new Visit(context, current, Stopwatch.StartNew(), clock.GetUtcNow());

        try
        {
            visit.Body = await RequestBody.ReadAsync(context.Request, context.RequestAborted);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException)
        {
            return; // The client left before it finished asking.
        }

        visit.Plan = current.FaultsOn
            ? planner.Plan(current.Rules, context.Request.Method, context.Request.Path.Value ?? "/")
            : FaultPlan.Nothing;
        Begin(visit);

        try
        {
            await RunAsync(visit);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException && context.RequestAborted.IsCancellationRequested)
        {
            visit.Exchange = visit.Exchange with { Outcome = Outcome.ClientGone, Status = null };
        }
        catch (ApiBrokeOffException)
        {
            visit.Exchange = visit.Exchange with { Outcome = Outcome.ApiDown };
            context.Abort();
        }
        finally
        {
            Finish(visit);
        }
    }

    private void Begin(Visit visit)
    {
        var request = visit.Context.Request;
        visit.RequestHeaders = HeaderRules.Flatten(request.Headers);
        visit.Detail = new ExchangeDetail
        {
            RequestHeaders = visit.RequestHeaders,
            RequestBody = BodyCapture.Preview(
                visit.Body.Bytes, visit.Body.Bytes.Length, request.ContentType, request.Headers.ContentEncoding.Count > 0),
        };
        visit.Exchange = traffic.Start(
            new Exchange
            {
                StartedAt = visit.StartedAt,
                Method = request.Method,
                Path = request.Path.Value ?? "/",
                Query = request.QueryString.Value ?? "",
                Client = ClientName(request.Headers.UserAgent.ToString()),
                BodyHash = visit.Body.Hash,
                IdempotencyKeyHash = HashOfIdempotencyKey(request.Headers),
                Faults = visit.Plan.Applied,
            },
            visit.Detail);
    }

    private void Finish(Visit visit)
    {
        visit.Exchange = visit.Exchange with { FinishedMs = visit.ElapsedMs };
        traffic.Update(visit.Exchange, visit.Detail);
    }

    private async Task RunAsync(Visit visit)
    {
        var context = visit.Context;
        var plan = visit.Plan;

        if (plan.DelayMs > 0)
        {
            await Task.Delay(plan.DelayMs, context.RequestAborted);
        }

        if (plan.Drop)
        {
            visit.Exchange = visit.Exchange with { Outcome = Outcome.Dropped };
            context.Abort();
            return;
        }

        if (plan.Status is { } fault)
        {
            await RefuseAsync(visit, fault);
            return;
        }

        if (context.WebSockets.IsWebSocketRequest)
        {
            await CarryWebSocketAsync(visit);
            return;
        }

        using var answer = visit.Settings.Mode == ProxyMode.Replay ? await FindOnTapeAsync(visit) : await AskApiAsync(visit);
        if (answer is null)
        {
            return;
        }

        if (plan.LoseAnswer)
        {
            await LoseAsync(visit, answer);
            return;
        }

        await DeliverAsync(visit, answer);
    }

    private static async Task RefuseAsync(Visit visit, FaultSettings fault)
    {
        visit.Exchange = visit.Exchange with
        {
            Outcome = Outcome.Refused,
            Status = fault.StatusCode,
            RetryAfterSeconds = fault.RetryAfterSeconds,
        };

        if (fault.RetryAfterSeconds is { } seconds)
        {
            visit.Context.Response.Headers.RetryAfter = seconds.ToString();
        }

        visit.Context.Response.Headers[MarkerHeader] = "status";
        await WriteProblemAsync(visit, fault.StatusCode, "Gadbad refused this request on purpose.");
    }

    private async Task<Answer?> FindOnTapeAsync(Visit visit)
    {
        var request = visit.Context.Request;
        if (tape.TryFind(request.Method, visit.RawPathAndQuery, visit.Body.Hash, out var entry))
        {
            visit.Exchange = visit.Exchange with { Outcome = Outcome.Replayed };
            return Answer.From(entry);
        }

        await RefuseReplayAsync(visit, "this request is not on the tape. Switch to Record and make it once.");
        return null;
    }

    private static async Task RefuseReplayAsync(Visit visit, string reason)
    {
        visit.Exchange = visit.Exchange with { Outcome = Outcome.NotOnTape, Status = StatusCodes.Status404NotFound };
        visit.Context.Response.Headers[MarkerHeader] = "not-on-tape";
        await WriteProblemAsync(visit, StatusCodes.Status404NotFound, $"Gadbad is replaying, and {reason}");
    }

    /// <summary>
    /// Delays, error statuses and drops strike before the connection opens, as they would for any request.
    /// Faults that change an answer's body don't apply, because a WebSocket has no single answer.
    /// </summary>
    private async Task CarryWebSocketAsync(Visit visit)
    {
        var context = visit.Context;
        if (visit.Settings.Mode == ProxyMode.Replay)
        {
            await RefuseReplayAsync(visit, "a tape can't hold WebSockets.");
            return;
        }

        visit.Exchange = visit.Exchange with { ForwardedMs = visit.ElapsedMs };
        traffic.Update(visit.Exchange);

        ClientWebSocket toApi;
        try
        {
            toApi = await api.OpenWebSocketAsync(
                visit.Settings.Target, visit.RawPathAndQuery, ForwardedHeaders(visit),
                context.WebSockets.WebSocketRequestedProtocols, context.RequestAborted);
        }
        catch (WebSocketException error)
        {
            await ReportApiDownAsync(visit, error);
            return;
        }

        using (toApi)
        using (var toClient = await context.WebSockets.AcceptWebSocketAsync(toApi.SubProtocol))
        {
            visit.Exchange = visit.Exchange with { Outcome = Outcome.Passed, Status = StatusCodes.Status101SwitchingProtocols };
            traffic.Update(visit.Exchange);
            var bytes = await WebSocketTunnel.RunAsync(toClient, toApi, context.RequestAborted);
            visit.Exchange = visit.Exchange with { AnsweredMs = visit.ElapsedMs, ResponseBytes = bytes };
        }
    }

    private async Task<Answer?> AskApiAsync(Visit visit)
    {
        visit.Exchange = visit.Exchange with { ForwardedMs = visit.ElapsedMs };
        traffic.Update(visit.Exchange);

        try
        {
            var headers = ForwardedHeaders(visit);
            var answer = await api.SendAsync(
                visit.Settings.Target, visit.Context.Request.Method, visit.RawPathAndQuery, headers, visit.Body, visit.Context.RequestAborted);
            visit.Exchange = visit.Exchange with { AnsweredMs = visit.ElapsedMs, Outcome = Outcome.Passed };
            return answer;
        }
        catch (HttpRequestException error)
        {
            await ReportApiDownAsync(visit, error);
            return null;
        }
    }

    private static Task ReportApiDownAsync(Visit visit, Exception error)
    {
        visit.Exchange = visit.Exchange with { Outcome = Outcome.ApiDown, Status = StatusCodes.Status502BadGateway };
        visit.Context.Response.Headers[MarkerHeader] = "api-down";
        return WriteProblemAsync(visit, StatusCodes.Status502BadGateway, $"Gadbad could not reach {visit.Settings.Target}: {error.Message}");
    }

    /// <summary>The API has done its work by now. The client only sees the connection close.</summary>
    private async Task LoseAsync(Visit visit, Answer answer)
    {
        var context = visit.Context;
        var recording = visit.Settings.Mode == ProxyMode.Record;
        var capture = CaptureFor(visit);
        var complete = false;

        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted))
        {
            limit.CancelAfter(TimeToFinishLostAnswer);
            try
            {
                complete = await BodyWriter.CopyAsync(
                    answer.Body, Stream.Null, answer.Length, bytesPerSecond: null, cutOff: false, capture, limit.Token);
            }
            catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
            {
                // An answer without an end. What the API began to say is enough.
            }
        }

        if (recording && complete && !capture.Truncated)
        {
            Record(visit, answer, capture.ToArray()); // The tape keeps the truth.
        }

        visit.Exchange = visit.Exchange with
        {
            Outcome = Outcome.AnswerLost,
            LostStatus = answer.Status,
            AnswerHash = complete ? HashOf(capture) : "",
        };
        visit.Detail = visit.Detail with
        {
            ResponseHeaders = answer.Headers,
            ResponseBody = capture.ToPreview(answer.ContentType, answer.IsCompressed),
        };
        context.Abort();
    }

    private async Task DeliverAsync(Visit visit, Answer answer)
    {
        var context = visit.Context;
        var response = context.Response;
        var plan = visit.Plan;
        var headers = HeaderRules.ForClient(answer.Headers, visit.Settings.Target, visit.Origin);
        var recording = visit.Settings.Mode == ProxyMode.Record;
        var capture = CaptureFor(visit);
        var body = answer.Body;
        var length = answer.Length;

        if (plan.Mangle is { } style && !answer.IsCompressed && BodyCapture.IsJson(answer.ContentType))
        {
            var original = await ReadAllAsync(answer.Body, context.RequestAborted);
            if (recording)
            {
                Record(visit, answer, original); // The tape keeps the truth.
                recording = false;
            }

            var damaged = mangler.Mangle(original, style) ?? original;
            body = new MemoryStream(damaged, writable: false);
            length = damaged.Length;
            headers = HeaderRules.Without(headers, "Content-Length", "ETag", "Content-MD5", "Digest");
        }

        response.StatusCode = answer.Status;
        foreach (var (name, value) in headers)
        {
            response.Headers.Append(name, value);
        }

        if (visit.Exchange.Outcome == Outcome.Replayed)
        {
            AllowReplayedPreflight(context);
        }

        MarkIfTouched(visit);

        visit.Detail = visit.Detail with { ResponseHeaders = HeaderRules.Flatten(response.Headers) };
        visit.Exchange = visit.Exchange with { Status = answer.Status, RetryAfterSeconds = RetryAfter(headers) };
        traffic.Update(visit.Exchange, visit.Detail);

        await response.StartAsync(context.RequestAborted);
        var complete = true;
        try
        {
            if (HasBody(context.Request.Method, answer.Status))
            {
                complete = await BodyWriter.CopyAsync(
                    body, response.Body, length, plan.BytesPerSecond, plan.CutOff, capture, context.RequestAborted);
            }
            else if (plan.CutOff)
            {
                complete = false;
            }
        }
        finally
        {
            visit.Exchange = visit.Exchange with { ResponseBytes = capture.Length };
            visit.Detail = visit.Detail with { ResponseBody = capture.ToPreview(answer.ContentType, answer.IsCompressed) };
        }

        if (!complete)
        {
            visit.Exchange = visit.Exchange with { Outcome = Outcome.CutOff };
            await Task.Delay(TimeToReadHalf, context.RequestAborted);
            context.Abort();
        }
        else
        {
            var isUntouched = ReferenceEquals(body, answer.Body);
            visit.Exchange = visit.Exchange with { AnswerHash = isUntouched ? HashOf(capture) : "" };
            if (recording && !capture.Truncated)
            {
                Record(visit, answer, capture.ToArray());
            }
        }
    }

    private static BodyCapture CaptureFor(Visit visit) =>
        new(visit.Settings.Mode == ProxyMode.Record ? TapeRecorder.MaxBodyBytes : BodyCapture.PreviewBytes);

    private static string HashOf(BodyCapture capture) => capture.Truncated ? "" : RequestBody.HashOf(capture.ToArray());

    private static string HashOfIdempotencyKey(IHeaderDictionary headers)
    {
        var key = headers["Idempotency-Key"].ToString() is { Length: > 0 } standard ? standard : headers["X-Idempotency-Key"].ToString();
        return RequestBody.HashOf(Encoding.UTF8.GetBytes(key));
    }

    private void Record(Visit visit, Answer answer, byte[] body) => tape.Record(new TapeEntry(
        visit.Context.Request.Method,
        visit.RawPathAndQuery,
        visit.Body.Hash,
        answer.Status,
        // Session cookies don't belong in a file.
        HeaderRules.Without(HeaderRules.ForClient(answer.Headers, visit.Settings.Target, visit.Origin), "Set-Cookie", "Content-Length", "Date"),
        body,
        clock.GetUtcNow()));

    /// <summary>
    /// Several methods on one path share a taped preflight, so echo what this preflight asks for.
    /// Only done when the real API allowed the origin.
    /// </summary>
    private static void AllowReplayedPreflight(HttpContext context)
    {
        var request = context.Request.Headers;
        var response = context.Response.Headers;
        if (!HttpMethods.IsOptions(context.Request.Method) || response.AccessControlAllowOrigin.Count == 0)
        {
            return;
        }

        response.AccessControlAllowMethods = request.AccessControlRequestMethod;
        response.AccessControlAllowHeaders = request.AccessControlRequestHeaders;
    }

    private static void MarkIfTouched(Visit visit)
    {
        var marks = visit.Plan.Applied.Select(f => f.Kind.ToString().ToLowerInvariant());
        if (visit.Exchange.Outcome == Outcome.Replayed)
        {
            marks = marks.Prepend("replayed");
        }

        var value = string.Join(", ", marks);
        if (value.Length > 0)
        {
            visit.Context.Response.Headers[MarkerHeader] = value;
        }
    }

    private static IReadOnlyList<KeyValuePair<string, string>> ForwardedHeaders(Visit visit)
    {
        var request = visit.Context.Request;
        return
        [
            .. visit.RequestHeaders,
            KeyValuePair.Create("X-Forwarded-For", visit.Context.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1"),
            KeyValuePair.Create("X-Forwarded-Host", request.Host.Value ?? ""),
            KeyValuePair.Create("X-Forwarded-Proto", request.Scheme),
        ];
    }

    private static Task WriteProblemAsync(Visit visit, int status, string detail)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new { title = "Gadbad", status, detail });
        var task = WriteProblemAsync(visit.Context, status, detail);
        visit.Exchange = visit.Exchange with { ResponseBytes = body.Length };
        visit.Detail = visit.Detail with
        {
            ResponseHeaders = HeaderRules.Flatten(visit.Context.Response.Headers),
            ResponseBody = BodyCapture.Preview(body, body.Length, "application/json", compressed: false),
        };
        return task;
    }

    private static async Task WriteProblemAsync(HttpContext context, int status, string detail)
    {
        var response = context.Response;
        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length > 0)
        {
            // Without these, a browser reports a CORS error and hides the status that was asked for.
            response.Headers.AccessControlAllowOrigin = origin;
            response.Headers.AccessControlAllowCredentials = "true";
            response.Headers.AccessControlExposeHeaders = $"Retry-After, {MarkerHeader}";
            response.Headers.Vary = "Origin";
        }

        response.StatusCode = status;
        response.ContentType = "application/problem+json";
        await response.Body.WriteAsync(
            JsonSerializer.SerializeToUtf8Bytes(new { title = "Gadbad", status, detail }), context.RequestAborted);
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken cancellation)
    {
        using var buffer = new MemoryStream();
        try
        {
            await stream.CopyToAsync(buffer, cancellation);
        }
        catch (Exception error) when (error is IOException or HttpRequestException)
        {
            throw new ApiBrokeOffException(error);
        }

        return buffer.ToArray();
    }

    private static bool HasBody(string method, int status) =>
        !HttpMethods.IsHead(method) && status is not (StatusCodes.Status204NoContent or StatusCodes.Status205ResetContent or StatusCodes.Status304NotModified);

    private static int? RetryAfter(IReadOnlyList<KeyValuePair<string, string>> headers) =>
        int.TryParse(HeaderRules.Find(headers, "Retry-After"), out var seconds) ? seconds : null;

    /// <summary>The first product in a User-Agent, such as "axios/1.7". Browsers all begin with Mozilla.</summary>
    private static string ClientName(string userAgent)
    {
        var first = userAgent.Split(' ', 2)[0];
        return first.StartsWith("Mozilla/", StringComparison.Ordinal) ? "browser" : first;
    }

    /// <summary>What is known about one request while it is being handled.</summary>
    private sealed class Visit(HttpContext context, Settings settings, Stopwatch stopwatch, DateTimeOffset startedAt)
    {
        public HttpContext Context { get; } = context;

        public Settings Settings { get; } = settings;

        public DateTimeOffset StartedAt { get; } = startedAt;

        public RequestBody Body { get; set; } = new([], "");

        public FaultPlan Plan { get; set; } = FaultPlan.Nothing;

        public IReadOnlyList<KeyValuePair<string, string>> RequestHeaders { get; set; } = [];

        public Exchange Exchange { get; set; } = new() { Method = "", Path = "" };

        public ExchangeDetail Detail { get; set; } = new();

        public double ElapsedMs => Math.Round(stopwatch.Elapsed.TotalMilliseconds, 1);

        public string Origin => $"{Context.Request.Scheme}://{Context.Request.Host}";

        /// <summary>The path exactly as the client wrote it, so that escapes such as %2F survive.</summary>
        public string RawPathAndQuery { get; } =
            context.Features.Get<IHttpRequestFeature>()?.RawTarget is { } raw && raw.StartsWith('/')
                ? raw
                : context.Request.Path + context.Request.QueryString;
    }
}
