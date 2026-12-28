using Cove.Data.Accounts;
using Cove.Domain.Configuration;

namespace Cove.Api.Auth;

/// <summary>
/// The limit on password, code and setup attempts from one address, over all machines together. The rate limiter in memory stands before it and
/// spares the database; the waits for each username (<see cref="SignInWaits"/>) stand behind it.
/// </summary>
public static class SignInAttempts
{
    public static bool Is(HttpContext http) => http.Request.Path.StartsWithSegments("/auth/password") || http.Request.Path.StartsWithSegments("/auth/setup");

    public static async Task CountAsync(HttpContext http, RequestDelegate next)
    {
        if (Is(http))
        {
            var services = http.RequestServices;
            var most = services.GetRequiredService<CoveOptions>().Limits.SignInsPerMinute;
            if (!await services.GetRequiredService<SignInWaits>().WithinMinuteAsync(Addresses.Neighborhood(http.Connection.RemoteIpAddress), most, http.RequestAborted))
            {
                await Problems.RateLimited(http).ExecuteAsync(http);
                return;
            }
        }
        await next(http);
    }
}
