using Demizon.Dal.Entities;
using Demizon.Mvc.Extensions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.WebUtilities;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Demizon.Mvc.Services.Activity;

/// <summary>
/// Opens an <see cref="ActivityScope"/> for every request and records the ones to the API. Runs outside the exception
/// handler: inside it, neither the final status nor the code of the error would be known.
/// </summary>
public sealed class ActivityMiddleware(RequestDelegate next, ActivityJournal journal, TimeProvider clock)
{
    /// <summary>
    /// What the mobile client says about itself, optionally with its session at the end:
    /// <c>Android 15; Pixel 8; 1.4.0; session=K7M2QX</c>.
    /// </summary>
    public const string ClientHeader = "X-Demizon-Client";

    private const string SessionKey = "session=";

    public async Task InvokeAsync(HttpContext context)
    {
        var isApi = context.Request.Path.StartsWithSegments("/api");
        var scope = new ActivityScope(isApi ? ActivitySource.Api : ActivitySource.Web);
        ReadClient(context.Request.Headers, scope);
        ActivityScope.Current = scope;

        if (!isApi)
        {
            await next(context);
            return;
        }

        var at = clock.GetUtcNow().UtcDateTime;
        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
            Record(context, scope, context.Response.StatusCode, at, startedAt);
        }
        catch
        {
            // Development only, elsewhere the exception handler has turned it into a response.
            Record(context, scope, StatusCodes.Status500InternalServerError, at, startedAt);
            throw;
        }
    }

    private void Record(HttpContext context, ActivityScope scope, int statusCode, DateTime at, long startedAt)
    {
        scope.MemberId = context.User.FindMemberId();
        if (!IsWorthRecording(context, scope.MemberId, statusCode))
            return;

        // The exception handler clears the endpoint of the request.
        var failed = context.Features.Get<IExceptionHandlerFeature>();
        var path = ActivityPath.Describe(
            (failed?.Endpoint ?? context.GetEndpoint()) as RouteEndpoint,
            failed?.RouteValues ?? context.Request.RouteValues,
            failed?.Path ?? context.Request.Path.Value);

        var text = statusCode >= 400 ? scope.ResponseText ?? ReasonPhrases.GetReasonPhrase(statusCode) : null;
        var entry = scope.NewEntry(ActivityKind.Request, $"{context.Request.Method} {path}", text);
        entry.At = at;
        entry.StatusCode = statusCode;
        entry.DurationMs = (int)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        entry.ErrorCode = statusCode >= 500 ? scope.Code : null;
        journal.Record(entry);
    }

    private static bool IsWorthRecording(HttpContext context, int? memberId, int statusCode)
    {
        if (statusCode >= 500)
            return true;
        // Of what anonymous visitors and bots get refused, only a failed sign-in may be a member in trouble.
        if (memberId is null)
            return statusCode is >= 400 and not StatusCodes.Status429TooManyRequests
                   && context.Request.Path.StartsWithSegments("/api/auth");
        // A gallery loads dozens of photos, they would hide what the member did.
        return statusCode >= 400 || context.Response.ContentType?.StartsWith("image/", StringComparison.Ordinal) != true;
    }

    private static void ReadClient(IHeaderDictionary headers, ActivityScope scope)
    {
        var client = headers[ClientHeader].ToString();
        if (client.Length == 0)
        {
            scope.Client = headers.UserAgent.ToString() is { Length: > 0 } browser ? browser : null;
            return;
        }

        var sessionAt = client.LastIndexOf(SessionKey, StringComparison.OrdinalIgnoreCase);
        if (sessionAt >= 0)
        {
            scope.Session = client[(sessionAt + SessionKey.Length)..].Trim().ToUpperInvariant();
            client = client[..sessionAt];
        }

        scope.Client = client.Trim(' ', ';');
    }
}
