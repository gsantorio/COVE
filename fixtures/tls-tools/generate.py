#!/usr/bin/env python3
"""Writes made-up results of testssl.sh and sslyze, in the shape their sources write (docs/connectors/tls-test-tools.md). No tool ran and no server exists."""
import argparse
import json
import pathlib

HERE = pathlib.Path(__file__).parent
PEMS = ["-----BEGIN CERTIFICATE-----" + p.split("-----END")[0] + "-----END CERTIFICATE-----"
        for p in (HERE.parent / "certificates/bundle.crt").read_text().split("-----BEGIN CERTIFICATE-----")[1:]]


def one_line(pem):
    """testssl.sh joins the lines of a certificate and keeps the break after its first and before its last line."""
    lines = pem.split("\n")
    return lines[0] + "\n" + "".join(lines[1:-1]) + "\n" + lines[-1]


def versions(newest, old=()):
    names = ["SSLv2", "SSLv3", "TLS1", "TLS1_1", "TLS1_2"]
    out = [(n, "OK" if n in old else "INFO", "offered (deprecated)" if n in old else "not offered") for n in names[:4]]
    out.append(("TLS1_2", "OK", "offered"))
    out.append(("TLS1_3", "OK", "offered with final") if newest == "1.3" else ("TLS1_3", "LOW", "not offered + downgraded to weaker protocol"))
    return out


# (name, address, port, sections)
SERVERS = [
    ("shop.example.test", "192.0.2.30", "443", {
        "pretest": [("service", "INFO", "HTTP")],
        "protocols": versions("1.3"),
        "fs": [("FS", "OK", "offered"), ("FS_KEMs", "OK", "X25519MLKEM768"), ("FS_ECDHE_curves", "OK", "prime256v1 secp384r1 X25519"), ("DH_groups", "OK", "ffdhe2048")],
        "serverDefaults": [("cert_numbers", "INFO", "1"), ("cert", "INFO", one_line(PEMS[0])), ("intermediate_cert <#1>", "INFO", one_line(PEMS[1])), ("cert_keySize", "INFO", "RSA 2048 bits")],
        "vulnerabilities": [("heartbleed", "OK", "not vulnerable, no heartbeat extension")],
    }),
    ("intranet.example.test", "10.20.0.31", "443", {
        "pretest": [("service", "INFO", "HTTP")],
        "protocols": versions("1.3"),
        "fs": [("FS_KEMs", "INFO", "No KEMs offered"), ("FS_ECDHE_curves", "OK", "prime256v1 X25519")],
    }),
    ("old.example.test", "10.20.0.32", "8443", {
        "pretest": [("service", "INFO", "HTTP")],
        "protocols": versions("1.2", old=("TLS1", "TLS1_1")),
        "fs": [("FS_KEMs", "INFO", "No KEMs offered"), ("FS_ECDHE_curves", "OK", "secp256r1")],
    }),
]


def finding(id_, severity, text, **more):
    return {"id": id_, **more, "severity": severity, "finding": text}


def flat():
    out = [finding("engine_problem", "WARN", "No engine or GOST support via engine", ip="/", port="443")]
    for name, address, port, sections in SERVERS:
        out += [finding(i, s, f, ip=f"{name}/{address}", port=port) for lines in sections.values() for i, s, f in lines]
    return out + [finding("scanTime", "INFO", "61", ip="old.example.test/10.20.0.32", port="8443")]


def pretty():
    return {
        "Invocation": "testssl.sh --jsonfile-pretty results.json --file targets.txt",
        "at": "tester.example.test:./bin/openssl",
        "version": "3.2.5 ",
        "openssl": "OpenSSL 1.0.2-bad",
        "startTime": "1796119200",
        "scanResult": [{"targetHost": n, "ip": a, "port": p, "rDNS": "--", "service": "HTTP", **{k: [finding(*f) for f in v] for k, v in s.items()}} for n, a, p, s in SERVERS],
        "scanTime": 61,
    }


CURVES = ["prime256v1", "secp384r1", "secp521r1", "X25519", "X448"]
PQ = ["X25519MLKEM768", "SecP256r1MLKEM768", "SecP384r1MLKEM1024", "MLKEM512", "MLKEM768", "MLKEM1024", "curveSM2MLKEM768"]


def done(result):
    return {"status": "COMPLETED", "error_reason": None, "error_trace": None, "result": result}


def sslyze_server(name, address, port, newest, pq, curves, pems, connected=True, starttls=None):
    location = {"hostname": name, "port": port, "connection_type": "DIRECT", "ip_address": address, "http_proxy_settings": None}
    settings = {"tls_server_name_indication": name, "tls_opportunistic_encryption": starttls, "tls_client_auth_credentials": None, "xmpp_to_hostname": None, "smtp_ehlo_hostname": "ehlo.example.test", "http_user_agent": None, "network_timeout": 5, "network_max_retries": 3}
    head = {"uuid": f"00000000-0000-4000-8000-{port:012d}", "server_location": location, "network_configuration": settings}
    if not connected:
        return {**head, "connectivity_status": "ERROR", "connectivity_error_trace": "made up", "connectivity_result": None, "scan_status": "ERROR_NO_CONNECTIVITY", "scan_result": None}
    has13 = newest == "TLS_1_3"
    ciphers = {f"{v}_cipher_suites": done({"tls_version_used": v.upper(), "is_tls_version_supported": yes, "accepted_cipher_suites": [], "rejected_cipher_suites": []})
               for v, yes in [("ssl_2_0", False), ("ssl_3_0", False), ("tls_1_0", False), ("tls_1_1", not has13), ("tls_1_2", True), ("tls_1_3", has13)]}
    groups = {
        "supported_post_quantum_groups": pq if has13 else None,
        "rejected_post_quantum_groups": [g for g in PQ if g not in pq] if has13 else None,
        "supported_elliptic_curve_groups": curves, "rejected_elliptic_curve_groups": [c for c in CURVES if c not in curves],
        "supported_finite_field_dh_groups": [], "rejected_finite_field_dh_groups": ["ffdhe2048", "ffdhe3072"],
    }
    certificates = {"hostname_used_for_server_name_indication": name, "certificate_deployments": [{"received_certificate_chain": [{"as_pem": p} for p in pems], "leaf_certificate_has_must_staple_extension": False}]}
    return {**head, "connectivity_status": "COMPLETED", "connectivity_error_trace": None,
            "connectivity_result": {"highest_tls_version_supported": newest, "cipher_suite_supported": "TLS_AES_256_GCM_SHA384", "client_auth_requirement": "DISABLED", "supports_ecdh_key_exchange": True},
            "scan_status": "COMPLETED", "scan_result": {"certificate_info": done(certificates), **ciphers, "supported_groups": done(groups), "heartbleed": done({"is_vulnerable_to_heartbleed": False})}}


def sslyze():
    return {
        "invalid_server_strings": [{"server_string": "missing.example.test", "error_message": "made up"}],
        "server_scan_results": [
            sslyze_server("shop.example.test", "192.0.2.30", 443, "TLS_1_3", ["X25519MLKEM768"], ["prime256v1", "X25519"], PEMS[:2]),
            sslyze_server("mail.example.test", "10.20.0.40", 25, "TLS_1_3", [], ["prime256v1", "X25519"], PEMS[:1], starttls="SMTP"),
            sslyze_server("old.example.test", "10.20.0.32", 8443, "TLS_1_2", [], ["prime256v1"], []),
            sslyze_server("gone.example.test", "10.20.0.41", 443, None, [], [], [], connected=False),
        ],
        "date_scans_started": "2026-12-01T09:59:00.000000Z", "date_scans_completed": "2026-12-01T10:00:00.000000Z", "sslyze_version": "7.0.0", "sslyze_url": "https://github.com/nabla-c0d3/sslyze",
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=pathlib.Path, default=HERE)
    out = parser.parse_args().out
    for name, content in [("testssl-flat.json", flat()), ("testssl-pretty.json", pretty()), ("sslyze.json", sslyze())]:
        (out / name).write_text(json.dumps(content, indent=1) + "\n")
