using System.Text.Json;

namespace Cove.Data.Queries;

// Response shapes of contracts/openapi/cove-v1.yaml. Serialized with web (camelCase) defaults; nulls are written.

public sealed record SiteRef(string Code, string Name);
public sealed record Rate(int Numerator, int Denominator, [property: System.Text.Json.Serialization.JsonPropertyName("rate")] double? Value)
{
    /// <summary>A rate with no denominator is null and displays as N/A.</summary>
    public static Rate Of(int numerator, int denominator) => new(numerator, denominator, denominator == 0 ? null : Math.Round((double)numerator / denominator, 6));
}
public sealed record WindowDto(DateTimeOffset? From, DateTimeOffset? To, DateTimeOffset AsOf, string Timezone = "UTC");
public sealed record KeySelectionCounts(int Hybrid, int PostQuantum, int Classical, int Unknown, int Total, Rate PqRate);
public sealed record ConfirmedCounts(int Hybrid, int PostQuantum, int Classical, int Unknown, int Total, Rate PqRate, int Unconfirmed, int Failed);
public sealed record OwnerDto(string Name, string? Reference, string? SupportGroup, DateTimeOffset? EffectiveFrom);
public sealed record ImportCountsDto(int Total, int Accepted, int Rejected, int Duplicate, int Unresolved);
public sealed record SourceStatusDto(string Code, string Name, string AdapterKind, string AdapterVersion, string Status, string Verification,
    DateTimeOffset? LastSuccessfulRunAt, DateTimeOffset? LastAttemptAt, string? LastFailure, int? FreshnessLimitMinutes, ImportCountsDto? LastRunCounts);
public sealed record FreshnessDto(DateTimeOffset? LatestObservationAt, DateTimeOffset? LatestIngestAt, IReadOnlyList<SourceStatusDto> Sources);
public sealed record ServiceSummaryDto(Guid Id, string Name, OwnerDto? Owner, string? BusinessImpact, string? Environment, int SegmentCount, int UnobservedSegments,
    KeySelectionCounts KeySelection, DateTimeOffset? LastObservedAt, IReadOnlyList<string> Reasons);
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);
public sealed record SegmentTargetDto(Guid AssetId, string AssetName, string? AssetClass, string? Hostname, int Port, string Transport, string? Protocol);
public sealed record SegmentInitiatorDto(string Kind, string Label, Guid? AssetId);
public sealed record AuthenticationDto(string Status, string Reason, int Observed);
public sealed record SegmentDto(Guid Id, int Sequence, string Name, SegmentInitiatorDto Initiator, SegmentTargetDto Target, string Status,
    KeySelectionCounts KeyEstablishment, ConfirmedCounts Confirmed, AuthenticationDto Authentication);
public sealed record ClientReleaseDto(string Key, string? Product, string? Release, int Flows, int Hybrid, int PostQuantum, int Classical, int Unknown);
public sealed record EvidenceGapDto(string Code, string Message, Guid? SegmentId);
public sealed record SystemRefDto(Guid Id, string Name);
public sealed record ServiceDetailDto(Guid Id, string Name, SystemRefDto? System, OwnerDto? Owner, string? BusinessImpact, string? Environment, string? Lifecycle,
    WindowDto Window, FreshnessDto Freshness, IReadOnlyList<SegmentDto> Segments, IReadOnlyList<ClientReleaseDto> ClientReleases,
    IReadOnlyList<EvidenceGapDto> EvidenceGaps, KeySelectionCounts KeySelection, ConfirmedCounts Confirmed, bool Discovered = false, Guid? DiscoveredAssetId = null)
{
    /// <summary>The caller's role may not see machines, so their names were emptied. Empty then means hidden, not unknown.</summary>
    public bool DetailHidden { get; init; }

    /// <summary>
    /// For a reader who may see totals and addresses, but no machine. The address that clients connect to is on the Systems page of every
    /// role. The one that a machine connects to is not, and is mostly the name of another machine.
    /// </summary>
    public ServiceDetailDto WithoutMachines() => this with
    {
        DetailHidden = true,
        Segments = [.. Segments.Select(s => s with
        {
            Initiator = s.Initiator.Kind == "asset" ? s.Initiator with { Label = "" } : s.Initiator,
            Target = s.Target with { AssetName = "", Hostname = s.Initiator.Kind == "asset" ? null : s.Target.Hostname },
        })],
    };
}
public sealed record GraphNodeDto(string Id, string Kind, string Label, string? AssetClass);
public sealed record GraphEdgeDto(string Id, string From, string To, string Label, int? Port, string? Protocol, string Status, int Flows);
public sealed record DependencyGraphDto(Guid ServiceId, IReadOnlyList<GraphNodeDto> Nodes, IReadOnlyList<GraphEdgeDto> Edges)
{
    /// <summary>For a reader who may not see machines: the shape of the path, with the name of client groups only.</summary>
    public DependencyGraphDto WithoutMachines() => this with { Nodes = [.. Nodes.Select(n => n.Kind == "clientGroup" ? n : n with { Label = "" })] };
}
public sealed record ObsClientDto(Guid? AssetId, string? Name, string Computer, string? Process, string? Release, string? ClientGroup, string? Address);
public sealed record ObsServerDto(string? Name, string? Address, int? Port);
public sealed record SourceRefDto(string Code, string Name);
public record ObservationSummaryDto
{
    public Guid Id { get; init; }
    public DateTimeOffset? ObservedAt { get; init; }
    public DateTimeOffset IngestedAt { get; init; }
    public required ObsClientDto Client { get; init; }
    public required ObsServerDto Server { get; init; }
    public string? Transport { get; init; }
    public string? Protocol { get; init; }
    public string? Version { get; init; }
    public string? SelectedGroup { get; init; }
    public required string Classification { get; init; }
    /// <summary>One of <see cref="Cove.Domain.Vocabulary.Protection"/>.</summary>
    public required string Protection { get; init; }
    /// <summary>"inbound" when the sensor saw the server side: the connection came in to the reporting computer.</summary>
    public required string Direction { get; init; }
    public required string HandshakeCompletion { get; init; }
    public required string PeerVerification { get; init; }
    public IReadOnlyList<string> CaptureQuality { get; init; } = [];
    public required SourceRefDto Source { get; init; }
    public required string MatchStatus { get; init; }
    public Guid? ServiceId { get; init; }
    public Guid? SegmentId { get; init; }
    public int RevisionCount { get; init; }
    public Guid EvidenceId { get; init; }
}
/// <summary>Connections that share a destination or a program, counted once.</summary>
public sealed record TrafficGroupDto(string Name, Guid? ServiceId, string? SystemName, bool Outside, int Connections, int QuantumSafe, int NotQuantumSafe, int Unreadable, int NotEncrypted);
/// <summary>Outgoing connections of one kind of destination, by protection.</summary>
public sealed record TrafficCountsDto(int QuantumSafe, int NotQuantumSafe, int Unreadable, int NotEncrypted, int None);
/// <summary>Outgoing connections of one UTC day whose key exchange could be read.</summary>
public sealed record TrafficDayDto(DateOnly Day, int QuantumSafe, int NotQuantumSafe);
public sealed record TrafficGroupsDto(TrafficCountsDto Own, TrafficCountsDto Outside, TrafficCountsDto Unmatched, int Inbound, IReadOnlyList<TrafficGroupDto> Destinations, int MoreDestinations, IReadOnlyList<TrafficGroupDto> Programs, int MorePrograms,
    IReadOnlyList<TrafficDayDto> ByDay)
{
    /// <summary>For a reader who may see totals only: how much each system of the site was used. No program, no outside service and no name that matched nothing.</summary>
    public TrafficGroupsDto OwnSystems() => this with { Destinations = [.. Destinations.Where(d => d.SystemName is not null && !d.Outside)], MoreDestinations = 0, Programs = [], MorePrograms = 0 };
}

public sealed record ObservationPageDto(IReadOnlyList<ObservationSummaryDto> Items, int Total, string? NextCursor);
public sealed record FactDto(string Function, string? Value, string? RawId, string Classification, string? Family, IReadOnlyList<string> Components,
    string EvidenceState, string Method, string Role, string? Reason, string? RegistryVersion,
    string Standing, string? Weakness, string? WeaknessReason);
public sealed record RevisionDto(Guid EvidenceId, string SourceRevision, DateTimeOffset? ObservedAt, DateTimeOffset IngestedAt, IReadOnlyList<string> ChangedFields);
public sealed record MatchedDto(string? AssetName, string? Endpoint, string? SegmentName, string? ServiceName, IReadOnlyList<string> Reasons);
/// <summary>A record of the same connection event from another source.</summary>
public sealed record OtherReportDto(Guid Id, string Source);
public sealed record ObservationDetailDto : ObservationSummaryDto
{
    public DateTimeOffset? FirstSeen { get; init; }
    public DateTimeOffset? LastSeen { get; init; }
    public IReadOnlyList<FactDto> Facts { get; init; } = [];
    public IReadOnlyList<RevisionDto> Revisions { get; init; } = [];
    public required MatchedDto Matched { get; init; }
    public IReadOnlyList<string> Uncertainty { get; init; } = [];
    /// <summary>Other sources that reported the same event. It is counted once.</summary>
    public IReadOnlyList<OtherReportDto> AlsoReportedBy { get; init; } = [];
    /// <summary>counted, countedElsewhere (another source's record of this event is the one that counts) or connectionRemoved.</summary>
    public string Counting { get; init; } = "counted";
}
public sealed record EvidenceSourceDto(string Code, string Name, string AdapterKind, string AdapterVersion, string? SchemaVersion);
public sealed record EvidenceImportDto(string Id, DateTimeOffset ReceivedAt);
public sealed record EvidenceDto(Guid Id, string RecordKind, string NativeKey, string SourceRevision, string RevisionMethod, EvidenceSourceDto Source, EvidenceImportDto Import,
    DateTimeOffset? ObservedAt, DateTimeOffset IngestedAt, string ContentDigest, string RowLocator, string Retained, JsonElement Extract);
public sealed record RetryDto(bool Safe, IReadOnlyList<string> Options);
public sealed record FailureDto(string Code, string Message);
public sealed record ImportRunDto(string Id, string Status, string Mode, SourceRefDto Source, string AdapterKind, string AdapterVersion, string? SchemaVersion, string? ContentDigest,
    ImportCountsDto Counts, long? LastSafeOffset, int RemainingPartitions, RetryDto Retry, FailureDto? Failure, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt, string StatusUrl)
{
    /// <summary>For a check only: the first records it would add. Given to the person who sent the file, and to those who may read details.</summary>
    public IReadOnlyList<ImportSampleDto>? Sample { get; init; }
    /// <summary>Servers this scanner import tested that match nothing in inventory. Null for a list of imports and for other kinds.</summary>
    public ScannedOutsideDto? NotInInventory { get; init; }
}
public sealed record ImportSampleDto(string Kind, string Name);
public sealed record RowDiagnosticDto(string RowLocator, string Outcome, string Code, string Message, string? Field);
public sealed record ReadinessDto(WindowDto Window, FreshnessDto Freshness, KeySelectionCounts ObservedPqKeySelection, ConfirmedCounts ConfirmedPqKeyEstablishment,
    IReadOnlyList<ServiceSummaryDto> ServicesNeedingAction, int UnresolvedObservations);

public sealed record QueryWindow(DateTimeOffset? From, DateTimeOffset? To, DateTimeOffset AsOf);
public sealed record ObservationFilter(Guid? ServiceId, Guid? SegmentId, string? Classification, string? Completion, string? ClientRelease, string? Process, string? SelectedGroup, string? MatchStatus, string? Protection = null, string? Direction = null);
/// <summary>Keyset position decoded from an opaque cursor: last row's sort time (ticks) and ID.</summary>
public sealed record Keyset(long Ticks, Guid Id);
