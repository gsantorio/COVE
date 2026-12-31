# COVE — Cryptographic Oversight and Visibility Engine

![COVE demo: a tour of the console, from the readiness answer to findings, certificates, code review and the install](docs/media/cove-demo.webp)

The demo plays by itself and repeats: 1 minute 31 seconds, no sound. It was recorded from COVE 0.9.0 running its built-in sample data. Every system, name and number in it is made up. A sharper copy is in [`docs/media/cove-demo.mp4`](docs/media/cove-demo.mp4).

COVE is an on-premises application for cryptographic inventory, post-quantum cryptography (PQC) readiness, certificate oversight, dependency analysis, supplier tracking, migration planning and verified remediation. It answers one question for a service owner: *which business services use cryptography, what does the evidence establish, who is responsible, and what change would reduce exposure* — with every conclusion traceable to its source.

- What was tested, and the known limits: [`docs/status.md`](docs/status.md)
- [Orbit design reference](docs/web/design/README.md) · [Logos and animated loaders](docs/web/design/Brand/Orbit/README.md) · [Style guide](docs/web/design/COVE-Style-Guide.pdf)
- Security policy: [`SECURITY.md`](SECURITY.md) · Threat model: [`docs/threat-model.md`](docs/threat-model.md)

## Install (one machine, no internet needed)

Each release has an offline package that carries COVE and the PostgreSQL database it uses. On a Linux machine with Docker:

```bash
tar -xf cove-0.9.0-offline.tar
cd cove-0.9.0
./install.sh
```

The installer asks which one you want, and for `install` who may reach it. Then it starts COVE and prints the address:

| Choice | What you get |
|---|---|
| `sample` | A look at COVE with made-up data and built-in accounts, on this machine only |
| `install` | COVE for your own use, starting empty. The installer prints a setup code; you open COVE and create the administrator |

People then sign in with a password, through your sign-in provider, or both. When other computers can reach COVE, it always uses HTTPS.

The package also holds the Helm chart for Kubernetes. COVE 0.2.0 is updated in place ([Coming from 0.2.0](docs/operations/offline-install.md#coming-from-020)); 0.1.0 is not ([Coming from 0.1.0](docs/operations/offline-install.md#coming-from-010)). The full guide, an install without questions, updates and what to do when it does not start: [Installing COVE without internet](docs/operations/offline-install.md).

## Run from source (synthetic demo)

Requirements: x86-64 Linux, Docker with Compose, .NET SDK 10.0, Node 22, `make`, `jq`, `gitleaks`. See [`docs/operations/local-setup.md`](docs/operations/local-setup.md).

```bash
make setup     # one time: generates local secrets in .local/
make doctor    # checks prerequisites and configuration without printing secrets
make verify    # locked restore, format check, build, unit/schema/connector tests, secret scan
make demo      # starts the stack, migrates, imports synthetic fixtures through the normal pipeline
make stop      # stops the demo, keeps volumes and evidence
```

The demo uses only fictional data under `example.test` and shows an unmistakable banner. Demo sign-in and sample data cannot be enabled in a production configuration: the API refuses to start.

## Operations

| Guide | For |
|---|---|
| [Local setup](docs/operations/local-setup.md) | The demo or lab on one host |
| [Kubernetes and OpenShift](docs/operations/kubernetes.md) | Real use |
| [Sign-in and first access](docs/operations/sign-in.md) | The first administrator, accounts, two-step sign-in and sign-in providers |
| [Connections and divers](docs/operations/divers-and-notifications.md) | Getting information in, and certificate alerts |
| [What it takes](docs/operations/what-it-takes.md) | How a server becomes quantum-safe: a setting, an upgrade or a replacement |
| [Changing cryptography](docs/operations/changing-cryptography.md) | What each system needs to change, and what the validation of its cryptographic modules is worth |
| [Certificates that stop being trusted before they end](docs/operations/p256-authorities.md) | What browsers, Windows and Apple announced about P-256 authorities, and how a certificate is judged |
| [Findings and changes for a SIEM or data lake](docs/operations/siem-and-data-lake.md) | JSON lines that a signed-in person downloads or fetches |
| [Knowing when something is wrong](docs/operations/monitoring.md) | Alerts, health addresses, what COVE does not measure |
| [The database](docs/operations/database.md) | What COVE needs from a PostgreSQL you run yourself |
| [Backup and restore](docs/operations/backup-restore.md) | Backups are not encrypted and not scheduled by COVE |
| [Docker Compose: upgrade, go back, size](docs/operations/compose-upgrade.md) | The demo or lab |
| [Installing without internet](docs/operations/offline-install.md) | One machine from the offline package, or Kubernetes in a closed network |
| [Several machines](docs/operations/several-machines.md) | One COVE on two or more machines from the offline package |
| [Code reviews](docs/operations/code-review.md) | What COVE keeps of uploaded source code, and its limits |
| [Cryptography lists (CBOMs)](docs/operations/cboms.md) | What is in the list of a product, a project and a system, and how to compare two |
| [Code hosts and pipelines](docs/operations/code-hosts-and-pipelines.md) | Optional: fetch a repository from GitHub or GitLab, or let a pipeline send code |
| [COVE AI](docs/operations/cove-ai.md) | Optional |
| [Runbooks](docs/runbooks/README.md) | One page for each alert |

## Layout

| Location | Contents |
|---|---|
| `src/Cove.Api`, `src/Cove.Web` | REST API, browser session, React console |
| `src/Cove.Domain`, `src/Cove.Data` | Entities, evidence rules, policy logic, database migrations, scoped views |
| `src/Cove.Worker`, `src/Cove.Connectors` | Job handlers, connector interfaces, one package per source |
| `contracts/` | JSON Schemas, OpenAPI, CSV mappings, vocabularies |
| `tools/`, `fixtures/` | Launch and test commands, synthetic datasets |
| `tests/` | Unit, connector, integration, authorization, browser, load, recovery tests |
| `deploy/` | Images, Helm chart, the offline package's installer (`deploy/package`), CI definitions |
| `docs/` | Decisions, status, traceability, operations |

## What COVE sees

COVE reads what you connect to it and nothing else. Every figure on a page can be traced to the record it came from.

| Where it comes from | What COVE reads |
|---|---|
| **Connections** to systems you already run, through their exports or a scheduled pull: an inventory (CMDB, Configuration Manager), scanner exports (Nessus, Tenable), observed connections (Cipherazzi, Zeek, AWS CloudTrail, the OpenSSH server log), a certificate authority (AD CS, AWS Certificate Manager), bills of materials (CycloneDX), supplier statements | Which systems exist, which algorithms their servers offer, which key exchange was really used, which certificates were issued, what the software declares, what a supplier promises |
| **Scan divers**: a script that a platform administrator starts on a host of their choice, for one private range named when the diver was made | TLS handshakes, public certificate details, and on port 22 what an SSH server says before login. It never logs in |
| **Source code** uploaded as a zip | Where the code uses cryptography. The zip is read in memory and never stored; COVE keeps the file path, the line number and one line with its quoted text removed |
| **People**: owners, approvals, plans, goals | Who is responsible, what was decided, and by when |

**What COVE never takes in:** packet captures, HTTP content, private keys, traffic secrets or credentials.

**What COVE never does:** issue certificates, intercept traffic, recover keys, change a system's configuration, or create a ticket by itself. COVE itself does not scan: a diver does, on the host and range a named person chose, and every such request is recorded with that person's name. See [Connections and divers](docs/operations/divers-and-notifications.md).

**What leaves COVE:** nothing, unless you switch one of three things on. With an address set for alerts, certificate alerts and connections that stopped reporting go to that one address ([monitoring](docs/operations/monitoring.md)). With COVE AI set up for a site by a platform administrator, questions go to the provider that administrator chose ([COVE AI](docs/operations/cove-ai.md)). With a code host set up by a platform administrator, COVE fetches a repository from it when a person asks for a review; the name of the repository and an access token go to that host, and nothing COVE has collected ([code hosts](docs/operations/code-hosts-and-pipelines.md)). Each send, and each review from a repository, is recorded in the audit trail.

## License

COVE's own code is under the [MIT license](LICENSE). The software it builds on keeps its own licenses: see [Dependencies and licenses](docs/dependencies.md). The offline package carries PostgreSQL, which is free software under the PostgreSQL License.
