# osquery results (`osquery.results`)

Reads what [osquery](https://osquery.io) answers about a machine: the output of `osqueryi --json`, or the results and snapshot logs of `osqueryd`. Nothing connects to osquery or to the machine; a person uploads the file.

**Verification: samples, and one real run.** The Linux queries ran on one real Ubuntu 22.04 machine with osquery 5.16.0. The tests use invented files of the same shape. The Windows queries and the logs of `osqueryd` have been tried with invented files only.

## What the evidence means

Everything is in state `installed`. A package shows that the software is on the machine, and a certificate that it is in a store there. Neither shows that anything uses it.

## File

One or more answers after each other, so the files of several machines can be joined with `cat`. In a log, each line is one JSON object. COVE reads the event, batch and snapshot forms.

Each row needs the machine and the time:

| What | From a query | From a log line |
|---|---|---|
| Machine | column `hostname` (`system_info.hostname`) | column `hostname`, the decoration `hostname`, or `hostIdentifier` |
| Time | column `unix_time` (`time.unix_time`) | `unixTime` |
| Addresses, optional | column `addresses`, separated by spaces | column or decoration `addresses` |

A row without a machine or a time is refused, and so is a UUID or `localhost` as the machine. osquery uses the host name as `hostIdentifier` unless it is configured otherwise.

| Table | Read | Goes to |
|---|---|---|
| `os_version` | `name`, `version` without the part in brackets | Deployment of the operating system |
| `deb_packages`, `rpm_packages` | `name`, `version` without the epoch, `status` | Deployment, for the packages below |
| `programs` | `name`, `version` | Deployment, for products of [the catalog](../operations/what-it-takes.md#the-catalog), nginx, Apache HTTP Server and HAProxy |
| `certificates` | `common_name`, `issuer2`, `serial`, `sha1`, the two dates, `key_algorithm`, `key_strength`, `signing_algorithm` | Installed certificate |

A query can name the table in a column `source_table`, as the ones COVE offers do. Without it, the columns decide. Rows of other tables are left alone.

| Product | Packages |
|---|---|
| OpenSSL | `openssl`, `openssl-libs`, `libssl3`, `libssl3t64`, `libssl1.1` and similar |
| OpenSSH | `openssh-server` |
| nginx, Apache HTTP Server, HAProxy, Node.js | `nginx`; `apache2`, `httpd`; `haproxy`; `nodejs` |
| OpenJDK, Eclipse Temurin | `openjdk-21-jre-headless`, `java-21-openjdk` and similar; `temurin-21-jdk` and similar |

When a machine has several versions of one product, the lowest is on record and the others are named beside it. A later file with a newer version replaces the older one. Software that is gone is not removed: COVE does not take silence for absence.

## How to get this file

The console offers both sets of queries under Connections, osquery.

    # Linux
    osqueryi --json < osquery-linux.sql > server01.json

    # Windows, in PowerShell
    Get-Content -Raw .\osquery-windows.sql | & "$env:ProgramFiles\osquery\osqueryi.exe" --json | Out-File -Encoding utf8 server01.json

## Certificates

osquery gives a SHA-1 fingerprint and no SHA-256. COVE's list of certificates goes by SHA-256, so an installed certificate is not added to it. When the list has one with the same serial number, end date and issuer, its row says "Installed on" and the machine. The others stand below the list under "Installed only". No count, alert or report includes them.

Authorities (`ca` = 1) are left out: a system brings them by the hundred.

## What is never kept

User names, SIDs, paths, maintainers, command lines and every column not named above. A certificate of a user's own store (`username` set, or `store_location` `Users` or `CurrentUser`) is left out. A common name with an e-mail address is withheld. Software without a role in key exchange is counted and not named. A column whose name announces a secret is dropped, and the machine's record says so. A file with a private key anywhere is refused whole.

## Matching

The machine is matched by the same rules as every other source: name and address, or the full host name. A short name alone goes to a person to decide.

## Sources, read 2026-12-27

- Tables: [certificates](https://github.com/osquery/osquery/blob/master/specs/certificates.table), [os_version](https://github.com/osquery/osquery/blob/master/specs/os_version.table), [system_info](https://github.com/osquery/osquery/blob/master/specs/system_info.table), [deb_packages](https://github.com/osquery/osquery/blob/master/specs/linux/deb_packages.table), [rpm_packages](https://github.com/osquery/osquery/blob/master/specs/linux/rpm_packages.table), [programs](https://github.com/osquery/osquery/blob/master/specs/windows/programs.table)
- [Output of osqueryi](https://github.com/osquery/osquery/blob/master/docs/wiki/introduction/using-osqueryi.md) and [log formats](https://github.com/osquery/osquery/blob/master/docs/wiki/deployment/logging.md)
- [Windows certificate stores](https://github.com/osquery/osquery/blob/5.16.0/osquery/tables/system/windows/certificates.cpp)
- Package names: packages.debian.org (bookworm), packages.fedoraproject.org and [Adoptium](https://adoptium.net/installation/linux). The pages of `libssl3` and `libssl3t64` could not be opened; `libssl3` was seen on the real machine. The packages of SUSE could not be read, so their OpenSSL library is not recognized.
