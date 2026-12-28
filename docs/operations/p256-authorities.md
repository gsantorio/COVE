# Certificates that stop being trusted before they end

In December 2026 the programs that decide which certificate authorities browsers and systems trust announced dates for authorities with an ECDSA P-256 key. A certificate below such an authority fails on that day, whatever its own end date says. **Certificates** counts them and says for each: affected, not affected, or not known.

## What each program says

Every source was opened on 2026-12-27.

| Program | Date | What it covers | Source |
|---|---|---|---|
| Windows | February 23, 2027 | ECDSA P-256 **root** certificates in the Microsoft Trusted Root Program. No purpose is named. Other Microsoft products: dates to follow | [Announcement of December 4, 2026](https://raw.githubusercontent.com/TrustedRootProgram/Program-Requirements/main/Announcements.md) |
| Edge, and apps with WebView2 | By March 15, 2027 | Any site certificate that chains to an authority with a P-256 key. The post does not mention private authorities | [Microsoft Edge Blog](https://blogs.windows.com/msedgedev/2026/12/04/post-quantum-certificate-changes-coming-to-microsoft-edge/) |
| Chrome, expected from version 164 | March 15, 2027, 00:00 UTC | TLS server certificates that chain to a root in the Chrome Root Store, if any authority in the chain has a P-256 key, whenever they were issued. Private authorities trusted locally are not affected. The date could move earlier | [CCADB list](https://groups.google.com/a/ccadb.org/g/public/c/E4M_IG6VT_o), [blog](https://blog.google/security/keeping-https-connections-safe-in-chrome/) |
| Firefox | March 15, 2027 | Intermediate and root certificates with a P-256 key, in publicly trusted chains, for TLS | [dev-security-policy](https://groups.google.com/a/mozilla.org/g/dev-security-policy/c/Hz2eddjL68c) |
| Apple, policy 2.1, section 1.7.1 | March 15, 2027 | Every authority certificate in the Apple Root Program with a P-256 key, for every trust purpose, so email too. From January 15, 2027 such a key must not sign a subscriber certificate | [Policy](https://raw.githubusercontent.com/apple/apple-root-program/main/policy.md) |

A P-256 key in the server's own certificate is not what these dates are about. Chrome and Edge advise servers to move away from it all the same.

## How a certificate is judged

- **Affected:** the chain on record leads to a public root, and an authority in it has an elliptic-curve key of 256 bits. A scan records the size and not the curve, so the page says "256-bit elliptic curve key", and "(P-256)" only where a certificate file or the list of public roots names the curve. The rules for public TLS certificates allow no other curve of that size (Baseline Requirements 2.3.2, section 6.1.5). A curve that a source names as another one does not count.
- **Not affected:** no such key in a chain that is complete, or an authority of your own: an administrator added it, or it is your certificate service. Chrome, Firefox, Apple and Windows named public authorities only. Edge did not say whether private ones are included.
- **Chain not known:** the server sent no chain, a key in it is not on record, the last authority is neither on record nor on the list, or two certificates with different keys fit one name.
- **Could not judge:** the chain has such a key, and its root is on record but not on the list of public roots. Microsoft or Apple may still trust that root, and then their dates apply. The count under this name also holds the certificates whose chain is not known.
- Servers often do not send the root. Its key then comes from the list of public roots that ships with each release ([dependencies](../dependencies.md)). The list is Mozilla's, so a root that only Microsoft or Apple trusts is not on it.
- The Windows date applies only where the root itself has such a key. Chrome, Edge and Firefox speak of TLS server certificates, so a certificate that was never seen on a server and has no root trusted for servers has the Apple date only.
- A browser may build another chain than the one the server sent.

## What to do

Get a new certificate from a chain without a P-256 authority. Renewing from the same authority does not help. An alert on Certificates counts to the day trust ends when that comes before the certificate's own end, and is sent once like the others. Home lists such a certificate from 30 days before.

## Shorter certificates of Let's Encrypt

[Let's Encrypt](https://letsencrypt.org/upcoming-features/) (page of July 22, 2026, read on 2026-12-27) issues for 64 days from February 10, 2027 and for 45 days from February 16, 2028, before the rules for every public authority ask for it. The advice for the next certificate and the renewals a year count it for chains that lead to a root of the Internet Security Research Group.
