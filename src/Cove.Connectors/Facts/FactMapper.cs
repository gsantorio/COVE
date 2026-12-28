using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CycloneDx;
using Cove.Connectors.Parsing;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Facts;

/// <summary>Validates one fact and maps it. JSON facts and CSV rows both arrive here as the same JSON object.</summary>
internal sealed partial class FactMapper(string sourceId, DateTimeOffset generatedAt, AdapterLimits limits)
{
    // The bounds of the EvidenceFacts columns, so that a value is refused here and never cut or failed on later.
    private const int MaxId = 128, MaxSubject = 300, MaxProduct = 200, MaxRelease = 100, MaxReference = 300, MaxAttribute = 2000;
    private const int MaxDigits = 9;

    private static readonly HashSet<string> AnyAttribute = FactKinds.Attributes.Values.SelectMany(a => a).ToHashSet(StringComparer.Ordinal);

    private readonly Dictionary<string, string> _seen = new(StringComparer.Ordinal);

    /// <summary>The key of a tunnel under any of its usual names. The two columns that say whether one is used are in the contract.</summary>
    [GeneratedRegex("psk|ppk|pre-?[ _]?shared|shared[ _-]?key|ike[ _-]?key", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TunnelKey();

    public static bool NamesSecret(string name) =>
        !AnyAttribute.Contains(name) && TunnelKey().IsMatch(name) || FactKinds.LooksSecret(name) || FactKinds.LooksSecret(name.ToLowerInvariant()) || SensitiveText.NamesSecret(name);

    public static AdapterDocumentException SecretField(string where) =>
        new(ErrorCodes.ProhibitedContent, $"{where} has a field that is named like a secret. The whole file is refused. Remove the field and its values.");

    public NormalizedRecord Map(JsonElement item, string locator)
    {
        RefuseUnknownFields(item, locator);
        var row = new FieldReader(item, limits);
        var kind = Text(item, row, "kind", 40) ?? throw RowRejectedException.Missing("kind");
        if (!FactTemplates.Rules.TryGetValue(kind, out var rule)) throw RowRejectedException.Invalid("kind", "is not a known fact kind");

        var product = Text(item, row, "product", MaxProduct);
        var release = Text(item, row, "release", MaxRelease);
        var attributes = Attributes(item, row, kind);
        foreach (var name in rule.Required)
            if ((name is "product" ? product : name is "release" ? release : attributes.GetValueOrDefault(name)) is null)
                throw RowRejectedException.Missing(PathOf(name));
        if (kind == FactKinds.Designation && attributes.Count == 0)
            throw new RowRejectedException(ErrorCodes.MissingField, "The designation states nothing. Fill in at least one attribute.", "attributes");
        if (kind == FactKinds.VpnTunnel && attributes.GetValueOrDefault("authentication") == IkeAuthentication.PresharedKey && attributes.GetValueOrDefault("usesPresharedKey") == "no")
            throw RowRejectedException.Invalid("attributes.usesPresharedKey", "contradicts the authentication, which is by preshared key");

        var subjectType = OneOf(Text(item, row, "subjectType", 20) ?? throw RowRejectedException.Missing("subjectType"), "subjectType", rule.Subjects);
        var subjectKey = Text(item, row, "subjectKey", MaxSubject) ?? throw RowRejectedException.Missing("subjectKey");
        if (subjectType == FactSubjects.Product && product != subjectKey)
            throw product is null ? RowRejectedException.Missing("product") : RowRejectedException.Invalid("product", "differs from 'subjectKey', which names the product");

        var validFrom = Date(Text(item, row, "validFrom"), "validFrom");
        var validTo = Date(Text(item, row, "validTo"), "validTo");
        if (validTo < validFrom) throw RowRejectedException.Invalid("validTo", "is earlier than 'validFrom'");

        var record = new EvidenceFactRecord
        {
            NativeKey = NativeKey(Text(item, row, "id", MaxId), kind, rule, subjectType, subjectKey, product, release, attributes),
            SourceRevision = "",
            RevisionMethod = "digest",
            ObservedAt = generatedAt,
            ContentDigest = "",
            RowLocator = locator,
            FactKind = kind,
            SubjectType = subjectType,
            SubjectKey = subjectKey,
            Product = product,
            Release = release,
            Attributes = attributes,
            ValidFrom = validFrom,
            ValidTo = validTo,
            Reference = Text(item, row, "reference", MaxReference),
            EvidenceState = State(Text(item, row, "evidenceState"), kind, attributes, row.Uncertainty),
        };
        foreach (var name in rule.Expected)
            if (name == "release" ? release is null : !attributes.ContainsKey(name) && !(name == "protectUntil" && attributes.ContainsKey("protectYears")))
                row.Uncertainty.Add($"{name}: not stated");

        var digest = Canonical.Digest(
        [
            ("kind", RecordKinds.EvidenceFact), ("nativeKey", record.NativeKey), ("factKind", kind), ("subjectType", subjectType), ("subjectKey", subjectKey),
            ("product", product), ("release", release), ("validFrom", validFrom), ("validTo", validTo), ("reference", record.Reference),
            ("evidenceState", record.EvidenceState), .. attributes.Select(a => ("attributes." + a.Key, (object?)a.Value)),
        ]);
        // One file cannot say which of two different statements is the later one, so the second is never dropped silently.
        if (!_seen.TryAdd(record.NativeKey, digest) && _seen[record.NativeKey] != digest)
            throw new RowRejectedException(ErrorCodes.AmbiguousRevision,
                "An earlier row of this file identifies the same fact with different content. Correct one of them, or give each its own 'id'.", "id");
        return record with { SourceRevision = digest, ContentDigest = digest, Uncertainty = row.Uncertainty };
    }

    /// <summary>
    /// Refuses the whole file for a field outside the contract. Secret-like names are looked for first and at any depth, so that
    /// a file is never reported as merely malformed when it carries a secret. The name is the sender's text and is not repeated.
    /// </summary>
    private static void RefuseUnknownFields(JsonElement item, string locator)
    {
        if (item.ValueKind != JsonValueKind.Object) return;
        if (AnyName(item, NamesSecret)) throw SecretField($"The fact at {locator}");
        var unknown = item.EnumerateObject().Any(p => p.Name != "attributes" && !FactTemplates.FixedColumns.Contains(p.Name, StringComparer.Ordinal));
        if (!unknown && item.TryGetProperty("attributes", out var attributes) && attributes.ValueKind == JsonValueKind.Object)
        {
            var kind = item.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString()!.Trim() : null;
            var allowed = FactKinds.IsKnown(kind) ? FactKinds.Attributes[kind!] : (IReadOnlyCollection<string>)AnyAttribute;
            unknown = attributes.EnumerateObject().Any(a => !allowed.Contains(a.Name, StringComparer.Ordinal));
        }
        if (unknown)
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, $"The fact at {locator} has a field that its kind does not define. The whole file is refused.");
    }

    private static bool AnyName(JsonElement value, Func<string, bool> test) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().Any(p => test(p.Name) || AnyName(p.Value, test)),
        JsonValueKind.Array => value.EnumerateArray().Any(v => AnyName(v, test)),
        _ => false,
    };

    private static SortedDictionary<string, string> Attributes(JsonElement item, FieldReader row, string kind)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (row.Object("attributes") is not { } reader) return result;
        var element = item.GetProperty("attributes");
        foreach (var name in FactKinds.Attributes[kind])
        {
            if (Text(element, reader, name, MaxAttribute) is not { } text) continue;
            var path = PathOf(name);
            if (FactTemplates.KeyReferences.Contains(name) && FactTemplates.LooksLikeKeyMaterial(text))
                throw new RowRejectedException(ErrorCodes.ProhibitedContent, $"Field '{path}' looks like key material. Give a name, label, slot or key ID, never the key.", path);
            if (FactTemplates.Vocabularies.TryGetValue(name, out var words)) OneOf(text, path, words);
            else if (FactTemplates.Dates.Contains(name)) Date(text, path);
            else if (FactTemplates.Booleans.Contains(name) && text is not ("true" or "false")) throw RowRejectedException.Invalid(path, "is not true or false");
            else if (FactTemplates.WholeNumbers.Contains(name) && !(text.Length <= MaxDigits && text.All(char.IsAsciiDigit) && (text.Length == 1 || text[0] != '0')))
                throw RowRejectedException.Invalid(path, $"is not a whole number of at most {MaxDigits} digits, without sign or leading zero");
            else if (FactTemplates.Digests.Contains(name) && !(text.Length == 71 && text.StartsWith("sha256:", StringComparison.Ordinal) && text.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0))
                throw RowRejectedException.Invalid(path, "is not 'sha256:' followed by 64 lower-case hexadecimal digits");
            result.Add(name, text);
        }
        return result;
    }

    private static string State(string? stated, string kind, SortedDictionary<string, string> attributes, List<string> uncertainty)
    {
        if (stated is null)
        {
            uncertainty.Add("evidenceState: not stated, recorded as " + FactTemplates.DefaultState(kind));
            return FactTemplates.DefaultState(kind);
        }
        if (!EvidenceState.IsKnown(stated)) throw RowRejectedException.Invalid("evidenceState", "is not a known evidence state");
        var permitted = FactTemplates.PermittedStates(kind);
        if (!permitted.Contains(stated, StringComparer.Ordinal))
            throw new RowRejectedException(ErrorCodes.EvidenceStateNotPermitted, $"A template cannot give this kind of fact that evidence state. Permitted: {string.Join(", ", permitted)}.", "evidenceState");
        if (stated == EvidenceState.Tested && !(attributes.ContainsKey("outcome") && attributes.ContainsKey("testedAt")))
            throw new RowRejectedException(ErrorCodes.EvidenceStateNotPermitted, "A pilot result is tested only when it states both 'outcome' and 'testedAt'.", "evidenceState");
        return stated;
    }

    private string NativeKey(string? id, string kind, FactRule rule, string subjectType, string subjectKey, string? product, string? release,
        SortedDictionary<string, string> attributes)
    {
        if (id is not null) return $"{sourceId}/facts/{kind}/id/{id}";
        // Hashed, because the parts are free text of any length and could contain the separator.
        var key = Canonical.Digest([("subjectType", subjectType), ("subjectKey", subjectKey), ("product", product), ("release", release),
            .. rule.Discriminator.Select(name => (name, (object?)attributes.GetValueOrDefault(name)))]);
        return $"{sourceId}/facts/{kind}/key/{key}";
    }

    private static string PathOf(string name) => name is "product" or "release" ? name : "attributes." + name;

    /// <summary>Absent, null and blank all mean "not stated". Text that looks like a secret is refused before anything else is said about it.</summary>
    private static string? Text(JsonElement element, FieldReader reader, string name, int maxLength = 512)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.String)
        {
            var raw = value.GetString()!;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (SensitiveText.IsSensitive(raw))
                throw new RowRejectedException(ErrorCodes.ProhibitedContent, $"Field '{reader.PathOf(name)}' contains what looks like a secret, or encoded key or certificate material.", reader.PathOf(name));
        }
        return reader.RequiredText(name, maxLength);
    }

    private static string OneOf(string value, string field, IReadOnlyList<string> allowed) =>
        allowed.Contains(value, StringComparer.Ordinal) ? value : throw RowRejectedException.Invalid(field, $"is not one of: {string.Join(", ", allowed)}");

    private static DateOnly? Date(string? text, string field) => text is null ? null
        : DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date
        : throw RowRejectedException.Invalid(field, "is not a calendar date in the form yyyy-MM-dd");
}
