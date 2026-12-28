using System.Text.Json;
using Cove.Data.Policy;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Planning;

/// <summary>A page or report that shows how far the site is.</summary>
/// <param name="Path">Its address in the console.</param>
public sealed record ObligationProof(string Text, string Path);
public sealed record ObligationSource(string Title, string Url);

/// <summary>One published obligation, ready to copy into a site.</summary>
/// <param name="Force">requirement or recommendation.</param>
/// <param name="Date">The day by which, or from which, it has to be met. Null when the source states no day; <paramref name="When"/> then says what it does state.</param>
/// <param name="ReadOn">When COVE's makers read the sources.</param>
/// <param name="Notice">A dated line about a change that the publisher announced and has not published. It says nothing about what will change.</param>
public sealed record LibraryObligation(string Key, string Title, string Issuer, string Force, string AppliesTo, DateOnly? Date, string? When, string Summary,
    IReadOnlyList<ObligationProof> Proof, IReadOnlyList<ObligationSource> Sources, DateOnly ReadOn, string? Notice = null);

public sealed record ObligationLibraryDto(int Version, DateOnly PreparedOn, IReadOnlyList<LibraryObligation> Items);

/// <summary>
/// The list of published obligations shipped with a release: Planning/obligation-library.json. It binds nobody. Adopting an entry saves
/// a draft in the site, which people change and approve like any other. An entry is in the file only when its source was read.
/// </summary>
public static class ObligationLibrary
{
    private sealed record File(string Schema, int Version, DateOnly PreparedOn, IReadOnlyList<LibraryObligation> Items);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true };

    /// <summary>By date, then those whose source names no day.</summary>
    public static ObligationLibraryDto Current { get; } = Load();

    private static ObligationLibraryDto Load()
    {
        using var stream = typeof(ObligationLibrary).Assembly.GetManifestResourceStream("Cove.obligation-library.json")!;
        var file = JsonSerializer.Deserialize<File>(stream, Json)!;
        if (file.Schema != "cove.obligation-library/1") throw new InvalidOperationException("The obligation library has an unknown schema.");
        return new(file.Version, file.PreparedOn, [.. file.Items.OrderBy(i => i.Date ?? DateOnly.MaxValue).ThenBy(i => i.Key, StringComparer.Ordinal)]);
    }

    /// <summary>What a site gets. Who it applies to, what proves it, the sources and the day they were read go along in the description.</summary>
    public static ObligationDraft DraftOf(LibraryObligation o) => new(o.Key, o.Title,
        string.Join("\n", [
            .. o.Notice is null ? Array.Empty<string>() : [o.Notice],
            $"{(o.When is null ? "" : o.When + ". ")}{o.Summary}",
            $"Applies to: {o.AppliesTo}.",
            $"Shown by: {string.Join("; ", o.Proof.Select(p => p.Text))}.",
            FormattableString.Invariant($"Source, read {o.ReadOn:MMMM d, yyyy}: {string.Join(" ", o.Sources.Select(s => s.Url))}"),
        ]),
        o.Issuer, string.Join("; ", o.Sources.Select(s => s.Title)), o.Date, null, false);
}

public sealed partial class PlanningService
{
    /// <summary>Copies an entry of the library into the site as a draft. A key the site already uses is left alone, whatever its status.</summary>
    public async Task<Obligation> AdoptObligationAsync(string key, CancellationToken ct)
    {
        var entry = ObligationLibrary.Current.Items.FirstOrDefault(i => i.Key == key) ?? throw WorkflowException.NotFound("Library entry");
        if (await db.Obligations.AnyAsync(o => o.Key == entry.Key, ct)) throw WorkflowException.Conflict("already_exists", "This site already has an obligation with this key.");
        return await SaveObligationDraftAsync(ObligationLibrary.DraftOf(entry), ct);
    }
}
