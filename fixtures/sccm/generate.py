#!/usr/bin/env python3
"""Writes COVE's synthetic cove.sccm-inventory/1 fixtures.

Everything here is fictional. Times are fixed, so every run produces the same bytes.
Python 3.10+, standard library only.

    python3 fixtures/sccm/generate.py             # rewrites fixtures/sccm/
    python3 fixtures/sccm/generate.py --out DIR   # writes the same files to DIR
"""
import argparse
import csv
import io
import json
from pathlib import Path

SCHEMA = "cove.sccm-inventory/1"
EXPORTED = "2026-12-01T04:30:00Z"
OS, SOFTWARE, CRYPTO = "v_GS_OPERATING_SYSTEM", "v_GS_INSTALLED_SOFTWARE", "v_GS_COVE_CRYPTO_PROVIDER"
COLUMNS = ["inventoryClass", "resourceId", "deviceName", "siteCode", "groupId", "productName", "release", "publisher", "provider", "edition",
           "architecture", "installDate", "lastInventoryAt"]


def planted(n):
    """A value that must never appear in anything COVE produces. Repetitive, so that the secret scanner does not mistake it for a key."""
    return f"PLANTED-PLANTED-{n:02d}"


def row(host, inventory_class, group=None, **more):
    number = int(host[-3:])
    base = {"inventoryClass": inventory_class, "resourceId": 16777200 + number, "deviceName": host, "siteCode": "WL1"}
    if group is not None:
        base["groupId"] = group
    return {**base, **more, "lastInventoryAt": f"2026-11-30T21:{number:02d}:07.120Z"}


def system(host):
    return row(host, OS, 1, productName="Windows 11", release="10.0.26100", publisher="Microsoft Corporation", edition="Enterprise", architecture="64-bit")


def java(host, release=None):
    release = release or ("17.0.9" if host in ("ws-017", "ws-018", "ws-019") else "21.0.5")
    return row(host, SOFTWARE, 1, productName="OpenJDK", release=release, publisher="Example OpenJDK Build", architecture="x64", installDate="2026-11-02")


def provider(host):
    return row(host, CRYPTO, 1, productName="Example Crypto Module (synthetic)", release="3.2.1", publisher="Example Crypto Vendor",
               provider="Example Primitive Provider")


def export(items, collected=(OS, SOFTWARE), unavailable=(CRYPTO,), **more):
    return {"schema": SCHEMA, "exportedAt": EXPORTED, "collectedClasses": list(collected), "unavailableClasses": list(unavailable), **more, "items": items}


def without(item, *fields):
    return {k: v for k, v in item.items() if k not in fields}


def table(rows, columns):
    out = io.StringIO()
    writer = csv.writer(out, lineterminator="\r\n")
    writer.writerow(columns)
    for item in rows:
        writer.writerow([item.get(c, "") for c in columns])
    return out.getvalue()


def files():
    hosts = [f"ws-{n:03d}" for n in range(11, 21)]
    # ws-020 reports no software inventory: the outer join leaves the product columns empty.
    west = [r for h in hosts for r in (system(h), row(h, SOFTWARE) if h == "ws-020" else java(h))]
    everything = [system("ws-011"), java("ws-011"), provider("ws-011")]
    upgraded = [{**r, "lastInventoryAt": "2026-12-14T21:17:07.120Z"} for r in (system("ws-017"), java("ws-017", "21.0.5"))]
    documents = {
        "west-inventory.json": export(west),
        "west-inventory.options.json": without(export([]), "items"),
        "west-crypto-provider.json": export(everything, (OS, SOFTWARE, CRYPTO), ()),
        "west-upgraded-later.json": export(upgraded, exportedAt="2026-12-15T04:30:00Z"),
        # Software is said to be collected but has no row, and nothing is said about crypto providers.
        "unavailable/class-without-rows.json": export([system("ws-011"), system("ws-012")], unavailable=()),
        # ws-012 is known from its operating system row only.
        "unavailable/device-without-software.json": export([system("ws-011"), java("ws-011"), system("ws-012")]),
        "malformed/secret-field.json": export([system("ws-011"), {**java("ws-011"), "productKey": planted(1)}]),
        "malformed/secret-value.json": export([system("ws-011"), {**java("ws-011"), "publisher": "password=" + planted(2)}]),
        "malformed/bad-rows.json": export([
            system("ws-011"), without(java("ws-011"), "productName"), without(java("ws-011"), "groupId"), {**java("ws-011"), "release": "17.x"},
            {**java("ws-011"), "lastInventoryAt": "2026-11-30 21:11:07"}, {**java("ws-011"), "inventoryClass": "v_GS_" + planted(3)},
            {**java("ws-011"), "unlisted": planted(4)}, provider("ws-011"), java("ws-011")]),
        "malformed/incompatible-version.json": export([system("ws-011")], schema="cove.sccm-inventory/2"),
    }
    texts = {name: json.dumps(value, indent=2, ensure_ascii=False) + "\n" for name, value in documents.items()}
    full = texts["west-inventory.json"]
    texts["malformed/interrupted-truncated.json"] = full[:len(full) * 2 // 3]
    texts["west-inventory.csv"] = table(west, COLUMNS)
    texts["malformed/secret-column.csv"] = table([{**java("ws-011"), "LocalAdminPassword0": planted(5)}], [*COLUMNS, "LocalAdminPassword0"])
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
