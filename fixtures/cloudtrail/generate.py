#!/usr/bin/env python3
"""Writes the made-up CloudTrail log file. The layout is that of AWS's examples; every value is invented, and each PLANTED value must never be stored."""
import argparse
import json
import pathlib

ACCOUNT = "111122223333"
JAVA = "aws-sdk-java/2.30.22 md/io#async md/http#AwsCommonRuntime app/PLANTED-app"
CLI = "aws-cli/2.40.1 md/awscrt#PLANTED-md ua/2.1 os/linux"
SAFE = ("TLSv1.3", "TLS_AES_256_GCM_SHA384", "X25519MLKEM768")
CLASSICAL = ("TLSv1.3", "TLS_AES_128_GCM_SHA256", "x25519")


def event(number, time, address, agent, tls, host="kms.us-west-2.amazonaws.com", source="kms.amazonaws.com"):
    entry = {
        "eventVersion": "1.11",
        "userIdentity": {
            "type": "AssumedRole",
            "principalId": "PLANTED-principal:PLANTED-session",
            "arn": f"arn:aws:sts::{ACCOUNT}:assumed-role/PLANTED-role/PLANTED-session",
            "accountId": ACCOUNT,
            "accessKeyId": "PLANTED-access-key-id",
            "sessionContext": {"attributes": {"mfaAuthenticated": "false"}},
        },
        "eventTime": time,
        "eventSource": source,
        "eventName": "Decrypt",
        "awsRegion": "us-west-2",
        "sourceIPAddress": address,
        "userAgent": agent,
        "requestParameters": {"keyId": "PLANTED-key-id", "encryptionContext": {"Department": "PLANTED-context"}},
        "responseElements": {"credentials": {"sessionToken": "PLANTED-session-token"}},
        "requestID": f"PLANTED-request-{number}",
        "eventID": f"PLANTED-event-{number}",
        "resources": [{"accountId": ACCOUNT, "ARN": "PLANTED-resource"}],
        "eventType": "AwsApiCall",
        "recipientAccountId": ACCOUNT,
        "eventCategory": "Management",
    }
    if tls:
        version, cipher, exchange = tls
        entry["tlsDetails"] = {"tlsVersion": version, "cipherSuite": cipher, "clientProvidedHostHeader": host}
        if exchange:
            entry["tlsDetails"]["keyExchange"] = exchange
    return entry


def events():
    yield event(1, "2026-12-08T09:05:00Z", "198.51.100.40", JAVA, SAFE)
    yield event(2, "2026-12-08T09:10:00Z", "198.51.100.41", CLI, CLASSICAL)
    # The same client again within the hour: the same entry.
    yield event(3, "2026-12-08T09:40:00Z", "198.51.100.41", CLI, CLASSICAL)
    yield event(4, "2026-12-08T10:10:00Z", "198.51.100.41", CLI, CLASSICAL)
    # TLS 1.2 without keyExchange: the suite proves it. TLS 1.3 without it: unknown.
    yield event(5, "2026-12-08T09:20:00Z", "198.51.100.42", "PLANTED agent without a version", ("TLSv1.2", "ECDHE-RSA-AES128-GCM-SHA256", None))
    yield event(6, "2026-12-08T09:21:00Z", "198.51.100.42", CLI, ("TLSv1.3", "TLS_AES_128_GCM_SHA256", None))
    # An access point's name holds the account number.
    yield event(7, "2026-12-08T09:30:00Z", "198.51.100.43", CLI, CLASSICAL, f"planted-{ACCOUNT}.s3-accesspoint.us-west-2.amazonaws.com", "s3.amazonaws.com")
    # A service of AWS made this call, so there are no TLS details.
    yield event(8, "2026-12-08T09:31:00Z", "AWS Internal", "AWS Internal", None)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=pathlib.Path, default=pathlib.Path(__file__).parent)
    out = parser.parse_args().out
    (out / "cloudtrail.json").write_text(json.dumps({"Records": list(events())}, indent=1) + "\n", encoding="utf-8")
