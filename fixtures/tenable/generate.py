#!/usr/bin/env python3
"""Writes COVE's synthetic Tenable fixtures. Nothing here came from a real scanner.

The clock is fixed, so every run produces the same bytes. Python 3.10+, standard library only.

    python3 fixtures/tenable/generate.py             # rewrites the generated files
    python3 fixtures/tenable/generate.py --out DIR   # writes the same files to DIR
"""
import argparse
import json
from datetime import datetime, timedelta, timezone
from pathlib import Path
from xml.sax.saxutils import escape, quoteattr

START = datetime(2026, 12, 1, 3, 0, 0, tzinfo=timezone.utc)
SCAN = "west-weekly-tls"
SCAN_ID = SCAN + "@2026-12-01T03:00:00Z"
PLANTED = "PLANTED-PROHIBITED-VALUE"
HYBRID = "X25519MLKEM768"
CLASSICAL = ["X25519", "secp256r1"]
ATTACHMENT = "cipher-inventory.synthetic.json"

PAYROLL = ("payroll.example.test", "198.51.100.20")
TIMEKEEPING = ("timekeeping.example.test", "198.51.100.31")
HR = ("hr-portal.example.test", "198.51.100.41")

NAMES = {
    "277650": "Remote Services Not Using Post-Quantum Ciphers",
    "277652": "Target Cipher Inventory",
    "277653": "Remote Services Using Post-Quantum Ciphers",
    "56984": "SSL / TLS Versions Supported",
    "19506": "Nessus Scan Information",
}


def epoch(moment):
    return int(moment.timestamp())


def output(groups):
    """COVE's synthetic-1 plugin output. It is deliberately unlike anything a real scanner would print."""
    return "COVE-SYNTHETIC-LAYOUT synthetic-1\nOffered groups:\n" + "\n".join("  - " + g for g in groups)


def item(plugin, port="443", text=None, extra="", name=None, protocol="tcp", severity="0"):
    attributes = [("port", port), ("svc_name", "www"), ("protocol", protocol), ("severity", severity), ("pluginID", plugin),
                  ("pluginName", name or NAMES[plugin]), ("pluginFamily", "General")]
    lines = ["      <ReportItem " + " ".join(f"{k}={quoteattr(v)}" for k, v in attributes if v is not None) + ">",
             "        <description>Synthetic description. " + PLANTED + "</description>",
             "        <plugin_modification_date>2025/12/08</plugin_modification_date>",
             "        <script_version>1.1</script_version>"]
    if text is not None:
        lines.append("        <plugin_output>" + escape(text) + "</plugin_output>")
    if extra:
        lines.append("        " + extra)
    return "\n".join(lines + ["      </ReportItem>"])


def host(target, minutes, items):
    name, address = target
    end = START + timedelta(minutes=minutes)
    tags = [("host-ip", address), ("host-fqdn", name), ("HOST_START_TIMESTAMP", str(epoch(START))),
            ("HOST_START", START.strftime("%a %b %e %H:%M:%S %Y")), ("HOST_END_TIMESTAMP", str(epoch(end))),
            ("HOST_END", end.strftime("%a %b %e %H:%M:%S %Y")), ("operating-system", PLANTED)]
    return "\n".join([f"    <ReportHost name={quoteattr(name)}>", "      <HostProperties>"]
                     + [f"        <tag name={quoteattr(k)}>{escape(v)}</tag>" for k, v in tags]
                     + ["      </HostProperties>"] + items + ["    </ReportHost>"])


def nessus(hosts, encoding="UTF-8", root="NessusClientData_v2", prolog=""):
    policy = f"""  <Policy>
    <policyName>synthetic</policyName>
    <Preferences>
      <ServerPreferences>
        <preference><name>synthetic credential</name><value>{PLANTED}</value></preference>
      </ServerPreferences>
    </Preferences>
  </Policy>"""
    return (f'<?xml version="1.0" encoding="{encoding}" ?>\n{prolog}<{root}>\n{policy}\n  <Report name="{SCAN}">\n'
            + "\n".join(hosts) + f"\n  </Report>\n</{root}>\n")


def dumps(value):
    return json.dumps(value, indent=2) + "\n"


OFFER = item("277653", text=output([HYBRID] + CLASSICAL))
NEGATIVE = item("277650", text=output(CLASSICAL))
INVENTORY = item("277652", text=PLANTED, extra=f'<attachment name="{ATTACHMENT}" type="application/json"/>')
INVENTORY_ALONE = item("277652", text=PLANTED)
SKIPPED = item("19506", port="0", text=PLANTED)


def inventory(target, port):
    entries = [
        ("protocolVersion", "TLSv1.3", "0x0304", None), ("protocolVersion", "TLSv1.2", "0x0303", None),
        ("keyEstablishment", HYBRID, "0x11EC", "TLSv1.3"), ("keyEstablishment", "X25519", "0x001D", "TLSv1.3"),
        ("keyEstablishment", "secp256r1", "0x0017", "TLSv1.2"),
        ("dataProtection", "TLS_AES_256_GCM_SHA384", "0x1302", "TLSv1.3"),
        ("handshakeAuthentication", "rsa_pss_rsae_sha256", "0x0804", "TLSv1.3"),
        ("certificateSubjectKey", "RSA-2048", None, None), ("issuerSignature", "sha256WithRSAEncryption", None, None),
        ("hash", "SHA-384", None, None),
    ]
    return {
        "layout": "cove.tenable-cipher-inventory/synthetic-1",
        "notice": "Synthetic COVE example. This is not Tenable's attachment format.",
        "pluginId": "277652", "pluginVersion": "1.1", "observedAt": "2026-12-01T03:00:00Z",
        "target": {"hostname": target[0], "address": target[1], "port": port, "transport": "tcp"},
        "entries": [{k: v for k, v in zip(("function", "name", "rawId", "protocolVersion"), e) if v is not None} for e in entries],
    }


# --- Security Center answers, shaped after the public API documentation -------------------------

def finding(plugin, target, minutes, text="", attachment="", **changes):
    row = {
        "pluginID": plugin, "severity": {"id": "0", "name": "Info", "description": "Informative"}, "hasBeenMitigated": "0",
        "ip": target[1], "port": "443", "protocol": "TCP", "pluginName": NAMES[plugin], "firstSeen": str(epoch(START)),
        "lastSeen": str(epoch(START + timedelta(minutes=minutes))), "synopsis": PLANTED, "pluginModDate": "1765152000",
        "pluginText": f"<plugin_output>{text}</plugin_output>", "dnsName": target[0], "macAddress": PLANTED,
        "hostUUID": "00000000-0000-4000-8000-0000000000" + target[1][-2:], "attachment": attachment,
        "repository": {"id": "7", "name": "West", "description": "", "dataFormat": "IPv4"},
    }
    return row | changes


def answer(response):
    return dumps({"type": "regular", "response": response, "error_code": 0, "error_msg": "", "warnings": [], "timestamp": epoch(START) + 86400})


def analysis(rows):
    return answer({"totalRecords": str(len(rows)), "returnedRecords": len(rows), "startOffset": "0", "endOffset": "1000",
                   "matchingDataElementCount": "-1", "results": rows})


def scan_result(number, name, start, minutes, repository="7"):
    return {"id": str(number), "name": name, "description": "", "status": "Completed", "repository": {"id": repository, "name": "West"},
            "startTime": str(epoch(start)), "finishTime": str(epoch(start + timedelta(minutes=minutes)))}


SCANS = [scan_result(101, SCAN, START, 30), scan_result(94, SCAN, START - timedelta(days=7), 30),
         scan_result(102, "other-repository", START, 30, "8")]

# --- Output --------------------------------------------------------------------------------------

full = nessus([host(PAYROLL, 6, [SKIPPED, OFFER, INVENTORY, item("56984")]), host(TIMEKEEPING, 5, [SKIPPED, OFFER]),
               host(HR, 4, [NEGATIVE])])
only_payroll = nessus([host(PAYROLL, 6, [OFFER])])
payroll_attachment = inventory(PAYROLL, 443)

FILES = {
    "payroll/west-weekly-tls.nessus": full,
    "payroll/west-weekly-tls.missing-attachment.nessus": nessus([host(PAYROLL, 6, [OFFER, INVENTORY_ALONE])]),
    "payroll/payroll-443.cipher-inventory.json": dumps(payroll_attachment),
    "security-center/analysis-cumulative.json": analysis([
        finding("277653", PAYROLL, 2, output([HYBRID] + CLASSICAL)), finding("277652", PAYROLL, 2, PLANTED, {"id": "501", "name": ATTACHMENT}),
        finding("277653", TIMEKEEPING, 2, output([HYBRID] + CLASSICAL)), finding("277650", HR, 2, output(CLASSICAL))]),
    "security-center/analysis-patched.json": analysis([
        finding("277650", PAYROLL, 2 - 7 * 24 * 60, output(CLASSICAL), firstSeen=str(epoch(START - timedelta(days=7))))]),
    "security-center/scan-results.json": answer({"usable": SCANS, "manageable": SCANS[:1]}),
    "malformed/truncated.nessus": full[:full.index("timekeeping.example.test") + 200],
    "malformed/dtd-entity.nessus": nessus([host(PAYROLL, 6, [OFFER.replace("COVE-SYNTHETIC-LAYOUT", "&leak;")])],
                                          prolog='<!DOCTYPE NessusClientData_v2 [<!ENTITY leak SYSTEM "file:///etc/hostname">]>\n'),
    "malformed/wrong-root.nessus": f"<report><value>{PLANTED}</value></report>\n",
    "malformed/unsupported-version.nessus": nessus([host(PAYROLL, 6, [OFFER])], root="NessusClientData_v3"),
    "malformed/oversize-string.nessus": nessus([host(PAYROLL, 6, [OFFER, item("277653", port="8443", name=PLANTED * 200)])]),
    "malformed/bad-port.nessus": nessus([host(PAYROLL, 6, [OFFER, item("277653", port="70000")])]),
    "malformed/missing-field.nessus": nessus([host(PAYROLL, 6, [OFFER, item("277653", port=None)])]),
    "malformed/duplicate-item.nessus": nessus([host(PAYROLL, 6, [OFFER, OFFER])]),
    "malformed/encoding.nessus": nessus([host(PAYROLL, 6, [OFFER])], encoding="ISO-8859-1"),
    "malformed/late-correction.nessus": nessus([host(PAYROLL, 6, [item("277653", text=output([HYBRID, "SecP256r1MLKEM768"] + CLASSICAL))])]),
    "malformed/interrupted-transfer.nessus": only_payroll,
    "malformed/attachment-truncated.json": dumps(payroll_attachment)[:600],
    "malformed/attachment-unknown-layout.json": dumps({"unknown": [{"value": PLANTED}], "entries": [{"function": "hash", "name": PLANTED}]}),
    "malformed/attachment-wrong-target.json": dumps(inventory(TIMEKEEPING, 443)),
    "malformed/attachment-unusable-entries.json": dumps(payroll_attachment | {"unlisted": PLANTED, "entries": [
        {"function": "keyEstablishment", "name": HYBRID, "unlisted": PLANTED}, {"function": PLANTED, "name": "X25519"},
        {"function": "hash"}, {"function": "hash", "name": "SHA-384\n" + PLANTED}]}),
}

ASSOCIATION = {"scanId": SCAN_ID, "targetHostname": PAYROLL[0], "targetAddress": PAYROLL[1], "port": 443}
EXPECTED = {
    "scanId": SCAN_ID,
    "untestedHost": "benefits-west.example.test",
    "attachmentOptions": ASSOCIATION,
    "files": {
        "payroll/west-weekly-tls.nessus": {"accepted": 5, "rejected": [], "skippedPlugins": 2},
        "payroll/west-weekly-tls.missing-attachment.nessus": {"accepted": 2, "rejected": []},
        "payroll/payroll-443.cipher-inventory.json": {"accepted": 1, "rejected": [], "items": 10},
        "malformed/truncated.nessus": {"documentError": "interrupted_transfer"},
        "malformed/dtd-entity.nessus": {"documentError": "malformed_document"},
        "malformed/wrong-root.nessus": {"documentError": "unsupported_schema"},
        "malformed/unsupported-version.nessus": {"documentError": "unsupported_schema"},
        "malformed/oversize-string.nessus": {"accepted": 1, "rejected": [{"code": "limit_exceeded", "field": "pluginName"}]},
        "malformed/bad-port.nessus": {"accepted": 1, "rejected": [{"code": "invalid_value", "field": "port"}]},
        "malformed/missing-field.nessus": {"accepted": 1, "rejected": [{"code": "missing_field", "field": "port"}]},
        "malformed/duplicate-item.nessus": {"accepted": 2, "rejected": [], "distinctRevisions": 1},
        "malformed/encoding.nessus": {"documentError": "malformed_document"},
        "malformed/late-correction.nessus": {"accepted": 1, "rejected": []},
        "malformed/interrupted-transfer.nessus": {"documentError": "interrupted_transfer", "expectedRecords": 5},
        "malformed/attachment-truncated.json": {"documentError": "interrupted_transfer"},
        "malformed/attachment-unknown-layout.json": {"accepted": 1, "rejected": [], "items": 0},
        "malformed/attachment-wrong-target.json": {"documentError": "invalid_value"},
        "malformed/attachment-unusable-entries.json": {"accepted": 1, "rejected": [], "items": 1},
    },
}

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parent)
    out = parser.parse_args().out
    for path, content in (FILES | {"expected.json": dumps(EXPECTED)}).items():
        (out / path).parent.mkdir(parents=True, exist_ok=True)
        (out / path).write_bytes(content.encode("utf-8"))
