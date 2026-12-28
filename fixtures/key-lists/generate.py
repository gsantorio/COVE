#!/usr/bin/env python3
"""Writes synthetic key lists in the shapes that the command lines of AWS KMS, Azure Key Vault and Google Cloud KMS print.

Everything here is fictional: no key, account or vault exists. The shapes are those of the pages named in docs/connectors/key-lists.md.
Every run produces the same bytes. Python 3.10+, standard library only.

    python3 fixtures/key-lists/generate.py             # rewrites fixtures/key-lists/
    python3 fixtures/key-lists/generate.py --out DIR   # writes the same files to DIR
"""
import argparse
import base64
import hashlib
import json
from pathlib import Path

ACCOUNT, REGION = "111122223333", "us-west-2"
VAULT = "https://example-west.vault.example.test"
RING = "projects/example-west/locations/europe-west4/keyRings/payroll"


def text(*values):
    """As a command run once for each key writes it: one JSON value after the other."""
    return "".join(json.dumps(value, indent=4) + "\n" for value in values)


def made_up(label, size):
    """Bytes of the right length that belong to no key."""
    out, n = b"", 0
    while len(out) < size:
        out += hashlib.sha256(f"cove-fixture|{label}|{n}".encode()).digest()
        n += 1
    return base64.urlsafe_b64encode(b"\xc1" + out[1:size]).decode().rstrip("=")


def aws():
    keys = [
        ("1111", "SYMMETRIC_DEFAULT", "ENCRYPT_DECRYPT", "Enabled", "AWS_KMS"),
        ("2222", "RSA_3072", "SIGN_VERIFY", "Enabled", "AWS_KMS"),
        ("3333", "ML_DSA_65", "SIGN_VERIFY", "Enabled", "AWS_KMS"),
        ("4444", "ECC_NIST_P384", "KEY_AGREEMENT", "PendingDeletion", "AWS_KMS"),
        ("5555", "SYMMETRIC_DEFAULT", "ENCRYPT_DECRYPT", "Enabled", "AWS_CLOUDHSM"),
        ("6666", "ML_KEM_1024", "ENCAPSULATE_DECAPSULATE", "Enabled", "AWS_KMS"),
        ("7777", "ML_DSA_99", "SIGN_VERIFY", "Enabled", "AWS_KMS"),
    ]
    ids = {short: f"{short}abcd-12ab-34cd-56ef-1234567890ab" for short, *_ in keys}
    arn = lambda short: f"arn:aws:kms:{REGION}:{ACCOUNT}:key/{ids[short]}"
    values = [{"Keys": [{"KeyId": ids[s], "KeyArn": arn(s)} for s, *_ in keys]}]
    for short, spec, usage, state, origin in keys:
        values.append({"KeyMetadata": {
            "AWSAccountId": ACCOUNT, "KeyId": ids[short], "Arn": arn(short), "CreationDate": "2025-03-04T10:15:30.123000+00:00", "Enabled": state == "Enabled",
            "Description": "Made up", "KeyUsage": usage, "KeyState": state, "Origin": origin, "KeyManager": "CUSTOMER", "CustomerMasterKeySpec": spec, "KeySpec": spec, "MultiRegion": False,
            **({"CurrentKeyMaterialId": hashlib.sha256(short.encode()).hexdigest()} if spec == "SYMMETRIC_DEFAULT" else {})}})
    values.append({"KeyId": arn("1111"), "KeyRotationEnabled": True, "RotationPeriodInDays": 365, "NextRotationDate": "2027-03-04T10:15:30.123000+00:00"})
    values.append({"KeyId": ids["5555"], "KeyRotationEnabled": False})
    values.append({"Aliases": [
        {"AliasName": "alias/payroll-ledger", "AliasArn": f"arn:aws:kms:{REGION}:{ACCOUNT}:alias/payroll-ledger", "TargetKeyId": ids["1111"]},
        {"AliasName": "alias/aws/unused", "AliasArn": f"arn:aws:kms:{REGION}:{ACCOUNT}:alias/aws/unused"}]})
    return text(*values)


def azure_attributes(size=None):
    return {"created": "2024-06-01T08:00:00+00:00", "enabled": True, "expires": None, "exportable": False, "hsmPlatform": "2", "keySize": size, "notBefore": None,
            "recoverableDays": 90, "recoveryLevel": "Recoverable", "updated": "2024-06-01T08:00:00+00:00"}


def azure_list():
    return text([{"attributes": azure_attributes(), "kid": f"{VAULT}/keys/{name}", "managed": None, "name": name, "releasePolicy": None, "tags": tags}
                 for name, tags in (("payroll-backup", {"cove-system": "Payroll"}), ("code-signing", None), ("only-listed", None))])


def azure_show():
    def key(name, kty, tags=None, **members):
        empty = {m: None for m in ("crv", "d", "dp", "dq", "e", "k", "n", "p", "q", "qi", "t", "x", "y")}
        return {"attributes": azure_attributes(), "key": {**empty, "kid": f"{VAULT}/keys/{name}/{hashlib.md5(name.encode()).hexdigest()}", "kty": kty, **members}, "managed": None, "releasePolicy": None, "tags": tags}
    return text(
        key("payroll-backup", "RSA-HSM", {"cove-system": "Payroll", "contact": "made up"}, keyOps=["wrapKey", "unwrapKey"], n=made_up("payroll-backup", 384), e="AQAB"),
        key("code-signing", "EC", keyOps=["sign", "verify"], crv="P-256", x=made_up("x", 32), y=made_up("y", 32)))


def google():
    def key(name, purpose, algorithm, level="SOFTWARE", labels=None, primary=False, **more):
        path = f"{RING}/cryptoKeys/{name}"
        first = {"primary": {"algorithm": algorithm, "createTime": "2025-01-02T03:04:05.123456789Z", "name": path + "/cryptoKeyVersions/1", "protectionLevel": level, "state": "ENABLED"}} if primary else {}
        return {"createTime": "2025-01-02T03:04:05.123456789Z", "destroyScheduledDuration": "2592000s", **({"labels": labels} if labels else {}), "name": path, **first, "purpose": purpose,
                "versionTemplate": {"algorithm": algorithm, "protectionLevel": level}, **more}
    return text([
        key("ledger", "ENCRYPT_DECRYPT", "GOOGLE_SYMMETRIC_ENCRYPTION", "HSM", {"cove-system": "payroll"}, True, rotationPeriod="7776000s", nextRotationTime="2026-12-30T00:00:00Z"),
        key("release", "ASYMMETRIC_SIGN", "RSA_SIGN_PSS_4096_SHA512", "HSM"),
        key("exchange", "KEY_ENCAPSULATION", "KEM_XWING"),
        key("firmware", "ASYMMETRIC_SIGN", "PQ_SIGN_SLH_DSA_SHA2_128S"),
        key("outside", "ENCRYPT_DECRYPT", "EXTERNAL_SYMMETRIC_ENCRYPTION", "EXTERNAL", None, True)])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parent)
    out = parser.parse_args().out
    for name, content in {"aws.json": aws(), "azure-list.json": azure_list(), "azure-show.json": azure_show(), "google.json": google()}.items():
        (out / name).write_text(content, encoding="utf-8", newline="\n")
