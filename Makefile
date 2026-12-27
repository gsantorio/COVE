# COVE command contract (COVE-Build.md §11). Run from the repository root.
SHELL := /usr/bin/env bash
.SHELLFLAGS := -euo pipefail -c
export DOTNET_CLI_TELEMETRY_OPTOUT := 1
export DOTNET_NOLOGO := 1

.PHONY: doctor setup demo verify integration e2e cluster-test restore-test stop secret-scan verify-remote

doctor:        ## Check prerequisites and configuration without disclosing secrets
	@tools/doctor.sh
setup:         ## One-time local setup: generate untracked secrets
	@tools/setup.sh
demo:          ## Start the synthetic demo and import fixtures through the normal pipeline
	@tools/demo.sh
verify:        ## Locked restore, format check, build, unit/schema/connector tests, secret scan
	@tools/verify.sh
integration:   ## Real PostgreSQL, authorization, queue and connector tests in throwaway containers
	@tools/integration.sh
e2e:           ## Browser and API workflows with seeded roles
	@tools/e2e.sh
cluster-test:  ## Lint/render the chart and exercise a disposable cluster
	@tools/cluster-test.sh
restore-test:  ## Restore into isolated resources and compare the snapshot manifest
	@tools/restore-test.sh
stop:          ## Stop the demo, keeping volumes and evidence
	@tools/stop.sh
secret-scan:
	@tools/secret-scan.sh
verify-remote:
	@tools/verify-remote.sh
