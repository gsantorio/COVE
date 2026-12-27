using Cove.Domain.Planning;

namespace Cove.UnitTests;

public sealed class SupplierRequestTests
{
    private static readonly RequestedProduct Client = new("Payroll Client 4.2.0", "You promised release 5.0.0 for 2027-03-31.", "SUP-EX-0001", ["RSA-2048", "X25519"], ["Payroll"]);

    [Fact]
    public void The_request_holds_what_is_on_record_and_the_fixed_questions()
    {
        const string expected = """
            Subject: Post-quantum support in Payroll Client 4.2.0

            Hello,

            We are moving to post-quantum cryptography and need your answer about:

            Payroll Client 4.2.0 (reference SUP-EX-0001)
            - You promised release 5.0.0 for 2027-03-31.
            - Not quantum-safe, by your bill of materials: RSA-2048, X25519.
            - Waiting for it: Payroll.

            Please tell us:
            1. Which release supports ML-KEM for key exchange and ML-DSA for signatures?
            2. Is that on by default, or a setting?
            3. Is the cryptographic module validated? If so, under which certificate?
            4. Can you send a cryptographic bill of materials (CBOM)?
            5. How do you sign firmware and updates?
            6. By what date will each of these be available?

            Please answer by [date].

            Thank you.
            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), SupplierRequest.Text([Client]));
    }

    [Fact]
    public void What_is_not_known_is_said_and_never_reads_as_safe()
    {
        var text = SupplierRequest.Text([Client with { Said = null, NotQuantumSafe = null, Reference = null }, Client with { Name = "Other 1", NotQuantumSafe = [] }]);
        Assert.Contains("Subject: Post-quantum support in Payroll Client 4.2.0, Other 1\n", text, StringComparison.Ordinal);
        Assert.Contains("- We have no answer from you yet.\n- We have no list of the cryptography in it.\n", text, StringComparison.Ordinal);
        Assert.Contains("names no algorithm that we know is not quantum-safe", text, StringComparison.Ordinal);
        Assert.Contains("For each product, please tell us:", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("law")]
    [InlineData("regulation")]
    [InlineData("deadline")]
    [InlineData("20")]
    public void The_clause_claims_no_law_and_no_date(string word) => Assert.DoesNotContain(word, SupplierRequest.PurchaseClause.Replace("FIPS 20", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
}
