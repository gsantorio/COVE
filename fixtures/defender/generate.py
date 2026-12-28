#!/usr/bin/env python3
"""Writes COVE's synthetic Microsoft Defender Vulnerability Management fixtures.

The columns are those of the advanced hunting tables, and the JSON has the property names of the response examples of the export APIs
(docs/connectors/defender.md lists the pages). The devices, serial numbers and thumbprints are invented.
Python 3.10+, standard library only.

    python3 fixtures/defender/generate.py             # rewrites fixtures/defender/
    python3 fixtures/defender/generate.py --out DIR   # writes the same files to DIR
"""
import argparse
import csv
import hashlib
import io
import json
from pathlib import Path


def planted(n):
    """A value that must never appear in anything COVE produces. Repetitive, so that the secret scanner does not mistake it for a key."""
    return f"PLANTED-PLANTED-{n:02d}"


def thumbprint(name):
    return hashlib.sha1(name.encode()).hexdigest().upper()


def table(columns, rows):
    text = io.StringIO()
    writer = csv.writer(text, lineterminator="\r\n")
    writer.writerow(columns)
    writer.writerows(rows)
    return "\ufeff" + text.getvalue()  # Excel writes a byte order mark in "CSV UTF-8"


SOFTWARE = ["DeviceName", "OSPlatform", "OSVersion", "OSDistribution", "SoftwareName", "SoftwareVersion"]
CERTIFICATES = ["DeviceName", "Thumbprint", "SerialNumber", "SignatureAlgorithm", "KeySize", "IssueDate", "ExpirationDate", "SubjectType"]


def software_csv():
    server, linux, desk = ["srv-051.example.test", "WindowsServer2019", "10.0", ""], ["srv-052.example.test", "Linux", "22.4", "Ubuntu"], ["ws-053.example.test", "Windows11", "10.0", ""]
    return table(SOFTWARE, [
        [*server, "", ""], [*server, "openssl", "3.0.13.0"], [*server, "openssl", "1.1.1.23"], [*server, "http_server", "2.4.62.0"], [*server, "example_editor", "8.1"],
        [*linux, "", ""], [*linux, "openssl", "3.0.2-0ubuntu1.18"], [*desk, "", ""], [*desk, "windows_11", "10.0.26100.2454"], [*desk, "windows_10_update_assistant", "1.4"],
    ])


def certificates_csv():
    return table(CERTIFICATES, [
        ["srv-051.example.test", thumbprint("srv-051"), "0A51", "sha256RSA", "2048", "2026-01-05T00:00:00Z", "2027-12-01T04:30:00Z", "EndEntity"],
        ["srv-051.example.test", thumbprint("root"), "01", "sha256RSA", "4096", "2020-01-05T00:00:00Z", "2040-01-05T00:00:00Z", "CA"],
    ])


def device(name, **more):
    return {"deviceId": hashlib.sha1(name.encode()).hexdigest(), "rbacGroupName": planted(1), "deviceName": name, **more}


def software_json():
    def one(name, version, vendor):
        return device("srv-054.example.test", osPlatform="WindowsServer2022", softwareVendor=vendor, softwareName=name, softwareVersion=version, numberOfWeaknesses=3,
                      diskPaths=["C:\\Users\\" + planted(2) + "\\" + name], registryPaths=[planted(3)], softwareFirstSeenTimestamp="2026-10-30 11:07:15", endOfSupportStatus="None", endOfSupportDate=None)
    return json.dumps({"@odata.context": "https://api.security.microsoft.com/api/$metadata#Collection(example)",
                       "value": [one("windows_server_2022", "10.0.20348.2849", "microsoft"), one("openssl", "3.5.4.0", "openssl"), one(".net_framework", "4.8", "microsoft")],
                       "@odata.nextLink": "https://api.security.microsoft.com/api/machines/SoftwareInventoryByMachine?$skiptoken=" + planted(4)}, indent=2) + "\n"


def certificates_json():
    def one(name, path, **more):
        return device("srv-054.example.test", thumbprint=thumbprint(name), path=path + "\\" + thumbprint(name), signatureAlgorithm="sha384ECDSA", keyLength=0, notAfter="2027-12-01T04:30:00Z",
                      notBefore="0001-01-01T00:00:00Z", subjectType="EndEntity", serialNumber="0A54", subjectObject={"name": planted(5)}, issuerObject=None, keyUsageArray=None, extendedKeyUsageArray=None,
                      isSelfSigned=False, **more)
    # The files of the export hold one record after another, without the response around them.
    return "".join(json.dumps(r) + "\n" for r in [one("srv-054", "LocalMachine\\My"), one("person", "CurrentUser\\My")])


FILES = {
    "software.csv": software_csv, "certificates.csv": certificates_csv, "software.json": software_json, "certificates.json": certificates_json,
    "malformed/other-columns.csv": lambda: table(["Computer", "Application"], [["srv-055", "openssl"]]),
    "malformed/bad-rows.csv": lambda: table(CERTIFICATES, [["", thumbprint("a"), "01", "", "", "", "", ""], ["srv-056.example.test", "1.23E+40", "01", "", "", "", "", ""],
                                                          ["srv-056.example.test", thumbprint("b"), "0A56", "sha256RSA", "2048", "", "12/1/2027 4:30", "EndEntity"]]),
    "malformed/private-key.csv": lambda: table(["DeviceName", "SoftwareName", "Notes"], [["srv-057.example.test", "openssl", "-----BEGIN " + "RSA PRIVATE KEY-----" + planted(6)]]),
}

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, default=Path(__file__).parent)
    out = parser.parse_args().out
    for name, make in FILES.items():
        path = out / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(make(), encoding="utf-8", newline="")
