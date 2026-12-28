# Cryptography lists (CBOMs)

A cryptography list (CBOM) names the algorithms, certificates, protocols and keys of one thing. COVE has three kinds and shows them in one place.

| Kind | What it is about | Where it comes from |
|---|---|---|
| Supplier | One version of a product | The bill of materials the supplier sent, when it names cryptography |
| Code | One project | Its newest [code review](code-review.md) |
| System | One system | COVE makes it from what it holds about the system |

COVE stores no list of its own. It puts each one together when you open it, so it is as new as the evidence behind it.

## What is in the list of a system

- **Seen.** The algorithms and certificates of its connections, and what scans found on its servers, in the time window. With no window, all that COVE holds.
- **From its code.** The newest review of each project tied to the system. A review is tied when someone picks the system at the upload, or by its pipeline key.
- **From suppliers.** The bills whose product is installed on a server of the system. COVE knows this by the digest of the installed file, which the inventory has to report (`u_artifact_sha256`, see [the CMDB connector](../connectors/cmdb.md)). Without it a bill belongs to no system. Programs on the workstations that use a system are not part of its list.
- **Stated.** The algorithms that owners name for stored data and signers ([how they are judged](../connectors/owner-templates.md)), and the types of keys that a [key list](../connectors/key-lists.md) ties to the system. What nobody stated is not a row. A signer of a product, and a key without a system, are in no list.

The window counts for what was seen only. The knowledge date counts for all four: the list then shows what COVE knew on that day. A bill counts from the day COVE also knew that its product is installed on a server of the system. When that day is before the end of the window, the window ends on that day and keeps its length.

A system without any evidence is not in the list. That does not mean it uses no cryptography.

## How it is known

Each row keeps how COVE knows it, and COVE never makes it stronger.

| State | Meaning |
|---|---|
| `observed` | Seen in a real connection |
| `offered` | A server offered it in a scan. It does not show that anyone used it |
| `tested` | A scan tested for it |
| `configured` | A key service lists a key of this type. Nobody saw it in use |
| `declared` | A supplier, an owner, an inventory or the code says so. Nobody saw it in use |

The same algorithm seen in traffic and named by a supplier is two rows. Everything from code is `declared`: code shows what a program names, not what it runs.

A certificate has the state of its use at an address. When an inventory only says that a certificate is there, the row is `declared`, also in the part about servers.

## How COVE counts

The page, the list and the file have the same numbers. Each row counts once, in the first of these that fits: not quantum-safe, weak today, not known, quantum-safe. An asset that is known in two ways is two rows and counts twice. A key written in the code has a number of its own and is in none of the others. It comes first in the list. A key or other material in a bill counts as not known. Hashes and symmetric ciphers without a weakness are in none of them, only in the total.

What one asset is:

- **Seen:** one algorithm for one use and one state, however many servers have it. One certificate and one protocol version for one state. When a connection shows its cipher suite and not its key exchange, the list has a row "Key exchange not reported".
- **Code:** one algorithm for one use and one key size, however many lines have it. Keys written in the code: one for each file. Uses without a name: one for each kind of use.
- **Supplier:** each cryptographic part of the bill, as the supplier wrote it. The name also gives the curve, mode and padding when the bill has them. "Where" names the component of the bill that holds or provides it. A dash means that the bill names none.
- **Stated:** one algorithm for one use and one state. "Where" names the first data set, signer or key that has it.

A certificate is not quantum-safe when its key or its signature is not. A protocol version, such as TLS 1.3, is not known: the version does not say which algorithms are used. SSL 2.0 and 3.0 and TLS 1.0 and 1.1 are not quantum-safe: they are no longer allowed, and quantum-safe key exchange needs TLS 1.3.

A post-quantum algorithm that is a withdrawn draft (Kyber, Dilithium, SPHINCS+) or broken (SIKE, Rainbow) counts as weak today, not as quantum-safe. A certificate with one of them is not quantum-safe.

## Comparing two lists

Compare two versions of a product, two reviews of a project, or one system on two dates. COVE shows what is new, what is gone and how many assets of the second list are also in the first. New and same together are the second list. It goes by what an asset is, not by how it is known or where it was found. For a system on two dates, each side looks at a window of the same length that ends on its date, so what COVE no longer sees shows as gone. An algorithm that moved to another file is no difference. One that a supplier declared before and that was now seen is none either.

COVE's rules for reading code get better between releases, and a new rule finds what was in the code all along. When the two sides hold code that was read with different rules, the page says so: a difference among the assets from code can then come from the rules. Review the older project again to compare like with like. The chart "Over time" on a review says the same when the rules changed between its points.

SHA-1, 3DES and RC4 are written in many ways, so each is one asset for one use, whatever the spelling or mode. An HMAC is an asset of its own, apart from its hash. Keys written in the code are one asset for each file: when one of two keys in a file goes, the comparison shows no difference.

## The file

The download is a CycloneDX JSON document. On the page of a list you choose version 1.6, which more tools read, or 1.7. The list of CBOMs always gives 1.6. What a supplier wrote in 1.7 and 1.6 cannot hold, such as TLS groups, is only in the 1.7 file. For a system, each asset has the properties `cove:evidenceState` and `cove:origin`, and the document names the window, the knowledge date and what was left out. A supplier's list is the bill as COVE read it, so it can also hold parts without cryptography. The list of a code review has one part for each asset the page counts, and one for each library. The page of the review and the CBOM page give the same file. A script that asks for `/api/v1/code-scans/{id}/export?format=cbom` gets one part for each algorithm instead, so its count is lower.

Each algorithm has a kind (`primitive`), such as `signature`, `kem` or `mac`. `nistQuantumSecurityLevel` is the security category NIST gives a parameter set, such as 3 for ML-KEM-768. It is 0 for what a quantum computer breaks. It is missing when the name gives no parameter set, for hashes, for drafts and for hybrids, because NIST lists no category for those.

The file names servers and weak spots. Treat it like a report. Each download is in the audit trail.

## Who sees what

- Lists of systems and suppliers: whoever may open single records (`detail.read`).
- Lists of code: whoever may read code reviews (`code.read`). A platform administrator sees these only.
- When you may not read code, the list of a system says that code was left out.
- The download needs an account that may create and download reports.

## Limits

- The page shows the 500 newest lists, and 2,000 assets of one list. The file has all assets.
- An earlier date shows what COVE knew then and still has. Reviews deleted since, and machines, programs and bills that no longer count, are missing from it.
- A comparison does not say when code was left out for someone who may not read code. No role has that mix today.
- A place whose name looks like a password or a key is left out of the file of a system. The file of a review names each file as the review does.
- A list is not proof that there is nothing else. COVE knows what it saw, was sent or was given.
