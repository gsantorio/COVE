# Sign-in and domain files (`identity.public-files`)

Reads what signs outside TLS, from public files a person saves and uploads: SAML metadata, an OpenID configuration, its key set, and the DNSSEC records of a domain. COVE fetches none of them, and opens no address it finds inside one.

**Verification: fixture only.** Tested with synthetic files made for COVE. No file of a real sign-in service or a real domain has been read.

## Why it is a list of its own

These are signatures, and the encryption of tokens. A forged signature needs a quantum computer that exists on that day. Recorded traffic can be kept now and read later. So key exchange comes first, and nothing from these files raises or lowers the key exchange verdict of a system, a goal or a rule.

## What the evidence means

- Everything is `declared`. The file says what is published or offered. It does not show what signed a given token or answer.
- "The key itself" marks a certificate, a key or a DNS record that is in the file. "Named in the file" marks an algorithm the file only names.
- SAML metadata without algorithms says nothing about them. The profile puts it this way: absence "implies no information, rather than lack of support".
- A DNS file without DNSKEY and DS records is refused. It does not show that a domain is unsigned.
- A name or number the registry does not list stays unknown, whatever it looks like.

## Post-quantum signatures, as of December 27, 2026

| Where | What the registry shows |
|---|---|
| OpenID Connect (JOSE) | ML-DSA-44, ML-DSA-65 and ML-DSA-87 are registered. They come from RFC 9964, a Proposed Standard of May 2026. SLH-DSA is not listed |
| SAML (XML Signature) | No ML-DSA and no SLH-DSA identifier. XMSS and XMSS^MT are listed (RFC 9231). The registry was last updated on 2022-07-08 |
| DNSSEC | No post-quantum algorithm is standardized. Two numbers are assigned from individual Internet-Drafts: 18 (MLDSA44) and 19 (MTLMLDSA44). Neither draft is an RFC |

COVE reads 18 as quantum-safe, because ML-DSA-44 is a NIST standard (FIPS 204), and says beside it that the number comes from a draft. It reads 19 as unknown: only a draft describes that scheme.

## Save the files

The addresses below are examples. Your administrator knows yours.

**SAML metadata**, of the sign-in provider and of each service:

    curl -o metadata.xml "https://login.example.test/metadata"

For Microsoft Entra ID, the address is `https://login.microsoftonline.com/<TenantDomainName>/FederationMetadata/2007-06/FederationMetadata.xml`.

**OpenID configuration**, at the address of the provider followed by `/.well-known/openid-configuration`. Then the key set, at the address the file gives as `jwks_uri`:

    curl -o openid.json "https://login.example.test/.well-known/openid-configuration"
    curl -o keys.json "<address in jwks_uri>"

For Keycloak the first address ends in `/realms/{realm-name}/.well-known/openid-configuration`.

**DNSSEC**, for each domain. The DS record stands in the parent zone and says which key the parent trusts:

    dig +dnssec +noall +answer example.test DNSKEY > dnssec.txt
    dig +dnssec +noall +answer example.test DS >> dnssec.txt

Do not add `+short`: it leaves out the domain. A zone file from your DNS server works too.

## Upload

On Connections, open "Sign-in and domain files", connect it, and choose the file. State two things where they apply:

| Field | When |
|---|---|
| System | The system the file is about, by its name on Systems. The entries then show on its page and in its cryptography list. A name that is not found is said, and the file still loads. State it at each upload |
| Provider or domain | For a key set, which never says whose it is. For a zone file that leaves the domain out of its names |

The console takes the day the file was saved from the file itself. A script states it as `savedAt` in the `options` of the manifest, with `system` and `provider`.

A newer file replaces everything an older one said about the same provider, service or domain, so a key that is gone from the file is gone from the list. An older file replaces nothing. The content that was replaced is not kept for these pages: with an earlier date chosen, they show the newest content of every provider, service or domain that was on record by then. The certificates in the files also join the list on Certificates.

You see the entries on Certificates under "Sign-in and domain signatures", on the page of the system, in its cryptography list, and in Inventory under Cryptographic uses.

## What is read

| File | Read |
|---|---|
| SAML metadata | `entityID`; for each `KeyDescriptor` its use, the certificate or bare key, and `EncryptionMethod`; `alg:SigningMethod` and `alg:DigestMethod`. The signature on the metadata itself is not read or checked |
| OpenID configuration | `issuer`, and the lists of signature and encryption algorithms for ID tokens, user details, request objects and client sign-in |
| Key set | For each key: type, curve or size, `use`, `alg`, `kid`, and the first certificate of `x5c` |
| DNS | DNSKEY: role, algorithm number, key size for RSA, key tag. DS: algorithm number, digest type, key tag. All other records are passed over and nothing of them is kept. `$INCLUDE` is not followed |

## What is refused

| Content | Result |
|---|---|
| A key with `d`, `p`, `q`, `dp`, `dq`, `qi`, `oth`, `k` or `priv`; a client secret; a private key in any form; a BIND private key file or a TSIG key | File refused whole, `prohibited_content` |
| XML with a document type definition, so also any with entities | File refused, `malformed_document` |
| Too deeply nested, or more than 500 entries for one provider, service or domain | `limit_exceeded` |
| No `savedAt`, or a key set without a provider | File refused, `missing_field` |
| A certificate that cannot be read | Its row is rejected. The entry stays, as not known |

The search for keys is a safeguard and not proof that a file is clean. If a private key was uploaded by mistake, treat it as exposed and replace it.

## S/MIME

There is no import of its own. An e-mail certificate is an X.509 certificate, and [Certificate files](certificate-files.md) already takes it, with its key, signature and end date. Mail addresses are not read. Export the certificates without their keys.

## Sources

All read on 2026-12-27.

| What | Address |
|---|---|
| JOSE algorithms, key types and private parameters (IANA, last updated 2026-11-16) | https://www.iana.org/assignments/jose |
| ML-DSA for JOSE | RFC 9964 |
| JSON Web Key, algorithms, Edwards curves | RFC 7517, RFC 7518, RFC 8037 |
| OpenID Connect Discovery 1.0 | https://openid.net/specs/openid-connect-discovery-1_0.html |
| SAML 2.0 metadata | https://docs.oasis-open.org/security/saml/v2.0/saml-metadata-2.0-os.pdf |
| SAML metadata profile for algorithm support 1.0 | https://docs.oasis-open.org/security/saml/Post2.0/sstc-saml-metadata-algsupport-v1.0-cs01.html |
| XML security identifiers (IANA, last updated 2022-07-08) | https://www.iana.org/assignments/xml-security-uris and RFC 9231 |
| DNSSEC algorithm numbers (IANA, last updated 2026-12-03) | https://www.iana.org/assignments/dns-sec-alg-numbers |
| DS digest types (IANA, last updated 2026-01-13) | https://www.iana.org/assignments/ds-rr-types |
| The two drafts and their status | draft-westerbaan-dnssec-mldsa and draft-kaizer-dnsop-ml-dsa-mtl-dnssec, on https://datatracker.ietf.org |
| DNSKEY, DS, key tag; RSA keys in DNS; SHA-1 in DNSSEC | RFC 4034, RFC 3110, RFC 9905 |
| `dig` | https://bind9.readthedocs.io |
| Microsoft Entra ID addresses | https://learn.microsoft.com/en-us/entra/identity-platform/federation-metadata |
| Keycloak address | https://www.keycloak.org/securing-apps/oidc-layers |

RFC 9906, on GOST in DNSSEC, was not read at the source. IANA cites it for algorithm 12 and digest type 3.
