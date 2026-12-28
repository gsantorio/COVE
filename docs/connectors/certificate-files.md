# Certificate files (`x509.certificate-bundle`)

Reads public certificates from a file. It is meant for any certificate authority, key vault, load balancer or appliance that can export certificates and has no adapter of its own.

**Verification: fixture only.** Tested with synthetic certificates made for COVE. No export of a real product has been read.

## What the evidence means

- A certificate is `declared`, with origin `declared`. The file shows that the certificate exists. It does not show who uses it, where it is deployed, or whether it was revoked.
- A certificate file has no export time, so the observation time stays unknown.

## File

One file with one or more PEM certificates (`-----BEGIN CERTIFICATE-----`), or one DER certificate. Common extensions are `.pem`, `.crt`, `.cer` and `.der`. The content decides, not the extension. Text around the PEM blocks is ignored, and UTF-16 text from Windows tools is accepted.

| Certificate field | Goes to |
|---|---|
| SHA-256 of the certificate | Fingerprint and native key |
| Subject, issuer | Common names. The full names are kept as `Uncertainty` text |
| Subject alternative names | DNS names and IP addresses. Mail addresses and other kinds are not read |
| Serial number, not before, not after | Fields of the same name, times in UTC |
| Subject public key | Algorithm. Size for RSA and elliptic-curve keys, and the curve |
| Signature algorithm | Name |

An elliptic-curve key is recorded as `ECDSA`, its use in certificates. ML-DSA and SLH-DSA are recorded by name, with their parameter set, even when the platform cannot use such a key. Any other algorithm is kept as its object identifier.

The revision is a digest of these fields, so the same certificate in a later file is a duplicate. Leaving a certificate out never deletes it.

## E-mail certificates (S/MIME)

An S/MIME certificate is an X.509 certificate, so this import takes it like any other. It shows by its common name, because mail addresses are not read. Export it without its key: a `.pfx` or `.p12` file is refused.

## Private keys

Private keys are never accepted. The whole file is searched before any certificate in it is parsed. It is refused with `prohibited_content` when it holds:

- any PEM block that names a private key, in whole or cut off, or a PKCS#12 container
- PKCS#8, PKCS#1 or elliptic-curve private key data, plain or encrypted, or a PKCS#12 file (`.pfx`, `.p12`), also when labeled as a certificate

Like every upload, the file is held in transient staging until the import has run, and is then deleted. What remains of a refused file is the import record: file name, size, SHA-256 digest, who sent it, when, and the reason. No certificate in it is kept. The search is a safeguard and not proof that a file is clean, so export certificates only. If a key was uploaded by mistake, treat it as exposed and replace it.

## Limits

| Limit | Value |
|---|---|
| File | 16 MiB, or the upload limit when that is lower |
| Certificates | The batch limit, 100,000 by default |
| One certificate | 256 KiB |
| Alternative names | 200 |
| Common name | 400 characters |

| Content | Result |
|---|---|
| A private key | File refused, `prohibited_content` |
| Neither PEM certificates nor one DER certificate, such as a Java keystore or a binary PKCS#7 file | File refused, `malformed_document` |
| A damaged or cut-off certificate | Row rejected, `malformed_row`. The others load |
| Another kind of PEM block, such as a request, a public key or PKCS#7 | Row rejected, `invalid_value` |
| A certificate over a limit | Row rejected, `limit_exceeded` |

## How to get this file

**Without a person:** deploy the certificate folder forwarder from Connections on the machine that holds the files. It sends new and changed certificates once a day, and never a private key. See [Divers](../operations/divers-and-notifications.md#forwarding-files-without-a-person). To send a file by hand:

    # What a server presents, with its chain
    openssl s_client -connect portal.example.test:443 -servername portal.example.test -showcerts </dev/null > portal.pem

    # A DER certificate as PEM
    openssl x509 -inform DER -in server.cer -out server.pem

    # The certificates of a PKCS#7 file (.p7b). Add -inform DER for a binary one
    openssl pkcs7 -print_certs -in chain.p7b -out chain.pem

    # The certificates of a PKCS#12 file, without its keys
    openssl pkcs12 -in store.p12 -nokeys -out certificates.pem

    # One entry of a Java keystore
    keytool -exportcert -rfc -alias myserver -keystore keystore.jks -file myserver.pem

    # Every issued certificate of one AWS region. Without keyTypes, AWS lists only RSA keys of up to 2048 bits
    aws acm list-certificates --region REGION --certificate-statuses ISSUED --includes keyTypes=RSA_1024,RSA_2048,RSA_3072,RSA_4096,EC_prime256v1,EC_secp384r1,EC_secp521r1

The console shows complete commands for AWS, Azure Key Vault, Kubernetes and Windows under Connections.

On Windows, this writes one certificate of the computer's personal store as DER, without its key:

    certutil -store My <serial number> server.cer

Several PEM files can be joined into one with `cat *.pem > all.pem`. Check that none of them holds a key first.
