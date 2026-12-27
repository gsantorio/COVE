# Synthetic Relay database

**Everything here is synthetic and written by COVE.** No row came from a real Cipherazzi Relay, and passing these fixtures is not live verification. Names use `example.test`, addresses are RFC 5737 ranges, and fingerprints are SHA-256 hashes of labels, not of certificates.

The tables use the table, column and type names of the Cipherazzi v1.4 Relay on SQL Server (commit `a22ef216d0a091ac294f5dede2505ce275d8b127`, schema version 6), so that COVE's reader can be tested. The SQL is COVE's own.

| File | Central revision | Content |
|---|---|---|
| `create-relay-v6.sql` | | Empty tables. Run in a new database |
| `seed-01-payroll-baseline.sql` | 1 to 10 | Payroll, west: `ws-011` to `ws-020` (`192.0.2.11` to `.20`) to `198.51.100.20:443`, SNI `payroll.example.test`. Ten sessions and flows, seven endpoint reports, one certificate |
| `seed-02-later-changes.sql` | 11 | `ws-016` updated and now confirmed, a `ws-012` heartbeat, a TLS 1.2 flow with certificate chains, an SSH flow, and an unmatched failure report |
| `seed-03-malformed.sql` | 12 | Rows to reject, and planted `PLANTED-NEVER-EMIT` markers that must never appear in output |

Seeds run in order. `seed-02` is optional before `seed-03`.

    sqlcmd -S <server> -d <empty database> -b -i create-relay-v6.sql
    sqlcmd -S <server> -d <empty database> -b -i seed-01-payroll-baseline.sql

## Compared with `fixtures/payroll`

Groups, times and confirmations match Baseline A, with two differences. The database ID and run IDs are different, so the two feeds do not overlap by accident; importing both counts every connection twice. `ws-017` is `unconfirmed` here, not `unknown`, because a packet observation with a selected group is a visible negotiation.

| Workstation | Selected group | Completion |
|---|---|---|
| `ws-011` to `ws-015` | X25519MLKEM768 | endpoint-confirmed |
| `ws-016` | X25519MLKEM768 | unconfirmed, then confirmed by `seed-02` |
| `ws-017` | X25519 | unconfirmed |
| `ws-018`, `ws-019` | X25519 | endpoint-confirmed |
| `ws-020` | none visible, with capture loss | unconfirmed |

## Departures from a real Relay database

- Many columns have defaults to keep the seeds short. Upstream declares none on them.
- The computed `protocol_key` column and most indexes are missing. `observation_revision` and `replication_sources` are not maintained.
- `metadata_json`, `crypto_json` and `detail_json` hold only a few properties. `der` is empty or a marker.
- A real transfer rewrites a flow's session with the flow. `seed-02` leaves the `ws-011` session at revision 1 on purpose, to test that parents are included.
- `key_exchange` is empty on hybrid flows, where the collector would repeat the group name.
- `seed-03` contains rows a correct Relay would not write.
