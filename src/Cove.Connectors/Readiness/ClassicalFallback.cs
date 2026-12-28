using Cove.Connectors.TlsScan;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Readiness;

public static class ClassicalState
{
    /// <summary>Everything the server accepts is quantum-safe, and nothing was left untested.</summary>
    public const string Required = "required";
    public const string AlsoClassical = "alsoClassical";
    public const string NotKnown = "notKnown";
}

/// <summary>Whether a server that accepts quantum-safe key exchange also accepts classical key exchange.</summary>
/// <param name="Accepted">The classical methods it accepted in the test.</param>
/// <param name="Refused">The classical methods it refused when each was offered alone.</param>
public sealed record ClassicalFallback(string State, IReadOnlyList<string> Accepted, IReadOnlyList<string> Refused, string Reason)
{
    /// <summary>A test that says nothing about classical key exchange, one way or the other.</summary>
    public static readonly ClassicalFallback NotTested = new(ClassicalState.NotKnown, [], [], "Not tested: the scan did not try classical key exchange.");

    /// <summary>Reads one scan result that found quantum-safe key exchange on offer.</summary>
    /// <param name="offered">What the server accepted, or for SSH everything it lists.</param>
    public static ClassicalFallback Of(string pluginId, IReadOnlyList<string> offered, string? testContext)
    {
        var accepted = offered.Where(g => ClassOf(g) == CryptoClass.Classical).ToList();
        if (accepted.Count > 0) return new(ClassicalState.AlsoClassical, accepted, [], $"Also accepts {string.Join(", ", accepted)}. A client without quantum-safe key exchange can still connect.");
        // An SSH server sends its whole list, so what is not on it is not accepted.
        if (pluginId == TlsScanAdapter.SshPlugin && offered.Count > 0)
            return offered.FirstOrDefault(g => ClassOf(g) == CryptoClass.Unknown) is { } unknown
                ? new(ClassicalState.NotKnown, [], [], $"Could not judge: the server also lists {unknown}, which is not a known method.")
                : new(ClassicalState.Required, [], [], "The server lists quantum-safe methods only.");
        if (pluginId != TlsScanAdapter.GroupsPlugin) return NotTested;
        var refused = TlsScanAdapter.TestedGroups(testContext).Where(g => !offered.Contains(g, StringComparer.OrdinalIgnoreCase) && ClassOf(g) == CryptoClass.Classical).ToList();
        // The diver lets the server choose the version, so a server with TLS 1.3 refuses there. Whether it answers a client that has only
        // TLS 1.2, with a key exchange of that version, is never asked. That is why a TLS test cannot show that quantum-safe is required.
        return refused.Count == 0 ? NotTested
            : new(ClassicalState.NotKnown, [], refused, $"Refused {string.Join(", ", refused)} in TLS 1.3. Not tested: whether a client that has only TLS 1.2 can still connect.");
    }

    private static string ClassOf(string group)
    {
        var known = AlgorithmRegistry.ClassifyKeyExchange(group);
        return AlgorithmRegistry.Verdict(known.Classification, known.Weakness is not null);
    }
}
