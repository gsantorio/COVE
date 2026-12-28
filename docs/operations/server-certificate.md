# COVE's own certificate, and the authorities COVE trusts

Two things, both in the console under **Admin → Server certificate**, for the root administrator and instance administrators:

- the certificate COVE shows to browsers;
- your organization's own certificate authorities (CAs), which COVE trusts when it calls other systems.

This is not the page **Certificates**. That one lists what COVE finds on your network.

**Status.** Tested on one host with an authority made with OpenSSL 3, using the commands below, and a Chromium browser that trusts only that authority (`tests/install/servercert.sh`). **Microsoft AD CS, step-ca, HashiCorp Vault and EJBCA have not been tested.**

## 1. From a self-signed certificate to one of your authority

The installer makes a self-signed certificate when you give it none. The traffic is encrypted, but browsers warn, because nobody they know stands behind the certificate.

1. **Make a certificate request.** Enter every name and IP address people use to open COVE, one on each line. Keep the key type ECDSA P-384 unless your authority cannot sign it; then take RSA 3072. ECDSA P-256 can still be chosen, but [Chrome](https://blog.google/security/keeping-https-connections-safe-in-chrome/) and [Edge](https://blogs.windows.com/msedgedev/2026/12/04/post-quantum-certificate-changes-coming-to-microsoft-edge/) advise servers to move away from it (read on 2026-12-27). COVE makes the key, keeps it, and shows the request.
2. **Send the request** (`cove.csr`) to your certificate authority, with the table below. The request holds no secret.
3. **Put in what comes back:** the certificate, then the certificates of the authorities above it. PEM text, or files. COVE checks it and says in plain words what is wrong. It goes on answering with the certificate in use.
4. **Use this certificate.** COVE says what will change. New connections get the certificate at once, on every replica within a few seconds. Nothing restarts.
5. Open COVE in a new browser window. A connection that is already open keeps the certificate it began with.

The one before stays stored, and one button goes back to it. When you remove a certificate, COVE deletes its key.

Certificates end. COVE tells instance administrators on Home from 30 days before, `/health/certificate` gives the days left, and there is an alert rule (`CoveServerCertificateExpiring`). If an authority in the chain ends before the certificate does, its end is the one that counts: browsers refuse COVE from then on. Renew with a new request: do not use the old key again.

**A certificate and key made elsewhere.** "Bring a certificate and key" takes a PKCS #12 file (`.pfx`, `.p12`) with its passphrase, or two PEM files. The checks are the same. A request made in COVE is safer, because its key never travels.

## 2. What the certificate authority needs

| What | Value |
|---|---|
| Extended key usage | Server authentication (1.3.6.1.5.5.7.3.1). COVE refuses a certificate without it |
| Key usage | Digital signature. For an RSA key also key encipherment |
| Names | Every host name and IP address people use, as a **subject alternative name**. The common name is not enough: browsers do not look at it |
| Valid for | As long as your policy allows. The limit of browsers (398 days, 200 since March 15, 2026) is for public authorities, not for your own. Apple devices accept 825 days at most, from any authority |
| Signature | SHA-256 or better |
| Key | The one in the request. An authority that makes a new key gives a certificate that does not fit COVE |
| Sent back with it | The certificate of the issuing authority, and any other between it and your root. The root itself may be there and is not needed |

### Microsoft Active Directory Certificate Services

*Not tried here with a real Active Directory. The steps come from how the product is documented to work.*

Once, in the Certificate Templates console (`certtmpl.msc`):

1. Duplicate the template **Web Server**, and give the copy a name, for example `CoveWebServer`.
2. **Subject Name:** "Supply in the request". The names then come from the request.
3. **Compatibility:** Windows Server 2008 or later, for the authority and for the recipient. Older settings do not offer the next steps.
4. **Request Handling:** purpose "Signature". For RSA "Signature and encryption".
5. **Cryptography:** category "Key Storage Provider". Algorithm `ECDSA_P384` for the default key type, `ECDSA_P256` for that one, or RSA with a minimum of 3072. A template for RSA refuses a request with an ECDSA key.
6. **Extensions:** application policy "Server Authentication"; key usage "Digital signature", and for RSA also "Allow key exchange only with key encryption".
7. **Security:** "Read" and "Enroll" for the person who sends the request, and for nobody else. Who can enroll with "Supply in the request" can ask for any name.
8. In the console of the authority (`certsrv.msc`): Certificate Templates → New → Certificate Template to Issue, and choose it.

Then, on a Windows machine of the domain:

```
certreq -submit -attrib "CertificateTemplate:CoveWebServer" cove.csr cove.cer
certutil -ca.cert issuing-ca.cer
```

Use the template's **name**, not its display name. If the authority wants a person to approve the request, `certreq` shows a number; once approved, `certreq -retrieve NUMBER cove.cer` fetches the certificate. Put `cove.cer` and then `issuing-ca.cer` into COVE. The console reads both kinds of `.cer` file. It does not read `.p7b`.

### OpenSSL, as a small authority

Tried for real. Your authority is in `ca.crt` and `ca.key` here. Save this as `cove.ext`, with your names:

```
basicConstraints = critical, CA:FALSE
keyUsage = critical, digitalSignature
extendedKeyUsage = serverAuth
subjectKeyIdentifier = hash
authorityKeyIdentifier = keyid
subjectAltName = DNS:cove.example.test, IP:10.20.0.8
```

For an RSA key the second line is `keyUsage = critical, digitalSignature, keyEncipherment`. Then sign:

```bash
openssl x509 -req -in cove.csr -CA ca.crt -CAkey ca.key -CAcreateserial -days 397 -sha256 -extfile cove.ext -out cove.crt
```

Put `cove.crt` into COVE, and `ca.crt` after it. The console shows the same file with the names of your request filled in.

### Another one: step-ca, HashiCorp Vault, EJBCA and others

*Not tried here.* Check in its own guide that it will:

- use a profile or role for servers, not one for users or clients;
- take the names from the request, or let you enter each of them;
- accept the key type of the request;
- sign the request as it is, and make no key of its own;
- give PEM, with the chain.

## 3. When the browser still warns

| What you see | What to do |
|---|---|
| The authority is not known (`ERR_CERT_AUTHORITY_INVALID`) | The device does not trust your root. Give it to the devices, for example by group policy. Firefox may have a list of its own. Or the authority in the middle is missing: put the certificate in again, with that one after it |
| The name does not fit (`ERR_CERT_COMMON_NAME_INVALID`) | The name in the address is not in the certificate. Make a new request with it |
| The date (`ERR_CERT_DATE_INVALID`) | The certificate has ended, or a clock is wrong |
| The old certificate | Open a new window. If it stays, a proxy in front of COVE answers with a certificate of its own |
| "The certificate chosen here cannot be used" in the console | COVE cannot open the key, and tries again every few seconds. If it stays, the database came without its key ring (section 5). Make a new request |

## 4. The way back, on the server

When nobody gets in any more, run in the installation folder:

```bash
./cove tls-reset
```

Without the offline package: `docker compose exec -T api dotnet /app/api/Cove.Api.dll tls-reset`.

In a cluster: `kubectl -n cove exec deploy/cove-api -- dotnet /app/api/Cove.Api.dll tls-reset`.

COVE then answers with the installer's certificate again, within a few seconds and without a restart. The certificate you had chosen stays stored, so the console can go back to it. It is in the audit trail. Exit code 0: done. 3: nothing was chosen in the console, so there was nothing to change. 64: it takes no options.

**A browser may then refuse without a way to go on.** COVE tells browsers to use only trusted HTTPS (HSTS). A browser that has once accepted a trusted certificate for this name shows no "continue anyway" for a self-signed one, for up to 30 days. Use another browser or a new profile, or open COVE by its IP address, and choose a good certificate.

## 5. What is stored, and what a backup holds

- The keys are in the database, encrypted with COVE's **key ring**. No page, route or log shows one. Pages and reports of a site cannot read the table.
- A backup holds them in the same form. The offline package keeps the key ring in a folder of its own, and `./cove backup` takes it along; with `Cove:Identity:SessionKeyRing=Database` (the default of the Helm chart) it is in the same database. Either way **whoever has the backup has the keys**, so protect it as you protect a key. If you make backups with your own tools and the key ring is in a folder, **that folder must travel with them**. Without it COVE cannot open the keys: it says so in the console, answers with the installer's certificate, and you make a new request.
- A key you removed is still in the backups made before.
- The installer's certificate and key stay as files in `secrets/`. New files there need a restart.

## 6. Where COVE does not answer on HTTPS itself

In a cluster HTTPS usually ends at the ingress. COVE then has no certificate of its own, and the page says so. Change the certificate at the ingress. The list of authorities below works the same.

## 7. Certificate authorities this server trusts

COVE checks the certificate of every system it calls: sign-in providers, Security Center, COVE AI, code hosts, the address for alerts, an S3 evidence store. It trusts the usual public authorities. For systems with a certificate from your own authority:

1. **Add an authority:** its certificate in PEM, or several. The root, and any authority between it and your servers. Compare the fingerprint with whoever runs it: COVE will accept every certificate it signs.
2. COVE uses it from the next call on, on every replica within a few seconds. Nothing restarts.

The page **Certificates** uses this list as your mark: a certificate whose chain leads to an authority you added is shown as your own.

Only certificates of authorities are taken here. A server's own certificate is refused, with the name of the authority to add instead. An authority whose issuer COVE does not know is marked "Not complete" and has no effect until you add the issuer too. Removing one works as quickly, also for bearer tokens: COVE asks the provider for its signing keys again.

- **Who may add one.** The root administrator. Instance administrators too, as long as no other instance administrator signs in through a provider: an authority that COVE trusts could stand in for that provider.
- **A server's self-signed certificate** (made with `openssl req -x509`) says that it is an authority. COVE asks before it trusts one, because whoever holds that server's key could then answer as any system COVE calls. Better: have your authority sign a certificate for that server.
- Not taken: RSA keys under 2048 bits, and authorities signed with SHA-1.
- **Servers must send their whole chain** except the root. COVE does not fetch a missing authority from the address in a certificate. If a server leaves one out, add that one here too.

Files in `trusted-ca/` (or a folder in `SSL_CERT_DIR`) still work, and need a restart. **Two connections use only those files, not this list:** COVE's connection to its own PostgreSQL, and the read-only connection to a SQL Server database. COVE needs the first before it can read any list.

COVE does not ask authorities for lists of withdrawn certificates (CRL, OCSP), neither before this page existed nor now. To stop trusting a certificate before it ends, remove its authority.
