# Local setup (single host)

## Host requirements
- Linux on x86-64. COVE has not been run on another architecture.
- 4 GiB of memory or more, 10 GiB of free disk. Building the image needs more memory than running it.
- Docker Engine with the Compose plugin. In an LXC container, nesting must be enabled on the host.
- .NET SDK 10.0 (band pinned in `global.json`), Node.js 22, GNU make, jq, gitleaks 8.

## One-time setup
```bash
make setup
```
- Generates random local secrets in `.local/secrets/` (untracked). Only the owner can open the folder. The files inside are readable by others, because the containers read them as another user.
- Writes `.local/demo.env`.

Running it again keeps what is there and adds what is missing.

**Coming from COVE 0.1?** Run `make setup` once more: 0.2 needs a password for PostgreSQL. The demo then starts with an empty database and loads its samples again. The old volumes of SQL Server and RabbitMQ stay on the disk, unused, until you remove them. No data is carried over.

## Your own PostgreSQL
The compose file at the top of the repository always starts its own database. To run COVE against another server, prepare it as described in [The database](database.md) and use the offline package or the Helm chart.

## The license-bound tests
The connector that reads a Cipherazzi Relay database is tested against SQL Server, because such a database runs on nothing else. `make integration` skips those tests and says so, unless you have read the terms at https://go.microsoft.com/fwlink/?linkid=857698 and set `COVE_ACCEPT_MSSQL_EULA=Y`. Nothing else in COVE uses SQL Server.

## Checks
`make doctor` reports prerequisites, storage, ports and configuration state. It prints names and states only.

## Next
- [The database](database.md)
- [Upgrade, go back, and size](compose-upgrade.md)
- [Knowing when something is wrong](monitoring.md)
