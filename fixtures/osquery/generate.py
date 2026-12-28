#!/usr/bin/env python3
"""Writes COVE's synthetic osquery fixtures.

The shape is that of osquery 5.16.0: rows with sorted keys and text values, as osqueryi --json prints them, and the
event, batch and snapshot lines of docs/wiki/deployment/logging.md. The machines, serial numbers and fingerprints are invented.
Python 3.10+, standard library only.

    python3 fixtures/osquery/generate.py             # rewrites fixtures/osquery/
    python3 fixtures/osquery/generate.py --out DIR   # writes the same files to DIR
"""
import argparse
import hashlib
import json
from pathlib import Path

RUN = 1796099400  # 2026-12-01T04:30:00Z


def planted(n):
    """A value that must never appear in anything COVE produces. Repetitive, so that the secret scanner does not mistake it for a key."""
    return f"PLANTED-PLANTED-{n:02d}"


def sha1(name):
    return hashlib.sha1(name.encode()).hexdigest()


def compact(row):
    return json.dumps(row, separators=(",", ":"), sort_keys=True)


def printed(rows):
    """One answer as osqueryi prints it: the brackets and each row on lines of their own."""
    return "[\n" + ",\n".join("  " + compact(r) for r in rows) + "\n]\n"


def software(host, address, table, name, version, at=RUN):
    return {"addresses": address, "hostname": host, "name": name, "source_table": table, "unix_time": str(at), "version": version}


def certificate(host, name, serial, end, at=RUN, **more):
    return {"ca": "0", "common_name": name, "hostname": host, "issuer2": "C = US, O = Example, CN = Example Issuing CA 2",
            "key_algorithm": "rsaEncryption", "key_strength": "2048", "not_valid_after": str(end), "not_valid_before": str(end - 31536000),
            "serial": serial, "sha1": sha1(name), "signing_algorithm": "sha256WithRSAEncryption", "source_table": "certificates", "unix_time": str(at), **more}


def linux():
    host, address = "app-041.example.test", "192.0.2.41 2001:db8::41"
    return printed([
        software(host, address, "os_version", "Red Hat Enterprise Linux", "9.4 (Plow)"),
        software(host, address, "rpm_packages", "openssl-libs", "3.0.7", RUN + 1),
        software(host, address, "rpm_packages", "openssh-server", "8.7p1", RUN + 1),
        software(host, address, "rpm_packages", "java-17-openjdk-headless", "17.0.12.0.7", RUN + 1),
        software(host, address, "rpm_packages", "java-21-openjdk-headless", "21.0.5.0.10", RUN + 1),
        software(host, address, "rpm_packages", "bash", "5.1.8", RUN + 1),
    ]) + printed([certificate(host, "app-041.example.test", "0A41", 1827635400)])


def windows():
    host, address = "win-042.example.test", "192.0.2.42"
    return printed([
        software(host, address, "os_version", "Microsoft Windows Server 2019 Standard", "10.0.17763"),
        software(host, address, "programs", "OpenSSL 3.0.13 (64-bit)", "3.0.13"),
        software(host, address, "programs", "OpenSSL 3.5.1 (64-bit)", "3.5.1"),
        software(host, address, "programs", "Windows 11 Installation Assistant", "1.4.19041.5003"),
        software(host, address, "programs", "Example Editor", "8.1"),
    ]) + printed([
        certificate(host, "win-042.example.test", "00:0B:42", 1827635400),
        certificate(host, "Example Issuing CA 2", "01", 1922330400, ca="1"),
        # What a query over every store and column brings. None of it may be kept.
        certificate(host, planted(1), "0C", 1827635400, store_location="Users", username=planted(2), sid=planted(3)),
        certificate(host, "someone@example.test", "0D", 1827635400, path=planted(4)),
    ])


def line(host, name, at, **more):
    return compact({"name": name, "hostIdentifier": host, "calendarTime": "not read", "unixTime": at, "epoch": 0, "counter": 1, "numerics": False, **more}) + "\n"


def log():
    host = "app-043.example.test"
    deb = {"arch": "amd64", "maintainer": planted(5), "source": "", "status": "install ok installed"}
    system = {"name": "Ubuntu", "version": "24.04.2 LTS (Noble Numbat)", "codename": "noble", "platform": "ubuntu", "platform_like": "debian", "major": "24", "minor": "4"}
    own = {"decorations": {"username": planted(6), "addresses": "192.0.2.43"}}
    return "".join([
        line(host, "pack_inventory_os", RUN, action="snapshot", snapshot=[system], **own),
        # Two complete lists a day apart. The later one replaces the earlier.
        line(host, "pack_inventory_packages", RUN, action="snapshot", snapshot=[
            {**deb, "name": "libssl3t64", "version": "3.0.13-0ubuntu3.1"}, {**deb, "name": "nginx", "version": "1.24.0-2ubuntu7"}]),
        line(host, "pack_inventory_packages", RUN + 86400, action="snapshot", snapshot=[
            {**deb, "name": "libssl3t64", "version": "3.0.13-0ubuntu3.5"}, {**deb, "name": "nginx", "version": "1.24.0-2ubuntu7"},
            {**deb, "name": "haproxy", "version": "2.8.5-1ubuntu3", "status": "deinstall ok config-files"}]),
        # An upgrade: the new version is written before the old one is taken off.
        line(host, "packages", RUN + 100, action="added", columns={**deb, "name": "openssh-server", "version": "1:9.6p1-3ubuntu13.5"}),
        line(host, "packages", RUN + 200, action="added", columns={**deb, "name": "openssh-server", "version": "1:9.6p1-3ubuntu13.8"}),
        line(host, "packages", RUN + 200, action="removed", columns={**deb, "name": "openssh-server", "version": "1:9.6p1-3ubuntu13.5"}),
        line(host, "packages", RUN + 300, diffResults={"added": [], "removed": [{**deb, "name": "nodejs", "version": "18.19.1"}]}),
        # Other questions of the same schedule: people, programs and what was typed.
        line(host, "shell_history", RUN, action="added", columns={"username": planted(7), "command": f"login --password {planted(8)}"}),
        line(host, "processes", RUN, action="snapshot", snapshot=[{"name": "nginx", "path": planted(9), "cmdline": planted(10)}]),
    ])


def bad_rows():
    good = software("app-044.example.test", "192.0.2.44", "os_version", "Debian GNU/Linux", "12 (bookworm)")
    def without(key):
        return {k: v for k, v in good.items() if k != key}
    return printed([good, without("hostname"), without("unix_time"), {**good, "hostname": "4C4C4544-0044-4810-8031-B4C04F564433"},
                    {**good, "hostname": "localhost"}, {k: v for k, v in certificate("app-044.example.test", "app-044.example.test", "0E", 1827635400).items() if k != "sha1"}])


def private_key():
    marker = "-----BEGIN " + "PRIVATE KEY-----"
    return printed([software("app-045.example.test", "192.0.2.45", "os_version", "Ubuntu", "24.04"), {"path": "/etc/example.pem", "line": marker + planted(11)}])


FILES = {
    "linux.json": linux, "windows.json": windows, "results.jsonl": log, "malformed/bad-rows.json": bad_rows, "malformed/private-key.json": private_key,
    "malformed/other-tables.json": lambda: printed([{"pid": "1", "name": "init", "path": "/sbin/init"}]),
    "malformed/interrupted.json": lambda: linux()[:400],
}

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, default=Path(__file__).parent)
    out = parser.parse_args().out
    for name, make in FILES.items():
        path = out / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(make(), encoding="utf-8", newline="")
