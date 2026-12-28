#!/usr/bin/env python3
"""Writes COVE's synthetic strongSwan fixtures (cove.swanctl/1).

Everything here is fictional: names under example.test, documentation addresses, repeated digits for SPIs. The layout is that of
src/swanctl/commands/list_sas.c and list_conns.c in https://github.com/strongswan/strongswan, read on 2026-12-27. Standard library only.

    python3 fixtures/vpn/generate.py             # rewrites fixtures/vpn/
    python3 fixtures/vpn/generate.py --out DIR   # writes the same files to DIR
"""
import argparse
import json
from pathlib import Path

GATEWAY, TAKEN, LATER = "gw-payroll-01", "2026-12-01T18:00:00Z", "2026-12-02T18:00:00Z"
LOCAL = ("gw-payroll-01.example.test", "192.0.2.10")


def heading(taken=TAKEN):
    return f"# cove.swanctl/1 gateway={GATEWAY} taken={taken}\n"


def sa(name, number, remote, algorithms, state="ESTABLISHED", version=2, extra="", child="ESP:AES_GCM_16-256"):
    identity, address = remote
    return (f"{name}: #{number}, {state}, IKEv{version}, {'1' * 16}_i* {'2' * 16}_r\n"
            f"  local  '{LOCAL[0]}' @ {LOCAL[1]}[4500]\n"
            f"  remote '{identity}' @ {address}[4500]{extra}\n"
            + (f"  {algorithms}\n" if algorithms else "")
            + f"  established 812s ago, rekeying in 12880s\n"
            f"  net: #{number}, reqid {number}, INSTALLED, TUNNEL, {child}\n"
            f"    installed 812s ago, rekeying in 2511s, expires in 3148s\n"
            f"    in  c1111111,   8400 bytes,   100 packets,     2s ago\n"
            f"    out c2222222,   8400 bytes,   100 packets,     2s ago\n"
            f"    local  10.1.0.0/16\n"
            f"    remote 10.{number}.0.0/16\n")


def conn(name, remote, local_auth="public key", remote_auth="public key", version="IKEv2", ppk="", times="no reauthentication, rekeying every 14400s"):
    return (f"{name}: {version}, {times}\n{ppk}"
            f"  local:  {LOCAL[1]}[500]\n"
            f"  remote: {remote}[500]\n"
            f"  local {local_auth} authentication:\n    id: {LOCAL[0]}\n    certs: C=ZZ, O=Example, CN={LOCAL[0]}\n"
            f"  remote {remote_auth} authentication:\n    id: PLANTED-peer-id\n"
            f"  net: TUNNEL, rekeying every 3600s\n    local:  10.1.0.0/16\n    remote: 10.2.0.0/16\n")


EAST, BANK, OLD = ("east.example.test", "198.51.100.20"), ("bank.example.test", "203.0.113.40"), ("old.example.test", "203.0.113.50")
HYBRID = "AES_GCM_16-256/PRF_HMAC_SHA2_384/CURVE_25519/KE1_ML_KEM_768"


def files():
    client = " EAP: 'PLANTED-person' [10.3.0.{0}]"
    sas = (sa("branch-east", 2, EAST, HYBRID)
           + sa("bank", 3, BANK, "AES_GCM_16-256/PRF_HMAC_SHA2_384/ECP_384/PPK")
           + sa("old-site", 4, OLD, "3DES_CBC/HMAC_SHA1_96/PRF_HMAC_SHA1/MODP_1024", version=1, child="ESP:3DES_CBC/HMAC_SHA1_96")
           # Two people on the same connection: one tunnel to COVE, and neither name nor address is kept.
           + sa("staff", 5, ("PLANTED-laptop-1", "203.0.113.101"), "AES_CBC-256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048", extra=client.format(1))
           + sa("staff", 6, ("PLANTED-laptop-2", "203.0.113.102"), "AES_CBC-256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048", extra=client.format(2)))
    conns = (conn("branch-east", EAST[1])
             + conn("bank", BANK[1], ppk="  ppk: PLANTED-ppk-id, required\n")
             + conn("partner", "%any", "pre-shared key", "pre-shared key", ppk="  ppk: PLANTED-ppk-id, not required\n")
             + conn("staff", "%any", remote_auth="EAP_MSCHAPV2", times="no reauthentication, rekeying every 14400s, dpd delay 30s")
             + conn("old-site", OLD[1], "pre-shared key", "pre-shared key", version="IKEv1", times="reauthentication every 10800s"))
    yield "west/swanctl.txt", heading() + sas + conns, {"accepted": 10, "rejected": []}
    yield "west/swanctl-later.txt", heading(LATER) + sa("branch-east", 9, EAST, HYBRID), {"accepted": 1, "rejected": []}

    good = sa("branch-east", 2, EAST, HYBRID)
    def refused(name, code, text): return f"malformed/{name}.txt", text, {"documentError": code}
    yield refused("no-heading", "unsupported_schema", good)
    yield refused("local-time", "invalid_value", heading("2026-12-01T18:00:00+02:00") + good)
    yield refused("raw", "unsupported_schema", heading() + "list-sa event {branch-east {uniqueid=2 version=2 state=ESTABLISHED}}\n")
    yield refused("starts-in-the-middle", "malformed_document", heading() + "".join(good.splitlines(True)[1:]))
    # What other commands and files hold. Each value must never appear in anything COVE produces.
    planted = "PLANTED" * 6
    yield refused("session-key", "prohibited_content", heading() + good + f"  SK_ei: {planted}\n")
    yield refused("kernel-key", "prohibited_content", heading() + good + f"\taead rfc4106(gcm(aes)) 0x{'ab' * 20} 128\n")
    yield refused("secrets-file", "prohibited_content", heading() + good + f'secrets {{\n  ike-1 {{\n    secret = "{planted}"\n  }}\n}}\n')
    yield refused("ipsec-secrets", "prohibited_content", heading() + good + f'192.0.2.10 198.51.100.20 : PSK "{planted}"\n')
    yield ("malformed/rows.txt", heading() + sa("coming-up", 1, EAST, "", state="CONNECTING") + "something else\n" + good
           + sa("odd", 7, BANK, "AES_GCM_16-256/CURVE_25519") + sa("no-line", 8, BANK, ""),
           {"accepted": 1, "rejected": ["invalid_value", "malformed_row", "malformed_row", "missing_field"]})


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parent)
    out = parser.parse_args().out
    expected = {}
    for path, text, outcome in files():
        (out / path).parent.mkdir(parents=True, exist_ok=True)
        (out / path).write_text(text, encoding="utf-8", newline="")
        expected[path] = outcome
    (out / "expected.json").write_text(json.dumps(expected, indent=2) + "\n", encoding="utf-8", newline="")


if __name__ == "__main__":
    main()
