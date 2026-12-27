using Cove.Data;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Auth;

/// <summary>What holds for whole groups of routes about accounts and sign-in. It hangs on the route, not on the text of the address, which can be written in several ways.</summary>
public static class RouteRules
{
    /// <summary>Forms of a few fields, and what an identity provider posts back.</summary>
    public const int SmallBody = 16 * 1024, ProviderBody = 1 << 20;

    /// <summary>The largest body these routes read. A route inside a group can set another one for itself.</summary>
    public static T LimitBody<T>(this T routes, int bytes) where T : IEndpointConventionBuilder => routes.WithMetadata(new RequestSizeLimitAttribute(bytes));

    public const string LimitItem = "cove.body-limit";

    /// <summary>Refuses a body that says it is too large before anything is read. One that does not say its size is cut off by the server at the same limit.</summary>
    public static async Task RefuseLargeAsync(HttpContext http, RequestDelegate next)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize is { } limit)
        {
            http.Items[LimitItem] = limit; // for the error page, which has no route any more
            if (http.Request.ContentLength > limit) { await Problems.TooLarge(http, limit).ExecuteAsync(http); return; }
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = limit;
        }
        await next(http);
    }

    /// <summary>
    /// The account changed between reading and saving it, so nothing was saved: see <see cref="Domain.Entities.Account.SessionStamp"/>.
    /// </summary>
    /// <param name="tries">How often to do the whole request again before giving this answer. An administrator's change then still wins.</param>
    public static T AnswerChangedAccount<T>(this T routes, int tries, Func<HttpContext, IResult> answer) where T : IEndpointConventionBuilder => routes.AddEndpointFilter(async (context, next) =>
    {
        for (var n = 1; ; n++)
        {
            try { return await next(context); }
            catch (DbUpdateConcurrencyException)
            {
                context.HttpContext.RequestServices.GetRequiredService<CoveDbContext>().ChangeTracker.Clear();
                if (n >= tries) return answer(context.HttpContext);
            }
        }
    });
}
