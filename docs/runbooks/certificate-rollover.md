# Certificate rollover

**Alerts:** `CoveServerCertificateExpiring` (30 days), `CoveCertificateExpiring` (21 days), `CoveCertificateUnreadable`

## What it means
A certificate that COVE's own connections depend on expires soon, or its file cannot be read. COVE watches **only** files
listed under `Cove__Monitoring__Certificates__<name>`. No alert for an unlisted certificate does not mean it is valid.
`CoveServerCertificateExpiring` is about the certificate COVE itself shows to browsers, where COVE answers on HTTPS. It needs no
setting. What to do: make a new request in the console, see [server-certificate.md](../operations/server-certificate.md).
Certificates in the monitored inventory are findings, not part of this alert.

## Which certificates matter
| Connection | Presented by | Effect when it expires |
|---|---|---|
| Browser and API clients to COVE | COVE itself, or the ingress or route in front of it | Nobody can sign in or send data |
| COVE to PostgreSQL | PostgreSQL | API and workers stop, when `SSL Mode` is `VerifyFull` or `VerifyCA`, as it should be |
| COVE to the identity provider | Identity provider | No new sign-in; bearer tokens are refused once signing keys must be read again |

Keys that sign offline packages are not TLS certificates; see [`docs/offline-packages.md`](../offline-packages.md).

## Confirm
- `openssl x509 -in <file> -noout -subject -issuer -enddate` on the mounted file.
- `openssl s_client -connect <host>:<port> -servername <host>` shows what is really served. For
  PostgreSQL add `-starttls postgres`.
- The metric reads the first certificate in the file, and at most every 30 seconds. An unreadable file is a wrong path,
  wrong permissions, or not PEM.

## Safe actions
1. New issuer: add its CA certificate to the trust store of the API and worker first, restart them, and keep the old CA. For the
   database this is the file named in `Root Certificate`; it may hold both.
2. Replace the server certificate and reload the server. PostgreSQL: `SELECT pg_reload_conf();`.
3. Watch `cove_database_up`, `cove_worker_consumer_connected`, `/health/ready` and one sign-in.
4. Remove the old CA only when nothing uses it.

Open connections keep working with the old certificate. Restart one replica to prove that a **new** connection works.

## Do not
- Do not weaken `SSL Mode` or turn TLS off to get past an error.
- Do not mount a private key for the expiry check. The certificate alone is enough.
- Do not put certificates with their keys in tickets or in Git.

## Replay
Jobs that waited are processed by themselves. A job that ran out of attempts is `failed` with `delivery_exhausted`; put
it back in the queue with `requeue`, see [Growing queues](growing-queues.md#replay).

## Done when
`cove_certificate_not_after_timestamp_seconds` shows the new date and a restarted replica is ready.
