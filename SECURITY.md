# Security

No security approval or production validation is claimed for this code, and nobody outside the project has reviewed its security. [`docs/status.md`](docs/status.md) says what was tested and what was not.

## Reporting a problem

Report a suspected vulnerability privately: on GitHub, open the repository's **Security** tab and choose **Report a vulnerability**. Do not open a public issue, and do not put live evidence, credentials, hostnames or exports in a report. Use synthetic `example.test` data to reproduce.

## Ground rules for contributors

- Never commit credentials, tokens, private keys, packet captures, HTTP Spy content, live exports or enterprise data. `make verify` runs a secret scan; it must pass before every push.
- Push only to this repository. `tools/verify-remote.sh` checks the destination by its ID and must pass before each push.
- COVE collection is read-only. No scanning, certificate issuance, interception, key recovery or automatic configuration change.
- Demo sign-in, bootstrap credentials and sample data must be off in production. The API refuses to start otherwise.
- See `docs/threat-model.md` for trust boundaries and data handling.
