using System.Text;

namespace Cove.Domain.Planning;

/// <param name="Said">What the supplier said so far, as a sentence. Null when it has not answered.</param>
/// <param name="NotQuantumSafe">From the supplier's bill of materials. Null when there is none with cryptography in it; empty when that names none.</param>
public sealed record RequestedProduct(string Name, string? Said, string? Reference, IReadOnlyList<string>? NotQuantumSafe, IReadOnlyList<string> Services);

/// <summary>
/// The text of a request to one supplier, and a clause for purchases. Fixed words around what is on record, so the same facts always give the
/// same text. A person reads it, changes it and sends it: nothing here is sent.
/// </summary>
public static class SupplierRequest
{
    /// <summary>What a person still has to fill in.</summary>
    public const string AnswerBy = "[date]";

    private const int MaxNames = 12;

    public const string PurchaseClause =
        """
        Products bought after [date] must support ML-KEM (FIPS 203) for key exchange and ML-DSA (FIPS 204) for signatures, on by default or by a documented setting.

        The supplier must:
        - name the first release that supports both;
        - state whether the cryptographic module is validated;
        - provide a cryptographic bill of materials (CBOM) with each release;
        - state how firmware and updates are signed, and by when with a post-quantum algorithm.
        """;

    private static readonly string[] Questions =
    [
        "Which release supports ML-KEM for key exchange and ML-DSA for signatures?",
        "Is that on by default, or a setting?",
        "Is the cryptographic module validated? If so, under which certificate?",
        "Can you send a cryptographic bill of materials (CBOM)?",
        "How do you sign firmware and updates?",
        "By what date will each of these be available?",
    ];

    public static string Text(IReadOnlyList<RequestedProduct> products)
    {
        var text = new StringBuilder();
        void Line(string line = "") => text.Append(line).Append('\n');
        Line("Subject: Post-quantum support in " + string.Join(", ", products.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase)));
        Line();
        Line("Hello,");
        Line();
        Line("We are moving to post-quantum cryptography and need your answer about:");
        foreach (var p in products)
        {
            Line();
            Line(p.Name + (p.Reference is null ? "" : $" (reference {p.Reference})"));
            Line("- " + (p.Said ?? "We have no answer from you yet."));
            Line("- " + p.NotQuantumSafe switch
            {
                null => "We have no list of the cryptography in it.",
                [] => "Your bill of materials names no algorithm that we know is not quantum-safe.",
                var names => $"Not quantum-safe, by your bill of materials: {string.Join(", ", names.Take(MaxNames))}{(names.Count > MaxNames ? $" and {names.Count - MaxNames} more" : "")}.",
            });
            Line($"- Waiting for it: {string.Join(", ", p.Services)}.");
        }
        Line();
        Line(products.Count == 1 ? "Please tell us:" : "For each product, please tell us:");
        for (var i = 0; i < Questions.Length; i++) Line($"{i + 1}. {Questions[i]}");
        Line();
        Line($"Please answer by {AnswerBy}.");
        Line();
        text.Append("Thank you.");
        return text.ToString();
    }
}
