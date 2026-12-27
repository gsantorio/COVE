using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Cove.Offline;

namespace Cove.OfflineTests;

/// <summary>Every case goes through <see cref="Lab.RefusesAsync"/>, which also asserts that staging is empty afterwards.</summary>
public sealed class RejectionTests : IDisposable
{
    private static readonly RawEntry A = new("files/a.json", Lab.Text("{\"a\":1}"));
    private readonly Lab _lab = new();
    public void Dispose() => _lab.Dispose();

    // Signature and key

    [Fact]
    public async Task Unsigned() => await _lab.RefusesAsync(Lab.Tamper(await _lab.BuildAsync(), e => e.Name == "manifest.sig" ? null : e),
        CheckNames.ManifestPresent, FailureCodes.SignatureMissing);

    [Fact]
    public async Task Empty_signature() => await _lab.RefusesAsync(Lab.Tamper(await _lab.BuildAsync(), e => e.Name == "manifest.sig" ? e with { Content = [] } : e),
        CheckNames.ManifestPresent, FailureCodes.SignatureMissing);

    [Fact]
    public async Task Malformed_signature() => await _lab.RefusesAsync(Lab.Tamper(await _lab.BuildAsync(), e => e.Name == "manifest.sig" ? e with { Content = [1, 2, 3] } : e),
        CheckNames.Signature, FailureCodes.SignatureInvalid);

    [Fact]
    public async Task Missing_manifest() => await _lab.RefusesAsync(Lab.Tamper(await _lab.BuildAsync(), e => e.Name == "manifest.json" ? null : e),
        CheckNames.ManifestPresent, FailureCodes.ManifestMissing);

    [Fact]
    public async Task Altered_manifest()
    {
        var package = Lab.Tamper(await _lab.BuildAsync(), e => e.Name == "manifest.json"
            ? e with { Content = Lab.Text(Encoding.UTF8.GetString(e.Content).Replace("\"recordCount\": 1", "\"recordCount\": 9", StringComparison.Ordinal)) } : e);
        var result = await _lab.RefusesAsync(package, CheckNames.Signature, FailureCodes.SignatureInvalid);
        Assert.Null(result.Manifest);
    }

    [Fact]
    public async Task Altered_manifest_whitespace() => await _lab.RefusesAsync(
        Lab.Tamper(await _lab.BuildAsync(), e => e.Name == "manifest.json" ? e with { Content = [.. e.Content, (byte)'\n'] } : e),
        CheckNames.Signature, FailureCodes.SignatureInvalid);

    [Fact]
    public async Task Signed_by_another_key_under_a_trusted_key_id()
    {
        var package = await _lab.BuildAsync();
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        _lab.Trusted = _lab.Trusted with { PublicKey = other.ExportSubjectPublicKeyInfo() };
        await _lab.RefusesAsync(package, CheckNames.Signature, FailureCodes.SignatureInvalid);
    }

    [Fact]
    public async Task Unknown_key()
    {
        var package = await _lab.BuildAsync();
        _lab.Trusted = _lab.Trusted with { KeyId = "someone-else" };
        await _lab.RefusesAsync(package, CheckNames.SigningKey, FailureCodes.KeyUnknown);
    }

    [Fact]
    public async Task Expired_key()
    {
        var package = await _lab.BuildAsync();
        _lab.Trusted = _lab.Trusted with { NotAfter = Lab.Now };
        await _lab.RefusesAsync(package, CheckNames.SigningKey, FailureCodes.KeyExpired);
    }

    [Fact]
    public async Task Key_not_yet_valid()
    {
        var package = await _lab.BuildAsync();
        _lab.Trusted = _lab.Trusted with { NotBefore = Lab.Now.AddSeconds(1) };
        await _lab.RefusesAsync(package, CheckNames.SigningKey, FailureCodes.KeyNotYetValid);
    }

    [Fact]
    public async Task Revoked_key()
    {
        var package = await _lab.BuildAsync();
        _lab.Trusted = _lab.Trusted with { Revoked = true };
        await _lab.RefusesAsync(package, CheckNames.SigningKey, FailureCodes.KeyRevoked);
    }

    [Fact]
    public async Task Unsupported_algorithm()
    {
        var manifest = Lab.Manifest(A);
        manifest["signing"]!["algorithm"] = "none";
        await _lab.RefusesAsync(_lab.Pack(manifest, A), CheckNames.SigningKey, FailureCodes.AlgorithmUnsupported);
    }

    // Origin, destination, time, replay

    [Fact]
    public async Task Unauthorized_origin()
    {
        var result = await _lab.RefusesAsync(await _lab.BuildAsync(Lab.Request() with { Site = "east" }), CheckNames.Origin, FailureCodes.OriginNotAuthorized);
        Assert.Equal("east", result.Manifest?.Site); // the verified claim stays available for the audit record
    }

    [Fact]
    public async Task Wrong_destination()
    {
        var elsewhere = new PackageDestination { Instance = "other", Site = "west" };
        _lab.Trusted = _lab.Trusted with { Destinations = [Lab.Hq, elsewhere] };
        await _lab.RefusesAsync(await _lab.BuildAsync(Lab.Request() with { Destination = elsewhere }), CheckNames.Destination, FailureCodes.DestinationMismatch);
    }

    [Fact]
    public async Task Wrong_destination_site()
    {
        _lab.Identity = Lab.Hq with { Site = "east" };
        await _lab.RefusesAsync(await _lab.BuildAsync(), CheckNames.Destination, FailureCodes.DestinationMismatch);
    }

    [Fact]
    public async Task Unauthorized_destination()
    {
        var elsewhere = new PackageDestination { Instance = "other", Site = "west" };
        _lab.Identity = elsewhere;
        await _lab.RefusesAsync(await _lab.BuildAsync(Lab.Request() with { Destination = elsewhere }), CheckNames.Destination, FailureCodes.DestinationNotAuthorized);
    }

    [Fact]
    public async Task Future_dated()
    {
        _lab.Clock.Now = Lab.Now.AddMinutes(5);
        var inside = await _lab.BuildAsync();
        _lab.Clock.Now = Lab.Now.AddMinutes(5).AddSeconds(1);
        var beyond = await _lab.BuildAsync();
        _lab.Clock.Now = Lab.Now;
        await _lab.RefusesAsync(beyond, CheckNames.CreationTime, FailureCodes.CreatedInFuture);
        Assert.True((await _lab.VerifyAsync(inside)).Accepted);
    }

    [Fact]
    public async Task Too_old()
    {
        var package = await _lab.BuildAsync();
        _lab.Clock.Now = Lab.Now.AddDays(30).AddSeconds(1);
        await _lab.RefusesAsync(package, CheckNames.CreationTime, FailureCodes.PackageTooOld);
        _lab.Clock.Now = Lab.Now.AddDays(30);
        Assert.True((await _lab.VerifyAsync(package)).Accepted);
    }

    [Fact]
    public async Task Created_before_its_key_was_valid()
    {
        var package = await _lab.BuildAsync();
        _lab.Trusted = _lab.Trusted with { NotBefore = Lab.Now.AddHours(1) };
        _lab.Clock.Now = Lab.Now.AddHours(2);
        await _lab.RefusesAsync(package, CheckNames.CreationTime, FailureCodes.CreatedOutsideKeyValidity);
    }

    [Fact]
    public async Task Replay()
    {
        var package = await _lab.BuildAsync();
        var first = await _lab.VerifyAsync(package);
        Directory.Delete(first.Staged!.Directory, recursive: true); // the import path has consumed it
        await _lab.RefusesAsync(package, CheckNames.Replay, FailureCodes.PackageReplayed);
    }

    [Fact]
    public async Task Replay_with_the_same_id_and_other_content()
    {
        var (first, second) = (Lab.Manifest(A), Lab.Manifest(A));
        second["packageId"] = first["packageId"]!.GetValue<string>();
        second["origin"]!["label"] = "Another label";
        Directory.Delete((await _lab.VerifyAsync(_lab.Pack(first, A))).Staged!.Directory, recursive: true);
        await _lab.RefusesAsync(_lab.Pack(second, A), CheckNames.Replay, FailureCodes.PackageReplayed);
    }

    // Manifest

    [Fact]
    public async Task Unsupported_schema()
    {
        var manifest = Lab.Manifest(A);
        manifest["schema"] = "cove.offline-package/2";
        await _lab.RefusesAsync(_lab.Pack(manifest, A), CheckNames.Manifest, FailureCodes.SchemaUnsupported);
    }

    [Theory]
    [InlineData("unknown member")]
    [InlineData("null origin")]
    [InlineData("offset timestamp")]
    [InlineData("no files")]
    [InlineData("null file")]
    [InlineData("upper-case hash")]
    [InlineData("negative count")]
    [InlineData("site with spaces")]
    [InlineData("control character")]
    public async Task Invalid_manifest(string change)
    {
        var m = Lab.Manifest(A);
        var file = m["files"]![0]!;
        switch (change)
        {
            case "unknown member": m["extra"] = 1; break;
            case "null origin": m["origin"] = null; break;
            case "offset timestamp": m["createdAt"] = "2026-12-01T11:00:00+00:00"; break;
            case "no files": m["files"] = new JsonArray(); break;
            case "null file": m["files"]!.AsArray().Add(null); break;
            case "upper-case hash": file["sha256"] = file["sha256"]!.GetValue<string>().ToUpperInvariant(); break;
            case "negative count": file["recordCount"] = -1; break;
            case "site with spaces": m["site"] = "we st"; break;
            case "control character": m["origin"]!["label"] = "a\u001b[2J"; break;
        }
        await _lab.RefusesAsync(_lab.Pack(m, A), CheckNames.Manifest, FailureCodes.ManifestInvalid);
    }

    // Entries

    [Fact]
    public async Task Altered_file()
    {
        var package = Lab.Tamper(await _lab.BuildAsync(), e => e.Name == "files/sub/b.jsonl" ? e with { Content = Lab.Text("one\nTWO\n") } : e);
        // The first file is intact and already written to the working folder at this point; nothing of it may remain.
        var result = await _lab.RefusesAsync(package, CheckNames.FileContent, FailureCodes.HashMismatch);
        Assert.DoesNotContain("TWO", string.Concat(result.Checks.Select(c => c.Message)), StringComparison.Ordinal);
        Assert.False(await _lab.Replay.IsAcceptedAsync(result.Manifest!.PackageId, default)); // the intact original can still be delivered
    }

    [Theory]
    [InlineData("one\n")]
    [InlineData("one\ntwo\nthree\n")]
    public async Task Altered_file_length(string content) => await _lab.RefusesAsync(
        Lab.Tamper(await _lab.BuildAsync(), e => e.Name == "files/sub/b.jsonl" ? e with { Content = Lab.Text(content) } : e),
        CheckNames.FileContent, FailureCodes.LengthMismatch);

    [Fact]
    public async Task Extra_file() => await _lab.RefusesAsync(Lab.Tamper(await _lab.BuildAsync(), e => e, new RawEntry("files/extra.json", [1])),
        CheckNames.FileList, FailureCodes.FileNotListed);

    [Fact]
    public async Task Missing_file() => await _lab.RefusesAsync(Lab.Tamper(await _lab.BuildAsync(), e => e.Name == "files/a.json" ? null : e),
        CheckNames.FileList, FailureCodes.FileMissing);

    [Fact]
    public async Task Entry_outside_files() => await _lab.RefusesAsync(Lab.Tamper(await _lab.BuildAsync(), e => e, new RawEntry("readme.txt", [1])),
        CheckNames.EntryNames, FailureCodes.EntryOutsideFiles);

    [Theory]
    [InlineData("files/../../escape.json")]
    [InlineData("../escape.json")]
    [InlineData("/etc/escape")]
    [InlineData("files/..\\escape.json")]
    [InlineData("files\\a.json")]
    [InlineData("C:/escape.json")]
    [InlineData("files/C:escape.json")]
    [InlineData("files/./a.json")]
    [InlineData("files//a.json")]
    [InlineData("files/folder/")]
    [InlineData("files/a.json.")]
    [InlineData("files/a\0.json")]
    [InlineData("files/NUL.json")]
    [InlineData("files/\u0430.json")]
    public async Task Path_traversal_and_unsafe_names(string name)
    {
        var entry = new RawEntry(name, name.EndsWith('/') ? [] : [1]);
        await _lab.RefusesAsync(_lab.Pack(entry), CheckNames.EntryNames, FailureCodes.PathUnsafe);
        // The same name in the signed list alone is refused as well.
        await _lab.RefusesAsync(_lab.Pack(Lab.Manifest(entry), A), CheckNames.Manifest, FailureCodes.PathUnsafe);
    }

    [Theory]
    [InlineData("files/a.json")]
    [InlineData("files/A.JSON")]
    [InlineData("files/a.json/b")]
    public async Task Duplicate_name(string second)
    {
        var entry = new RawEntry(second, [1]);
        await _lab.RefusesAsync(_lab.Pack(A, entry), CheckNames.EntryNames, FailureCodes.DuplicateName);
        await _lab.RefusesAsync(_lab.Pack(Lab.Manifest(A, entry), A), CheckNames.Manifest, FailureCodes.DuplicateName);
    }

    [Fact]
    public async Task Second_manifest() => await _lab.RefusesAsync(Lab.Tamper(await _lab.BuildAsync(), e => e, new RawEntry("manifest.json", Lab.Text("{}"))),
        CheckNames.EntryNames, FailureCodes.DuplicateName);

    [Theory]
    [InlineData(0xA1FF)] // symbolic link
    [InlineData(0x41ED)] // folder
    [InlineData(0x11A4)] // named pipe
    public async Task Symlink_and_special_entries(int unixMode) =>
        await _lab.RefusesAsync(_lab.Pack(A with { Attributes = unixMode << 16 }), CheckNames.EntryNames, FailureCodes.LinkEntry);

    // Limits

    [Fact]
    public async Task Oversize_package()
    {
        var package = await _lab.BuildAsync();
        _lab.Limits = new PackageLimits { MaxPackageBytes = package.Length - 1 };
        await _lab.RefusesAsync(package, CheckNames.Container, FailureCodes.PackageTooLarge);
    }

    [Fact]
    public async Task Oversize_file()
    {
        _lab.Limits = new PackageLimits { MaxFileBytes = 6 };
        await _lab.RefusesAsync(_lab.Pack(A), CheckNames.Manifest, FailureCodes.FileTooLarge);
    }

    [Fact]
    public async Task Oversize_total()
    {
        _lab.Limits = new PackageLimits { MaxTotalBytes = 13 };
        await _lab.RefusesAsync(_lab.Pack(A, A with { Name = "files/b.json" }), CheckNames.Manifest, FailureCodes.TotalTooLarge);
    }

    [Fact]
    public async Task Oversize_manifest()
    {
        _lab.Limits = new PackageLimits { MaxManifestBytes = 100 };
        await _lab.RefusesAsync(await _lab.BuildAsync(), CheckNames.ManifestPresent, FailureCodes.ManifestTooLarge);
    }

    [Fact]
    public async Task Too_many_files()
    {
        _lab.Limits = new PackageLimits { MaxFiles = 1 };
        await _lab.RefusesAsync(await _lab.BuildAsync(), CheckNames.Container, FailureCodes.TooManyFiles);
        // Listing more files than are present does not get around the limit.
        await _lab.RefusesAsync(_lab.Pack(Lab.Manifest(A, A with { Name = "files/b.json" }), A), CheckNames.Manifest, FailureCodes.TooManyFiles);
    }

    [Fact]
    public async Task Zip_bomb_honestly_declared_and_signed() =>
        await _lab.RefusesAsync(_lab.Pack(new RawEntry("files/bomb.json", new byte[32 << 20])), CheckNames.FileContent, FailureCodes.CompressionRatio);

    [Fact]
    public async Task Zip_bomb_behind_a_small_signed_length()
    {
        var manifest = Lab.Manifest(new RawEntry("files/bomb.json", [0]));
        await _lab.RefusesAsync(_lab.Pack(manifest, new RawEntry("files/bomb.json", new byte[32 << 20])), CheckNames.FileContent, FailureCodes.LengthMismatch);
    }

    [Fact]
    public async Task Zip_bomb_with_a_false_size_in_the_zip_header()
    {
        var package = _lab.Pack(Lab.Manifest(new RawEntry("files/bomb.json", [0])), new RawEntry("files/bomb.json", new byte[32 << 20]));
        PatchLastDirectoryEntry(package, offset: 24, value: 1);
        var result = await _lab.VerifyAsync(package);
        // The ZIP reader may cut the output at the false size or refuse it. What matters is that nothing is accepted beyond one byte.
        Assert.True(!result.Accepted || result.Staged!.Files.Single().Length == 1);
        if (!result.Accepted) _lab.AssertStagingEmpty();
    }

    [Fact]
    public async Task Entries_that_claim_more_compressed_data_than_the_package_holds()
    {
        var package = _lab.Pack(A);
        PatchLastDirectoryEntry(package, offset: 20, value: (uint)package.Length);
        await _lab.RefusesAsync(package, CheckNames.Container, FailureCodes.PackageMalformed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(5000)]
    public async Task Not_a_zip(int length) => await _lab.RefusesAsync(new byte[length], CheckNames.Container, FailureCodes.PackageMalformed);

    [Fact]
    public async Task Data_after_the_zip() => await _lab.RefusesAsync([.. await _lab.BuildAsync(), 0], CheckNames.Container, FailureCodes.PackageMalformed);

    [Fact]
    public async Task Every_single_byte_change_is_refused_or_harmless()
    {
        var original = await _lab.BuildAsync();
        var random = new Random(42);
        for (var i = 0; i < original.Length; i++)
        {
            var package = (byte[])original.Clone();
            package[i] ^= (byte)random.Next(1, 256);
            _lab.Replay = new InMemoryReplayStore();
            var result = await _lab.VerifyAsync(package);
            if (result.Accepted)
            {
                // ZIP fields without meaning here, such as timestamps, can change. The delivered bytes cannot.
                Assert.Equal(["{\"a\":1}", "one\ntwo\n"], result.Staged!.Files.Select(f => File.ReadAllText(f.FullPath)));
                Directory.Delete(result.Staged.Directory, recursive: true);
            }
            _lab.AssertStagingEmpty();
        }
    }

    private static void PatchLastDirectoryEntry(byte[] package, int offset, uint value)
    {
        var header = package.AsSpan().LastIndexOf("PK\u0001\u0002"u8);
        BinaryPrimitives.WriteUInt32LittleEndian(package.AsSpan(header + offset), value);
    }
}
