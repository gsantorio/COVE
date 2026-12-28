using Microsoft.AspNetCore.Mvc;

namespace Cove.Api.Auth;

/// <summary>Problem Details (RFC 9457) with a stable machine-readable <c>code</c> and the request's correlation ID.</summary>
public static class Problems
{
    public static IResult Create(HttpContext http, int status, string code, string title, string? detail = null, IDictionary<string, string[]>? errors = null)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Detail = detail, Type = "https://cove.example.test/problems/" + code };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = http.TraceIdentifier;
        if (errors is not null) problem.Extensions["errors"] = errors;
        return Results.Json(problem, statusCode: status, contentType: "application/problem+json");
    }

    public static IResult RateLimited(HttpContext http)
    {
        http.Response.Headers.RetryAfter = "10";
        return Create(http, 429, "rate_limited", "Too many requests.", "Wait a moment, then try again.");
    }

    /// <summary>Too many failures: nothing was checked, right or wrong.</summary>
    public static IResult Wait(HttpContext http, TimeSpan wait)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
        http.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var words = seconds < 90 ? $"{seconds} seconds" : $"{(seconds + 59) / 60} minutes";
        var problem = new ProblemDetails { Status = 429, Title = "Too many failed attempts.", Detail = $"Too many attempts failed. Wait {words}, then try again.", Type = "https://cove.example.test/problems/sign_in_wait" };
        (problem.Extensions["code"], problem.Extensions["traceId"], problem.Extensions["retryAfterSeconds"]) = ("sign_in_wait", http.TraceIdentifier, seconds);
        return Results.Json(problem, statusCode: 429, contentType: "application/problem+json");
    }

    public static IResult Unauthorized(HttpContext http) => Create(http, 401, "unauthenticated", "Authentication is required.");
    /// <summary>Signed in, but with no role anywhere. Names the account, so the person can pass it on to whoever grants roles.</summary>
    public static IResult NoRole(HttpContext http) =>
        Create(http, 403, "no_role", "Forbidden.", $"You are signed in, but neither your account ({http.User.FindFirst("sub")?.Value ?? "unknown"}) nor a group you are in has a role.");
    public static IResult Forbidden(HttpContext http, string detail = "You are not allowed to do this.") => Create(http, 403, "forbidden", "Forbidden.", detail);
    /// <summary>Also used for objects in other sites, so their existence is concealed.</summary>
    public static IResult NotFound(HttpContext http) => Create(http, 404, "not_found", "The resource was not found.");
    public static IResult Invalid(HttpContext http, string code, string detail, IDictionary<string, string[]>? errors = null) => Create(http, 422, code, "The request is invalid.", detail, errors);
    public static IResult Conflict(HttpContext http, string code, string detail) => Create(http, 409, code, "The request conflicts with the current state.", detail);
    /// <summary>The route and its rights stand; the work behind it does not yet.</summary>
    public static IResult NotBuilt(HttpContext http) => Create(http, 501, "not_built", "This is not available yet.");
    public static IResult TooLarge(HttpContext http, long limit) => Create(http, 413, "payload_too_large", "The request body is too large.", $"The limit is {limit} bytes.");
}
