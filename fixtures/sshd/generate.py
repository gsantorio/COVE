#!/usr/bin/env python3
"""Writes made-up journal lines of an SSH server. The message is the one in kex.c of OpenSSH 10.6; every value is invented, and PLANTED values must never be stored."""
import argparse
import json
import pathlib


def line(micros, message, program="sshd-session"):
    return {
        "__CURSOR": "s=PLANTED-cursor",
        "__REALTIME_TIMESTAMP": str(micros),
        "_BOOT_ID": "PLANTED-boot",
        "_HOSTNAME": "login-01.example.test",
        "_CMDLINE": "PLANTED-command-line",
        "SYSLOG_IDENTIFIER": program,
        "MESSAGE": message,
    }


def warning(client, port, kex, who="", rekeyed="", suffix=" [preauth]"):
    return f'WARNING: {rekeyed}connection from {who}{client} port {port} is not using a post-quantum key exchange algorithm: "{kex}"{suffix}'


START = 1796731200000000  # 2026-12-08T12:00:00Z
LINES = [
    line(START, warning("198.51.100.50", 50001, "curve25519-sha256")),
    line(START + 60_000_000, warning("198.51.100.51", 50002, "ecdh-sha2-nistp256"), "sshd"),
    # The client chooses the user name, and this one tries to pass for another address.
    line(START + 120_000_000, warning("2001:db8::52", 50003, "curve25519-sha256@libssh.org", who="user PLANTED 203.0.113.9 port 1 ", rekeyed="rekeyed ", suffix="")),
    # Not from the SSH server, and not the warning.
    line(START + 180_000_000, warning("203.0.113.10", 50004, "curve25519-sha256"), "PLANTED-program"),
    line(START + 240_000_000, "Accepted publickey for PLANTED from 198.51.100.50 port 50001 ssh2: ED25519 PLANTED-key"),
]

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=pathlib.Path, default=pathlib.Path(__file__).parent)
    out = parser.parse_args().out
    (out / "journal.jsonl").write_text("".join(json.dumps(entry) + "\n" for entry in LINES), encoding="utf-8")
