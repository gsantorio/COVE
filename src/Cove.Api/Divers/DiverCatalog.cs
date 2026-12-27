namespace Cove.Api.Divers;

/// <summary>
/// One kind of diver COVE can hand out. <see cref="StandIn"/> marks a payload that only replays a recorded synthetic
/// sample: it proves the deploy, enrol and deliver path, observes nothing on the host it runs on, and its sample is
/// checked but never added to the site's evidence.
/// </summary>
public sealed record DiverKind(string Kind, string Name, string Summary, string Brings, string AdapterKind, string ContentType, string Format, string SampleResource, bool StandIn, string Platform = "posix")
{
    /// <summary>How often a working diver of this kind contacts COVE. Null when it reports once and stops.</summary>
    public int? ReportsEveryMinutes => Cove.Domain.Entities.DiverSchedule.EveryMinutes(Kind);

    /// <summary>What the install command does on the host, in plain sentences, for the person about to run it.</summary>
    public IReadOnlyList<string> Installs { get; init; } = [];

    /// <summary>
    /// The start of the version text a diver of this kind sends when it is the one this build ships. A working diver
    /// that states anything else is an older one, and can be updated with a new install command.
    /// </summary>
    public string? Version { get; init; }
}

public static class DiverCatalog
{
    // Declared before Kinds: static fields are set in the order they are written.
    private static readonly string[] StandInInstalls =
    [
        "Runs as the user who runs the command. It installs no service and no schedule.",
        "Needs curl on the host.",
        "Creates one folder, ~/.cove-diver, holding the diver's key, readable only by that user.",
        "Sends one recorded sample to COVE and stops. It does not observe or scan the host or its network.",
        "To remove it: delete the folder. Revoke the diver here so its key stops working.",
    ];

    public static readonly IReadOnlyList<DiverKind> Kinds =
    [
        new("cipherazzi", "Cipherazzi", "Watches connections on a host and reports which key exchange each one selected.", "Observed connections",
            "cipherazzi.publisher-jsonl", "application/x-ndjson", "jsonl", "Cove.Divers.cipherazzi.sample.jsonl", StandIn: true) { Installs = StandInInstalls },
        new(CipherazziWindows, "Cipherazzi on Windows", "Sends the connections Cipherazzi observes on a Windows computer.", "Observed connections",
            "cipherazzi.publisher-jsonl", "application/x-ndjson", "jsonl", "", StandIn: false, Platform: "windows")
        {
            Installs =
            [
                "Needs Cipherazzi already installed on the computer, with its publisher writing to the Windows event log. It does not install or change Cipherazzi.",
                "Creates one folder, %ProgramData%\\CoveDiver, holding a small script and the diver's key. The folder is given to Administrators, and only SYSTEM and Administrators can read or change it.",
                "Adds one scheduled task, running as SYSTEM every 15 minutes, also on battery. It reads Cipherazzi's own events from the Application log and sends the new ones.",
                "Does not capture traffic, read other events or files, or open a port. It only makes outgoing calls to COVE.",
                "To remove it, in an elevated PowerShell: schtasks /Delete /TN \"COVE diver <its code>\" /F, then delete the folder %ProgramData%\\CoveDiver\\<its code>. Revoke the diver here so its key stops working.",
            ],
            Version = "cipherazzi-windows 2",
        },
        new("tls-scan", "Network scan", "Finds TLS and SSH services in a network range you name, tests which key exchange each one accepts, and reads which operating system an SSH server names.", "Hosts, operating systems, endpoints, scan results and certificates",
            "cove.tls-scan", "application/json", "json", "", StandIn: false)
        {
            Installs =
            [
                "Runs as the user who runs the command. It does not need root and installs no service.",
                "Needs curl, openssl, awk, sed, nc, timeout, od, grep, sort and find on the host. It stops and says so if one is missing. Testing quantum-safe TLS needs OpenSSL 3.5 or newer; with an older one, servers are recorded as not tested.",
                "Creates one folder, ~/.cove-diver, holding the scan script, its settings, a log and the diver's key, readable only by that user.",
                "Scans only the range you named: private IPv4 addresses, at most 1,024 in one scan. It tries TLS ports 443, 8443, 4443, 10443, 8006, 9443, 6443, 2376, 5001, 636, 3269, 993, 995, 465, 853, 8883, 5671, 9093, 6380, 6514, 2083, 5986 and 10250 on each address, completes TLS handshakes and reads the public certificates the server sends and the kind of signature it proves itself with.",
                "On mail, directory and database ports (25, 587, 143, 110, 389, 5432, 3306 and 21) it first asks the service to switch to TLS, as every client of that service does, and then does the same.",
                "On ports 22 and 2222 it reads what an SSH server sends to every caller before login: the line naming its software, which often names the operating system, and its lists of key exchange methods, host key methods, ciphers and MACs. Then it hangs up. The server's log will show a connection that closed before login.",
                "A server with TLS gets up to about 20 short connections per port in one scan. To leave fragile devices alone, put COVE_SCAN_EXCLUDE=\"address address\" before sh in the command. COVE_SCAN_PORTS, COVE_SCAN_STARTTLS and COVE_SCAN_SSH_PORTS change the ports; an empty value turns that part off. The choices are saved and used by every later scan.",
                "Public names: only when a platform administrator lists a host name for this diver and states that your organization owns it or has written permission to test it. The diver fetches that list before every scan and tests each name by TLS on port 443 only, with up to about 20 short connections. It tests no name that is not on the list, at most 50 names, and never a public range.",
                "Does not log in to anything, send application data or try passwords. Outside the range and the listed names it contacts only COVE, and this host's DNS resolver and default gateway to ask for names and addresses.",
                "Adds one line to that user's crontab so the scan repeats every 6 hours. Put COVE_SCAN_EVERY_HOURS=0 before sh in the command to scan once only.",
                "To remove it: delete the crontab line marked \"COVE diver\" (crontab -e), then delete the folder. Revoke the diver here so its key stops working.",
            ],
            Version = "tls-scan 5",
        },
        new(ZeekForward, "Zeek log forwarder", "Sends the TLS logs a Zeek sensor writes, every hour, so nobody uploads them.", "Observed connections and certificates",
            "zeek.ssl-log", "text/plain", "log", "", StandIn: false)
        {
            Installs =
            [
                "Runs on the sensor, as the user who runs the command. That user must be able to read Zeek's logs. It installs no service.",
                "Needs curl, awk, sed, find, sort, grep, tail, od and gzip on the host. It stops and says so if one is missing.",
                "Creates one folder, ~/.cove-diver, holding the script, its settings, a log and the diver's key, readable only by that user.",
                "Finds Zeek's logs in /opt/zeek/logs, /usr/local/zeek/logs, /nsm/zeek/logs or /var/log/zeek. Put COVE_ZEEK_LOGS=/your/folder before sh in the command if they are elsewhere.",
                "Every hour it sends the ssl and x509 log files that are new or have grown: whole lines as Zeek wrote them, which hold connection and certificate details and no traffic content. Only the fields listed in the Zeek guide are used.",
                "Does not capture traffic, read other logs, change or delete any file, or open a port. It only makes outgoing calls to COVE.",
                "Adds one line to that user's crontab. To remove it: delete the crontab line marked \"COVE diver\" (crontab -e), then delete the folder. Revoke the diver here so its key stops working.",
            ],
            Version = "zeek-forward 1",
        },
        new(CertificateForward, "Certificate folder forwarder", "Sends the public certificates in a folder once a day, so nobody uploads them.", "Certificates",
            "x509.certificate-bundle", "application/x-pem-file", "pem", "", StandIn: false)
        {
            Installs =
            [
                "Runs on the machine that holds the certificate files, as the user who runs the command. That user must be able to read the folder. It installs no service.",
                "Needs curl, openssl, awk, sed, find, sort, grep, tail and od on the host. It stops and says so if one is missing.",
                "Creates one folder, ~/.cove-diver, holding the script, its settings, a log and the diver's key, readable only by that user.",
                "Put COVE_CERT_DIR=/your/folder before sh in the command. Once a day it reads the files there that are new or changed, up to 2 MB each.",
                "Only certificates leave the machine. From a file that also holds a private key it takes the certificates and nothing else; a file that is not a certificate is skipped. A private key would be refused in any case.",
                "Does not change or delete any file, read outside that folder, or open a port. It only makes outgoing calls to COVE.",
                "Adds one line to that user's crontab. To remove it: delete the crontab line marked \"COVE diver\" (crontab -e), then delete the folder. Revoke the diver here so its key stops working.",
            ],
            Version = "certificate-forward 1",
        },
        new("nessus", "Nessus scanner", "Tests endpoints in a stated range and reports what each one can offer.", "Scan results",
            "tenable.nessus-xml", "application/xml", "xml", "Cove.Divers.nessus.sample.nessus", StandIn: true) { Installs = StandInInstalls },
    ];

    public static DiverKind? Find(string? kind) => Kinds.FirstOrDefault(k => string.Equals(k.Kind, kind, StringComparison.Ordinal));

    public static Stream? OpenSample(DiverKind kind) => typeof(DiverCatalog).Assembly.GetManifestResourceStream(kind.SampleResource);

    public const string TlsScan = "tls-scan";
    public const string ZeekForward = "zeek-forward";
    public const string CertificateForward = "certificate-forward";
    public const string CipherazziWindows = "cipherazzi-windows";

    /// <summary>The installer for the Windows diver that forwards the events Cipherazzi publishes to the event log.</summary>
    /// <summary>The installer of a diver that forwards files the host already has: Zeek's TLS logs, or a folder of certificates.</summary>
    public static string ForwardInstaller(DiverKind kind, string code, string token) =>
        Script("Cove.Divers.file-forward.sh").Replace("@CODE@", code).Replace("@TOKEN@", token).Replace("@KIND@", kind.Kind).Replace("@NAME@", kind.Name);

    public static string CipherazziWindowsInstaller(string code, string token) => Script("Cove.Divers.cipherazzi-windows.ps1").Replace("@CODE@", code).Replace("@TOKEN@", token);

    private static string Script(string resource)
    {
        using var stream = typeof(DiverCatalog).Assembly.GetManifestResourceStream(resource) ?? throw new InvalidOperationException($"The diver script {resource} is missing from this build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }

    /// <summary>
    /// A range the TLS scan diver may be given: an IPv4 block of private addresses, no larger than 1024 addresses.
    /// Returns it in canonical form, or null. The value is written into a shell script, so nothing else is accepted.
    /// </summary>
    public static string? ScanRange(string text)
    {
        var parts = text.Trim().Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var prefix) || prefix is < 22 or > 32) return null;
        var octets = parts[0].Split('.');
        if (octets.Length != 4 || octets.Any(o => o.Length is 0 or > 3 || !o.All(char.IsAsciiDigit) || int.Parse(o, System.Globalization.CultureInfo.InvariantCulture) > 255)) return null;
        var b = octets.Select(o => int.Parse(o, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var isPrivate = b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
        if (!isPrivate) return null;
        var address = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | (uint)b[3];
        var network = prefix == 32 ? address : address & (uint.MaxValue << (32 - prefix));
        return $"{network >> 24}.{(network >> 16) & 255}.{(network >> 8) & 255}.{network & 255}/{prefix}";
    }

    /// <summary>The installer for the TLS scan diver: enrols once, then scans the stated range and delivers the result.</summary>
    public static string TlsScanInstaller(string code, string token, string range)
    {
        using var stream = typeof(DiverCatalog).Assembly.GetManifestResourceStream("Cove.Divers.tls-scan.sh") ?? throw new InvalidOperationException("The TLS scan script is missing from this build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n").Replace("@RANGE@", range).Replace("@CODE@", code).Replace("@TOKEN@", token);
    }

    /// <summary>
    /// The installer for a stand-in diver. It is a POSIX shell script that enrols once, stores its key readable only
    /// by the installing user, and delivers the recorded sample. It installs no service and changes nothing else.
    /// </summary>
    public static string StandInInstaller(DiverKind kind, string code, string token) => $$"""
        #!/bin/sh
        # COVE diver installer: {{kind.Name}} (stand-in). Made for one diver. The token works once and expires.
        # A stand-in sends a recorded synthetic sample, which COVE checks and does not add to the site's evidence.
        # It does not observe or scan this host or its network.
        set -eu
        COVE="${COVE_URL:?Set COVE_URL to the address of COVE, as shown with the install command}"
        DIR="${COVE_DIVER_HOME:-$HOME/.cove-diver}/{{code}}"
        command -v curl >/dev/null 2>&1 || { echo "COVE diver: curl is required" >&2; exit 1; }
        umask 077
        mkdir -p "$DIR"
        echo "COVE diver: enrolling {{code}} with $COVE"
        host=$(hostname 2>/dev/null | tr -cd 'A-Za-z0-9._-' | cut -c1-200)
        reply=$(curl -fsS -X POST "$COVE/divers/enrol" -H 'Content-Type: application/json' \
          -d "{\"token\":\"{{token}}\",\"hostname\":\"$host\",\"version\":\"stand-in 1\"}")
        key=$(printf '%s' "$reply" | sed -n 's/.*"key":"\([^"]*\)".*/\1/p')
        [ -n "$key" ] || { echo "COVE diver: enrollment was refused" >&2; exit 1; }
        printf '%s' "$key" > "$DIR/key"
        curl -fsS "$COVE/divers/sample" -H "Authorization: Diver $key" -o "$DIR/sample"
        curl -fsS -X POST "$COVE/divers/deliveries" -H "Authorization: Diver $key" -H 'Content-Type: {{kind.ContentType}}' \
          --data-binary "@$DIR/sample" >/dev/null
        rm -f "$DIR/sample"
        echo "COVE diver: connected. Sent one recorded sample for checking (stand-in)."
        """.Replace("\r\n", "\n") + "\n";
}
