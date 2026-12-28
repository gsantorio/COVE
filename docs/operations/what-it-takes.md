# What it takes to make a server quantum-safe

A scan finds which servers do not accept quantum-safe key exchange. For each of them the console says what a person has to do. It stands on the system's page under Systems, as a filter there, and as four counts on Home under "To fix".

## The answers

| Answer | Meaning |
|---|---|
| Only a setting | The version on record can. The scan did not find it on offer, so something is switched off or has to be turned on. |
| An upgrade | A later version can. The step names it. |
| A replacement | The vendor ended support, so no version will. Also when your own lifecycle records say that support for the operating system or device has ended. |
| Not known | Nothing on record settles it. It never means that there is nothing to do. |

A server without a current test gets no answer: test it first. Servers whose tests disagree do get one, so the four counts add up to the servers that Home calls not quantum-safe.

## What an answer rests on

Open "Certificate and test details" and read "What this rests on" to see the product and version, the connection that delivered them, the first version that can, and the vendor's page with the day it was read.

- **An SSH server** is judged by what it says of itself when the scan connects. Only without that does installed software count.
- **A TLS server** is judged by the software on record for its machine. A device or a server with TLS of its own (F5 BIG-IP, Caddy) counts first, then the operating system and TLS libraries, then runtimes such as Java. Among equals, the one that needs the most work decides. The others stay listed.

Answers are worked out each time the page is read. Nothing is stored, so a new import changes them at once.

## Accepting it is not requiring it

A server that accepts quantum-safe key exchange mostly accepts classical key exchange too. Systems, the service's page, All figures and the executive report say which. It changes no count of quantum-safe servers.

| Answer | When |
|---|---|
| Requires quantum-safe | An SSH server lists quantum-safe methods only. |
| Still accepts classical | It accepted X25519, secp256r1 or secp384r1 in the scan, or lists a classical SSH method. |
| Not known | The scan did not try classical key exchange, or the server refused those groups in TLS 1.3. The scan never connects as a client that has only TLS 1.2, so for TLS it cannot show that quantum-safe is required. |

"Before you make it a requirement" on the service's page reads the connections in the time window for two changes: requiring quantum-safe key exchange, and requiring TLS 1.3. A client is one program on one machine or address.

- **Would keep it:** it used what would be required every time, or the same program on the same machine did, here or with another server on this site, and has not gone without it since.
- **Would lose the connection:** it used an older TLS version after the server was known to accept TLS 1.3. A server picks TLS 1.3 whenever the client offers it.
- **Cannot be judged:** everything else. A client that chose classical key exchange may still support quantum-safe. One that used quantum-safe once and only classical since is here too, with the day it last used it (in UTC). The service's page also lists it as fallen back when its connections of 90 days show it.

It is a reading of what was seen. A client that did not connect in the window is not in it.

## Bringing in installed software

Any of these fills in the unknowns:

- a CMDB snapshot with the operating system or deployments of each machine
- a Configuration Manager export with operating systems and installed software
- [osquery results](../connectors/osquery.md): operating system and packages of a machine
- [a Microsoft Defender export](../connectors/defender.md): the same for each device
- an evidence file (`cove.facts`) with `softwareInstall` rows

Give operating systems their exact release ("9.7", not "9"). See [Connections and divers](divers-and-notifications.md).

## Limits

- **"Can" is not "does".** The catalog says what a version is able to do. Only a scan shows what a server does, so scan again after a change.
- **Inventory does not say which program answers.** A machine can hold OpenSSL while its web server uses something else. Check what the answer rests on before you plan work.
- **Distributions carry changes back** into older package numbers. An old OpenSSL or OpenSSH package on Linux therefore gets "Not known", unless the exact release of the distribution is on record.
- **nginx and Apache** use the TLS of the machine they run on, so they are not in the catalog. Look at OpenSSL or the operating system.
- **Key exchange only.** Certificates and signatures are a separate step.
- **The catalog ages.** It ships with each release and carries its date. A product or version that came later is missing until the next release.

## The catalog

Version 2026.12-1, read 2026-12-27. Every row was read at the page of its vendor or project; products without such a statement are left out. For Debian and FreeBSD the page states only the OpenSSL version, and the rest is our conclusion from OpenSSL 3.5. For Java the page is Oracle’s; the OpenJDK source agrees, and the pages of other vendors were not read. For Envoy, whether a version before 1.40.0 accepts the group was not confirmed at the source. The file is `src/Cove.Connectors/Readiness/pqc-catalog.json`.

| Product | Can from | On by default from | Read at |
|---|---|---|---|
| OpenSSL | 3.5.0 | 3.5.0 | [source](https://github.com/openssl/openssl/blob/openssl-3.5/NEWS.md) |
| LibreSSL | 4.3.0 | No, or not stated | [source](https://ftp.openbsd.org/pub/OpenBSD/LibreSSL/libressl-4.3.0-relnotes.txt) |
| Mozilla NSS | 3.105 | 3.118 | [source](https://firefox-source-docs.mozilla.org/security/nss/releases/nss_3_105.html) |
| Caddy | 2.10.0 | 2.10.0 | [source](https://github.com/caddyserver/caddy/releases/tag/v2.10.0) |
| Traefik | 3.5.0 | 3.5.0 | [source](https://github.com/traefik/traefik/blob/v3.5.0/CHANGELOG.md) |
| Envoy | 1.40.0 | 1.40.0 | [source](https://www.envoyproxy.io/docs/envoy/latest/version_history/v1.40/v1.40.0) |
| Kong Gateway | 3.17 | No, or not stated | [source](https://developer.konghq.com/gateway/post-quantum-tls/) |
| HAProxy Enterprise | 3.2 | No, or not stated | [source](https://www.haproxy.com/blog/how-to-enable-post-quantum-cryptography-and-tls-termination-with-haproxy) |
| Oracle Database | 23.26.0 | 23.26.1 | [source](https://www.oracle.com/security/database-security/crypto-roadmap/) |
| Java (JDK or JRE) | 25.0.5 or 27 | 25.0.5 or 27 | [source](https://www.oracle.com/java/technologies/javase/25-0-5-relnotes.html) |
| Node.js | 22.20.0 or 24.5.0 | No, or not stated | [source](https://nodejs.org/en/blog/release/v24.5.0) |
| Go | 1.24 | 1.24 | [source](https://go.dev/doc/go1.24) |
| OpenSSH | 8.5 | 8.9 | [source](https://www.openssh.com/releasenotes.html) |
| OpenSSH for Windows | 10.0 | No, or not stated | [source](https://github.com/PowerShell/Win32-OpenSSH/releases) |
| Dropbear SSH | 2025.87 | 2025.87 | [source](https://github.com/mkj/dropbear/blob/master/CHANGES) |
| Bitvise SSH Server | 9.51 | No, or not stated | [source](https://bitvise.com/ssh-server-version-history) |
| F5 BIG-IP | 17.5.1 | No, or not stated | [source](https://techdocs.f5.com/en-us/bigip-17-5-1/big-ip-release-notes/big-ip-new-features.html) |
| FortiOS (FortiGate) | 7.6.5 | 7.6.5 | [source](https://docs.fortinet.com/document/fortigate/7.6.0/new-features/980825/enhanced-https-management-security-with-post-quantum-tls-algorithms-7-6-5) |
| PAN-OS | 12.1 | No, or not stated | [source](https://docs.paloaltonetworks.com/network-security/quantum-security/administration/quantum-security-concepts/support-for-quantum-features) |
| Windows Server | 2025 | No, or not stated | [source](https://learn.microsoft.com/en-us/windows/win32/secauthn/tls-supported-groups-in-windows-11-24h2-and-later) |
| Windows Server 2012 | None: support ended 2023-10-10 | No, or not stated | [source](https://learn.microsoft.com/en-us/lifecycle/products/windows-server-2012-r2) |
| Windows 11 | 10.0.26100 | No, or not stated | [source](https://learn.microsoft.com/en-us/windows/win32/secauthn/tls-supported-groups-in-windows-11-24h2-and-later) |
| Windows 10 | None: support ended 2025-10-14 | No, or not stated | [source](https://learn.microsoft.com/en-us/lifecycle/products/windows-10-enterprise-and-education) |
| Red Hat Enterprise Linux | 9.7 or 10.1 | 10.1 | [source](https://access.redhat.com/security/pqc/rhel) |
| AlmaLinux | 9.7 or 10.1 | 10.1 | [source](https://wiki.almalinux.org/release-notes/10.1.html) |
| Rocky Linux | 9.7 or 10.1 | 10.1 | [source](https://docs.rockylinux.org/releases/release_notes/10_1/) |
| Oracle Linux | 9.7 or 10.1 | 10.1 | [source](https://docs.oracle.com/en/operating-systems/oracle-linux/10/relnotes10.1/ol10-features-Security.html) |
| Amazon Linux | 2023.12 | No, or not stated | [source](https://docs.aws.amazon.com/linux/al2023/ug/crypto-policies-pq.html) |
| Debian | 13 | 13 | [source](https://www.debian.org/releases/trixie/release-notes/whats-new.en.html) |
| Ubuntu | 25.10 | 25.10 | [source](https://discourse.ubuntu.com/t/post-quantum-support-in-the-upcoming-26-04-lts/76840) |
| SUSE Linux Enterprise Server | 16.0 | No, or not stated | [source](https://www.suse.com/c/what-is-new-in-suse-linux-enterprise-server-16-0) |
| CentOS Linux 7 | None: support ended 2024-06-30 | No, or not stated | [source](https://blog.centos.org/2023/04/end-dates-are-coming-for-centos-stream-8-and-centos-linux-7/) |
| FreeBSD | 15.0 | 15.0 | [source](https://www.freebsd.org/releases/15.0R/relnotes/) |
