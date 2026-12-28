# VPN tunnels

Tunnels carry a lot of traffic for a long time, so recording one today pays off more than recording a single connection. There are two ways to bring them in:

| Way | Connection | What it says |
|---|---|---|
| A CSV file that an administrator of any vendor fills in | `cove.facts`, template `vpnTunnel` | `declared` or `claimed`: a person stated it |
| The lists strongSwan prints | `strongswan.swanctl` | `observed` for what is in use, `configured` for the settings |

Nothing connects to a gateway or tests one. The tunnels are on the Systems page, under "VPN tunnels", for readers of details. They are in no other number, because those count tested servers and seen connections.

**Verification: fixture only.** `fixtures/vpn/` and `fixtures/facts/` are invented. The strongSwan layout was read in strongSwan's own source, not tried on a running gateway.

## Any vendor: the CSV template

`contracts/templates/facts/vpnTunnel.csv`, with a filled-in `vpnTunnel.example.csv`. One row for each tunnel. General rules are in [owner-templates.md](owner-templates.md).

| Column | What to write |
|---|---|
| `subjectType`, `subjectKey` | `asset` and the gateway's name in the inventory, or `system` or `service` and its name |
| `tunnelName` (required) | The name on the gateway |
| `localGateway`, `remoteGateway` | Address or name of each end |
| `ikeVersion` | `1` or `2` |
| `keyExchange` | The group: `group19`, `19`, `DH Group 14`, `ML-KEM-768`. Several choices: separate them with `;` |
| `additionalKeyExchanges` | Exchanges made on top of the first (RFC 9370), such as `ML-KEM-768`. `none` when there are none |
| `authentication` | `presharedKey`, `rsa`, `ecdsa`, `eddsa`, `mlDsa`, `slhDsa`, `publicKey` (algorithm not known), `eap` or `other` |
| `encryption`, `integrity` | The cipher, and the integrity check or PRF |
| `usesPresharedKey` | `yes` or `no`. **Never the key** |
| `postQuantumPresharedKey` | RFC 8784: `yes`, `optional` (the tunnel can come up without it) or `no`. **Never the key** |
| `lifetimeSeconds` | Whole number |

A column named like a key (`psk`, `ppk`, `shared key`, `ike key`, `secret` and the like) refuses the whole file. A value that looks like a key refuses its row. A short key typed into a name cannot be recognized.

## strongSwan

Run this on the gateway. It needs strongSwan 5.7 or newer, managed with swanctl:

```sh
{ echo "# cove.swanctl/1 gateway=$(hostname) taken=$(date -u +%Y-%m-%dT%H:%M:%SZ)"; sudo swanctl --list-sas; sudo swanctl --list-conns; } > vpn.txt
```

The first line is required: swanctl prints neither the gateway's name nor the time. The gateway is tied to the inventory by that name. Do not use `--raw` or `--pretty`. Files of several gateways can be joined.

| List | Read | State |
|---|---|---|
| `--list-sas` | Connection name, both addresses, IKE version, cipher, integrity, key exchange, additional key exchanges, `/PPK` | `observed` |
| `--list-conns` | Connection name, addresses, IKE version, rekey time, kind of authentication, whether a PPK is set up and required | `configured` |

**Why `observed`.** `--list-sas` is the gateway's own report of negotiations it completed, the same standing as a sensor's log. It is no setting and no person's statement. Only tunnels in the state `ESTABLISHED` or `REKEYING` count; the others are listed as not accepted.

**What stays unknown.** `--list-conns` does not print the key exchange, and `--list-sas` does not print the authentication. Neither fills the other's gap. A child tunnel's own ML-KEM exchange is not read, so such a tunnel can be better than it looks. A tunnel that is down when the list is made is missing from it.

**Newer lists.** The newest list of a gateway counts. Tunnels that only an older one names are counted under the table and not shown. Someone who dials in is counted by connection, without name or address.

**Not kept:** identities, certificates, the ID of a post-quantum key, SPIs, networks behind the tunnel, traffic counts, and the name and address of a person's device.

**Refused whole:** a file with a line that looks like a key: `SK_…` session keys, keys from `ip xfrm state`, a `secrets` section, `ipsec.secrets`, PEM. A file without the first line. The raw form.

## What the verdict says

| Fact | Verdict |
|---|---|
| Key exchange with ML-KEM (IANA IDs 35 to 37), alone or as an additional exchange | Quantum-safe |
| Any MODP, ECP, Brainpool, Curve25519 or Curve448 group without one | Not quantum-safe |
| Several choices | As good as the worst of them |
| A name nobody knows, or none | Not known |
| Post-quantum preshared key (RFC 8784) | Said beside the verdict, never instead of it. It protects recorded traffic if the key is long, random and secret, which nobody can see from outside |
| Authentication | On its own. It matters for live attacks and does not change the key exchange |
| IKE version 1, small groups, old ciphers | "Weak today", beside the verdict |

RFC 8784 mixes the key into the keys of the tunnel's traffic, not into the first IKE messages. RFC 9867 describes a way that covers those too; neither file tells which of the two is used.

## Other vendors

Use the CSV template. No other vendor's output is read:

- **Fortinet:** `diagnose vpn ike gateway list` prints session keys (`SK_ei`, `SK_er`). **Never send it.**
- **Cisco IOS XE:** a sample of `show crypto ikev2 sa detail` names an ML-KEM exchange, but Cisco's page refused a direct download, so its exact layout is not confirmed.
- **Palo Alto Networks and others:** not looked at.

## Sources, read on 2026-12-27

- strongSwan: `src/swanctl/commands/list_sas.c`, `list_conns.c`, `src/libcharon/plugins/vici/vici_query.c`, `src/libstrongswan/crypto/key_exchange.c`, `src/libstrongswan/credentials/auth_cfg.c` in <https://github.com/strongswan/strongswan>; <https://docs.strongswan.org/docs/latest/swanctl/swanctlListSas.html> and `swanctlListConns.html`
- IANA, key exchange method IDs: <https://www.iana.org/assignments/ikev2-parameters/ikev2-parameters-8.csv>
- [RFC 9370](https://www.rfc-editor.org/rfc/rfc9370) additional key exchanges, [RFC 8784](https://www.rfc-editor.org/rfc/rfc8784) and [RFC 9867](https://www.rfc-editor.org/rfc/rfc9867) post-quantum preshared keys, [RFC 9395](https://www.rfc-editor.org/rfc/rfc9395) end of IKE version 1
- Fortinet: <https://docs.fortinet.com/document/fortigate/latest/administration-guide/44240/ipsec-related-diagnose-commands>
