using Cove.Data.Planning;

namespace Cove.UnitTests;

public class BlockersTests
{
    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 6).Select(i => new Guid(i, 0, 0, new byte[8]))];
    private static readonly Dictionary<Guid, string> Names = Ids.Select((id, i) => (id, Name: "S" + (i + 1))).ToDictionary(x => x.id, x => x.Name);
    private static readonly (string, string) Windows = (BlockerKind.Product, "Windows Server 2016"), Firewall = (BlockerKind.Hardware, "Example Firewall");

    private static BlockedAddress At((string, string)? by, params int[] services) => new(Guid.NewGuid(), by, by is null ? null : "upgrade", by is null ? null : "Upgrade it.", [.. services.Select(s => Ids[s - 1])]);
    private static (List<BlockerDto> Ranked, NotKnownDto NotKnown) Rank(BlockedAddress[] open, (string, Guid)[]? held = null, params int[] untested) =>
        Blockers.Rank(open, held ?? [], untested.Select(s => Ids[s - 1]).ToHashSet(), Names);
    private static string Of(IEnumerable<WaitingServiceDto> services) => string.Join(" ", services.Select(s => s.Name));

    [Fact]
    public void What_frees_more_systems_comes_first_however_many_addresses_another_has()
    {
        var ranked = Rank([At(Firewall, 1), At(Firewall, 1), At(Firewall, 1), At(Windows, 2), At(Windows, 3)]).Ranked;
        Assert.Equal([("Windows Server 2016", 2, "S2 S3"), ("Example Firewall", 3, "S1")], ranked.Select(b => (b.Name, b.Addresses, Of(b.Frees))));
        Assert.Equal(("hardware", 3), (ranked[1].Kind, Assert.Single(ranked[1].Steps).Addresses));
    }

    [Fact]
    public void A_system_that_waits_for_two_things_is_freed_by_neither()
    {
        var ranked = Rank([At(Windows, 1), At(Firewall, 1, 2)]).Ranked;
        Assert.Equal(["Example Firewall", "Windows Server 2016"], ranked.Select(b => b.Name));
        Assert.Equal("S2", Of(ranked[0].Frees));
        Assert.Equal(["Windows Server 2016"], Assert.Single(ranked[0].AlsoHeld).By);
        Assert.Empty(ranked[1].Frees);
    }

    [Fact]
    public void An_address_nobody_can_judge_or_nobody_tested_keeps_its_system_from_counting_as_free()
    {
        var (ranked, notKnown) = Rank([At(Windows, 1), At(null, 1), At(Windows, 2), At(null, 4), At(Windows, 3)], null, 2);
        var windows = Assert.Single(ranked);
        Assert.Equal("S3", Of(windows.Frees));
        Assert.Contains("nothing on record says what it needs", windows.AlsoHeld.Single(s => s.Name == "S1").By.Single(), StringComparison.Ordinal);
        Assert.Contains("without a current test", windows.AlsoHeld.Single(s => s.Name == "S2").By.Single(), StringComparison.Ordinal);
        // Its own count, never one of the ranked.
        Assert.Equal((2, "S1 S4"), (notKnown.Addresses, Of(notKnown.Services)));
    }

    [Fact]
    public void A_supplier_joins_the_same_list_with_its_addresses_and_without_any()
    {
        var ranked = Rank([At((BlockerKind.Supplier, "Example Vendor"), 1), At(Windows, 3)], [("Example Vendor", Ids[1]), ("Silent Ltd", Ids[2])]).Ranked;
        Assert.Equal([("Example Vendor", 1, "S1 S2", 0), ("Windows Server 2016", 1, "", 1), ("Silent Ltd", 0, "", 1)], ranked.Select(b => (b.Name, b.Addresses, Of(b.Frees), b.AlsoHeld.Count)));
    }

    [Fact]
    public void A_system_that_is_gone_is_not_named() => Assert.Empty(Assert.Single(Rank([new(Guid.NewGuid(), Windows, "upgrade", "Upgrade it.", [Guid.NewGuid()])]).Ranked).Frees);
}
