using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;

namespace Cove.Data.Telemetry;

/// <summary>
/// Collects the COVE meter and writes it in the Prometheus text format 0.0.4. Written on the base class library: the
/// format is small, so it needs no package.
/// </summary>
public sealed class PrometheusExporter : IDisposable
{
    public const string ContentType = "text/plain; version=0.0.4; charset=utf-8";
    /// <summary>Last line of defense against label growth. Series beyond it are not recorded and are counted instead.</summary>
    public const int MaxSeriesPerMetric = 2000;
    private const string DroppedName = "cove_metrics_series_dropped_total";

    private sealed class Series
    {
        public double Value;
        public long Count;
        public long[]? Buckets;
    }

    private sealed class Family(Instrument instrument, string type, double[] bounds)
    {
        public readonly Instrument Instrument = instrument;
        public readonly string Type = type;
        public readonly double[] Bounds = bounds;
        public readonly SortedDictionary<string, Series> Series = new(StringComparer.Ordinal);
    }

    private readonly Lock _gate = new();
    private readonly SortedDictionary<string, Family> _families = new(StringComparer.Ordinal);
    private readonly MeterListener _listener = new();
    private long _dropped;

    public PrometheusExporter(CoveMetrics metrics)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            // By instance: another host in the same process has its own meter of the same name.
            if (!ReferenceEquals(instrument.Meter, metrics.Meter)) return;
            var family = instrument switch
            {
                Histogram<double> h => new Family(h, "histogram", [.. h.Advice?.HistogramBucketBoundaries ?? []]),
                Counter<long> => new Family(instrument, "counter", []),
                ObservableGauge<double> => new Family(instrument, "gauge", []),
                _ => throw new NotSupportedException("This instrument type is not exported: " + instrument.GetType().Name),
            };
            lock (_gate) _families.Add(instrument.Name, family);
            listener.EnableMeasurementEvents(instrument, family);
        };
        _listener.SetMeasurementEventCallback<long>((_, value, tags, state) => Record((Family)state!, value, tags));
        _listener.SetMeasurementEventCallback<double>((_, value, tags, state) => Record((Family)state!, value, tags));
        _listener.Start();
        metrics.StartAtZero();
    }

    private void Record(Family family, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var labels = Labels(tags);
        lock (_gate)
        {
            if (!family.Series.TryGetValue(labels, out var series))
            {
                if (family.Series.Count >= MaxSeriesPerMetric) { _dropped++; return; }
                family.Series[labels] = series = new Series { Buckets = family.Type == "histogram" ? new long[family.Bounds.Length] : null };
            }
            if (family.Type == "gauge") { series.Value = value; return; }
            series.Value += value;
            series.Count++;
            for (var i = 0; i < family.Bounds.Length; i++) if (value <= family.Bounds[i]) series.Buckets![i]++;
        }
    }

    /// <summary>Renders the labels in a fixed order. A label name that is not allowed is left out, so it can never become a series.</summary>
    private static string Labels(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var parts = new List<string>(tags.Length);
        foreach (var (name, value) in tags)
            if (CoveMetrics.AllowedLabels.Contains(name)) parts.Add(name + "=\"" + EscapeLabel(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "") + "\"");
        parts.Sort(StringComparer.Ordinal);
        return string.Join(',', parts);
    }

    public string Write()
    {
        lock (_gate)
        {
            // Gauges are replaced as a whole: a series that was not measured this time disappears.
            foreach (var f in _families.Values) if (f.Type == "gauge") f.Series.Clear();
            _listener.RecordObservableInstruments();
            var sb = new StringBuilder(8192);
            foreach (var (name, f) in _families)
            {
                Header(sb, name, f.Instrument.Description ?? "", f.Type);
                foreach (var (labels, s) in f.Series)
                {
                    if (f.Type != "histogram") { Line(sb, name, labels, s.Value); continue; }
                    for (var i = 0; i < f.Bounds.Length; i++) Line(sb, name + "_bucket", Join(labels, "le=\"" + Number(f.Bounds[i]) + "\""), s.Buckets![i]);
                    Line(sb, name + "_bucket", Join(labels, "le=\"+Inf\""), s.Count);
                    Line(sb, name + "_sum", labels, s.Value);
                    Line(sb, name + "_count", labels, s.Count);
                }
            }
            Header(sb, DroppedName, "Measurements not recorded because a metric reached its series limit.", "counter");
            Line(sb, DroppedName, "", _dropped);
            return sb.ToString();
        }
    }

    private static void Header(StringBuilder sb, string name, string help, string type) =>
        sb.Append("# HELP ").Append(name).Append(' ').Append(help.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)).Append('\n')
          .Append("# TYPE ").Append(name).Append(' ').Append(type).Append('\n');

    private static void Line(StringBuilder sb, string name, string labels, double value)
    {
        sb.Append(name);
        if (labels.Length > 0) sb.Append('{').Append(labels).Append('}');
        sb.Append(' ').Append(Number(value)).Append('\n');
    }

    private static string Join(string a, string b) => a.Length == 0 ? b : a + "," + b;

    private static string Number(double v) => double.IsNaN(v) ? "NaN" : double.IsPositiveInfinity(v) ? "+Inf" : double.IsNegativeInfinity(v) ? "-Inf" : v.ToString("R", CultureInfo.InvariantCulture);

    private static string EscapeLabel(string v) => v.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    public void Dispose() => _listener.Dispose();
}
