using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Parsing;

/// <summary>Row numbering, resume, record limits and end-of-document checks shared by the file adapters.</summary>
public sealed class DocumentRun(FileManifest manifest, AdapterLimits limits, long? resumeAfterOffset)
{
    /// <summary>Rows seen so far, including rows skipped by a resume.</summary>
    public long Count { get; private set; }

    /// <summary>Assigns the next offset. Returns false when a resumed run has already accounted for the row.</summary>
    public bool Begin(out long offset)
    {
        offset = Count++;
        if (Count > limits.MaxRecords)
            throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The file contains more rows than permitted.");
        return resumeAfterOffset is not { } last || offset > last;
    }

    /// <summary>Checks the manifest once the whole document has been read.</summary>
    public void Complete(BoundedByteSource source)
    {
        if (manifest.ExpectedRecords is { } expected && Count < expected)
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer,
                "The file contains fewer rows than its manifest states. The transfer was interrupted.");
        source.VerifyDigest();
    }

    /// <summary>Runs a row mapping and turns a refusal into a safe rejection.</summary>
    public static AdapterRow Map(long offset, string locator, Func<NormalizedRecord> map)
    {
        try
        {
            return AdapterRow.Accept(offset, map());
        }
        catch (RowRejectedException refused)
        {
            return AdapterRow.Reject(offset, locator, refused.Code, refused.Message, refused.Field);
        }
        catch (InvalidOperationException)
        {
            // Raised by System.Text.Json for property names that are not valid Unicode.
            return AdapterRow.Reject(offset, locator, ErrorCodes.MalformedRow, "The row contains text that is not valid Unicode.");
        }
    }
}

/// <summary>Validates the small, non-secret configuration objects used by file adapters.</summary>
public static class ConfigCheck
{
    public static IReadOnlyList<ConfigIssue> Object(JsonElement? config, IReadOnlyList<string> allowed,
        Func<string, JsonElement, ConfigIssue?> check)
    {
        if (config is not { } root || root.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return [];
        if (root.ValueKind != JsonValueKind.Object)
            return [new ConfigIssue("$", ErrorCodes.InvalidValue, "Configuration must be a JSON object.")];
        var issues = new List<ConfigIssue>();
        foreach (var property in root.EnumerateObject())
        {
            // An unknown name may be a secret pasted into the wrong place, so it is not repeated.
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                issues.Add(new ConfigIssue("$", ErrorCodes.InvalidValue, "Configuration contains an unsupported setting."));
            else if (check(property.Name, property.Value) is { } issue)
                issues.Add(issue);
        }
        return issues;
    }
}
