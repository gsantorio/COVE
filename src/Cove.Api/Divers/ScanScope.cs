using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Cove.Api.Endpoints;
using Cove.Domain.Classification;
using Cove.Domain.Entities;

namespace Cove.Api.Divers;

/// <summary>
/// Checks a scan diver's delivery against what that diver may scan, before anything in it is read as evidence: every
/// host is an address inside the diver's range, or a public name that stands on the diver's list. The diver checks
/// the same on its side; this is the check that does not depend on the diver's host being honest.
/// </summary>
public static class ScanScope
{
    public sealed record Outcome(string? Refusal, IReadOnlyList<(string Name, string State)> Names);

    public static Outcome Check(ReadOnlyMemory<byte> document, string range, IReadOnlySet<string> listed)
    {
        static Outcome No(string why) => new(why, []);
        try
        {
            using var json = JsonDocument.Parse(document, new JsonDocumentOptions { MaxDepth = 32 });
            if (json.RootElement.ValueKind != JsonValueKind.Object) return No("The delivery is not a scan document.");
            JsonElement? hosts = null, names = null;
            foreach (var property in json.RootElement.EnumerateObject())
            {
                // A name given twice could be read one way here and another way later, so it is refused.
                if (property.NameEquals("hosts")) { if (hosts is not null) return No("The scan repeats its hosts."); hosts = property.Value; }
                if (property.NameEquals("publicNames")) { if (names is not null) return No("The scan repeats its list of names."); names = property.Value; }
            }
            if (hosts is { ValueKind: JsonValueKind.Array } list)
            {
                foreach (var host in list.EnumerateArray())
                {
                    if (host.ValueKind != JsonValueKind.Object) return No("The scan holds a host that is not an object.");
                    JsonElement? address = null, hostname = null, isPublic = null;
                    foreach (var property in host.EnumerateObject())
                    {
                        if (property.NameEquals("address")) { if (address is not null) return No("A host in the scan states its address twice."); address = property.Value; }
                        if (property.NameEquals("hostname")) { if (hostname is not null) return No("A host in the scan states its name twice."); hostname = property.Value; }
                        if (property.NameEquals("public")) { if (isPublic is not null) return No("A host in the scan states twice whether it is a public name."); isPublic = property.Value; }
                    }
                    if (isPublic is { } flag && flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return No("A host in the scan does not say plainly whether it is a public name.");
                    if (isPublic is { ValueKind: JsonValueKind.True })
                    {
                        var name = hostname is { ValueKind: JsonValueKind.String } h ? PublicName.Normalize(h.GetString()) : "";
                        if (!PublicName.IsValid(name) || !listed.Contains(name))
                            return No($"The scan tested the public name '{Common.Bounded(name, 80)}', which is not on this diver's list. Nothing from this scan was kept.");
                        continue;
                    }
                    if (address is not { ValueKind: JsonValueKind.String } a) return No("A host in the scan has no address.");
                    // Read the way the scan reader reads it. What that reader cannot parse it rejects by itself.
                    if (!IPAddress.TryParse(a.GetString(), out var ip)) continue;
                    if (ip.AddressFamily != AddressFamily.InterNetwork || !DiverEndpoints.Overlaps(range, ip + "/32"))
                        return No($"The scan holds the address {ip}, which is outside this diver's range {range}. Nothing from this scan was kept.");
                }
            }
            var states = new List<(string, string)>();
            if (names is { ValueKind: JsonValueKind.Array } stated)
            {
                foreach (var item in stated.EnumerateArray().Take(PublicName.MaxPerDiver * 2))
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? PublicName.Normalize(n.GetString()) : "";
                    var state = item.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                    if (listed.Contains(name) && PublicNameState.IsKnown(state)) states.Add((name, state!));
                }
            }
            return new(null, states);
        }
        catch (JsonException) { return No("The delivery is not a readable scan document."); }
    }
}
