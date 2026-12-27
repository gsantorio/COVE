#!/usr/bin/env python3
"""Writes COVE's synthetic Payroll and malformed-input fixtures.

Everything here is fictional. The clock is fixed and identifiers are hashes of
labels, so every run produces the same bytes. Python 3.10+, standard library only.

    python3 fixtures/payroll/generate.py             # rewrites fixtures/
    python3 fixtures/payroll/generate.py --out DIR   # writes the same tree to DIR
"""
import argparse
import csv
import hashlib
import io
import json
from datetime import datetime, timedelta, timezone
from pathlib import Path

DAY = datetime(2026, 12, 1, tzinfo=timezone.utc)
HOST = "payroll.example.test"
HYBRID, CLASSICAL = ("X25519MLKEM768", 0x11EC), ("X25519", 0x001D)


def digest(label):
    return hashlib.sha256(("cove-fixture|" + label).encode()).hexdigest()


def sys_id(label):
    return digest("sys|" + label)[:32]


def database_id(computer):
    # A capture journal identifies itself with 16 random bytes in lower-case hexadecimal.
    return digest("journal|" + computer)[:32]


def us(moment):
    return (moment - datetime(1970, 1, 1, tzinfo=timezone.utc)) // timedelta(microseconds=1)


def at(hours, minutes=0, seconds=0, micros=0):
    return DAY + timedelta(hours=hours, minutes=minutes, seconds=seconds, microseconds=micros)


def compact(value):
    return json.dumps(value, separators=(",", ":"), ensure_ascii=False)


# --- Cipherazzi Publisher events -------------------------------------------------

class Sensor:
    """One Windows collector with its own capture journal and one capture run."""

    def __init__(self, computer, address, site_started=None):
        self.computer, self.address = computer, address
        self.db = database_id(computer)
        self.started = site_started or at(6)
        self.run = f"{us(self.started)}-{4000 + int(computer[-3:])}-{int(digest('run|' + computer)[:8], 16)}"
        self.pid = 6000 + int(computer[-3:])

    def envelope(self, kind, revision, key, timestamp, payload, truncated=False):
        kinds = {"connection": 1, "endpoint": 2, "health": 3}
        source = f"{self.db}|{revision}|{kinds.get(kind, kind)}|{key}"
        event = {"schema": "cipherazzi.event/1", "id": hashlib.sha256(source.encode()).hexdigest().upper(),
                 "database_id": self.db, "revision": revision, "type": kind, "timestamp_us": us(timestamp),
                 "computer": self.computer, "payload": payload}
        if truncated:
            event["truncated"] = True
        return event

    def endpoint_id(self, flow_id):
        return digest(f"endpoint|{self.computer}|{flow_id}")

    def connection(self, revision, flow_id, first, last, group, confirmed, server="198.51.100.20", sni=HOST,
                   truncated=False, port=None):
        name, number = group or ("", None)
        # The collector repeats the group here for TLS 1.3. The hybrid name is left out because the secret scanner
        # mistakes a "key..." property with a long mixed value for a credential.
        exchange = name if group == CLASSICAL else ""
        payload = {
            "run_id": self.run, "flow_id": flow_id, "first_us": us(first), "last_us": us(last),
            "source_address": self.address, "source_port": port or 50000 + flow_id,
            "destination_address": server, "destination_port": 443, "tls_version": 0x0304, "protocol": "TLS 1.3",
            "cipher_id": 0x1302, "cipher_name": "TLS_AES_256_GCM_SHA384", "sni": sni, "selected_alpn": "",
            "state": "hellos_observed", "group_name": name, "key_exchange": exchange, "encryption": "AES-256-GCM",
            "key_bits": 256, "authentication": "Encrypted; unknown",
            "certificate_sha256": digest("certificate|" + sni), "alert": "", "ended_us": None, "close_reason": "",
            "source_pid": self.pid, "source_process": "java.exe",
            "source_path": "C:\\Program Files\\Payroll Client\\bin\\java.exe",
            "destination_pid": None, "destination_process": "", "destination_path": ""}
        if not truncated:
            evidence = {
                "group_class": "Hybrid" if group == HYBRID else "Classical", "handshake_signature": "",
                "selected_group_id": number, "transport": "TCP",
                "handshake_confirmation": "Endpoint confirmed completion" if confirmed else "Not confirmed by endpoint"}
            if confirmed:
                evidence["endpoint_confirmations"] = [{
                    "event_id": self.endpoint_id(flow_id), "provider": "Payroll client TLS reporter",
                    "timestamp_us": us(first + timedelta(milliseconds=42)), "pid": self.pid,
                    "observation": "handshake", "local_role": "Client", "success": True,
                    "match": "Exact socket, process lifetime, timing, and parameters", "peer_verified": 1,
                    "handshake_signature_id": None, "handshake_signature": "", "selected_alpn": ""}]
            payload["evidence"] = evidence
        return self.envelope("connection", revision, f"{flow_id:020d}", last, payload, truncated)

    def endpoint(self, revision, flow_id, first, group, server="198.51.100.20"):
        when = first + timedelta(milliseconds=42)
        identifier = self.endpoint_id(flow_id)
        payload = {
            "run_id": self.run, "id": identifier, "provider": "Payroll client TLS reporter", "kind": "TLS endpoint",
            "result": "Endpoint reported handshake completion", "pid": self.pid, "peer": server, "port": 443,
            "protocol": "TLS 1.3", "cipher": "TLS_AES_256_GCM_SHA384", "certificate_id": "",
            "evidence": {"transport": "TCP", "success": True, "peer_verified": 1, "selected_alpn": "",
                         "group_id": group[1], "signature_scheme": -1, "local_signature_scheme": -1, "role": "client",
                         "handshake_started_us": us(first),
                         "correlation": "Exact socket, process lifetime, timing, and parameters",
                         "observation": "handshake"}}
        return self.envelope("endpoint", revision, identifier, when, payload)

    def health(self, revision, updated, packets, lost=0, truncated=0):
        payload = {
            "run_id": self.run, "source": "Packet Monitor", "process_status": "Process events active",
            "status": "running", "started_us": us(self.started), "stopped_us": None, "packets": packets,
            "bytes": packets * 640, "capture_lost": lost, "queue_lost": 0, "storage_lost": 0,
            "process_events_lost": 0, "telemetry_lost": 0, "truncated": truncated, "malformed": 0, "unsupported": 0,
            "flow_limit": 0, "reassembly_limit": 0, "active_flows": 1, "buffered_bytes": 0}
        return self.envelope("health", revision, self.run, updated, payload)

    def policy(self, revision, flow_id, observed):
        name = "Require hybrid key exchange"
        payload = {
            "observation_id": flow_id, "run_id": self.run, "flow_id": flow_id, "endpoint_event_id": "",
            "policy": name, "status": "Violation", "protocol": "TLS", "evidence_source": "Packet", "server": HOST,
            "client_process": "C:\\Program Files\\Payroll Client\\bin\\java.exe", "server_process": "",
            "emitting_process": "", "issue_count": 1,
            "issues": [{"status": "Violation", "message": "Classical key exchange selected"}]}
        event = self.envelope("policy", revision, f"{flow_id:020d}", observed, payload)
        source = f"{self.db}|{revision}|1|{flow_id:020d}|{digest('policy file').upper()}|{name}"
        event["id"] = hashlib.sha256(source.encode()).hexdigest().upper()
        return event


WEST = {f"ws-{n:03d}": Sensor(f"ws-{n:03d}", f"192.0.2.{n}") for n in range(11, 21)}
# computer: (start, selected group, endpoint-confirmed)
BASELINE = {
    "ws-011": (at(8, 5, 12, 104211), HYBRID, True),
    "ws-012": (at(8, 17, 40, 350007), HYBRID, True),
    "ws-013": (at(9, 2, 3, 78), HYBRID, True),
    "ws-014": (at(9, 44, 51, 900450), HYBRID, True),
    "ws-015": (at(10, 30, 0, 1), HYBRID, True),
    "ws-016": (at(11, 12, 27, 512340), HYBRID, False),
    "ws-018": (at(13, 1, 9, 640128), CLASSICAL, True),
    "ws-019": (at(14, 20, 33, 281999), CLASSICAL, True),
    "ws-020": (at(16, 48, 5, 777777), None, False),
}


def baseline_connection(computer, revision=12, extra=timedelta(0)):
    first, group, confirmed = BASELINE[computer]
    return WEST[computer].connection(revision, 1, first, first + timedelta(seconds=2, microseconds=125) + extra, group,
                                     confirmed, truncated=group is None)


def baseline_events():
    for computer, (first, group, confirmed) in BASELINE.items():
        sensor = WEST[computer]
        yield baseline_connection(computer)
        if confirmed:
            yield sensor.endpoint(12, 1, first, group)
        if computer == "ws-018":
            yield sensor.policy(12, 1, first + timedelta(seconds=2, microseconds=125))
        lossy = group is None
        yield sensor.health(40, at(23, 59, 30), 18000 + int(computer[-3:]), 3 if lossy else 0, 1 if lossy else 0)


# --- Gate G2: Change B and Regression C ---------------------------------------------

CHANGE_AT = datetime(2026, 12, 2, 8, 0, 0, tzinfo=timezone.utc)


def later(computer, flow_id, revision, first, group):
    sensor = WEST[computer]
    yield sensor.connection(revision, flow_id, first, first + timedelta(seconds=2, microseconds=125), group, True)
    yield sensor.endpoint(revision, flow_id, first, group)


def change_b_events():
    """After the recorded change, the three Java 17 clients select the hybrid group and their endpoints confirm it."""
    for n, computer in enumerate(JAVA_17):
        yield from later(computer, 2, 70, CHANGE_AT + timedelta(hours=1, minutes=10 * n, seconds=7), HYBRID)


def late_events():
    """Arrives after closure but was observed before the change was recorded: history, not a regression."""
    yield from later("ws-016", 2, 71, CHANGE_AT - timedelta(minutes=30), CLASSICAL)


def regression_events():
    """Endpoint-confirmed classical selection the day after closure."""
    yield from later("ws-018", 3, 90, CHANGE_AT + timedelta(days=1, hours=2), CLASSICAL)


def scans():
    """Scanner exports in COVE's synthetic layout, written with the Tenable fixture's own helpers."""
    import importlib.util
    import sys
    sys.dont_write_bytecode = True
    spec = importlib.util.spec_from_file_location("tenable_fixture", Path(__file__).resolve().parent.parent / "tenable" / "generate.py")
    t = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(t)
    plain = {name: (f"{host}.west.example.test", address) for name, _, _, _, (host, address) in OTHER_SYSTEMS}
    weekly = t.nessus([
        t.host(t.PAYROLL, 6, [t.OFFER]), t.host(t.TIMEKEEPING, 5, [t.OFFER]), t.host(t.HR, 4, [t.NEGATIVE]),
        *[t.host(plain[name], 3, [t.NEGATIVE]) for name in ("Directory Services", "Intranet", "Document Archive", "Service Desk")]])
    start = t.START
    t.START = datetime(2026, 10, 15, 3, 0, 0, tzinfo=timezone.utc)
    try:
        legacy = t.nessus([t.host(plain["Legacy Reporting"], 3, [t.NEGATIVE])]).replace(t.SCAN, "west-legacy-tls")
    finally:
        t.START = start
    return weekly, legacy


POLICY = {
    "note": "Fictional policy for the synthetic demo. It is not guidance and names no real requirement. "
            "The rules set no freshnessHours because the fixture's dates are fixed and the demo runs on a later date; "
            "verification still only counts evidence observed after the recorded change.",
    "profileKey": "fictional-pq-transition", "name": "Fictional PQ transition profile",
    "description": "Synthetic rules used to exercise assessment, findings and verification.",
    "ownerName": "Jordan Blake", "reference": "FICTIONAL-POL-001", "fictional": True,
    "rules": {
        "schema": "cove.policy-rules/1",
        "rules": [
            {"key": "kx-clients", "title": "Payroll clients must use quantum-safe key exchange", "family": "pq-key-establishment",
             "purpose": "keyEstablishment", "scope": {"services": ["Payroll"], "clientGroups": ["payroll-clients"]},
             "acceptedAlgorithms": ["X25519MLKEM768"], "requiredCompletion": "endpointConfirmed", "minimumSamples": 3,
             "deadline": "2027-03-31", "changeLeadDays": 30},
            {"key": "auth-server", "title": "Payroll server must prove who it is with a quantum-safe signature",
             "family": "pq-authentication", "purpose": "handshakeAuthentication", "scope": {"services": ["Payroll"]},
             "acceptedAlgorithms": ["ML-DSA-65"], "requiredCompletion": "endpointConfirmed", "minimumSamples": 3,
             "deadline": "2028-12-31"}]}}


OBSERVATION = {
    "schema": "cove.observations/1", "sourceId": "west-lab", "batchId": "payroll-west-20261201-01",
    "records": [{
        "recordId": "flow-042", "revision": 1, "observedAt": "2026-12-01T15:00:00Z", "evidenceState": "observed",
        "method": "packet", "client": {"assetRef": "ws-017", "process": "java.exe"},
        "server": {"name": HOST, "port": 443}, "transport": "TCP", "protocol": "TLS", "version": "1.3",
        "function": "keyEstablishment", "selectedGroup": "X25519", "handshakeCompletion": "unknown",
        "peerVerification": "unknown"}]}


# --- CMDB snapshots ---------------------------------------------------------------

def reference(label, name):
    return {"display_value": name, "value": sys_id(label)}


def stamped(row, days_before, count):
    row["sys_updated_on"] = (DAY - timedelta(days=days_before, hours=-9)).strftime("%Y-%m-%d %H:%M:%S")
    row["sys_mod_count"] = str(count)
    return row


def application(site, name, owner, group, criticality, count, high_value=False):
    return stamped({
        "sys_id": sys_id(f"{site}|app|{name}"), "name": name, "sys_class_name": "cmdb_ci_business_app",
        "owned_by": reference("user|" + owner, owner), "support_group": reference("group|" + group, group),
        "used_for": "Production", "install_status": "Installed", "business_criticality": criticality,
        "u_high_value": "true" if high_value else "false"}, 20, count)


def service(site, name, app, owner, group, criticality, count):
    return stamped({
        "sys_id": sys_id(f"{site}|service|{name}"), "name": name, "sys_class_name": "cmdb_ci_service",
        "u_business_app": sys_id(f"{site}|app|{app}"), "owned_by": reference("user|" + owner, owner),
        "support_group": reference("group|" + group, group), "used_for": "Production",
        "install_status": "Installed", "business_criticality": criticality}, 18, count)


def asset(site, name, native_class, address, system=None, os=None, client_group=None, endpoints=(), count=4):
    row = {"sys_id": sys_id(f"{site}|ci|{name}"), "name": name, "sys_class_name": native_class,
           "fqdn": f"{name}.{site}.example.test", "ip_address": address, "os": os, "location": f"{site.title()} campus",
           "u_client_group": client_group, "u_business_app": system and sys_id(f"{site}|app|{system}"),
           "u_endpoints": [dict(zip(("hostname", "port", "transport", "protocol"), e)) for e in endpoints]}
    return stamped({k: v for k, v in row.items() if v not in (None, [])}, 10, count)


def workstation(site, name, address, group):
    return asset(site, name, "cmdb_ci_computer", address, os="Windows 11 Enterprise", client_group=group, count=7)


def java(site, computer, version, count=2):
    return stamped({"sys_id": sys_id(f"{site}|install|{computer}|OpenJDK"), "installed_on": sys_id(f"{site}|ci|{computer}"),
                    "display_name": "OpenJDK", "version": version, "publisher": "Example OpenJDK Build",
                    "u_process_names": ["java.exe"]}, 5, count)


def payroll_export(site, computer, count=1):
    """
    The nightly export runs the file of Payroll Client 4.2.0 that fixtures/cyclonedx/payroll-client-*.cdx.json describes: same digest,
    listed under its own name. So the supplier's bill is deployed here, and the facts about upgrading the client product stay with the workstations.
    """
    return stamped({"sys_id": sys_id(f"{site}|install|{computer}|Payroll Export"), "installed_on": sys_id(f"{site}|ci|{computer}"),
                    "display_name": "Payroll Export", "version": "4.2.0", "publisher": "Example Payroll Software",
                    "u_artifact_sha256": digest("artifact|payroll-client-4.2.0")}, 5, count)


def relation(site, parent, child, kind):
    return stamped({"sys_id": sys_id(f"{site}|rel|{parent}|{child}"), "parent": sys_id(f"{site}|{parent}"),
                    "child": sys_id(f"{site}|{child}"), "type": reference("reltype|" + kind, kind)}, 15, 0)


def segment(site, service_name, sequence, name, target, host, port, client_group=None, initiator=None, provider=None):
    row = {"service": sys_id(f"{site}|service|{service_name}"), "sequence": sequence, "name": name,
           "initiator_ci": initiator and sys_id(f"{site}|ci|{initiator}"), "initiator_client_group": client_group,
           "target_ci": sys_id(f"{site}|ci|{target}"), "target_hostname": host, "target_port": port,
           "target_transport": "TCP", "target_protocol": "TLS",
           "customer_responsibility": "Client runtime and configuration" if client_group else "Gateway upstream configuration",
           "provider_responsibility": provider or "Server endpoint configuration"}
    return stamped({k: v for k, v in row.items() if v is not None}, 12, 1)


def snapshot(site, tables):
    return {"schema": "cove.cmdb-snapshot/1", "instance": "cmdb.example.test", "exportedAt": "2026-12-01T05:30:00Z",
            "complete": True, "site": site, "tables": tables}


JAVA_17 = ("ws-017", "ws-018", "ws-019")
# Gate G2 population: name, owner, support group, criticality, (host, address). Ten systems with Payroll and Timekeeping.
OTHER_SYSTEMS = [
    ("HR Portal", "Priya Nair", "People Systems", "2 - somewhat critical", ("app-hr-01", "198.51.100.41")),
    ("Benefits West", "Priya Nair", "People Systems", "2 - somewhat critical", ("app-benefits-01", "198.51.100.51")),
    ("Directory Services", "Lee Okafor", "Identity Platform", "2 - somewhat critical", ("dir-01", "198.51.100.61")),
    ("Intranet", "Lee Okafor", "Web Platform", "3 - less critical", ("web-intranet-01", "198.51.100.62")),
    ("Document Archive", "Lee Okafor", "Records", "3 - less critical", ("app-archive-01", "198.51.100.63")),
    ("Service Desk", "Lee Okafor", "Support Tools", "3 - less critical", ("app-desk-01", "198.51.100.64")),
    ("Legacy Reporting", "Morgan Reyes", "Workforce Systems", "4 - not critical", ("app-legacy-01", "198.51.100.71")),
    ("Training Lab", "Morgan Reyes", "Workforce Systems", "4 - not critical", ("lab-train-01", "198.51.100.81")),
]
CLIENT_FACING = {"HR Portal": "hr-portal.example.test", "Benefits West": "benefits-west.example.test"}


def west_snapshot():
    backend = "app-payroll-01.west.example.test"
    return snapshot("west", {
        "cmdb_ci_business_app": [
            application("west", "Payroll", "Dana Whitfield", "Payroll Platform", "1 - most critical", 14, True),
            application("west", "Timekeeping", "Morgan Reyes", "Workforce Systems", "1 - most critical", 7),
            *[application("west", name, owner, group, criticality, 2) for name, owner, group, criticality, _ in OTHER_SYSTEMS]],
        "cmdb_ci_service": [
            service("west", "Payroll", "Payroll", "Dana Whitfield", "Payroll Platform", "1 - most critical", 9),
            service("west", "Timekeeping", "Timekeeping", "Morgan Reyes", "Workforce Systems", "1 - most critical", 4),
            service("west", "HR Portal", "HR Portal", "Priya Nair", "People Systems", "2 - somewhat critical", 2),
            service("west", "Benefits West", "Benefits West", "Priya Nair", "People Systems", "2 - somewhat critical", 2)],
        "cmdb_ci": [
            asset("west", "gw-payroll-01", "u_cmdb_ci_gateway", "198.51.100.20", "Payroll",
                  endpoints=[(HOST, 443, "TCP", "TLS")]),
            asset("west", "app-payroll-01", "cmdb_ci_linux_server", "198.51.100.21", "Payroll", "Linux",
                  endpoints=[(backend, 8443, "TCP", "TLS")]),
            asset("west", "app-time-01", "cmdb_ci_linux_server", "198.51.100.31", "Timekeeping", "Linux",
                  endpoints=[("timekeeping.example.test", 443, "TCP", "TLS")]),
            *[asset("west", host, "cmdb_ci_linux_server", address, name, "Linux",
                    endpoints=[(CLIENT_FACING[name], 443, "TCP", "TLS")] if name in CLIENT_FACING else ())
              for name, _, _, _, (host, address) in OTHER_SYSTEMS],
            *[workstation("west", name, sensor.address, "payroll-clients") for name, sensor in WEST.items()]],
        "cmdb_sam_sw_install": [
            *[java("west", name, "17.0.9" if name in JAVA_17 else "21.0.5") for name in WEST],
            payroll_export("west", "app-payroll-01")],
        "cmdb_rel_ci": [
            relation("west", "service|Payroll", "ci|gw-payroll-01", "Depends on::Used by"),
            relation("west", "ci|gw-payroll-01", "ci|app-payroll-01", "Depends on::Used by"),
            relation("west", "service|Timekeeping", "ci|app-time-01", "Depends on::Used by"),
            relation("west", "service|HR Portal", "ci|app-hr-01", "Depends on::Used by"),
            relation("west", "service|Benefits West", "ci|app-benefits-01", "Depends on::Used by")],
        "service_segments": [
            segment("west", "Payroll", 1, "Clients → gateway", "gw-payroll-01", HOST, 443, "payroll-clients"),
            segment("west", "Payroll", 2, "Gateway → backend", "app-payroll-01", backend, 8443, initiator="gw-payroll-01"),
            segment("west", "Timekeeping", 1, "Clients → timekeeping", "app-time-01", "timekeeping.example.test", 443,
                    "payroll-clients"),
            segment("west", "HR Portal", 1, "Staff → HR portal", "app-hr-01", CLIENT_FACING["HR Portal"], 443, "west-staff"),
            segment("west", "Benefits West", 1, "Staff → benefits", "app-benefits-01", CLIENT_FACING["Benefits West"], 443,
                    "west-staff")]})


EAST = {name: Sensor(name, address) for name, address in (("ws-101", "203.0.113.101"), ("ws-102", "203.0.113.102"))}


def east_snapshot():
    return snapshot("east", {
        "cmdb_ci_business_app": [application("east", "Benefits Portal", "Robin Achterberg", "Benefits Operations",
                                             "2 - somewhat critical", 5)],
        "cmdb_ci_service": [service("east", "Benefits Portal", "Benefits Portal", "Robin Achterberg",
                                    "Benefits Operations", "2 - somewhat critical", 4)],
        "cmdb_ci": [asset("east", "gw-benefits-01", "u_cmdb_ci_gateway", "203.0.113.20", "Benefits Portal",
                          endpoints=[(HOST, 443, "TCP", "TLS")]),
                    *[workstation("east", name, sensor.address, "benefits-clients") for name, sensor in EAST.items()]],
        "cmdb_sam_sw_install": [java("east", name, "17.0.9") for name in EAST],
        "cmdb_rel_ci": [relation("east", "service|Benefits Portal", "ci|gw-benefits-01", "Depends on::Used by")],
        "service_segments": [segment("east", "Benefits Portal", 1, "Clients → gateway", "gw-benefits-01", HOST, 443,
                                     "benefits-clients")]})


def east_events():
    for index, (sensor, confirmed) in enumerate(zip(EAST.values(), (True, False))):
        first = at(9 + index, 15, 30, 45)
        yield sensor.connection(9, 1, first, first + timedelta(seconds=1), CLASSICAL, confirmed, "203.0.113.20")
        if confirmed:
            yield sensor.endpoint(9, 1, first, CLASSICAL, "203.0.113.20")
        yield sensor.health(30, at(23, 59, 30), 9000 + index)


def ambiguous_events():
    unlisted = Sensor("ws-099", "192.0.2.99")
    yield unlisted.connection(5, 1, at(12, 0, 0, 10), at(12, 0, 1), CLASSICAL, False)
    yield WEST["ws-011"].connection(28, 2, at(12, 30, 0, 20), at(12, 30, 1), CLASSICAL, False,
                                    "198.51.100.77", "payroll-legacy.example.test")


# --- Malformed inputs -------------------------------------------------------------

PLANTED = "PLANTED-PROHIBITED-VALUE"


def lines(events):
    return "".join(compact(e) + "\n" for e in events).encode()


def malformed():
    """Yields (path, bytes, expectation). Expectations are for the default adapter limits."""
    sensor = WEST["ws-011"]

    def event(flow=1, revision=12, last=2, group=HYBRID):
        return sensor.connection(revision, flow, at(8), at(8, 0, last), group, False)

    def edited(change, **kwargs):
        value = event(**kwargs)
        change(value)
        return value

    def rejected(code, field=None, accepted=1, **extra):
        return {"accepted": accepted, "rejected": [dict({"code": code}, **({"field": field} if field else {}))], **extra}

    good = event()
    base = "cipherazzi/"
    yield base + "malformed-json.jsonl", lines([good]) + b'{"schema":"cipherazzi.event/1",broken\n' + lines([event(2)]), \
        rejected("malformed_row", accepted=2)
    yield base + "missing-field.jsonl", lines([good, edited(lambda e: e["payload"].pop("run_id"), flow=2)]), \
        rejected("missing_field", "run_id")
    yield base + "incompatible-version-row.jsonl", lines([good, edited(lambda e: e.update(schema="cipherazzi.event/2"))]), \
        rejected("unsupported_schema", "schema")
    yield base + "incompatible-version-all.jsonl", \
        lines([edited(lambda e: e.update(schema="cipherazzi.event/2"), flow=n) for n in (1, 2)]), \
        {"documentError": "unsupported_schema"}
    yield base + "invalid-utf8.jsonl", lines([good]) + lines([event(2)]).replace(b"java.exe", b"java\xff\xfeexe"), \
        {"documentError": "malformed_document"}
    yield base + "oversized-line.jsonl", \
        lines([good, edited(lambda e: e["payload"].update(padding="x" * 40000), flow=2), event(3)]), \
        rejected("limit_exceeded", accepted=2)
    yield base + "duplicate-row.jsonl", lines([good, good]), {"accepted": 2, "rejected": [], "distinctRevisions": 1}
    yield base + "late-correction.jsonl", \
        lines([event(1, 20, 9, None), edited(lambda e: e["payload"].update(first_us=us(at(7, 59))), revision=21, last=9)]), \
        {"accepted": 2, "rejected": [], "distinctRevisions": 2, "note":
         "The second row is a later revision with an earlier observation time. It amends the same flow."}
    yield base + "interrupted-missing-rows.jsonl", lines([good, event(2)]), \
        {"documentError": "interrupted_transfer", "expectedRecords": 3}
    yield base + "interrupted-truncated-line.jsonl", lines([good, event(2)])[:-200], \
        {"documentError": "interrupted_transfer"}

    def plant(e):
        e["payload"].update(private_key=PLANTED + "-1", http_body=PLANTED + "-2")
        e["payload"]["evidence"].update(session_secret=PLANTED + "-3")
        e["operator_note"] = PLANTED + "-4"
    yield base + "prohibited-fields.jsonl", lines([edited(plant)]), \
        {"accepted": 1, "rejected": [], "note": "Unlisted fields are ignored and must not appear in any output."}

    # CMDB snapshots
    def cmdb(rows, **envelope):
        document = snapshot("west", {"cmdb_ci": rows})
        document.update(envelope)
        return (json.dumps(document, indent=1) + "\n").encode()

    def ci(name="gw-example-01", count=4, **changes):
        row = asset("west", name, "u_cmdb_ci_gateway", "198.51.100.50", count=count)
        row.update(changes)
        return {k: v for k, v in row.items() if v is not None}

    base = "cmdb/"
    yield base + "malformed-json.json", cmdb([ci()]).replace(b'"name": "gw-example-01"', b'"name": gw-example-01'), \
        {"documentError": "malformed_document"}
    yield base + "missing-field.json", cmdb([ci(), ci("gw-example-02", sys_id=None)]), rejected("missing_field", "sys_id")
    yield base + "incompatible-version.json", cmdb([ci()], schema="cove.cmdb-snapshot/9"), \
        {"documentError": "unsupported_schema"}
    yield base + "duplicate-row.json", cmdb([ci(), ci()]), {"accepted": 2, "rejected": [], "distinctRevisions": 1}
    yield base + "late-correction.json", cmdb([ci(count=5), ci(count=6, sys_updated_on="2026-11-01 08:00:00", os="Linux")]), \
        {"accepted": 2, "rejected": [], "distinctRevisions": 2}
    yield base + "interrupted-truncated.json", cmdb([ci(), ci("gw-example-02")])[:-260], \
        {"documentError": "interrupted_transfer"}
    yield base + "prohibited-fields.json", \
        cmdb([ci(u_admin_password=PLANTED + "-5", comments=PLANTED + "-6")], operator_note=PLANTED + "-7"), \
        {"accepted": 1, "rejected": [], "note": "Unlisted fields are ignored and must not appear in any output."}

    text = io.StringIO()
    writer = csv.writer(text, lineterminator="\r\n")
    writer.writerow(["sys_id", "name", "sys_class_name", "fqdn", "ip_address", "u_endpoints", "sys_updated_on",
                     "sys_mod_count", "comments"])
    writer.writerow([sys_id("csv|1"), "Gateway, \"primary\"", "u_cmdb_ci_gateway", "gw-example-01.west.example.test",
                     "198.51.100.50", "a.example.test:443/TCP/TLS;b.example.test:8443/TCP", "2026-11-20 08:00:00", "3",
                     PLANTED + "-8"])
    writer.writerow([sys_id("csv|2"), "", "cmdb_ci_linux_server", "", "", "", "2026-11-20 08:00:00", "1", ""])
    text.write(sys_id("csv|3") + ",short row\r\n")
    yield base + "cmdb_ci.csv", text.getvalue().encode(), \
        {"accepted": 1, "rejected": [{"code": "missing_field", "field": "name"}, {"code": "malformed_row"}],
         "format": "csv", "options": {"table": "cmdb_ci", "mapping": "cove.cmdb-csv/1", "site": "west"}}

    # COVE observation batches
    def batch(*changes, **envelope):
        records = []
        for change in changes:
            record = json.loads(json.dumps(OBSERVATION["records"][0]))
            record.update(change)
            records.append({k: v for k, v in record.items() if v is not None})
        return (json.dumps({**OBSERVATION, "records": records, **envelope}, indent=2) + "\n").encode()

    base = "observations/"
    yield base + "malformed-json.json", batch({}).replace(b'"revision": 1', b'"revision": 1 1'), \
        {"documentError": "malformed_document"}
    yield base + "missing-field.json", batch({}, {"recordId": None}), rejected("missing_field", "recordId")
    yield base + "incompatible-version.json", batch({}, schema="cove.observations/2"), {"documentError": "unsupported_schema"}
    yield base + "duplicate-row.json", batch({}, {}), {"accepted": 2, "rejected": [], "distinctRevisions": 1}
    yield base + "late-correction.json", batch({"revision": 2}, {"revision": 3, "observedAt": "2026-12-01T14:00:00Z"}), \
        {"accepted": 2, "rejected": [], "distinctRevisions": 2}
    yield base + "interrupted-truncated.json", batch({}, {"recordId": "flow-043"})[:-120], \
        {"documentError": "interrupted_transfer"}
    yield base + "unsupported-function.json", batch({}, {"recordId": "flow-043", "function": "issuerSignature"}), \
        rejected("invalid_value", "function")
    yield base + "prohibited-fields.json", batch({"private_key": PLANTED + "-9", "http_body": PLANTED + "-10"}), \
        {"accepted": 1, "rejected": [], "note": "Unlisted fields are ignored and must not appear in any output."}


# --- Output -----------------------------------------------------------------------

def expected():
    keys = [f"{WEST[c].db}/{WEST[c].run}/1" for c in BASELINE]
    flows = [{"nativeKey": key, "computer": c, "selectedGroup": group and group[0],
              "completion": "endpointConfirmed" if confirmed else "unconfirmed",
              "release": "OpenJDK|" + ("17.0.9" if c in JAVA_17 else "21.0.5")}
             for key, (c, (_, group, confirmed)) in zip(keys, BASELINE.items())]
    flows.append({"nativeKey": "west-lab/flow-042", "computer": "ws-017", "selectedGroup": "X25519",
                  "completion": "unknown", "release": "OpenJDK|17.0.9"})
    west, east = west_snapshot()["tables"], east_snapshot()["tables"]

    def counted(rows, duplicates=0, unresolved=0, **more):
        return {"rows": rows, "accepted": rows - duplicates, "rejected": 0, "duplicate": duplicates,
                "unresolved": unresolved, **more}

    baseline = list(baseline_events())
    kinds = {k: sum(e["type"] == k for e in baseline) for k in ("connection", "endpoint", "health", "policy")}
    return {
        "note": "Expected results for gate G1. All data is synthetic. Counts assume the import order below.",
        "window": {"from": "2026-12-01T00:00:00Z", "to": "2026-12-02T00:00:00Z"},
        "importOrder": ["west/cmdb-snapshot.json", "west/cipherazzi-baseline-a.jsonl", "west/observations-flow-042.json",
                        "west/cipherazzi-replay.jsonl", "west/cipherazzi-ambiguous.jsonl", "east/cmdb-snapshot.json",
                        "east/cipherazzi-east.jsonl"],
        "files": {
            "west/cmdb-snapshot.json": counted(sum(map(len, west.values())), adapter="cmdb.snapshot",
                                               byTable={k: len(v) for k, v in west.items()}),
            "west/cipherazzi-baseline-a.jsonl": counted(len(baseline), adapter="cipherazzi.publisher-jsonl", byType=kinds),
            "west/observations-flow-042.json": counted(1, adapter="cove.observations"),
            "west/cipherazzi-replay.jsonl": counted(2, 1, adapter="cipherazzi.publisher-jsonl",
                                                    secondImport=counted(2, 2)),
            "west/cipherazzi-ambiguous.jsonl": counted(2, 0, 2, adapter="cipherazzi.publisher-jsonl"),
            "east/cmdb-snapshot.json": counted(sum(map(len, east.values())), adapter="cmdb.snapshot",
                                               byTable={k: len(v) for k, v in east.items()}),
            "east/cipherazzi-east.jsonl": counted(len(list(east_events())), adapter="cipherazzi.publisher-jsonl"),
        },
        "west": {
            "site": "west",
            "payroll": {
                "serviceSysId": sys_id("west|service|Payroll"),
                "logicalFlows": 10, "classification": {"hybrid": 6, "classical": 3, "unknown": 1},
                "observedPqKeySelection": {"numerator": 6, "denominator": 10, "rate": 0.6},
                "endpointConfirmed": {"hybrid": 5, "classical": 2, "total": 7},
                "confirmedPqKeyEstablishment": {"numerator": 5, "denominator": 7},
                "notEndpointConfirmed": {"total": 3, "unconfirmed": 2, "unknown": 1},
                "classicalByRelease": {"OpenJDK|17.0.9": 3}, "flows": flows},
            "logicalFlowsAllServices": 12, "unresolved": 2,
            "unresolvedNativeKeys": [f"{e['database_id']}/{e['payload']['run_id']}/{e['payload']['flow_id']}"
                                     for e in ambiguous_events()],
        },
        "east": {
            "site": "east", "serviceSysId": sys_id("east|service|Benefits Portal"), "logicalFlows": 2,
            "classification": {"hybrid": 0, "classical": 2, "unknown": 0},
            "observedPqKeySelection": {"numerator": 0, "denominator": 2, "rate": 0.0},
            "endpointConfirmed": {"hybrid": 0, "classical": 1, "total": 1},
            "flows": [f"{s.db}/{s.run}/1" for s in EAST.values()]},
        "g2": {
            "note": "Gate G2. Window as above; scans and inventory imported before the metrics are read.",
            "importOrder": ["west/west-weekly-tls.nessus", "west/west-legacy-tls.nessus"],
            "exclusion": {"system": "Training Lab", "approvalReference": "FICTIONAL-EXC-014"},
            "coverage": {"population": 10, "excluded": 1, "eligible": 9, "full": 5, "partial": 2, "stale": 1, "unseen": 1,
                         "rate": 0.556,
                         "bySystem": {"Payroll": "partial", "Timekeeping": "partial", "HR Portal": "full",
                                      "Directory Services": "full", "Intranet": "full", "Document Archive": "full",
                                      "Service Desk": "full", "Benefits West": "unseen", "Legacy Reporting": "stale"}},
            "capability": {"offered": 2, "negative": 1, "conflicting": 0, "untested": 1, "eligible": 4, "rate": 0.5,
                           "byEndpoint": {HOST: "offered", "timekeeping.example.test": "offered",
                                          "hr-portal.example.test": "negative", "benefits-west.example.test": "untested"}},
            "baselineA": {"policy": "west/policy-fictional.json", "rule": "kx-clients", "result": "fail",
                          "findings": 1, "affectedClients": ["ws-018", "ws-019"],
                          "authenticationRule": {"rule": "auth-server", "result": "insufficientEvidence"}},
            "changeB": {"changeRecordedAt": "2026-12-02T08:00:00Z", "file": "west/cipherazzi-change-b.jsonl",
                        "freshConfirmedHybrid": 3, "result": "pass", "status": "verifiedClosed"},
            "regressionC": {"lateFile": "west/cipherazzi-late-before-change.jsonl", "lateReopens": False,
                            "file": "west/cipherazzi-regression-c.jsonl", "reopens": True, "reopenCount": 1,
                            "repeatImportCreatesDuplicate": False}},
        "replay": {"retransmittedNativeKey": keys[0], "updatedNativeKey": keys[1], "updatedRevision": 57},
    }


def pretty(value):
    return (json.dumps(value, indent=2, ensure_ascii=False) + "\n").encode()


def files():
    yield "payroll/west/cmdb-snapshot.json", pretty(west_snapshot())
    yield "payroll/east/cmdb-snapshot.json", pretty(east_snapshot())
    yield "payroll/west/cipherazzi-baseline-a.jsonl", lines(baseline_events())
    yield "payroll/west/cipherazzi-replay.jsonl", \
        lines([baseline_connection("ws-011"), baseline_connection("ws-012", 57, timedelta(minutes=5))])
    yield "payroll/west/cipherazzi-ambiguous.jsonl", lines(ambiguous_events())
    yield "payroll/east/cipherazzi-east.jsonl", lines(east_events())
    yield "payroll/west/observations-flow-042.json", pretty(OBSERVATION)
    yield "payroll/west/cipherazzi-change-b.jsonl", lines(change_b_events())
    yield "payroll/west/cipherazzi-late-before-change.jsonl", lines(late_events())
    yield "payroll/west/cipherazzi-regression-c.jsonl", lines(regression_events())
    weekly, legacy = scans()
    yield "payroll/west/west-weekly-tls.nessus", weekly.encode()
    yield "payroll/west/west-legacy-tls.nessus", legacy.encode()
    yield "payroll/west/policy-fictional.json", pretty(POLICY)
    yield "payroll/expected.json", pretty(expected())
    expectations = {}
    for path, content, outcome in malformed():
        yield "malformed/" + path, content
        expectations[path] = outcome
    yield "malformed/expected.json", pretty(expectations)


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parent.parent)
    out = parser.parse_args().out
    for path, content in files():
        target = out / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(content)


if __name__ == "__main__":
    main()
