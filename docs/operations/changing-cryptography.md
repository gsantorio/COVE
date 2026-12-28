# How a system can change, and validated modules

A system's page shows both under "Changing its cryptography", for roles with the right to details. Each answer is worked out when the page is read. Nothing is stored and there is no score.

## How a system can change

| Answer | Meaning |
|---|---|
| Needs new equipment | At least one part cannot change without it |
| Needs a release | A new version of a product or of the system's own code |
| Not known | Nothing on record settles it, or one part cannot be judged |
| Can change by configuration | Every fact on record says so |

The table is in order: the hardest fact gives the answer. "Not known" stands above "Can change by configuration", so an easy part never covers one that nobody can judge. The page shows the facts that decided, and folds the others.

| Fact | Source | Gives |
|---|---|---|
| Change path of an installed product | Template `changePath`: `pathKind`, `needsEquipment` | `configuration`: configuration. `code`, `supplier`: release. `equipment`, or `needsEquipment` true: equipment |
| Support that has ended | Template `productLifecycle`: `endOfSupportDate` | Release. A later date gives nothing |
| Trust anchor that cannot be updated | Template `signingTrust`: `anchorUpdatable` false | `firmware`: equipment. Other purposes: release. `true` or an empty cell gives nothing |
| Server address people connect to | [What it takes](what-it-takes.md) | Only a setting: configuration. An upgrade: release. A replacement: equipment for a device, release for software. Not known or not tested: not known |
| Code review of the system | Newest review of each project; public-key algorithms that are not quantum-safe, named in a program | Release. Algorithms in settings files and TLS versions do not count |

- A product counts where inventory lists it on a machine of the system's path, client groups included. A release that is missing on one side rules nothing out.
- A stated change path answers for a machine whose server address is not known or not tested.
- A server that is quantum-safe already gives no fact: that does not show how the next change will go.
- These assignments are this product's own reading. No standard defines them.

The report "Federal migration plan", part 5, has the same answer for each system.

## Validated modules

NIST's Cryptographic Module Validation Program (CMVP) publishes each certificate on a page of its own. **Its search offers no file to download**, so there is no import of the list and nothing is compared with it. A person copies the lines of a certificate into the owner template `moduleValidation`:

| Column | On the certificate's page |
|---|---|
| `validationReference` | Certificate number |
| `standard` | Standard, for example `FIPS 140-3` |
| `status` | Status: `Active`, `Historical` or `Revoked` |
| `sunsetDate` | Sunset Date, written as `2031-11-12` |
| `approvedAlgorithms` | Approved Algorithms, separated by commas. At most 2,000 characters; if the list is longer, leave out others before ML-KEM, ML-DSA and SLH-DSA |
| `moduleName`, `moduleVersion` | Module name and its version |
| `assuranceReviewDate` | The day you looked it up |

`product` and `release` are the names inventory uses. A file with the former header, without the last two columns, is still read.

| Answer | When | For federal agencies |
|---|---|---|
| Active | Recorded as active, FIPS 140-3, with a number, sunset date not passed | New and existing systems |
| Historical | Recorded as historical, or FIPS 140-2 recorded as active after September 21, 2026 | Existing systems only |
| Revoked | Recorded as revoked | Use is no longer permitted |
| Could not judge | Anything else: no number, no standard, another status such as "in process", a sunset date that has passed | Look the certificate up again |

On a system's page the answer holds only where the installed release is exactly the one on record. For another release, or one nobody recorded, it is "Could not judge".

The report "Federal cryptographic inventory" counts the modules on record by answer, says how many active certificates list a post-quantum algorithm, and names them in a table that is not for submission.

### What was read at NIST

All on 2026-12-27, below `https://csrc.nist.gov/projects/cryptographic-module-validation-program`.

| Page | What it says |
|---|---|
| (the page itself) | FIPS 140-2 modules are accepted "through September 21, 2026. After that time CMVP will place the FIPS 140-2 validated modules on the Historical list, allowing agencies to continue using these modules for existing systems only." FIPS 140-3 modules are active for 5 years, or 2 for interim validations. Use of a revoked module "is no longer permitted" |
| `/validated-modules` | A revoked validation "may not be referenced to demonstrate compliance". Historical modules should not go into new systems and can be procured for legacy systems |
| `/validated-modules/search` | No download. The result has certificate number, vendor, module name, module type, validation date and status, and no algorithms. Its list of algorithms to filter by has none of the post-quantum ones. A search for active FIPS 140-2 certificates finds none; FIPS 140-3 has 791 |
| `/certificate/4282` | FIPS 140-2, Historical, "Moved to historical list due to sunsetting" |
| `/certificate/5586`, `5588`, `5618` | FIPS 140-3. Approved Algorithms list entries such as "ML-KEM KeyGen" and "ML-DSA SigGen"; 5586 and 5618 also "SLH-DSA SigVer" |

The first page says what NIST planned and not on which day it moved the certificates. That none is active now was seen in the search.
