using System.Collections.Concurrent;
using Cove.Api.Auth;
using Cove.Connectors.CodeScan;
using Cove.Data.Queries;
using Cove.Domain.Configuration;

namespace Cove.Api.CodeReviews;

/// <summary>Every place for a scan stayed taken. The message is for the person who has to try again.</summary>
public sealed class CodeReviewBusyException(string message) : Exception(message);

/// <summary>Who sent the code may not send any more. Nothing was saved.</summary>
public sealed class CodeReviewStoppedException() : Exception("The sender may not send code any more.");

/// <summary>
/// The one way in for a review, whichever way its zip came: an upload, a fetch from a code host or a pipeline. The zip is read in memory,
/// once, and is never written to disk or stored: only the findings, each with its cleaned line, are kept.
/// </summary>
public static class CodeReviewIntake
{
    public const int MaxName = 200;
    /// <summary>Scans that run at the same time. The others wait, and are refused after <see cref="Wait"/>.</summary>
    private static readonly SemaphoreSlim Places = new(2);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    /// <summary>Reviews whose zip may be in memory at the same time, whoever sends them: arriving, waiting or being read.</summary>
    internal const int MostInMemory = 4;
    private static readonly SemaphoreSlim Memory = new(MostInMemory);
    /// <summary>Who is sending code now. One review for each person or key, so nobody holds more of the memory than one file.</summary>
    private static readonly ConcurrentDictionary<string, bool> Sending = new(StringComparer.Ordinal);

    /// <summary>
    /// Takes the one turn of this person or key, or answers null while it has another review running. Take it before the zip is read or
    /// fetched, and dispose it when the review is saved or refused.
    /// </summary>
    public static IDisposable? Begin(string who) => Sending.TryAdd(who, true) ? new Held(() => Sending.TryRemove(who, out _)) : null;

    /// <summary>
    /// Takes one of the places for a zip in memory, or answers null at once when none is free. Take it after <see cref="Begin"/> and before
    /// the first byte is read or fetched, and dispose it when the review is saved or refused.
    /// </summary>
    public static IDisposable? Enter() => Memory.Wait(0) ? new Held(() => Memory.Release()) : null;

    private sealed class Held(Action end) : IDisposable
    {
        private int _ended;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0) end();
        }
    }

    /// <summary>Scans the zip and saves the review with its audit entry. The caller holds what <see cref="Begin"/> and <see cref="Enter"/> gave.</summary>
    /// <param name="zip">Seekable and in memory.</param>
    /// <param name="mayStillSend">Asked once more just before the review is saved. Receiving and scanning can take minutes.</param>
    /// <exception cref="CodeScanException">The zip cannot be scanned.</exception>
    /// <exception cref="CodeReviewBusyException">Other scans took too long.</exception>
    /// <exception cref="CodeReviewStoppedException"><paramref name="mayStillSend"/> said no.</exception>
    public static async Task<CodeScanDto> AddAsync(Stream zip, CodeReviewRequest review, CodeScanQueries q, CodeScanOptions limits, string? requestId, CancellationToken ct, Func<Task<bool>>? mayStillSend = null)
    {
        if (!await Places.WaitAsync(Wait, ct)) throw new CodeReviewBusyException("Other uploads are being read. Try again in a minute.");
        CodeScanResult result;
        try { result = CodeScanner.Scan(zip, limits, review.Source, review.RepositoryUrl, ct); }
        finally { Places.Release(); }
        // An archive from a code host says in its wrapping folder which commit it holds. That is exact, and a branch moves.
        if (review.Fetched is not null && review.RepositoryRef is not { Length: 40 })
            review = review with { RepositoryRef = RepositoryAddress.CommitIn(result.Wrapper, fetched: true) ?? review.RepositoryRef };
        else if (review.RepositoryUrl is not null && review.RepositoryRef is null) review = review with { RepositoryRef = RepositoryAddress.CommitIn(result.Wrapper) };
        if (mayStillSend is not null && !await mayStillSend()) throw new CodeReviewStoppedException();
        return await q.SaveAsync(review, result, requestId, ct);
    }

    public static IResult Full(HttpContext http) => Busy(http, "Other code is being read. Try again in a minute.");

    public static IResult Busy(HttpContext http, string detail)
    {
        http.Response.Headers.RetryAfter = "60";
        return Problems.Create(http, 429, "code_scan_busy", "The server is busy.", detail);
    }

    public static IResult TooLarge(HttpContext http, CodeScanOptions limits) =>
        Problems.Create(http, 413, "payload_too_large", "The file is too large.", $"This zip is larger than {limits.MaxUploadBytes / (1024 * 1024)} MB. Leave out libraries and build output, or upload one part at a time.");

    /// <summary>The last part of a file name that someone sent, safe to show.</summary>
    public static string FileName(string sent) => Plain(Path.GetFileName(sent.Replace('\\', '/')), 200) is { Length: > 0 } leaf ? leaf : "source.zip";

    public static string Plain(string text, int max)
    {
        var plain = new string([.. text.Where(c => !char.IsControl(c))]).Trim();
        return plain.Length <= max ? plain : plain[..max];
    }
}
