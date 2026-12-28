#!/usr/bin/env python3
"""Writes made-up sign-in and domain files. Public halves only: every key number is a hash of a label, so no private key exists for any of them."""
import argparse
import base64
import hashlib
import json
import pathlib

HERE = pathlib.Path(__file__).parent


def made(label, length):
    out = b"".join(hashlib.sha256(f"cove fixture {label} {i}".encode()).digest() for i in range(length // 32 + 1))[:length]
    return bytes([out[0] | 0x80]) + out[1:]


def b64(data):
    return base64.b64encode(data).decode()


def url(data):
    return base64.urlsafe_b64encode(data).decode().rstrip("=")


# The first certificate of the certificate fixture, whose key was deleted.
CERTIFICATE = "".join((HERE.parent / "certificates/bundle.crt").read_text().split("-----BEGIN CERTIFICATE-----")[1].split("-----END")[0].split())

DSIG, MORE, ENC = "http://www.w3.org/2000/09/xmldsig#", "http://www.w3.org/2001/04/xmldsig-more#", "http://www.w3.org/2001/04/xmlenc#"

SAML = f"""<?xml version="1.0" encoding="UTF-8"?>
<md:EntitiesDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="{DSIG}" xmlns:alg="urn:oasis:names:tc:SAML:metadata:algsupport">
  <md:EntityDescriptor entityID="https://login.example.test/saml">
    <md:Extensions>
      <alg:DigestMethod Algorithm="{ENC}sha256"/>
      <alg:SigningMethod Algorithm="{MORE}rsa-sha256"/>
      <alg:SigningMethod Algorithm="{DSIG}rsa-sha1"/>
    </md:Extensions>
    <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
      <md:KeyDescriptor use="signing">
        <ds:KeyInfo><ds:X509Data><ds:X509Certificate>{CERTIFICATE}</ds:X509Certificate></ds:X509Data></ds:KeyInfo>
      </md:KeyDescriptor>
      <md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="https://login.example.test/saml/sso"/>
    </md:IDPSSODescriptor>
  </md:EntityDescriptor>
  <md:EntityDescriptor entityID="https://payroll.example.test/saml">
    <md:SPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
      <md:KeyDescriptor use="encryption">
        <ds:KeyInfo><ds:KeyName>payroll-encryption</ds:KeyName><ds:KeyValue><ds:RSAKeyValue><ds:Modulus>{b64(made("saml", 384))}</ds:Modulus><ds:Exponent>AQAB</ds:Exponent></ds:RSAKeyValue></ds:KeyValue></ds:KeyInfo>
        <md:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#aes256-gcm"/>
        <md:EncryptionMethod Algorithm="{ENC}rsa-oaep-mgf1p"/>
      </md:KeyDescriptor>
      <md:AssertionConsumerService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST" Location="https://payroll.example.test/saml/acs" index="0"/>
    </md:SPSSODescriptor>
  </md:EntityDescriptor>
</md:EntitiesDescriptor>
"""

OPENID = {
    "issuer": "https://login.example.test",
    "authorization_endpoint": "https://login.example.test/authorize",
    "token_endpoint": "https://login.example.test/token",
    "jwks_uri": "https://login.example.test/keys",
    "response_types_supported": ["code"],
    "subject_types_supported": ["public"],
    "id_token_signing_alg_values_supported": ["RS256", "ES256", "ML-DSA-65"],
    "id_token_encryption_alg_values_supported": ["RSA-OAEP-256", "ECDH-ES"],
    "id_token_encryption_enc_values_supported": ["A256GCM"],
    "token_endpoint_auth_signing_alg_values_supported": ["HS256", "PS256"],
}

KEYS = {
    "keys": [
        {"kty": "RSA", "use": "sig", "alg": "RS256", "kid": "2026-rsa", "n": url(made("rsa", 256)), "e": "AQAB"},
        {"kty": "EC", "use": "sig", "alg": "ES256", "kid": "2026-ec", "crv": "P-256", "x": url(made("x", 32)), "y": url(made("y", 32))},
        {"kty": "OKP", "use": "enc", "alg": "ECDH-ES", "kid": "2026-x", "crv": "X25519", "x": url(made("okp", 32))},
        {"kty": "AKP", "use": "sig", "alg": "ML-DSA-65", "kid": "2026-pq", "pub": url(made("akp", 1952))},
    ]
}

DNS = f"""; <<>> DiG 9.20.0 <<>> +dnssec +noall +answer example.test DNSKEY
example.test.\t3600\tIN\tDNSKEY\t257 3 13 {b64(made("ksk", 64))}
example.test.\t3600\tIN\tDNSKEY\t256 3 8 {b64(bytes([3, 1, 0, 1]) + made("zsk", 256))}
example.test.\t3600\tIN\tDS\t12345 13 2 {hashlib.sha256(b"cove fixture ds").hexdigest().upper()}
example.test.\t3600\tIN\tDS\t12345 13 1 {hashlib.sha1(b"cove fixture ds").hexdigest().upper()}
"""

FILES = {
    "saml-metadata.xml": SAML,
    "openid-configuration.json": json.dumps(OPENID, indent=2) + "\n",
    "jwks.json": json.dumps(KEYS, indent=2) + "\n",
    "dnssec.txt": DNS,
}

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=pathlib.Path, default=HERE)
    out = parser.parse_args().out
    out.mkdir(parents=True, exist_ok=True)
    for name, text in FILES.items():
        (out / name).write_text(text, encoding="utf-8", newline="\n")
