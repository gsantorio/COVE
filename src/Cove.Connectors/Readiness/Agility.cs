namespace Cove.Connectors.Readiness;

/// <summary>What a system needs to change its cryptography. Facts, never a score. The same words go to the contract and the console.</summary>
public static class AgilityVerdict
{
    public const string Configuration = "configuration";
    public const string Release = "release";
    public const string Equipment = "equipment";
    /// <summary>Nothing on record settles it. Never "easy".</summary>
    public const string NotKnown = "notKnown";

    // The worst first. An unknown stands above "by configuration", so one part that is easy to change never speaks for a part nobody can judge.
    private static readonly string[] Worst = [Equipment, Release, NotKnown, Configuration];
    public static int Rank(string verdict) => Array.IndexOf(Worst, verdict);
}

public static class AgilityFactKind
{
    public const string ChangePath = "changePath";
    public const string ProductLifecycle = "productLifecycle";
    public const string SigningTrust = "signingTrust";
    /// <summary>What the catalog says about a server, from the software on record.</summary>
    public const string Server = "server";
    public const string CodeReview = "codeReview";
}

/// <summary>One recorded fact that says what a change needs.</summary>
/// <param name="EvidenceState">How the fact is known. Null for a reading of versions or of code.</param>
public sealed record AgilityFact(string Verdict, string Kind, string Text, string? EvidenceState = null, string? Reference = null);

/// <param name="Facts">Every fact, those that gave the verdict first.</param>
public sealed record Agility(string Verdict, IReadOnlyList<AgilityFact> Facts)
{
    public static Agility Of(IEnumerable<AgilityFact> facts)
    {
        var all = facts.Distinct().OrderBy(f => AgilityVerdict.Rank(f.Verdict)).ThenBy(f => f.Kind, StringComparer.Ordinal).ThenBy(f => f.Text, StringComparer.Ordinal).ToList();
        return new(all.Count == 0 ? AgilityVerdict.NotKnown : all[0].Verdict, all);
    }

    /// <param name="kind">The template's pathKind.</param>
    /// <param name="name">The product with its release.</param>
    public static AgilityFact FromChangePath(string? kind, bool needsEquipment, string name, int? leadDays, string evidenceState, string? reference)
    {
        var (verdict, how) = (needsEquipment ? "equipment" : kind) switch
        {
            "equipment" => (AgilityVerdict.Equipment, "needs new equipment to change"),
            "code" => (AgilityVerdict.Release, "changes by a new version of its code"),
            "supplier" => (AgilityVerdict.Release, "changes by a release of its supplier"),
            "configuration" => (AgilityVerdict.Configuration, "changes by configuration"),
            _ => (AgilityVerdict.NotKnown, "has a change path nobody can read"),
        };
        return new(verdict, AgilityFactKind.ChangePath, $"{name} {how}{(leadDays switch { null or 0 => "", 1 => ", with 1 day's notice", { } days => $", with {days} days' notice" })}.", evidenceState, reference);
    }

    /// <summary>Null while support lasts: that a product is supported does not say how it changes.</summary>
    public static AgilityFact? FromLifecycle(DateOnly? supportEnds, string name, DateOnly today, string evidenceState, string? reference) => supportEnds is not { } day || day > today ? null
        : new(AgilityVerdict.Release, AgilityFactKind.ProductLifecycle, $"Support for {name} ended on {ModuleValidation.Day(day)}, so only another release brings new algorithms.", evidenceState, reference);

    /// <summary>Null when the anchor can be updated or nobody said: neither shows how the rest changes.</summary>
    public static AgilityFact? FromTrust(string? purpose, string? anchorUpdatable, string name, string evidenceState, string? reference) => anchorUpdatable != "false" ? null
        : purpose == "firmware" ? new(AgilityVerdict.Equipment, AgilityFactKind.SigningTrust, $"{name} trusts a firmware signing key that cannot be updated.", evidenceState, reference)
        : new(AgilityVerdict.Release, AgilityFactKind.SigningTrust, $"{name} trusts {(purpose is "identity" or "update" ? "an" : "a")} {purpose} signing key that cannot be updated in place.", evidenceState, reference);

    /// <param name="appliance">Whether the product that decided is a device. The replacement of a program is a release, not equipment.</param>
    public static AgilityFact? FromServer(WhatItTakes? takes, bool appliance, string address)
    {
        if (takes?.Verdict == Takes.QuantumSafeNow) return null;
        var verdict = takes?.Verdict switch
        {
            Takes.SettingOnly => AgilityVerdict.Configuration,
            Takes.Upgrade => AgilityVerdict.Release,
            Takes.Replace => appliance ? AgilityVerdict.Equipment : AgilityVerdict.Release,
            _ => AgilityVerdict.NotKnown,
        };
        return new(verdict, AgilityFactKind.Server, $"{address}: {takes?.Step ?? "No current test, so what it takes is not known."}");
    }

    /// <summary>Without its number: the review counts settings files and hashes too, and two numbers for one review read as a mistake.</summary>
    public static AgilityFact? FromCode(string review, int fixedInCode) => fixedInCode == 0 ? null
        : new(AgilityVerdict.Release, AgilityFactKind.CodeReview, $"Code review {review}: the code itself names public-key algorithms that are not quantum-safe.");
}
