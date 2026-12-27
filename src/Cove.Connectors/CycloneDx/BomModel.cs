using Cove.Domain.Normalized;

namespace Cove.Connectors.CycloneDx;

/// <summary>One BOM as COVE holds it. Records keep document order.</summary>
public sealed record BomModel(BomDocumentRecord Document, IReadOnlyList<BomComponentRecord> Components, IReadOnlyList<BomDependencyRecord> Dependencies)
{
    /// <summary>Collects the accepted records of a single document.</summary>
    public static BomModel From(IEnumerable<NormalizedRecord> records)
    {
        var all = records.ToList();
        return new BomModel(all.OfType<BomDocumentRecord>().Single(), [.. all.OfType<BomComponentRecord>()], [.. all.OfType<BomDependencyRecord>()]);
    }
}

public static class BomGraph
{
    /// <summary>
    /// True when the dependsOn edges contain a cycle, including a component that depends on itself. Iterative, and every
    /// node is visited once, so neither a cycle nor a very long chain can hang it or exhaust the stack.
    /// </summary>
    public static bool HasCycle(IEnumerable<BomDependencyRecord> dependencies)
    {
        var edges = dependencies.ToDictionary(d => d.Ref, d => d.DependsOn, StringComparer.Ordinal);
        var finished = new Dictionary<string, bool>(StringComparer.Ordinal);
        var path = new Stack<(string Ref, int Next)>();
        foreach (var start in edges.Keys)
        {
            if (!finished.TryAdd(start, false)) continue;
            path.Push((start, 0));
            while (path.TryPop(out var step))
            {
                var targets = edges.GetValueOrDefault(step.Ref) ?? [];
                if (step.Next == targets.Count)
                {
                    finished[step.Ref] = true;
                    continue;
                }
                path.Push((step.Ref, step.Next + 1));
                var target = targets[step.Next];
                if (finished.TryAdd(target, false)) path.Push((target, 0));
                else if (!finished[target]) return true;
            }
        }
        return false;
    }
}
