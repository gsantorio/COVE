# Status: what was tested, and the known limits

COVE is at version 0.9.0. Everything below ran on one machine with made-up data under `example.test`, unless a line says otherwise. **No production deployment, security approval or independent security review is claimed.**

This repository's history starts at version 0.6.0. The 0.9.0 package on the release page was built and tested before this repository was published. The source here differs from what was tested in documents, code comments and one removed test that compared a fixture with a document that is not published.

## Tested for 0.9.0

Each stage ended with exit code 0.

| Stage | What ran |
|---|---|
| `make verify` | Tests that need no database: 3,649 in seven .NET test projects and 1,201 for the console. Also the format check, the API contract, the fixtures, the alert rules and the secret scan |
| `make integration` | 567 tests against PostgreSQL 18, 30 for the Relay connector against SQL Server, and the scan diver and the forwarding diver end to end |
| `make e2e` | 70 checks in a browser, and 51 pages measured at 10 window sizes |
| `make cluster-test` | A three-node `kind` cluster: install from the 0.8.0 image, the loss of an API pod, the loss of every worker, the upgrade to 0.9.0, and the image rolled back |
| The signed offline package | 34 runs of `tests/install/`, listed below |

**The offline package, `cove-0.9.0-offline.tar`:**

- **One machine:** a fresh install on Docker 29 and Docker 25, with sample data and with HTTPS, on a machine with no network.
- **Updates in place:** from each release from 0.2.0 to 0.8.0, with sample data and as a real installation with its root administrator.
- **Sign-in through a provider:** five ways against Keycloak in a browser.
- **COVE's own HTTPS certificate** (`servercert.sh`).
- **Several machines:** join, loss of a machine, standby, take-over and return, on Docker 29 and Docker 25, and an update of several machines from 0.8.0.
- **The signature check:** the right key passes; another key and a changed file are refused.

Two of the 34 runs failed first, both for a reason in the test, and passed when repeated: a browser run disturbed by other tests beside it, and a test that expected wording the product no longer uses.

## Limits of these tests

- **Several machines were simulated.** The "machines" were containers on one host, each with its own Docker. No run used separate physical or virtual machines, a real load balancer, DNS with several addresses or a firewall between machines.
- **The Kubernetes test kept files in an S3 store.** Keeping them in the database (`evidenceStore.kind: database`) was rendered and linted, not run on a cluster.
- **Connectors are tested against fixtures, not against the products themselves.** The guides are under [`docs/connectors/`](connectors/). Only the scan diver and the Cipherazzi diver for Windows have run against real hosts, on one small lab network.
- **COVE AI is tested against a stand-in provider.** [`docs/operations/cove-ai.md`](operations/cove-ai.md) says what was tried against a real one.
- **Not checked:** SELinux, Docker's `nftables` backend, a large database, a slow network, two PostgreSQL minor versions in one pair of main and standby, and restoring a 0.8.0 backup into an installation that keeps its files in the database.
- **The repairs to the take-over were not read by an independent reviewer** after they were made. Their tests, and the same tests failing with each repair removed, stand for them.

## Limits of the product

- **Nothing takes over by itself.** With a standby database, a person runs `./cove db promote`. Until then nobody can work, and what the main database wrote in its last moments can be lost. [`docs/operations/several-machines.md`](operations/several-machines.md) says for each failure what stops and what is lost.
- **Backups are not encrypted and not scheduled by COVE.** See [`docs/operations/backup-restore.md`](operations/backup-restore.md).
- **No objectives are set** for recovery time, recovery point or alert thresholds. Whoever runs COVE sets them.
- **The threat model lists what is covered and what is not:** [`docs/threat-model.md`](threat-model.md).

## Continuous integration

No workflow runs on GitHub. The definition is held in [`deploy/ci/github/`](../deploy/ci/README.md); the stages above are run locally before a release.
