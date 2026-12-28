#!/usr/bin/env python3
"""Writes COVE's synthetic owner-template fixtures (cove.facts/1 and its CSV templates).

Everything here is fictional. Times are fixed and digests are hashes of labels, so every run produces the same bytes.
System, service, segment and host names are those of fixtures/payroll/west. Python 3.10+, standard library only.

    python3 fixtures/facts/generate.py             # rewrites fixtures/facts/
    python3 fixtures/facts/generate.py --out DIR   # writes the same files to DIR
"""
import argparse
import csv
import hashlib
import io
import json
from pathlib import Path

GENERATED = "2026-12-01T18:00:00Z"
SOURCE = "west-facts"
FIXED = ["kind", "id", "subjectType", "subjectKey", "product", "release", "validFrom", "validTo", "reference", "evidenceState"]
TEMPLATES = Path(__file__).resolve().parent.parent.parent / "contracts" / "templates" / "facts"
CLIENT, BACKEND = "Payroll Client", "Payroll Server"


def sha256(label):
    return "sha256:" + hashlib.sha256(("cove-fixture|" + label).encode()).hexdigest()


def fact(kind, subject, attributes, release=None, id=None, state="declared", start=None, end=None, reference=None, product=None):
    subject_type, key = subject
    row = {"kind": kind, "id": id, "subjectType": subject_type, "subjectKey": key,
           "product": key if subject_type == "product" else product, "release": release,
           "validFrom": start, "validTo": end, "reference": reference, "evidenceState": state}
    return {**{k: v for k, v in row.items() if v is not None}, "attributes": {k: str(v) for k, v in attributes.items()}}


def system(name): return "system", name
def service(name): return "service", name
def segment(name): return "serviceSegment", name
def host(name): return "asset", name
def product(name): return "product", name
def person(name): return "person", "demo:" + name
def role(name): return "role", name


def facts():
    # Designations differ in every field, so that each filter can be tested on its own.
    yield fact("designation", system("Payroll"), {"highValue": "true", "mission": "Pay staff on time", "environment": "production",
               "impact": "high", "sensitivityEndDate": "2041-12-31", "approvedBy": "demo:owner.west"}, id="des-001", reference="GOV-EX-014")
    yield fact("designation", system("Timekeeping"), {"highValue": "false", "mission": "Pay staff on time", "environment": "production",
               "impact": "high", "sensitivityEndDate": "2033-12-31", "approvedBy": "demo:owner.time"}, id="des-002")
    yield fact("designation", system("HR Portal"), {"highValue": "true", "mission": "Staff records", "environment": "production",
               "impact": "moderate", "approvedBy": "demo:owner.hr"}, id="des-003")
    yield fact("designation", system("Training Lab"), {"highValue": "false", "mission": "Training", "environment": "test", "impact": "low"}, id="des-004")

    yield fact("softwareInstall", host("gw-payroll-01"), {"category": "cryptographicProvider", "publisher": "Example Crypto Works",
               "provider": "Example Crypto Module", "edition": "Server", "architecture": "x64", "installDate": "2026-05-04"},
               product="Example Crypto Module", release="3.1.4", reference="CHG-EX-0201")
    yield fact("softwareInstall", host("ws-011"), {"category": "product", "publisher": "Example Payroll Software", "architecture": "x64",
               "installDate": "2026-08-17"}, product=CLIENT, release="4.2.0")

    build = sha256("artifact|payroll-client-4.2.0")
    yield fact("buildDependency", product(CLIENT), {"artifactDigest": build, "dependencyName": "example-tls", "dependencyVersion": "2.8.1",
               "dependencyDigest": sha256("dependency|example-tls-2.8.1"), "dependencyType": "library", "buildId": "pc-4.2.0-1187"}, release="4.2.0")
    yield fact("buildDependency", product(CLIENT), {"artifactDigest": build, "dependencyName": "example-runtime-base", "dependencyVersion": "21.0.5",
               "dependencyDigest": sha256("dependency|example-runtime-base-21.0.5"), "dependencyType": "container", "buildId": "pc-4.2.0-1187"}, release="4.2.0")

    yield fact("storageProtection", system("Payroll"), {"dataSet": "Payroll ledger", "medium": "database", "encryptionAlgorithm": "AES-256-XTS",
               "keyReference": "label payroll-ledger-kek, version 7", "wrappingMethod": "RSA-OAEP-3072", "hsmReference": "hsm-west-01 slot 3",
               "hsmModel": "Example HSM 9000", "backupProtected": "true", "backupLocationClass": "off-site", "keyRotationDays": 365},
               reference="STD-EX-031")
    yield fact("storageProtection", system("Payroll"), {"dataSet": "Payroll ledger", "medium": "backup", "encryptionAlgorithm": "AES-256-GCM",
               "keyReference": "label payroll-backup-kek, version 2", "wrappingMethod": "AES-KW-256", "backupLocationClass": "off-site"})
    yield fact("storageProtection", host("app-legacy-01"), {"dataSet": "Report archive", "medium": "file share", "backupProtected": "false"})

    yield fact("signingTrust", system("Payroll"), {"purpose": "identity", "signer": "Example Test Issuing CA", "verifier": "gw-payroll-01",
               "trustAnchor": "Example Test Root CA", "signatureAlgorithm": "sha256WithRSAEncryption", "trustAnchorAlgorithm": "RSA-4096",
               "updatePath": "Group policy", "anchorUpdatable": "true"})
    yield fact("signingTrust", product(CLIENT), {"purpose": "software", "signer": "Example Payroll Software release signing",
               "verifier": "Workstation installer", "trustAnchor": "Example Code Signing Root", "signatureAlgorithm": "ECDSA-P256-SHA256",
               "trustAnchorAlgorithm": "ECDSA-P384", "updatePath": "Software distribution", "anchorUpdatable": "true"}, release="4.2.0")
    yield fact("signingTrust", product("Example Gateway Appliance"), {"purpose": "firmware", "signer": "Example Gateway Vendor",
               "verifier": "Boot loader", "trustAnchor": "Key fused in hardware", "signatureAlgorithm": "RSA-2048-SHA256",
               "trustAnchorAlgorithm": "RSA-2048", "updatePath": "Hardware replacement", "anchorUpdatable": "false"}, release="11.3")
    yield fact("signingTrust", product(CLIENT), {"purpose": "update", "signer": "Example Payroll Software update service",
               "verifier": "Payroll Client updater", "trustAnchor": "Pinned update key in the client", "signatureAlgorithm": "Ed25519",
               "updatePath": "New client release", "anchorUpdatable": "false"}, release="4.2.0")

    yield fact("dataLifetime", system("Payroll"), {"dataSet": "Payroll ledger", "protectUntil": "2041-12-31", "protectYears": 15,
               "exposedPath": "Clients → gateway", "replacementLeadDays": 270})
    # Owner input is missing on purpose: nobody has said how long this data must stay protected.
    yield fact("dataLifetime", system("HR Portal"), {"dataSet": "Staff records", "exposedPath": "Staff → HR portal", "replacementLeadDays": 120})

    yield fact("changePath", product(CLIENT), {"pathKind": "configuration", "leadDays": 14, "needsOutage": "false", "needsSupplier": "false",
               "needsEquipment": "false", "notes": "Enable the hybrid group in the client profile"}, release="5.0.0")
    yield fact("changePath", product(CLIENT), {"pathKind": "supplier", "leadDays": 120, "needsOutage": "false", "needsSupplier": "true",
               "needsEquipment": "false", "notes": "Needs release 5.0.0"}, release="4.2.0")
    yield fact("changePath", product(BACKEND), {"pathKind": "code", "leadDays": 60, "needsOutage": "true", "needsSupplier": "false",
               "needsEquipment": "false"}, release="9.4")
    yield fact("changePath", product("Example Gateway Appliance"), {"pathKind": "equipment", "leadDays": 270, "needsOutage": "true",
               "needsSupplier": "true", "needsEquipment": "true"}, release="11.3")

    yield fact("productLifecycle", product(CLIENT), {"edition": "Enterprise", "maintainer": "Example Payroll Software", "releaseDate": "2025-02-10",
               "endOfSupportDate": "2027-06-30", "endOfLifeDate": "2028-06-30", "supportCommitment": "Security fixes until end of support"}, release="4.2.0")
    # The support commitment is not known, so the attribute is absent.
    yield fact("productLifecycle", product("Example Gateway Appliance"), {"edition": "Standard", "maintainer": "Example Gateway Vendor",
               "releaseDate": "2021-09-01"}, release="11.3")

    yield fact("supplierResponse", product(CLIENT), {"supplier": "Example Payroll Software", "function": "keyEstablishment", "response": "plannedUpgrade",
               "explanation": "Hybrid key exchange ships in the next major release", "contact": "demo:supplier.payroll",
               "nextReviewDate": "2027-01-15", "targetRelease": "5.0.0", "committedDate": "2027-03-31"}, release="4.2.0", state="claimed", reference="SUP-EX-0001")
    yield fact("supplierResponse", product("Example Gateway Appliance"), {"supplier": "Example Gateway Vendor", "function": "firmwareVerification",
               "response": "noResponse", "contact": "demo:supplier.gateway", "nextReviewDate": "2027-01-15"}, release="11.3", state="claimed", reference="SUP-EX-0007")

    # "Gateway → backend" of the Payroll service has no row: nobody has been made responsible for it.
    yield fact("segmentResponsibility", segment("Clients → gateway"), {"party": "customer", "responsibility": "Client runtime and configuration",
               "organization": "Payroll Platform", "contact": "demo:owner.west", "agreementReference": "SLA-EX-100"}, start="2026-01-01")
    yield fact("segmentResponsibility", segment("Clients → gateway"), {"party": "provider", "responsibility": "Gateway endpoint configuration",
               "organization": "Example Hosting", "contact": "demo:provider.gateway", "agreementReference": "SLA-EX-100"}, start="2026-01-01", end="2027-12-31")

    yield fact("moduleValidation", product("Example Crypto Module"), {"validationReference": "FICTIONAL-CERT-0001", "standard": "FIPS 140-3",
               "moduleName": "Example Crypto Module", "moduleVersion": "3.1.4", "operatingEnvironment": "Example Linux 9 on x86-64 with AES-NI",
               "mode": "approved", "status": "active", "assuranceReviewDate": "2026-09-15", "assuranceReviewer": "demo:assurance.west",
               "sunsetDate": "2031-09-14", "approvedAlgorithms": "AES-GCM, ML-KEM KeyGen, ML-KEM EncapDecap, ML-DSA SigGen, ML-DSA SigVer"}, release="3.1.4 build 2207")
    yield fact("moduleValidation", product("Example HSM 9000"), {"standard": "FIPS 140-3", "moduleName": "Example HSM 9000 firmware",
               "moduleVersion": "7.0.2", "status": "in process"}, release="7.0.2")

    yield fact("pilotResult", service("Payroll"), {"clientBuild": "Payroll Client 5.0.0-rc1", "serverBuild": "Payroll Server 9.5-b12",
               "algorithm": "X25519MLKEM768", "outcome": "passed", "latencyMsP50": 24, "latencyMsP95": 61, "baselineLatencyMsP50": 22,
               "clientHelloBytes": 1720, "serverFlightBytes": 5230, "fallbackObserved": "false",
               "rollbackCriteria": "Error rate above 1 percent for 15 minutes", "rolledBack": "false", "testedAt": "2026-11-18"}, state="tested", reference="PILOT-EX-01")
    yield fact("pilotResult", service("Payroll"), {"clientBuild": "Payroll Client 5.0.0-rc1", "serverBuild": "Payroll Server 9.4",
               "algorithm": "X25519MLKEM768", "outcome": "failed", "latencyMsP50": 23, "latencyMsP95": 88, "baselineLatencyMsP50": 22,
               "clientHelloBytes": 1720, "serverFlightBytes": 4110, "fallbackObserved": "true",
               "rollbackCriteria": "Any selection of a classical group", "rolledBack": "true", "testedAt": "2026-11-19"}, state="tested", reference="PILOT-EX-02")

    yield fact("trainingRequirement", role("Cryptography owner"), {"course": "PQ-101", "dueWithinDays": 90})
    yield fact("trainingRequirement", role("Cryptography owner"), {"course": "PQ-201", "dueWithinDays": 180})
    yield fact("trainingRequirement", role("Service operator"), {"course": "PQ-101", "dueWithinDays": 90})
    yield fact("roleAssignment", person("owner.west"), {"role": "Cryptography owner", "team": "Payroll Platform"}, start="2026-01-01")
    yield fact("roleAssignment", person("operator.west"), {"role": "Service operator", "team": "Payroll Platform"}, start="2026-03-01")
    # One tunnel with an additional post-quantum exchange, one with only a post-quantum preshared key, one with a choice of two classical groups.
    yield fact("vpnTunnel", host("gw-payroll-01"), {"tunnelName": "Branch office east", "localGateway": "192.0.2.10", "remoteGateway": "198.51.100.20",
               "ikeVersion": 2, "keyExchange": "group19", "additionalKeyExchanges": "ML-KEM-768", "authentication": "rsa", "encryption": "AES-256-GCM",
               "integrity": "HMAC-SHA2-384", "usesPresharedKey": "no", "postQuantumPresharedKey": "no", "lifetimeSeconds": 14400}, reference="NET-EX-011")
    yield fact("vpnTunnel", host("gw-payroll-01"), {"tunnelName": "Bank connection", "localGateway": "192.0.2.10", "remoteGateway": "203.0.113.40",
               "ikeVersion": 2, "keyExchange": "group20", "authentication": "ecdsa", "encryption": "AES-256-GCM", "integrity": "HMAC-SHA2-384",
               "usesPresharedKey": "no", "postQuantumPresharedKey": "yes", "lifetimeSeconds": 28800}, reference="NET-EX-012")
    yield fact("vpnTunnel", system("Payroll"), {"tunnelName": "Backup site", "remoteGateway": "backup.example.test", "ikeVersion": 1,
               "keyExchange": "group14; group5", "authentication": "presharedKey", "usesPresharedKey": "yes"})
    # demo:owner.west has not taken PQ-201, which the role requires.
    yield fact("trainingAttendance", person("owner.west"), {"course": "PQ-101", "completedOn": "2026-04-22", "provider": "Example Academy"})
    yield fact("trainingAttendance", person("operator.west"), {"course": "PQ-101", "completedOn": "2026-05-06", "provider": "Example Academy"})


GAPS = {
    "missingCourses": [{"person": "demo:owner.west", "role": "Cryptography owner", "course": "PQ-201"}],
    "unassignedSegments": [{"service": "Payroll", "segment": "Gateway → backend"}],
    "missingProtectUntil": [{"system": "HR Portal", "dataSet": "Staff records"}],
    "unknownSupportCommitment": [{"product": "Example Gateway Appliance", "release": "11.3"}],
    "noSupplierResponse": [{"product": "Example Gateway Appliance", "release": "11.3", "function": "firmwareVerification"}],
    "fallbackObserved": [{"clientBuild": "Payroll Client 5.0.0-rc1", "serverBuild": "Payroll Server 9.4"}],
}


def document(rows, **more):
    return {"schema": "cove.facts/1", "sourceId": SOURCE, "generatedAt": GENERATED, **more, "facts": rows}


def as_json(value):
    return (json.dumps(value, indent=2, ensure_ascii=False) + "\n").encode()


def as_csv(header, rows):
    out = io.StringIO()
    writer = csv.writer(out, lineterminator="\r\n")
    writer.writerow(header)
    writer.writerows([{**r, **r["attributes"]}.get(c, "") for c in header] for r in rows)
    return out.getvalue().encode()


def planted(n):
    """A value that must never appear in anything COVE produces. Repetitive, so that the secret scanner does not mistake it for a key."""
    return f"PLANTED-PLANTED-{n:02d}"


def malformed():
    """Yields (path, bytes, expectation). schemaRejects says whether the published JSON Schema refuses the file as well."""
    good = fact("dataLifetime", system("Payroll"), {"dataSet": "Payroll ledger", "protectUntil": "2041-12-31"})
    storage = fact("storageProtection", system("Payroll"), {"dataSet": "Payroll ledger", "medium": "database"})
    pilot = fact("pilotResult", service("Payroll"), {"clientBuild": "c1", "serverBuild": "s1", "outcome": "passed", "testedAt": "2026-11-18"}, state="tested")

    def change(row, **fields):
        return {k: v for k, v in {**row, **fields}.items() if v is not None}

    def attribute(row, **fields):
        return {**row, "attributes": {k: v for k, v in {**row["attributes"], **fields}.items() if v is not None}}

    def refused(name, code, content, schema=True):
        return name, content if isinstance(content, bytes) else as_json(content), {"documentError": code, **({"schemaRejects": True} if schema else {})}

    def rows(name, items, accepted, rejected, schema=True):
        return name, as_json(document(items)), {"accepted": accepted, "rejected": [{"code": c, "field": f} for c, f in rejected], "schemaRejects": schema}

    yield refused("truncated.json", "interrupted_transfer", as_json(document([good]))[:-40], schema=False)
    yield refused("incompatible-version.json", "unsupported_schema", {**document([good]), "schema": "cove.facts/2"})
    yield refused("local-time.json", "invalid_value", {**document([good]), "generatedAt": "2026-12-01T18:00:00+02:00"})
    yield refused("unknown-field.json", "malformed_document", document([good, change(good, note=planted(1))]))
    yield refused("unknown-attribute.json", "malformed_document", document([good, attribute(good, comment=planted(2))]))
    yield refused("attribute-of-another-kind.json", "malformed_document", document([good, attribute(good, hsmReference=planted(3))]))
    yield refused("secret-attribute.json", "prohibited_content", document([good, attribute(storage, hsmPassword=planted(4))]))
    yield refused("nested-secret.json", "prohibited_content", document([good, attribute(storage, dataSet={"privateKey": planted(5)})]))
    yield refused("secret-envelope.json", "prohibited_content", document([good], accessToken=planted(6)))
    yield rows("key-material.json", [
        attribute(storage, keyReference="-----BEGIN PLANTED EXAMPLE"),
        attribute(storage, hsmReference="00" * 32),
        attribute(storage, keyReference="label payroll-ledger-kek"),
    ], 1, [("prohibited_content", "attributes.keyReference"), ("prohibited_content", "attributes.hsmReference")])
    yield rows("bad-values.json", [
        change(good, kind="wish"), change(good, subjectType="person"), change(good, subjectKey=" "),
        attribute(good, protectUntil="31/12/2041"), attribute(good, protectYears="-5"), attribute(storage, backupProtected="yes"),
        attribute(storage, keyRotationDays=365), attribute(pilot, outcome="great"), attribute(pilot, serverBuild=None),
        change(good, validFrom="2026-02-30"),
    ], 0, [("invalid_value", "kind"), ("invalid_value", "subjectType"), ("missing_field", "subjectKey"),
           ("invalid_value", "attributes.protectUntil"), ("invalid_value", "attributes.protectYears"), ("invalid_value", "attributes.backupProtected"),
           ("invalid_value", "attributes.keyRotationDays"), ("invalid_value", "attributes.outcome"), ("missing_field", "attributes.serverBuild"),
           ("invalid_value", "validFrom")])
    yield rows("promoted-state.json", [
        change(good, evidenceState="observed"), change(good, evidenceState="tested"), attribute(pilot, testedAt=None),
        fact("supplierResponse", product(CLIENT), {"supplier": "Example Payroll Software", "response": "supported"}, state="declared"), pilot,
    ], 1, [("evidence_state_not_permitted", "evidenceState")] * 4)
    yield rows("contradiction.json", [good, good, attribute(good, protectUntil="2035-12-31")], 2, [("ambiguous_revision", "id")], schema=False)

    header = (TEMPLATES / "dataLifetime.csv").read_text(encoding="utf-8").strip().split(",")
    storage_header = (TEMPLATES / "storageProtection.csv").read_text(encoding="utf-8").strip().split(",")
    yield refused("unknown-column.csv", "malformed_document", as_csv([*header, "comment"], [attribute(good, comment=planted(7))]), schema=False)
    yield refused("missing-column.csv", "malformed_document", as_csv(header[:-1], [good]), schema=False)
    yield refused("secret-column.csv", "prohibited_content", as_csv([*storage_header, "unlockPassword"], [attribute(storage, unlockPassword=planted(8))]), schema=False)
    tunnel = fact("vpnTunnel", host("gw-payroll-01"), {"tunnelName": "Backup site", "keyExchange": "group14"})
    tunnel_header = (TEMPLATES / "vpnTunnel.csv").read_text(encoding="utf-8").strip().split(",")
    yield refused("tunnel-key-column.csv", "prohibited_content", as_csv([*tunnel_header, "psk"], [attribute(tunnel, psk=planted(9))]), schema=False)
    yield ("wrong-kind.csv", as_csv(header, [good, change(good, kind="designation"), change(good, kind="")]),
           {"accepted": 1, "rejected": [{"code": "invalid_value", "field": "kind"}, {"code": "missing_field", "field": "kind"}]})


def files():
    rows = list(facts())
    kinds = sorted({r["kind"] for r in rows})
    yield "west/facts.json", as_json(document(rows))
    listed = {"west/facts.json": {"rows": len(rows), "accepted": len(rows), "rejected": 0, "adapter": "cove.facts"}}
    for kind in kinds:
        header = (TEMPLATES / f"{kind}.csv").read_text(encoding="utf-8").strip().split(",")
        mine = [r for r in rows if r["kind"] == kind]
        yield f"west/csv/{kind}.csv", as_csv(header, mine)
        listed[f"west/csv/{kind}.csv"] = {"rows": len(mine), "accepted": len(mine), "rejected": 0, "adapter": "cove.facts",
                                          "format": "csv", "options": {"generatedAt": GENERATED}}
    yield "expected.json", as_json({
        "note": "Expected results for the owner templates. All data is synthetic. The CSV files repeat facts.json: both forms give the same keys and digests, so import either one.",
        "sourceId": SOURCE, "generatedAt": GENERATED, "total": len(rows),
        "byKind": {kind: sum(r["kind"] == kind for r in rows) for kind in kinds}, "gaps": GAPS, "files": listed})
    outcomes = {}
    for path, content, outcome in malformed():
        yield "malformed/" + path, content
        outcomes[path] = outcome
    yield "malformed/expected.json", as_json(outcomes)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parent)
    out = parser.parse_args().out
    for path, content in files():
        target = out / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(content)


if __name__ == "__main__":
    main()
