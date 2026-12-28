using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CycloneDx;
using Cove.Connectors.Parsing;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.KeyLists;

/// <summary>
/// Reads what the command lines of AWS KMS, Azure Key Vault and Google Cloud KMS print about keys, and keeps what a key is, never the key.
/// A file that holds a private or secret key is refused before a row is given out. Public key values are dropped. See docs/connectors/key-lists.md.
/// </summary>
public sealed partial class KeyListAdapter : IFileAdapter
{
    public const string Kind = "cloud.key-list";
    public const string KeyMaterialMessage = "This file contains a private or secret key. Keys are never accepted. Export the list only.";
    /// <summary>The tag or label that says which system a key belongs to.</summary>
    public const string SystemTag = "cove-system";
    /// <summary>Held in memory, because the whole file is searched for a key first, and the lines about one key can be far apart.</summary>
    public const long MaxFileBytes = 16L * 1024 * 1024;
    /// <summary>The bounds of the columns, so that a value is refused here and never cut.</summary>
    private const int MaxId = 300, MaxText = 400;

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["aws kms list-keys, describe-key, list-aliases, get-key-rotation-status (JSON)", "az keyvault key list, key show (JSON)", "gcloud kms keys list --format=json"],
        AcceptedContentTypes = ["application/json", "text/plain", "application/octet-stream"],
        RecordKinds = [RecordKinds.EvidenceFact],
        EvidenceStates = [EvidenceState.Configured],
        IdStrategy = "The ID the key service gives the key: ARN, key identifier without its version, or resource name. Revision is a digest of the kept fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Permission to list and describe keys, for the export only. No permission to use, export or manage a key is needed.",
        HealthCheck = "Every entry is parsed. The lists do not say when they were made.",
        FieldAllowlist = ["name or ID", "type and size or curve", "purpose or operations", "state", "creation date", "rotation", "protection level or origin", $"tag {SystemTag}"],
    };

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [], (_, _) => null);

    /// <summary>What the file says about one key, from however many entries.</summary>
    private sealed class Entry(string provider, string id, string locator)
    {
        public string Provider { get; } = provider;
        public string Id { get; } = id;
        public string Locator { get; } = locator;
        public string? System { get; set; }
        public SortedDictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);
        public RowRejectedException? Problem { get; set; }
    }

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var file = await LoadAsync(content, manifest, limits, cancellationToken).ConfigureAwait(false);
        var list = new KeyList();
        foreach (var value in Values(file, limits)) using (value) list.Add(value.RootElement, limits.MaxRecords);
        list.Complete();
        if (list.Rows.Count == 0) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file names no key.");

        // The lists carry no time, and a changed key must replace what an earlier list said about it: the order of arrival decides.
        var order = (DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch).Ticks / 10;
        var run = new DocumentRun(manifest, limits, resumeAfterOffset);
        foreach (var entry in list.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (run.Begin(out var offset)) yield return DocumentRun.Map(offset, entry.Locator, () => Record(entry, order));
        }
        if (manifest.ExpectedRecords is { } expected && run.Count < expected)
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The file contains fewer keys than its manifest states. The transfer was interrupted.");
    }

    private static async Task<byte[]> LoadAsync(Stream content, FileManifest manifest, AdapterLimits limits, CancellationToken cancellationToken)
    {
        var max = Math.Min(limits.MaxBytes, MaxFileBytes);
        using var file = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) is > 0 and var read)
        {
            if (file.Length + read > max) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The file exceeds the maximum permitted size for a key list.");
            file.Write(buffer, 0, read);
        }
        if (!string.IsNullOrWhiteSpace(manifest.ExpectedSha256) && !string.Equals(Canonical.Sha256Hex(file.ToArray()), manifest.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The file does not match the SHA-256 digest in its manifest. The transfer was incomplete or altered.");
        file.Position = 0;
        // PowerShell writes UTF-16. A byte order mark says so.
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        if (KeyArmour().IsMatch(text)) throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, KeyMaterialMessage);
        return Encoding.UTF8.GetBytes(text);
    }

    [GeneratedRegex(@"--\s?(BEGIN|END)[^\r\n]{0,64}?PRIVATE KEY", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyArmour();

    /// <summary>A command run once for each key prints one JSON value after the other, so a file may hold many.</summary>
    private static List<JsonDocument> Values(byte[] file, AdapterLimits limits)
    {
        var values = new List<JsonDocument>();
        var reader = new Utf8JsonReader(file, new JsonReaderOptions { AllowMultipleValues = true, MaxDepth = limits.MaxJsonDepth });
        try
        {
            while (reader.Read())
            {
                var start = (int)reader.TokenStartIndex;
                reader.Skip();
                values.Add(JsonDocument.Parse(file.AsMemory(start, (int)reader.BytesConsumed - start), SafeJson.Options(limits.MaxJsonDepth)));
                RefuseKeys(values[^1].RootElement);
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file is not valid JSON, or it was cut off.");
        }
        return values;
    }

    /// <summary>The members of a JSON Web Key that are the key itself (RFC 7517 and RFC 7518), with Azure's key_hsm.</summary>
    private static readonly HashSet<string> PrivateMembers = new(StringComparer.OrdinalIgnoreCase) { "d", "dp", "dq", "p", "q", "qi", "oth", "k", "t", "key_hsm", "keyHsm" };
    private static readonly HashSet<string> KeyValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "Plaintext", "PlaintextKey", "CiphertextBlob", "KeyMaterial", "EncryptedKeyMaterial", "ImportToken", "PrivateKey", "PrivateKeyPlaintext", "PrivateKeyCiphertextBlob",
        "SharedSecret", "WrappedKey", "RsaAesWrappedKey", "SecretString", "SecretBinary", "SecretAccessKey", "Password", "Passphrase",
    };

    /// <summary>Refuses the whole file for a private or secret key anywhere in it. Tags are somebody's own words and are not read here: only one of them is kept.</summary>
    private static void RefuseKeys(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) RefuseKeys(item);
        if (value.ValueKind != JsonValueKind.Object) return;
        var isKey = value.TryGetProperty("kty", out _) || value.TryGetProperty("kid", out _) || value.TryGetProperty("crv", out _) || value.TryGetProperty("n", out _);
        foreach (var member in value.EnumerateObject())
        {
            if (member.Name is "tags" or "labels") continue;
            var filled = member.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && !(member.Value.ValueKind == JsonValueKind.String && member.Value.GetString()!.Length == 0);
            if (filled && (KeyValues.Contains(member.Name.Replace("_", "", StringComparison.Ordinal)) || (isKey && PrivateMembers.Contains(member.Name))))
                throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, KeyMaterialMessage);
            RefuseKeys(member.Value);
        }
    }

    private static EvidenceFactRecord Record(Entry entry, long order)
    {
        if (entry.Problem is { } problem) throw problem;
        if (entry.Id.Length > MaxId) throw new RowRejectedException(ErrorCodes.LimitExceeded, "The ID of the key is too long.", "keyId");
        foreach (var (name, text) in entry.Attributes.Append(new("keyId", entry.Id)).Append(new("tag", entry.System ?? "")))
        {
            if (text.Length > MaxText || (name == "tag" && text.Length > MaxId)) throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{name}' is too long.", name);
            if (text.Any(char.IsControl)) throw RowRejectedException.Invalid(name, "contains control characters");
            if (SensitiveText.IsSensitivePlace(text)) throw new RowRejectedException(ErrorCodes.ProhibitedContent, $"Field '{name}' contains what looks like a secret or an encoded key.", name);
        }
        var attributes = new SortedDictionary<string, string>(entry.Attributes, StringComparer.Ordinal) { ["provider"] = entry.Provider, ["keyId"] = entry.Id };
        var (type, subject) = entry.System is { } system ? (FactSubjects.System, system) : (FactSubjects.Key, entry.Id);
        var uncertainty = new List<string> { "observedAt: the list does not say when it was made" };
        foreach (var name in new[] { "keySpec", "usage", "state", "createdAt", "rotation", "inHsm" })
            if (!attributes.ContainsKey(name)) uncertainty.Add($"{name}: not stated");
        if (entry.System is null) uncertainty.Add($"system: the key has no tag {SystemTag}");
        var nativeKey = $"keys/{entry.Provider}/{entry.Id}";
        var digest = Canonical.Digest([("kind", RecordKinds.EvidenceFact), ("nativeKey", nativeKey), ("factKind", FactKinds.CryptographicKey), ("subjectType", type), ("subjectKey", subject),
            .. attributes.Select(a => ("attributes." + a.Key, (object?)a.Value))]);
        return new EvidenceFactRecord
        {
            NativeKey = nativeKey,
            SourceRevision = digest,
            RevisionMethod = "digest",
            RevisionOrder = order,
            ContentDigest = digest,
            RowLocator = entry.Locator,
            FactKind = FactKinds.CryptographicKey,
            SubjectType = type,
            SubjectKey = subject,
            Attributes = attributes,
            EvidenceState = EvidenceState.Configured,
            Uncertainty = uncertainty,
        };
    }

    /// <summary>Gathers the entries of a file into one row for each key. The three services name their fields differently, so no hint is needed.</summary>
    private sealed partial class KeyList
    {
        private readonly Dictionary<string, Entry> _byId = new(StringComparer.Ordinal);
        /// <summary>Rotation and alias entries name a key by its short ID. They wait until every key is known.</summary>
        private readonly List<(JsonElement Item, bool Alias)> _later = [];
        private int _seen;
        public List<Entry> Rows { get; } = [];

        public void Add(JsonElement value, int max)
        {
            if (value.ValueKind == JsonValueKind.Array) { foreach (var item in value.EnumerateArray()) Add(item, max); return; }
            if (_seen++ > max) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The file contains more entries than permitted.");
            if (value.ValueKind != JsonValueKind.Object) throw NotAList();
            if (value.TryGetProperty("Keys", out var keys) && keys.ValueKind == JsonValueKind.Array) { foreach (var key in keys.EnumerateArray()) Aws(key); return; }
            if (value.TryGetProperty("Aliases", out var aliases) && aliases.ValueKind == JsonValueKind.Array) { _later.AddRange(aliases.EnumerateArray().Select(a => (a.Clone(), true))); return; }
            if (value.TryGetProperty("KeyMetadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object) { Aws(metadata); return; }
            if (value.TryGetProperty("KeyRotationEnabled", out _)) { _later.Add((value.Clone(), false)); return; }
            if (Text(value, "name") is { } name && GoogleName().IsMatch(name)) { Google(value, name); return; }
            if ((Text(value, "kid") ?? Text(Object(value, "key"), "kid")) is { } kid) { Azure(value, kid); return; }
            throw NotAList();
        }

        private static AdapterDocumentException NotAList() => new(ErrorCodes.MalformedDocument, "The file is not a key list of AWS KMS, Azure Key Vault or Google Cloud KMS. Use the commands shown with the connection.");

        [GeneratedRegex(@"^projects/[^/]+/locations/[^/]+/keyRings/[^/]+/cryptoKeys/[^/]+$")]
        private static partial Regex GoogleName();
        [GeneratedRegex(@"^(https://[^/]+/keys/([^/]+))(?:/[^/]*)?$")]
        private static partial Regex AzureId();

        private Entry Row(string provider, string id)
        {
            var key = provider + " " + id;
            if (!_byId.TryGetValue(key, out var entry)) Rows.Add(_byId[key] = entry = new Entry(provider, id, $"key:{Rows.Count + 1}"));
            return entry;
        }

        private static void Set(Entry entry, string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) entry.Attributes[name] = value.Trim();
        }

        // list-keys gives KeyId and KeyArn; describe-key gives KeyId, Arn and the rest.
        private void Aws(JsonElement item)
        {
            var entry = Row(KeySpecs.Aws, Text(item, "Arn") ?? Text(item, "KeyArn") ?? Text(item, "KeyId") ?? throw NotAList());
            if (!entry.Attributes.ContainsKey("keyName")) Set(entry, "keyName", Text(item, "KeyId"));
            Set(entry, "keySpec", Text(item, "KeySpec") ?? Text(item, "CustomerMasterKeySpec"));
            Set(entry, "usage", Text(item, "KeyUsage"));
            Set(entry, "state", Text(item, "KeyState"));
            Set(entry, "createdAt", Time(entry, item, "CreationDate"));
            var origin = Text(item, "Origin");
            Set(entry, "protection", origin);
            // The other origins do not say here whether an HSM holds the key.
            if (origin == "AWS_CLOUDHSM") Set(entry, "inHsm", "true");
        }

        // key list gives kid, name, attributes and tags; key show adds the type under "key".
        private void Azure(JsonElement item, string kid)
        {
            var id = AzureId().Match(kid);
            if (!id.Success) throw NotAList();
            var entry = Row(KeySpecs.Azure, id.Groups[1].Value);
            Set(entry, "keyName", id.Groups[2].Value);
            var attributes = item.TryGetProperty("attributes", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
            if (item.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.Object && Text(key, "kty") is { } type)
            {
                var size = Text(key, "crv") ?? Text(attributes, "keySize") ?? Bits(Text(key, "n"));
                Set(entry, "keySpec", size is null ? type : $"{type} {size}");
                if (type is "RSA-HSM" or "EC-HSM" or "oct-HSM") Set(entry, "inHsm", "true");
                else if (type is "RSA" or "EC") Set(entry, "inHsm", "false");
                foreach (var name in new[] { "key_ops", "keyOps" })
                    if (key.TryGetProperty(name, out var operations) && operations.ValueKind == JsonValueKind.Array)
                        Set(entry, "usage", string.Join(", ", operations.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.String).Select(o => o.GetString()!.Trim())));
            }
            if (attributes.ValueKind == JsonValueKind.Object)
            {
                if (attributes.TryGetProperty("enabled", out var enabled) && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False) Set(entry, "state", enabled.GetBoolean() ? "Enabled" : "Disabled");
                Set(entry, "createdAt", Time(entry, attributes, "created"));
                if (Text(attributes, "hsmPlatform") is { } platform) Set(entry, "protection", "HSM platform " + platform);
            }
            entry.System = Tag(item, "tags") ?? entry.System;
        }

        /// <summary>The size of an RSA key from the length of its public modulus. The modulus itself goes no further.</summary>
        private static string? Bits(string? modulus) => modulus?.TrimEnd('=').Length * 6 / 8 * 8 is { } bits and > 0 ? bits.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

        private void Google(JsonElement item, string name)
        {
            var entry = Row(KeySpecs.Google, name);
            Set(entry, "keyName", name[(name.LastIndexOf('/') + 1)..]);
            var (primary, template) = (Object(item, "primary"), Object(item, "versionTemplate"));
            var usage = Text(item, "purpose");
            Set(entry, "usage", usage);
            // The version in use comes first; the template says what the next one will be. Without either, Google's page names the default.
            Set(entry, "keySpec", Text(primary, "algorithm") ?? Text(template, "algorithm") ?? (usage == "ENCRYPT_DECRYPT" ? "GOOGLE_SYMMETRIC_ENCRYPTION" : null));
            Set(entry, "state", Text(primary, "state"));
            Set(entry, "createdAt", Time(entry, item, "createTime"));
            Set(entry, "rotation", Text(item, "rotationPeriod") is { } period ? Days(period) : "off");
            Set(entry, "nextRotationAt", Time(entry, item, "nextRotationTime"));
            var level = Text(primary, "protectionLevel") ?? Text(template, "protectionLevel");
            Set(entry, "protection", level);
            Set(entry, "inHsm", level switch { "HSM" or "HSM_SINGLE_TENANT" => "true", "SOFTWARE" => "false", _ => null });
            entry.System = Tag(item, "labels") ?? entry.System;
        }

        /// <summary>"7776000s" as days, or "on" when it is no whole number of days.</summary>
        private static string Days(string period) => long.TryParse(period.TrimEnd('s'), out var seconds) && seconds > 0 && seconds % 86400 == 0 ? (seconds / 86400).ToString(System.Globalization.CultureInfo.InvariantCulture) : "on";

        public void Complete()
        {
            var byArn = Rows.Where(r => r.Provider == KeySpecs.Aws).ToLookup(r => r.Id, StringComparer.Ordinal);
            var byShortId = Rows.Where(r => r.Provider == KeySpecs.Aws && r.Id.Contains(":key/", StringComparison.Ordinal)).ToLookup(r => r.Id[(r.Id.IndexOf(":key/", StringComparison.Ordinal) + 5)..], StringComparer.Ordinal);
            foreach (var (item, alias) in _later)
            {
                var id = Text(item, alias ? "TargetKeyId" : "KeyId");
                // An alias that points to no key is one AWS keeps for itself.
                if (alias && id is null) continue;
                // A key with a copy in another region has the same short ID there. The ARN of an alias says which one it means.
                var region = alias && Text(item, "AliasArn") is { } arn && arn.LastIndexOf(":alias/", StringComparison.Ordinal) is > 0 and var end ? arn[..(end + 1)] : "";
                var matches = byArn[id ?? ""].Concat(byShortId[id ?? ""].Where(r => r.Id.StartsWith(region, StringComparison.Ordinal))).ToList();
                if (matches.Count != 1)
                {
                    if (alias) continue;
                    Rows.Add(new Entry(KeySpecs.Aws, id ?? "", $"key:{Rows.Count + 1}")
                    { Problem = new RowRejectedException(ErrorCodes.InvalidValue, matches.Count == 0 ? "A rotation entry is about a key that the file does not list." : "A rotation entry fits more than one key of the file. Put each region in a file of its own.", "KeyId") });
                    continue;
                }
                var entry = matches[0];
                if (alias) { if (entry.Attributes.GetValueOrDefault("keyName")?.StartsWith("alias/", StringComparison.Ordinal) != true) Set(entry, "keyName", Text(item, "AliasName")); continue; }
                Set(entry, "rotation", item.GetProperty("KeyRotationEnabled").ValueKind switch { JsonValueKind.True => Text(item, "RotationPeriodInDays") ?? "on", JsonValueKind.False => "off", _ => null });
                Set(entry, "nextRotationAt", Time(entry, item, "NextRotationDate"));
            }
        }

        private static JsonElement Object(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : default;

        private static string? Tag(JsonElement item, string name) => Object(item, name) is { ValueKind: JsonValueKind.Object } tags && Text(tags, SystemTag) is { } system ? system.Trim() : null;

        private static string? Text(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value)
            ? value.ValueKind switch { JsonValueKind.String when !string.IsNullOrWhiteSpace(value.GetString()) => value.GetString(), JsonValueKind.Number => value.GetRawText(), _ => null } : null;

        /// <summary>A time in UTC to the second. Google writes up to nine digits after the second.</summary>
        private static string? Time(Entry entry, JsonElement item, string name)
        {
            if (Text(item, name) is not { } text) return null;
            // "wire" is a setting of the AWS command line, and the default of its version 1: seconds with a fraction.
            if (decimal.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var unix) && unix is > 0 and < 253402300800) return Shown(DateTimeOffset.FromUnixTimeSeconds((long)unix));
            if (SourceTime.TryParseIso(Fraction().Replace(text, ""), out var time, out _)) return Shown(time);
            entry.Problem ??= RowRejectedException.Invalid(name, "is not a time with a zone");
            return null;
            static string Shown(DateTimeOffset time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        [GeneratedRegex(@"\.\d+(?=Z|[+-]\d\d:\d\d$)")]
        private static partial Regex Fraction();
    }
}
