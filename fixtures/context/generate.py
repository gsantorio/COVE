#!/usr/bin/env python3
"""Writes COVE's synthetic cove.context/1 fixtures.

Everything here is fictional. Times are fixed and fingerprints are hashes of labels,
so every run produces the same bytes. Python 3.10+, standard library only.

    python3 fixtures/context/generate.py             # rewrites fixtures/context/
    python3 fixtures/context/generate.py --out DIR   # writes the same files to DIR
"""
import argparse
import hashlib
import json
from pathlib import Path


def digest(label):
    return hashlib.sha256(("cove-fixture|" + label).encode()).hexdigest()


def planted(n):
    """A value that must never appear in anything COVE produces. Repetitive, so that the secret scanner does not mistake it for a key."""
    return f"PLANTED-PLANTED-{n:02d}"


STATEMENT = {
    "statementId": "payroll-client-4.2.0-upgrade", "supplier": "Example Payroll Software", "product": "Payroll Client", "release": "4.2.0",
    "statementKind": "plannedUpgrade", "targetRelease": "5.0.0", "committedDate": "2027-03-31",
    "capability": "Hybrid post-quantum key exchange", "reference": "SUP-EX-0001",
}
# The malformed files keep the bytes they always had, except the duplicate, which repeats the good file's rows.
OLD_STATEMENT = {**STATEMENT, "capability": "Hybrid post-quantum key establishment"}
CERTIFICATE = {
    "sha256": digest("certificate|payroll-issued-2026"), "origin": "issued", "subjectCommonName": "payroll.example.test",
    "subjectAlternativeNames": ["payroll.example.test"], "issuerCommonName": "Example Test Issuing CA",
    "issuerSha256": digest("certificate|example-test-issuing-ca"), "serialNumber": "5e0a02",
    "notBefore": "2026-06-01T00:00:00Z", "notAfter": "2027-06-01T00:00:00Z", "subjectKeyAlgorithm": "RSA", "subjectKeyBits": 2048,
    "signatureAlgorithm": "sha256WithRSAEncryption", "template": "Example Web Server",
}


def context(statements=(), certificates=(), **more):
    return {"schema": "cove.context/1", "sourceId": "west-context", "generatedAt": "2026-11-30T16:00:00Z", **more,
            "supplierStatements": list(statements), "certificates": list(certificates)}


def without(row, field):
    return {k: v for k, v in row.items() if k != field}


def documents():
    yield "payroll-context-west.json", context([STATEMENT], [CERTIFICATE])
    yield "late-correction.json", context([{**STATEMENT, "committedDate": "2027-06-30"}], [CERTIFICATE], generatedAt="2026-12-15T16:00:00Z")
    # In each of these the good row must survive the bad ones.
    yield "malformed/pem-body.json", context([OLD_STATEMENT], [
        {**CERTIFICATE, "pem": planted(1)},
        {**CERTIFICATE, "template": f"-----BEGIN {planted(2)}"},
        {**CERTIFICATE, "template": "MII" + "Synthetic" * 6}])
    yield "malformed/private-key-field.json", context([OLD_STATEMENT, {**OLD_STATEMENT, "supplier": "password=" + planted(3)}], [
        {**CERTIFICATE, "privateKey": planted(4)}, {**CERTIFICATE, "extra": {"private_key": planted(5)}}])
    yield "malformed/prohibited-document-field.json", context([OLD_STATEMENT], [], privateKey=planted(6))
    yield "malformed/bad-date.json", context([{**OLD_STATEMENT, "committedDate": "31/03/2027"}, OLD_STATEMENT], [
        {**CERTIFICATE, "notAfter": "2027-06-01"}, {**CERTIFICATE, "notAfter": "2026-05-01T00:00:00Z"}])
    yield "malformed/missing-field.json", context([without(OLD_STATEMENT, "supplier"), OLD_STATEMENT], [without(CERTIFICATE, "sha256"), without(CERTIFICATE, "origin")])
    yield "malformed/unlisted-field.json", context([{**OLD_STATEMENT, planted(7): planted(8)}, OLD_STATEMENT])
    yield "malformed/incompatible-version.json", context([OLD_STATEMENT], schema="cove.context/2")
    yield "malformed/duplicate.json", context([STATEMENT, STATEMENT], [CERTIFICATE, CERTIFICATE])


def write(out):
    texts = {name: json.dumps(value, indent=2, ensure_ascii=False) + "\n" for name, value in documents()}
    full = json.dumps(context([OLD_STATEMENT], [CERTIFICATE]), indent=2, ensure_ascii=False) + "\n"
    texts["malformed/interrupted-truncated.json"] = full[:len(full) * 2 // 3]
    for name, text in texts.items():
        path = out / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.encode())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parent)
    write(parser.parse_args().out)
