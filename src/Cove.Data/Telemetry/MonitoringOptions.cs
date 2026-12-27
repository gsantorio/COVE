namespace Cove.Data.Telemetry;

/// <summary>Bound from "Cove:Monitoring".</summary>
public sealed class MonitoringOptions
{
    public const string Section = "Cove:Monitoring";

    public bool Enabled { get; set; } = true;
    /// <summary>Port of the monitoring listener. It is never the port that serves the console and the API. 0 lets the system choose.</summary>
    public int Port { get; set; } = 9090;
    /// <summary>How long gauges that need a query are reused before the next scrape measures again.</summary>
    public int SampleSeconds { get; set; } = 30;
    /// <summary>Certificates to watch: a short name and the path of its PEM file. Mount the certificate only, never the key.</summary>
    public Dictionary<string, string> Certificates { get; set; } = [];

    public IEnumerable<string> Validate()
    {
        if (Port is < 0 or > 65535) yield return "Cove:Monitoring:Port is out of range.";
        if (SampleSeconds is < 1 or > 3600) yield return "Cove:Monitoring:SampleSeconds is between 1 and 3600.";
        if (Certificates.Count > CoveMetrics.MaxCertificates) yield return $"Cove:Monitoring:Certificates holds at most {CoveMetrics.MaxCertificates} entries.";
    }
}
