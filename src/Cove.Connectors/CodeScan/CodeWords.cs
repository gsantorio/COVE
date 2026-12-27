using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CodeScan;

/// <summary>What a file says a finding is and how it is judged, in the words of the console.</summary>
public static class CodeWords
{
    /// <summary>
    /// A quantum computer does not break it, and it needs work all the same: MD5 or 3DES. What is not quantum-safe or not known has that
    /// verdict already, and keeps it when it is weak too.
    /// </summary>
    public static bool IsWeak(string? classification, string? weakness) => weakness is not null && classification is not (null or CryptoClass.Classical or CryptoClass.Unknown);

    public static string What(string function) => function switch
    {
        CodeFunction.KeyExchange => "Key exchange",
        CodeFunction.Signature => "Signature",
        CodeFunction.Encryption => "Encryption",
        CodeFunction.Hash => "Hash",
        CodeFunction.TlsSetting => "TLS setting",
        CodeFunction.KeyGeneration => "Key generation",
        CodeFunction.HardCodedKey => "Key in the code",
        _ => function,
    };

    public static string Verdict(string? classification, string? weakness) => classification switch
    {
        _ when IsWeak(classification, weakness) => "Weak today",
        null => "Replace this key",
        CryptoClass.Classical => "Not quantum-safe",
        CryptoClass.Hybrid or CryptoClass.PostQuantum => "Quantum-safe",
        CryptoClass.Unknown => "Not known",
        _ => "Not at risk",
    };
}
