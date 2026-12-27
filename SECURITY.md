# Security

COVE is a private project. This repository, its builds, images, logs, demos and reports are private until the owner authorizes otherwise.

## Reporting a problem

Report suspected vulnerabilities privately to the repository owner through a private GitHub security advisory on `gsantorio/COVE`, or directly to the owner. Do not open a public issue and do not include live evidence, credentials, hostnames or exports in a report. Use synthetic `example.test` data to reproduce.

## Ground rules for contributors and agents

- Never commit credentials, tokens, private keys, packet captures, HTTP Spy content, live exports or enterprise data. `make verify` runs a secret scan; it must pass before every push.
- Push only to the verified private destination (repository ID recorded in `docs/build-status.md`). `tools/verify-remote.sh` checks identity and visibility and must pass before each push.
- COVE collection is read-only. No scanning, certificate issuance, interception, key recovery or automatic configuration change.
- Demo sign-in, bootstrap credentials and sample data must be off in production. The API refuses to start otherwise.
- See `docs/threat-model.md` for trust boundaries and data handling.

No security approval or production validation is claimed for this code.
