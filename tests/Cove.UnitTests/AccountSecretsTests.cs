using System.Text;
using Cove.Data.Accounts;

namespace Cove.UnitTests;

public class AccountSecretsTests
{
    private static readonly byte[] Rfc = Encoding.ASCII.GetBytes("12345678901234567890");

    /// <summary>Appendix B of RFC 6238, cut to the six digits that COVE uses.</summary>
    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void Codes_are_those_of_the_standard(long seconds, string code) => Assert.Equal(code, Totp.Code(Rfc, seconds / 30));

    [Fact]
    public void A_code_works_one_step_early_or_late_and_only_after_the_last_one_used()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_010);
        var step = Totp.Step(now);
        foreach (var offset in new[] { -1, 0, 1 }) Assert.Equal(step + offset, Totp.Match(Rfc, Totp.Code(Rfc, step + offset), now, 0));
        foreach (var offset in new[] { -2, 2 }) Assert.Null(Totp.Match(Rfc, Totp.Code(Rfc, step + offset), now, 0));
        Assert.Null(Totp.Match(Rfc, Totp.Code(Rfc, step), now, step));
        Assert.Null(Totp.Match(Rfc, Totp.Code(Rfc, step - 1), now, step));
        Assert.Equal(step + 1, Totp.Match(Rfc, Totp.Code(Rfc, step + 1), now, step));
        Assert.Null(Totp.Match(Rfc, "", now, 0));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("fo", "MZXQ")]
    [InlineData("foo", "MZXW6")]
    [InlineData("foob", "MZXW6YQ")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Base32_is_that_of_RFC_4648_without_padding(string text, string expected) => Assert.Equal(expected, Totp.Base32(Encoding.ASCII.GetBytes(text)));

    [Fact]
    public void The_address_for_the_app_carries_the_secret_and_a_safe_name()
    {
        var uri = Totp.Uri(Rfc, "ana@example.test");
        Assert.StartsWith("otpauth://totp/COVE:ana%40example.test?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&", uri, StringComparison.Ordinal);
        Assert.Equal(20, Totp.NewSecret().Length);
    }

    [Fact]
    public void A_password_is_hashed_with_its_own_salt_and_only_the_same_one_passes()
    {
        const string password = "a made-up password";
        var (one, two) = (Passwords.Hash(password), Passwords.Hash(password));
        Assert.NotEqual(one, two);
        Assert.StartsWith("v1.210000.", one, StringComparison.Ordinal);
        Assert.True(Passwords.Verify(one, password));
        Assert.False(Passwords.Verify(one, "a made-up passwore"));
        Assert.False(Passwords.Verify(one, ""));
        Assert.False(Passwords.Verify(null, password));
        Assert.False(Passwords.Verify("something else", password));
        // The same letters, typed as one code point or as two.
        Assert.True(Passwords.Verify(Passwords.Hash("caf\u00e9 au lait 12"), "cafe\u0301 au lait 12"));
        Assert.False(Passwords.IsOutdated(one));
        Assert.True(Passwords.IsOutdated("v1.100000.x.y"));
    }

    [Theory]
    [InlineData("eleven char", null, "at least 12")]
    [InlineData("rowan.example", "rowan.example", "username")]
    [InlineData("ROWAN.example1", "rowan.example", "username")]
    [InlineData("password1234", null, "most common")]
    [InlineData("Password1234!", null, "most common")]
    [InlineData("aaaaaaaaaaaaaaaa", null, "most common")]
    [InlineData("twelve chars", null, null)]
    [InlineData("rowan.example likes tea", "rowan.example", null)]
    public void A_weak_password_is_refused_with_the_reason(string password, string? username, string? words)
    {
        var problem = Passwords.Problem(password, username);
        if (words is null) Assert.Null(problem); else Assert.Contains(words, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_password_of_256_characters_is_the_longest()
    {
        var longest = string.Concat(Enumerable.Repeat("abcdefgh", 32));
        Assert.Null(Passwords.Problem(longest, null));
        Assert.Contains("at most 256", Passwords.Problem(longest + "x", null), StringComparison.Ordinal);
        Assert.False(Passwords.Verify(Passwords.Hash(longest + "x"), longest + "x"));
    }

    [Fact]
    public void Codes_can_be_typed_in_any_case_with_or_without_hyphens_and_never_repeat()
    {
        var code = SecretCode.New();
        Assert.Matches("^[a-z02-9]{4}(-[a-z02-9]{4}){3}$", code);
        Assert.Equal(SecretCode.Hash(code), SecretCode.Hash(" " + code.ToUpperInvariant().Replace("-", " ", StringComparison.Ordinal)));
        Assert.Equal(500, Enumerable.Range(0, 500).Select(_ => SecretCode.New()).Distinct().Count());
        Assert.Null(Passwords.Problem(code, null));
    }

    [Fact]
    public void The_door_of_a_username_does_not_show_the_username()
    {
        Assert.Equal(SignInWaits.ForUsername("Ana.West"), SignInWaits.ForUsername(" ana.west "));
        Assert.DoesNotContain("ana", SignInWaits.ForUsername("ana.west"), StringComparison.Ordinal);
    }
}
