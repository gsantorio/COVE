#!/usr/bin/env python3
"""Writes COVE's synthetic cove.adcs-export/1 fixtures.

Everything here is fictional. Times are fixed and identifiers are hashes of labels,
so every run produces the same bytes. Python 3.10+, standard library only.

    python3 fixtures/adcs/generate.py             # rewrites fixtures/adcs/
    python3 fixtures/adcs/generate.py --out DIR   # writes the same files to DIR
"""
import argparse
import csv
import hashlib
import io
import json
from pathlib import Path

CA = "West Lab Issuing CA (synthetic)"
SCHEMA = "cove.adcs-export/1"
EXPORTED = "2026-12-01T04:00:00Z"
COLUMNS = ["caName", "requestId", "serialNumber", "sha256", "subjectCommonName", "subject", "subjectAlternativeNames", "issuerCommonName", "issuer",
           "issuerSha256", "subjectKeyAlgorithm", "subjectKeyBits", "subjectKeyParameters", "signatureAlgorithm", "notBefore", "notAfter", "template",
           "status", "revokedAt", "revocationReason"]


def digest(label):
    return hashlib.sha256(("cove-fixture|" + label).encode()).hexdigest()


def planted(n):
    """A value that must never appear in anything COVE produces. Repetitive, so that the secret scanner does not mistake it for a key."""
    return f"PLANTED-PLANTED-{n:02d}"


def certificate(request, name, fingerprint, key=("RSA", 2048, None), template="West Lab Web Server", **more):
    algorithm, bits, parameters = key
    row = {
        "caName": CA, "requestId": request, "serialNumber": "5c" + digest(f"serial|{request}")[:30], "sha256": fingerprint,
        "subjectCommonName": name, "subject": f"CN={name}, O=West Lab (synthetic)", "subjectAlternativeNames": [name],
        "issuerCommonName": CA, "issuer": f"CN={CA}, DC=west, DC=example, DC=test", "issuerSha256": digest("certificate|west-lab-issuing-ca"),
        "subjectKeyAlgorithm": algorithm, "subjectKeyBits": bits, "subjectKeyParameters": parameters, "signatureAlgorithm": "sha256RSA",
        "notBefore": "2026-06-01T08:00:00Z", "notAfter": "2027-06-01T08:00:00Z", "template": template, "status": "issued", **more}
    return {k: v for k, v in row.items() if v is not None}


# The first fingerprint is the one that the Payroll flows present.
PAYROLL = certificate(1041, "payroll.example.test", digest("certificate|payroll.example.test"))
GATEWAY = certificate(1042, "gw-payroll-01.west.example.test", digest("certificate|gw-payroll-01-management"), ("ECC", 256, "ECDSA_P256"))
CLIENT = certificate(1043, "ws-011.west.example.test", digest("certificate|ws-011-client"), template="West Lab Workstation")
REVOKED = {**CLIENT, "status": "revoked", "revokedAt": "2026-12-03T14:05:09.25Z", "revocationReason": "superseded"}
BINDING = {"sha256": PAYROLL["sha256"], "hostname": "payroll.example.test", "port": 443, "role": "serverLeaf"}


def export(certificates, bindings=None, **more):
    document = {"schema": SCHEMA, "exportedAt": EXPORTED, **more, "certificates": certificates}
    return document if bindings is None else {**document, "bindings": bindings}


def without(row, field):
    return {k: v for k, v in row.items() if k != field}


def table(rows, columns):
    out = io.StringIO()
    writer = csv.writer(out, lineterminator="\r\n")
    writer.writerow(columns)
    for row in rows:
        writer.writerow([";".join(v) if isinstance(v := row.get(c, ""), list) else v for c in columns])
    return out.getvalue()


def files():
    rows = [PAYROLL, GATEWAY, CLIENT]
    documents = {
        "west-issuing-ca.json": export(rows, [BINDING]),
        "west-issuing-ca.revoked-later.json": export([PAYROLL, GATEWAY, REVOKED], [BINDING], exportedAt="2026-12-08T04:00:00Z"),
        "west-certificates.options.json": {"schema": SCHEMA, "exportedAt": EXPORTED, "table": "certificates"},
        "west-bindings.options.json": {"schema": SCHEMA, "exportedAt": EXPORTED, "table": "bindings"},
        "malformed/private-key-field.json": export([PAYROLL, {**GATEWAY, "privateKey": planted(1)}]),
        "malformed/request-body-field.json": export([{**PAYROLL, "Request.RawRequest": planted(2)}]),
        "malformed/secret-value.json": export([PAYROLL, {**GATEWAY, "template": "password=" + planted(3)}, {**CLIENT, "subject": "MII" + "Synthetic" * 6}]),
        "malformed/bad-rows.json": export([
            PAYROLL, without(GATEWAY, "sha256"), {**GATEWAY, "sha256": "ab" * 20}, {**GATEWAY, "notAfter": "2027-06-01 08:00:00"},
            {**GATEWAY, "notAfter": "2026-05-01T08:00:00Z"}, {**GATEWAY, "revocationReason": "superseded"}, {**GATEWAY, "unlisted": planted(4)}, 7]),
        "malformed/incompatible-version.json": export([PAYROLL], schema="cove.adcs-export/2"),
    }
    texts = {name: json.dumps(value, indent=2, ensure_ascii=False) + "\n" for name, value in documents.items()}
    full = texts["west-issuing-ca.json"]
    texts["malformed/interrupted-truncated.json"] = full[:len(full) * 2 // 3]
    texts["west-certificates.csv"] = table(rows, COLUMNS)
    texts["west-bindings.csv"] = table([BINDING], list(BINDING))
    texts["malformed/private-key-column.csv"] = table([{**PAYROLL, "PrivateKey": planted(5)}], [*COLUMNS, "PrivateKey"])
    texts["malformed/unlisted-column.csv"] = table([{**PAYROLL, "Request Disposition Message": planted(6)}], [*COLUMNS, "Request Disposition Message"])
    return texts


def write(out):
    for name, text in files().items():
        path = out / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.encode())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parent)
    write(parser.parse_args().out)
