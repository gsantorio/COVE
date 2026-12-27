using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CodeScan;

/// <summary>
/// The registry's own names for what a code review kept as an algorithm. What is kept is text from somebody's code, so it is never
/// passed on: a name the registry does not have gives nothing, and one it has gives the registry's word for it.
/// </summary>
public static class CodeAlgorithmNames
{
    // The registry takes any text as a hash when it is told that it is one, and then calls it by that text. Only these are its own words.
    private static readonly HashSet<string> Hashes = ["SHA-1", "SHA-2", "SHA-3", "MD5", "MD4", "MD2"];

    /// <param name="algorithm">What the finding holds: one name, or several with a comma between them. A list that was too long ends in "…".</param>
    /// <param name="classification">The verdict the review gave. A name that would be judged differently now is left out.</param>
    public static IReadOnlyList<string> Of(string function, string? algorithm, string? classification)
    {
        if (algorithm is null || classification is null or CryptoClass.Unknown) return [];
        return [.. algorithm.Split(", ").Where(name => !name.EndsWith('…')).Select(name => Known(function, name.Trim(), classification)).OfType<string>().Distinct(StringComparer.Ordinal)];
    }

    private static string? Known(string function, string written, string classification)
    {
        if (function == CodeFunction.Encryption) written = written.Split('/')[0].Trim();
        var name = CodeRules.Current.Names.GetValueOrDefault(written, written);
        var declared = AlgorithmRegistry.ClassifyDeclared(name, function == CodeFunction.Hash ? "hash" : null).Algorithm;
        var suite = AlgorithmRegistry.ClassifyCipherSuite(name).FirstOrDefault(part => part.Function == CryptoFunction.KeyEstablishment)?.Algorithm;
        // In a TLS setting a name is a cipher suite first: AES256-SHA there is about the key exchange, not about AES.
        AlgorithmClass?[] readings = function == CodeFunction.TlsSetting ? [suite, declared] : [declared, suite];
        return readings.OfType<AlgorithmClass>().FirstOrDefault(a => a.Classification == classification) is not { } found ? null
            : found.Classification == CryptoClass.HashFunction && !Hashes.Contains(found.Family) ? null
            : found.Identity ?? found.Family;
    }
}
