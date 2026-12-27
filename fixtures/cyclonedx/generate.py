#!/usr/bin/env python3
"""Writes COVE's synthetic CycloneDX fixtures.

Everything here is fictional. Times are fixed and digests are hashes of labels, so
every run produces the same bytes. Python 3.10+, standard library only.

    python3 fixtures/cyclonedx/generate.py             # rewrites fixtures/cyclonedx/
    python3 fixtures/cyclonedx/generate.py --out DIR   # writes the same files to DIR
"""
import argparse
import base64
import copy
import hashlib
import json
import uuid
from pathlib import Path

ROOT = "pkg:generic/payroll-client@4.2.0"
CRYPT = "pkg:generic/examplecrypt@3.1.0"
JSON_LIB = "pkg:generic/examplejson@2.4.1"
ENTROPY = "pkg:generic/example-entropy@1.0.0"   # never defined: the unresolved reference
SERIAL = {"1.6": "urn:uuid:5f1c0e52-6a34-4c1b-9d27-0c0be0a16001", "1.7": "urn:uuid:5f1c0e52-6a34-4c1b-9d27-0c0be0a17001"}


def digest(label):
    return hashlib.sha256(("cove-fixture|" + label).encode()).hexdigest()


def sha256(label):
    return [{"alg": "SHA-256", "content": digest(label)}]


def algorithm(name, ref, primitive, oid, functions, classical, quantum, **more):
    properties = {"primitive": primitive, **more, "executionEnvironment": "software-plain-ram", "cryptoFunctions": functions,
                  "classicalSecurityLevel": classical, "nistQuantumSecurityLevel": quantum}
    return {"type": "cryptographic-asset", "bom-ref": ref, "name": name,
            "cryptoProperties": {"assetType": "algorithm", "algorithmProperties": properties, "oid": oid}}


def payroll(spec):
    v17 = spec == "1.7"
    curve = {"ellipticCurve": "other/Curve25519"} if v17 else {"curve": "Curve25519"}
    family = (lambda name: {"algorithmFamily": name}) if v17 else (lambda name: {})
    algorithms = [
        algorithm("ML-KEM-768", "crypto/algorithm/ml-kem-768", "kem", "2.16.840.1.101.3.4.4.2", ["keygen", "encapsulate", "decapsulate"], 192, 3,
                  **family("ML-KEM"), parameterSetIdentifier="768"),
        algorithm("X25519", "crypto/algorithm/x25519", "key-agree", "1.3.101.110", ["keygen", "keyderive"], 128, 0, **curve),
        algorithm("RSA-2048", "crypto/algorithm/rsa-2048", "signature", "1.2.840.113549.1.1.11", ["sign", "verify"], 112, 0,
                  **family("RSASSA-PKCS1"), parameterSetIdentifier="2048", padding="pkcs1v15"),
        algorithm("AES-256-GCM", "crypto/algorithm/aes-256-gcm", "ae", "2.16.840.1.101.3.4.1.46", ["encrypt", "decrypt"], 256, 5,
                  **family("AES"), parameterSetIdentifier="256", mode="gcm"),
        algorithm("SHA-384", "crypto/algorithm/sha-384", "hash", "2.16.840.1.101.3.4.2.2", ["digest"], 192, 4,
                  **family("SHA-2"), parameterSetIdentifier="384"),
    ]
    refs = [a["bom-ref"] for a in algorithms]
    suites = [
        {"name": "TLS_AES_256_GCM_SHA384", "algorithms": [refs[3], refs[4]], "identifiers": ["0x13", "0x02"]},
        {"name": "TLS_AES_128_GCM_SHA256", "identifiers": ["0x13", "0x01"]},
    ]
    certificate = {"subjectName": "CN=payroll.example.test", "issuerName": "CN=Example Test Issuing CA",
                   "notValidBefore": "2026-06-01T00:00:00Z", "notValidAfter": "2027-06-01T00:00:00Z",
                   "signatureAlgorithmRef": refs[2], "subjectPublicKeyRef": "crypto/material/payroll-public", "certificateFormat": "X.509"}
    if v17:
        suites[0]["tlsGroups"] = ["X25519MLKEM768", "x25519"]
        certificate = {"serialNumber": "5e0a01", **certificate, "certificateFileExtension": "crt",
                       "fingerprint": {"alg": "SHA-256", "content": digest("certificate|payroll-client-declared")},
                       "certificateState": [{"state": "active"}]}
    else:
        certificate["certificateExtension"] = "crt"
    components = [
        {"type": "library", "bom-ref": CRYPT, "supplier": {"name": "Example Crypto Project"}, "name": "examplecrypt", "version": "3.1.0",
         "hashes": sha256("artifact|examplecrypt-3.1.0"), "licenses": [{"license": {"id": "Apache-2.0"}}], "purl": CRYPT,
         "externalReferences": [{"url": "https://examplecrypt.example.test/", "type": "website"}]},
        {"type": "library", "bom-ref": JSON_LIB, "name": "examplejson", "version": "2.4.1",
         "licenses": [{"license": {"id": "MIT"}}], "cpe": "cpe:2.3:a:example:examplejson:2.4.1:*:*:*:*:*:*:*", "purl": JSON_LIB},
        *algorithms,
        {"type": "cryptographic-asset", "bom-ref": "crypto/protocol/tls-1.3", "name": "TLS",
         "cryptoProperties": {"assetType": "protocol", "protocolProperties": {"type": "tls", "version": "1.3", "cipherSuites": suites}}},
        {"type": "cryptographic-asset", "bom-ref": "crypto/certificate/payroll", "name": "payroll.example.test",
         "cryptoProperties": {"assetType": "certificate", "certificateProperties": certificate}},
        {"type": "cryptographic-asset", "bom-ref": "crypto/material/payroll-public", "name": "payroll.example.test subject public key",
         "cryptoProperties": {"assetType": "related-crypto-material",
                              "relatedCryptoMaterialProperties": {"type": "public-key", "id": "payroll-subject-2026", "size": 2048}}},
    ]
    return {
        "$schema": f"http://cyclonedx.org/schema/bom-{spec}.schema.json",
        "bomFormat": "CycloneDX", "specVersion": spec, "serialNumber": SERIAL[spec], "version": 1,
        "metadata": {
            "timestamp": "2026-11-15T09:30:00Z",
            "component": {
                "type": "application", "bom-ref": ROOT, "supplier": {"name": "Example Payroll Software"}, "name": "Payroll Client",
                "version": "4.2.0", "hashes": sha256("artifact|payroll-client-4.2.0"), "purl": ROOT,
                "components": [
                    {"type": "library", "bom-ref": "payroll-client/ui", "name": "payroll-client-ui", "version": "4.2.0"},
                    {"type": "library", "bom-ref": "payroll-client/sync", "name": "payroll-client-sync", "version": "4.2.0",
                     "components": [{"type": "file", "bom-ref": "payroll-client/sync/transport", "name": "transport.dll", "version": "4.2.0",
                                     "hashes": sha256("artifact|payroll-client-transport")}]},
                ],
                "properties": [{"name": "cove:release-channel", "value": "stable"}],
            },
            "supplier": {"name": "Example Payroll Software"},
        },
        "components": components,
        "dependencies": [
            {"ref": ROOT, "dependsOn": [CRYPT, JSON_LIB, "crypto/certificate/payroll"]},
            {"ref": "payroll-client/sync/transport", "dependsOn": [CRYPT, "crypto/protocol/tls-1.3"]},
            {"ref": CRYPT, "dependsOn": [ENTROPY], "provides": [*refs, "crypto/protocol/tls-1.3"]},
            {"ref": JSON_LIB},
            {"ref": "crypto/protocol/tls-1.3", "dependsOn": refs},
        ],
    }


def small(serial, *components, dependencies=(), **more):
    bom = {"bomFormat": "CycloneDX", "specVersion": "1.6", "serialNumber": f"urn:uuid:5f1c0e52-6a34-4c1b-9d27-0c0be0a1{serial:04x}", "version": 1,
           "metadata": {"timestamp": "2026-11-15T09:30:00Z",
                        "component": {"type": "application", "bom-ref": "app", "name": "Example App", "version": "1.0.0", "hashes": sha256("artifact|app")}},
           "components": list(components)}
    if dependencies:
        bom["dependencies"] = [{"ref": ref, "dependsOn": targets} for ref, targets in dependencies]
    return {**bom, **more}


def library(ref, name=None, **more):
    return {"type": "library", "bom-ref": ref, "name": name or ref, "version": "1.0.0", **more}


def material(ref, name, kind, **more):
    return {"type": "cryptographic-asset", "bom-ref": ref, "name": name,
            "cryptoProperties": {"assetType": "related-crypto-material", "relatedCryptoMaterialProperties": {"type": kind, **more}}}


def nested(depth):
    component = library(f"level-{depth}")
    for level in range(depth - 1, 0, -1):
        component = library(f"level-{level}", components=[component])
    return component


def planted(n):
    """A value that must never appear in anything COVE produces. Repetitive, so that the secret scanner does not mistake it for a key."""
    return f"PLANTED-PLANTED-{n:02d}"


def secrets():
    attachment = {"contentType": "text/plain", "content": planted(1)}
    return small(
        0x5EC,
        material("secret-material", planted(2), "secret-key", id="k1", size=256, value=planted(3), securedBy={"mechanism": planted(4)}),
        library("marker-in-value", properties=[{"name": "cove:note", "value": f"-----BEGIN {planted(5)}"}]),
        library("user-info", purl=f"pkg:generic/x@1?download_url=https://{planted(6)}:x@example.test/"),
        library(f"-----BEGIN {planted(7)}", "marker-in-ref", components=[library("child-of-rejected")]),
        library("dropped-fields", description=planted(8), author=planted(9), copyright=planted(10),
                licenses=[{"license": {"name": "Example Licence", "text": attachment}}],
                properties=[{"name": f"vendor:{planted(11)}", "value": planted(12)}, {"name": "cove:api-token", "value": planted(13)},
                            {"name": "cove:kept", "value": "yes"}],
                externalReferences=[{"url": f"https://example.test/get?sig={planted(14)}", "type": "distribution", "comment": planted(15)},
                                    {"url": f"https://{planted(16)}@example.test/", "type": "website"},
                                    {"url": f"https://example.test/{planted(17)}", "type": "chat"}],
                evidence={"copyright": [{"text": planted(18)}]},
                pedigree={"notes": planted(19)},
                signature={"algorithm": "RS256", "value": planted(20)}),
        material("kept-material", "Kept material", "secret-key", id="k2", size=256, state="active", securedBy={"mechanism": planted(21)}),
        dependencies=[("app", ["secret-material", "dropped-fields"]), (f"-----BEGIN {planted(7)}", ["dropped-fields"])],
        signature={"algorithm": "RS256", "value": planted(22)},
        annotations=[{"subjects": ["app"], "annotator": {"individual": {"name": planted(23)}}, "timestamp": "2026-11-15T09:30:00Z", "text": planted(24)}])


def no_identity():
    bom = small(0, {"type": "library", "name": "unlabelled", "components": [{"type": "file", "name": "part.bin"}]}, library("labelled"),
                dependencies=[("app", ["labelled"])])
    del bom["serialNumber"], bom["version"], bom["metadata"]["timestamp"]
    return bom


def scan(spec):
    """What a scanner of images and folders writes: no described product, random references, places in files, and the value of a public key.

    The shape follows the public source and documentation of the CBOMkit tools (read on 2026-12-27). The content is made up.
    """
    v17 = spec == "1.7"
    ref = lambda label: str(uuid.UUID(digest(f"scan|{label}")[:32]))
    at = lambda location, line=None, context=None: {"location": location, **({"line": line} if line else {}), **({"additionalContext": context} if context else {})}
    related = lambda **targets: {"relatedCryptographicAssets": [{"type": kind, "ref": ref(target)} for kind, target in targets.items()]}
    family = lambda name: {"algorithmFamily": name} if v17 else {}
    crt, tls, java = "etc/ssl/certs/shop.crt", "etc/ssl/openssl.cnf", "app/src/main/java/com/example/shop/checkout/payment/provider/implementation/signature/verification/internal/support/ReceiptSigner.java"
    # Not a key: a DER header and a made-up filling, so that it has the length and the look of one.
    public = base64.b64encode(b"\x30\x82\x01\x22" + b"PLANTED-PLANTED-30 " * 15).decode()

    def asset(label, name, kind, properties, *places, oid=None):
        field = {"algorithm": "algorithmProperties", "certificate": "certificateProperties", "protocol": "protocolProperties",
                 "related-crypto-material": "relatedCryptoMaterialProperties"}[kind]
        return {"type": "cryptographic-asset", "bom-ref": ref(label), "name": name, "evidence": {"occurrences": list(places)},
                "cryptoProperties": {"assetType": kind, field: properties, **({"oid": oid} if oid else {})}}

    def public_key(label, name, size, algorithm_label, *places):
        properties = {"type": "public-key", "size": size, "format": "DER", "value": public}
        # The current tools write both forms in 1.7, older ones only the new one.
        properties |= related(algorithm=algorithm_label) if v17 else {"algorithmRef": ref(algorithm_label)}
        return asset(label, name, "related-crypto-material", properties, *places)

    def certificate(label, subject, key, signature, *places):
        properties = {"subjectName": subject, "issuerName": "CN=Example Test Issuing CA,O=Example", "notValidBefore": "2026-06-01T02:00:00+02:00",
                      "notValidAfter": "2027-06-01T02:00:00+02:00", "certificateFormat": "X.509"}
        properties |= {"certificateFileExtension": "crt", **related(algorithm=signature, publicKey=key)} if v17 else \
            {"certificateExtension": "crt", "signatureAlgorithmRef": ref(signature), "subjectPublicKeyRef": ref(key)}
        return asset(label, subject, "certificate", properties, *places)

    suite = {"name": "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", "algorithms": [ref("ecdhe"), ref("aes")], "identifiers": ["0xC0", "0x2F"]}
    protocol = {"type": "tls", "version": "1.2", "cipherSuites": [suite]}
    if v17:
        suite["tlsGroups"] = ["X25519MLKEM768", "x25519"]
        protocol["relatedCryptographicAssets"] = [{"type": "algorithm", "ref": r} for r in suite["algorithms"]]
    else:
        protocol["cryptoRefArray"] = suite["algorithms"]
    curve = {"curve": "secp256r1", **({"ellipticCurve": "secg/secp256r1"} if v17 else {})}
    components = [
        asset("sha256", "SHA-256", "algorithm", {"primitive": "hash", **family("SHA-2"), "parameterSetIdentifier": "256", "cryptoFunctions": ["digest"]}, at(crt), at("etc/ssl/certs/next.crt")),
        asset("rsa-signature", "RSA-PKCS1-1.5-SHA-256-2048", "algorithm", {"primitive": "signature", **family("RSASSA-PKCS1"), "parameterSetIdentifier": "2048", "padding": "pkcs1v15"}, at(crt), oid="1.2.840.113549.1.1.11"),
        asset("rsa", "RSA-2048", "algorithm", {"primitive": "pke", "parameterSetIdentifier": "2048"}, at(crt), oid="1.2.840.113549.1.1.1"),
        public_key("rsa-key", "RSA-2048", 2048, "rsa", at(crt)),
        certificate("shop", "CN=shop.example.test,O=Example", "rsa-key", "rsa-signature", at(crt), at("opt/shop/conf/shop.crt")),
        asset("ml-dsa", "ML-DSA-65", "algorithm", {"primitive": "signature", **family("ML-DSA"), "parameterSetIdentifier": "65"}, at("etc/ssl/certs/next.crt"), oid="2.16.840.1.101.3.4.3.18"),
        public_key("ml-dsa-key", "ML-DSA-65", 15616, "ml-dsa", at("etc/ssl/certs/next.crt")),
        certificate("next", "CN=next.example.test,O=Example", "ml-dsa-key", "ml-dsa", at("etc/ssl/certs/next.crt")),
        asset("private", "RSA-2048", "related-crypto-material", {"type": "private-key", "size": 2048, "format": "PEM", "securedBy": {"mechanism": "Software", "algorithmRef": ref("aes")}}, at("etc/ssl/private/shop.pem", 1)),
        asset("ecdhe", "ECDHE-secp256r1", "algorithm", {"primitive": "key-agree", **family("ECDH"), **curve}, at(tls)),
        asset("aes", "AES-128-GCM", "algorithm", {"primitive": "ae", **family("AES"), "parameterSetIdentifier": "128", "mode": "gcm"}, at(tls)),
        asset("tls", "TLSv1.2", "protocol", protocol, at(tls)),
        # Source code: one asset with every place, and what stands on the line as context.
        asset("ecdsa", "ECDSA-secp256r1-SHA-256", "algorithm", {"primitive": "signature", **family("ECDSA"), **curve, "cryptoFunctions": ["sign"]},
              at(java, 41, planted(31)), at(java, 88, planted(32)), at("app/tools/seal.py", 7)),
        {"type": "file", "bom-ref": ref("config"), "name": "openssl.cnf", "properties": [{"name": "theia:openssl:MinProtocol", "value": "TLSv1.2"}], "evidence": {"occurrences": [at(tls)]}},
    ]
    return {
        "$schema": f"http://cyclonedx.org/schema/bom-{spec}.schema.json",
        "bomFormat": "CycloneDX", "specVersion": spec, "serialNumber": f"urn:uuid:{ref('document ' + spec)}", "version": 1,
        "metadata": {"timestamp": "2026-12-01T08:00:00Z", "lifecycles": [{"phase": "post-build"}],
                     "tools": {"services": [{"provider": {"name": "Example Tools"}, "name": "Example scanner", "version": "1.0.0"}]},
                     "properties": [{"name": "commit", "value": digest("commit")[:40]}]},
        "components": components,
        "dependencies": [
            {"ref": ref("rsa-signature"), "dependsOn": [ref("rsa"), ref("sha256")]},
            {"ref": ref("rsa-key"), "dependsOn": [ref("rsa")]},
            {"ref": ref("shop"), "dependsOn": [ref("rsa-key"), ref("rsa-signature")]},
            {"ref": ref("next"), "dependsOn": [ref("ml-dsa-key"), ref("ml-dsa")]},
            {"ref": ref("tls"), "dependsOn": [ref("ecdhe"), ref("aes")]},
        ],
    }


def documents():
    for spec in ("1.6", "1.7"):
        yield f"image-scan-{spec}.cdx.json", scan(spec)
    yield "payroll-client-1.6.cdx.json", payroll("1.6")
    yield "payroll-client-1.7.cdx.json", payroll("1.7")
    corrected = payroll("1.6")
    corrected["version"] = 2
    corrected["metadata"]["timestamp"] = "2026-11-20T14:00:00Z"
    next(c for c in corrected["components"] if c["name"] == "examplejson")["version"] = "2.4.2"
    yield "late-correction.cdx.json", corrected

    yield "malformed/duplicate-bom-ref.cdx.json", small(1, library("a"), library("b", components=[library("a", "other")]))
    for spec in ("1.4", "2.0"):
        yield f"malformed/unsupported-spec-{spec}.cdx.json", small(2, library("a"), specVersion=spec)
    yield "malformed/wrong-bom-format.cdx.json", small(3, library("a"), bomFormat="SPDX")
    yield "malformed/schema-invalid.cdx.json", small(4, library("a", scope="sometimes"))
    yield "malformed/excessive-nesting.cdx.json", small(5, nested(40))
    yield "malformed/embedded-secret.cdx.json", secrets()
    yield "malformed/no-identity.cdx.json", no_identity()
    # Valid documents that a careless importer would mishandle.
    yield "malformed/dependency-cycle.cdx.json", small(6, library("a"), library("b"), library("c"),
                                                       dependencies=[("app", ["a"]), ("a", ["b"]), ("b", ["c"]), ("c", ["a", "c"])])
    yield "malformed/external-references.cdx.json", small(
        7, library("a", externalReferences=[
            {"url": "https://bom.example.test/a.cdx.json", "type": "bom", "hashes": sha256("artifact|a-bom")},
            {"url": "urn:cdx:5f1c0e52-6a34-4c1b-9d27-0c0be0a16001/1#crypto/algorithm/x25519", "type": "bom"},
            {"url": "ftp://example.test/a", "type": "distribution"}]),
        externalReferences=[{"url": "https://bom.example.test/all.cdx.json", "type": "bom"}])
    # Imported with lowered limits, so the file itself can stay small.
    yield "malformed/oversize.cdx.json", small(8, *[library(f"lib-{i:03d}") for i in range(200)])


def write(out):
    texts = {name: json.dumps(bom, indent=2, ensure_ascii=False) + "\n" for name, bom in documents()}
    full = texts["payroll-client-1.6.cdx.json"]
    # The same document with other whitespace: same keys and digests, different bytes.
    texts["duplicate.cdx.json"] = json.dumps(copy.deepcopy(payroll("1.6")), separators=(",", ":")) + "\n"
    texts["malformed/interrupted-truncated.cdx.json"] = full[:len(full) * 2 // 3]
    for name, text in texts.items():
        path = out / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.encode())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parent)
    write(parser.parse_args().out)
