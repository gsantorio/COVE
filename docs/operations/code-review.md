# Code reviews

On the Code page, an analyst, service owner or integration operator uploads a zip of source code. COVE lists where the code uses cryptography and which of it is not quantum-safe.

## What is kept

COVE reads the zip in memory, once. It never writes the zip or a file from it to disk, and stores neither.

It keeps the name of the review, the name of the zip, who uploaded it and when, counts, and one row for each finding: path, line number, algorithm, verdict and that one line of code. It also keeps the libraries that do cryptography: name, version as written, and the file that declares them. A version that is an address or looks like a key is left out. With a repository address, it keeps that address and the branch, tag or commit. Comments are taken out of the line. Every text in quotes is replaced by `…`, except names of algorithms, and so are rows of eight or more numbers and values that look like a key. In configuration files, so is what stands after a name such as `password`. Of a line in a text that runs over several lines, in a text with code in it or between the tags of a page, only the names of the algorithms are kept, because a password can stand there without quotes. A line in which COVE finds a private or secret key is not kept, whether the key is written as text or as bytes.

This is best effort, and no proof that no secret is left. Check the code for secrets before you upload it.

A review stays until someone deletes it. The person who uploaded it and a platform administrator may; its findings go with it. A platform administrator opens every review of the site, with its findings and the kept lines of code, so that they can manage and delete them. They cannot upload.

## What is read

Java, Kotlin, Python, C#, C and C++, Go, JavaScript and TypeScript, and configuration for nginx, Apache, SSH and OpenSSL, `.env` and `.properties` files included. Keys are also looked for in key files, JSON and XML. When COVE could read none of the files, the review says so. Comments, the code of libraries, build output, generated code, tests, minified files and archives inside the zip are left out. Each review says how many files it skipped, and why.

A test is left out by its folder or by its own name:

- Folders: `test`, `tests`, `__tests__`, `testdata`, `androidTest`, `sharedTest`, `testFixtures`, and names that end in `Tests` or `.Test`.
- Names: `*_test.go`, `test_*.py`, `*_test.py`, `tests.py`, `conftest.py`, `*Test.java`, `*Tests.java`, `*Test.kt`, `*Tests.kt`, `*Test.cs` and `*Tests.cs`.
- JavaScript and TypeScript only: `*.test.*` and `*.spec.*`. A file such as `portal.test.example.com.conf` or `tls.test.key` is read.

Generated code is a folder named `generated`, and files named `*.pb.go`, `*.pb.cc`, `*.pb.h`, `*_pb2.py`, `*_pb2_grpc.py`, `*.g.cs`, `*.generated.cs` and `*.Designer.cs`. A tool wrote it, so the fix belongs in what it was generated from. Folders named `testing` and `external` are read: they can hold code that runs in production.

Upper and lower case count in the names of files and in names that end in `Tests` or `.Test`, so `Latest.java` is read. COVE goes by the name alone. A production file that is named like a test, such as `LabTest.java` or `test_connection.py`, is skipped too. Rename it, or check it by hand.

## What counts as a use

A finding is a line where the code uses or chooses an algorithm. That can be a call, such as `hashlib.md5(data)` or `Cipher.getInstance("AES")`. It can also be a name on its own, because the call that uses it often stands somewhere else:

| Language | Names that count |
|---|---|
| Python | A name passed on or kept without a call, such as `hmac.new(key, data, hashlib.sha1)`, `DIGEST = hashes.SHA256` and `{"small": ec.SECP256R1}`. A name the file imports from a cryptography library, such as `sha1(data)` after `from hashlib import sha1` |
| JavaScript and TypeScript | The name in a Web Crypto object, such as `{ name: "ECDSA" }` and `hash: "SHA-256"`. A name the file imports from `@noble`, such as `secp256k1.sign(…)` |
| Python, JavaScript and TypeScript | The algorithm of a JSON Web Token as a setting or handed to a call, one name or two: `algorithm="RS256"`, `{ alg: "ES256" }` and `idTokenSigningAlgValues: ["RS256", "EdDSA"]`. A hash in a setting, such as `hash_type="sha256"`. The settings of the SSH libraries, such as `kex: ["curve25519-sha256"]`, and a list of TLS cipher suites joined with `:`, such as `CIPHERS = ":".join(["ECDHE-RSA-AES128-SHA", "AES128-SHA"])` |
| Java and Kotlin | Names in quotes such as `"SHA256withRSA"`, `"HmacSHA256"` and `"RSA/ECB/PKCS1Padding"`, members such as `HashType.SHA256` and `DigestUtils.sha256Hex(text)`, `KeyProperties`, a cipher suite handed to a call such as `cipherSuites(…)`, and Bouncy Castle classes, in Kotlin also without `new` |
| C# | `HashAlgorithmName`, `RSASignaturePadding`, `RSAEncryptionPadding`, `CngAlgorithm`, `KeyDerivationPrf` and `SecurityAlgorithms` |
| Go | `crypto.SHA256`, a hash that is passed on such as `sha256.New`, a signature such as `x509.SHA256WithRSA` in the setting `SignatureAlgorithm` or in a call, and the curves and cipher suites in the settings of `tls` |
| C and C++ | OpenSSL names such as `EVP_sha256`, and a list of cipher suites in one text such as `"ECDHE-RSA-AES128-SHA:!aNULL"`. The names of Mbed TLS and Windows CNG inside a call of that library, such as `mbedtls_md_info_from_type(MBEDTLS_MD_SHA256)` |
| Java, Kotlin, C# and Go | The algorithm of a JSON Web Token, such as `ES256`, `ECDH-ES` and `ML-DSA-65`, when it is handed to a call or is the value of one setting: `setAlgorithm(Algorithm.RS256)` and `alg = "RS256"` |
| Java, Kotlin, C#, Go, C and C++ | A curve in a call that makes a key, such as `GenerateKeyPair("P-256", random)`. SSH methods and key types in a setting or call that is named for them, such as `kexAlgorithms = […]` |

A line that only asks about a name is left out: a comparison such as `if alg == "RS256"`, a `case`, the left side of an arrow in a `when` or `switch`, a check such as `isinstance(key, ec.SECP256R1)`, and an error that is thrown. So are an import on its own, the types of parameters and TypeScript types, a name in a comment, and a variable that is only named like an algorithm. So is a call that only asks about an SSH name, such as `hostKeyAllowed("ssh-rsa")`. A call to the algorithm itself still counts in such a place: `isinstance(hashlib.md5(x), str)` and `h.equals(DigestUtils.md5Hex(x))` use MD5.

Each name in a call is a finding of its own: `setAlgorithms("ES256", "ES384")` gives two. When one line names the same algorithm twice, also in two ways such as `"RS256"` and `"SHA256withRSA"`, it is one finding. Two names of different strength, such as `"RS256"` and `SHA1WithRSA`, are two. A hash inside an HMAC is shown as an HMAC, as in `hmac.New(sha1.New, key)`, because what breaks the hash does not break the HMAC.

COVE also leaves out lines that name an algorithm and choose none:

- **Tables of names.** The rows of an enum, and of a map that gives names a label or a number. Three or more rows in a row that each hand over a class or function, such as `"small": ec.SECP256R1()` in Python and `"a": crypto.SHA256` in Go. A row of a table in C, such as `{ "md5", 16, EVP_md5 }`. A constant that only gives an algorithm its own name, the label of an object identifier (OID), and a list of three or more names outside a TLS or SSH setting. A library that lists every algorithm it knows gives no finding for each of them. A server that offers many token algorithms in one list gives none for that list either.
- **What the program refuses.** A list or call whose name says so, such as `weakSuites`, `disallowedCiphers` or `blockedAlgorithms`.
- **Labels.** A name in a log, a printed text, a title or description, an example, an annotation such as `@Schema(example = "RS256")`, a C# attribute or a Go struct tag.
- **Keys that are only loaded.** `KeyFactory.getInstance("RSA")`, `keyType = "RSA"`, `RSAPublicNumbers(e, n).public_key()`, and key types such as `EVP_PKEY_ED25519`. The line that makes the key or uses it is a finding when COVE knows its form.
- **Curves, TLS groups, cipher suites and SSH names on their own.** `return "P-256"`, `tls.CurveP256` or a suite outside the TLS settings, `elliptic.P384()` outside a call that makes a key, and an SSH name such as `"ssh-rsa"` outside a setting or call that is named for it.

Some such lines still come through:

- Code that turns a text or a number into an algorithm, one line for each: a `switch` or an `if` in front of `return hashlib.sha1`.
- A Python map with one or two algorithm classes, a Java or Kotlin map with a member such as `HashType.SHA256` as its value, and a map written as `Map.of("SHA256withRSA", 256)`.
- A constant whose name spells the algorithm in another way than its value, such as `AlgorithmRsaSha256 = "RS256"`.
- A call that only handles a name, such as `joinKexNames("curve25519-sha256", other)`.

The last two points of the first list are for Java, Kotlin, C#, Go, C and C++; in JavaScript and TypeScript a curve in a setting, such as `namedCurve: "P-256"`, is not a finding, and the `name: "ECDSA"` beside it is.

COVE reads patterns. It does not run the code or understand it, so it has limits:

- It follows no value through variables or from one file to another. The line with the name is a finding, and a call that gets its algorithm from a variable is one that says so.
- It misses names in forms it does not know: a function a project or library names itself, such as `sha256Hex(text)`, an import under another name (`from hashlib import sha256 as fast_hash`, `import hashlib as h`, `import *`), and an algorithm written as a number, an object identifier or a web address, as in XML signatures. The Java constants for those, such as `SignatureMethod.RSA_SHA1`, are not found either.
- It leaves out the symmetric encryption and key wrapping of tokens, such as `A256GCM`, and the TLS versions a program names outside its TLS settings.
- In Java, Kotlin, C# and Go, an example in JSON inside the code, such as `"alg": "ES256"`, is left out. In Go, that also leaves out a map written that way.
- It can miss a real choice that looks like something above: a name in quotes alone on its line between the arguments of a call, a Bouncy Castle class made without `new` in a comparison, the value behind the label of a `case` for the same algorithm, or a default value such as `name: String = "SHA-1"` when nothing in the name says what it is for.
- A key and the MAC or cipher it is for are one finding when they stand on lines next to each other, and two when they stand further apart.
- It can miss a real choice written as a list of three or more names, such as the token algorithms a server accepts, because it looks like a table. The settings for SSH and TLS are read whole.
- In Python and JavaScript it misses a list of cipher suites written as one text, such as `CIPHERS = "ECDHE-RSA-AES128-SHA:AES128-SHA"`, unless the line hands it to TLS, as `set_ciphers("…")` and `ciphers: "…"` do.
- A name in a list of ciphers or key exchange methods that COVE does not know is shown as it is written.

A review without findings is therefore no proof that the code uses no cryptography.

## The folder around the project

Many zips hold one folder with the whole project in it. COVE can leave that folder out of the paths. The name of a folder that is left out never makes COVE skip what is in it. It depends on how the code came:

| How the code came | The one top folder is left out |
|---|---|
| Fetched from a code host | Always: the host adds it |
| Sent with a pipeline key | Only when its name ends in a commit, as in `payroll-0a1b2c3` |
| Uploaded with a repository address | When its name ends in a commit, or is the name of the repository, alone or with `-` and more behind it, as in `payroll-main` |
| Uploaded without a repository address | Always |

With a repository address, any other folder stays in the path, so that the link of `src/a.java` leads to that file. What macOS adds to a zip, `__MACOSX` and `.DS_Store`, is not read and not counted.

## What needs work

A review puts together what needs work: keys written in the code, what is not quantum-safe, what is not known, and what is **weak today**. The last is a hash or cipher such as MD5 or 3DES. A quantum computer does not break it, but it is already broken or no longer allowed. A signature or key exchange that is weak today as well stays with what is not quantum-safe, and its row gives the reason.

The number of weak ones is among the hashes and symmetric encryption, not on top of them. It counts the findings COVE kept, so it can be too low when a review reached `MaxFindings`.

### What each finding says

Each finding says in words what is wrong and what to do. The page, the CSV and the CBOM use the same words. COVE works them out when it shows a review and does not store them, so better words also reach older reviews. A finding with nothing wrong says nothing: what is quantum-safe, and a hash or symmetric cipher without a known weakness, also when its name is in a variable. Two kinds of name are the exception, because they come with something to do: an algorithm whose standard is not finished, and a hash that is allowed only until 2030. This is general direction, not advice for one system.

The algorithm in a sentence changes with the finding. The sentence uses its short name, such as RSA for `RSA/ECB/OAEPWithSHA-256AndMGF1Padding`. A list names up to four. For a longer one, the sentence names three and says how many more there are.

**A quantum computer breaks it**

| Found | Problem | What to do | Standard |
|---|---|---|---|
| Key exchange | This uses X25519 key exchange. A quantum computer can later read traffic recorded today. | Replace it with ML-KEM, or with the hybrid group X25519MLKEM768. | FIPS 203 |
| Key exchange in an SSH setting | This uses key exchange with X25519 and P-256. A quantum computer can later read traffic recorded today. | Add the hybrid method mlkem768x25519-sha256. It needs OpenSSH 9.9 or later. | FIPS 203 |
| Signature | This uses ECDSA signatures. A quantum computer can forge them. | Sign with ML-DSA. SLH-DSA also works. | FIPS 204, FIPS 205 |
| Signature in an SSH setting, such as `HostKeyAlgorithms` | This uses Ed25519 signatures. A quantum computer can forge them. | Plan to move to the hybrid key type ssh-mldsa44-ed25519. It needs OpenSSH 10.6 or later and is still new. | |
| Signature named in a call that hashes, as `RSA-SHA256` in Node.js | This name stands for an RSA signature. A quantum computer can forge it. | Sign with ML-DSA. SLH-DSA also works. | FIPS 204, FIPS 205 |
| Encryption with a public key | This uses RSA encryption. A quantum computer can break it. | Agree on a key with ML-KEM, then encrypt with AES-256. | FIPS 203 |
| RSA or elliptic-curve key | This makes a P-256 key. A quantum computer can break keys of this kind. | Make an ML-KEM key for key exchange or an ML-DSA key for signatures instead. | FIPS 203, FIPS 204 |
| Key for key exchange only, such as X25519 | This makes an X25519 key. A quantum computer can break keys of this kind. | Make an ML-KEM key instead, or use the hybrid group X25519MLKEM768. | FIPS 203 |
| Key for signatures only, such as Ed25519 | This makes an Ed25519 key. A quantum computer can break keys of this kind. | Make an ML-DSA key instead. SLH-DSA also works. | FIPS 204, FIPS 205 |
| TLS groups | This TLS setting allows only X25519, which is not quantum-safe. | Add the hybrid group X25519MLKEM768. It needs TLS 1.3. | FIPS 203 |
| TLS cipher suites | This TLS setting allows ECDHE key exchange, which is not quantum-safe. | Use TLS 1.3 with the hybrid group X25519MLKEM768. | FIPS 203 |
| TLS group with a quantum-safe one on the same line | X25519 is still allowed next to a quantum-safe group. | Remove X25519 once every client supports the quantum-safe group. | |
| Key exchange with a quantum-safe one on the same line | X25519 is still allowed next to a quantum-safe key exchange. | Remove X25519 once every client supports the quantum-safe one. | |
| Signature in an SSH setting with a quantum-safe key type on the same line | Ed25519 is still allowed next to a quantum-safe key type. | Remove Ed25519 once every client supports the quantum-safe one. | |
| Old version of TLS, when the setting names no other: SSL 2.0, SSL 3.0, TLS 1.0, TLS 1.1 | This setting allows TLS 1.0, which is out of date and weak today. Quantum-safe key exchange needs TLS 1.3. | Use TLS 1.3 with the hybrid group X25519MLKEM768. | FIPS 203 |
| Key exchange as above, and one of the others is weak today | X25519 and Diffie-Hellman are still allowed next to a quantum-safe key exchange. Part of this list is also weak today: it uses SHA-1. | Remove diffie-hellman-group14-sha1 now, and the rest once every client supports the quantum-safe one. | |

"Only" is left out when the line also has a name COVE does not know. When one of these is weak today as well, the problem adds why: "This uses RSA signatures. A quantum computer can forge them, and the algorithm is weak today: it uses SHA-1 or MD5." When the setting names several, it says that part of the list is weak.

**Post-quantum, and still not something to keep**

A withdrawn draft and a broken scheme count as weak today, never as quantum-safe. A scheme whose standard is not finished counts as quantum-safe, with a note.

| Found | Problem | What to do | Standard |
|---|---|---|---|
| Kyber, the draft of ML-KEM | Kyber768 is a withdrawn draft and does not work with the final standard. | Replace it with ML-KEM. | FIPS 203 |
| Dilithium, the draft of ML-DSA | Dilithium3 is a withdrawn draft and does not work with the final standard. | Replace it with ML-DSA. | FIPS 204 |
| SPHINCS+, the draft of SLH-DSA | SPHINCS+ is a withdrawn draft and does not work with the final standard. | Replace it with SLH-DSA. | FIPS 205 |
| A draft in a TLS setting | X25519Kyber768Draft00 is a withdrawn draft and does not work with the final standard. | Replace it with the hybrid group X25519MLKEM768. | FIPS 203 |
| A draft in a list with good ones | The sentence of that one | Remove X25519Kyber768Draft00 from this list. | |
| SIKE, Rainbow | SIKEp434 is broken today. The attack needs no quantum computer. | Replace it with ML-KEM. For Rainbow: with ML-DSA. | FIPS 203 or FIPS 204 |
| FN-DSA (Falcon), HQC | NIST has not finished the standard for Falcon-512. | Do not rely on it in production yet. | |

**Weak today**

A quantum computer is not the matter here.

| Found | Problem | What to do |
|---|---|---|
| MD5 | MD5 is broken today: two different files can get the same MD5 value. | Use SHA-256 or SHA-3. |
| MD4 | MD4 is broken today: two different files can get the same MD4 value. | Use SHA-256 or SHA-3. |
| MD2 | MD2 is weak today: attacks on MD2 are known, and the IETF retired it in 2011. | Use SHA-256 or SHA-3. |
| SHA-1 | SHA-1 is broken for signatures. NIST will end all use of it by the end of 2030. | Use SHA-256 or SHA-3. |
| HMAC with one of these hashes | This HMAC uses MD5, which is out of date. | Use HMAC-SHA-256. |
| 3DES | 3DES is out of date. NIST has not allowed it for new encryption since the end of 2023. | Use AES-256-GCM. |
| DES | DES is broken today. Its key is so short that every possible key can be tried. | Use AES-256-GCM. |
| RC4 | RC4 is broken today, and TLS forbids it. | Use AES-256-GCM. |
| RC2 | RC2 is weak today. TLS used it only with a 40-bit key, which is no longer allowed. | Use AES-256-GCM. |
| IDEA | IDEA is weak today. The internet standards body (IETF) advises against it in TLS. | Use AES-256-GCM. |
| Blowfish, CAST5 | Blowfish is weak today: this cipher works in blocks of 64 bits, so long sessions leak data. | Use AES-256-GCM. |
| `NULL` as a cipher | NULL means no encryption. Anyone who sees the data can read it. | Use AES-256-GCM. |
| One of these in a list with good ones | The sentence of that one | Remove 3DES from this list. |
| Several of these in a list | 3DES and RC4 are weak today and should no longer be used. | Remove 3DES and RC4 from this list. |

SHA-224, SHA-512/224 and SHA3-224 are not weak today. They still get a sentence: "SHA-224 is allowed until 2030. After that, NIST no longer accepts this strength." with "Plan to move to SHA-256 or SHA-3." An HMAC with one of them gets none.

**Not known**

| Found | Problem | What to do |
|---|---|---|
| Name in a variable | The algorithm used here is not known: it is set in a variable. | Look up the value. RSA, Diffie-Hellman and elliptic curves need a quantum-safe replacement. |
| The same in a TLS setting | The algorithm used here is not known: it is set in a variable. | Look up the value, then check which key exchange groups it allows. |
| No name on the line | The algorithm used here is not known: the line does not name it. | Find out which algorithm this is. RSA, Diffie-Hellman and elliptic curves need a quantum-safe replacement. |
| Name that looks like a key | The algorithm used here is not known: the name looks like a key, so it was not kept. | Check this line. If it holds a key, make a new one, keep it outside the code, and stop using this one. |
| Name COVE does not know | The name Example is not known, so it is unclear whether this is quantum-safe. | Find out what this name stands for. RSA, Diffie-Hellman and elliptic curves need a quantum-safe replacement. |
| The same in a TLS setting | The name HIGH is not known, so it is unclear whether this is quantum-safe. | Check which key exchange groups this server allows. |
| Signature that names only a hash | This signature names only its hash. The kind of key decides whether it is quantum-safe. | Find out which kind of key signs here. RSA, DSA and elliptic-curve keys need a quantum-safe replacement. |
| TLS 1.2 or 1.3 | This sets the TLS version. It does not show whether the key exchange is quantum-safe. | Check which key exchange groups this server allows. For a setting with TLS 1.2 and not 1.3: The quantum-safe ones need TLS 1.3. |
| TLS suite with a shared key | This TLS setting uses a key that both sides already share. The code does not show how that key was made. | Find out how both sides got the shared key. |

**Keys in the code**

| Found | Problem | What to do |
|---|---|---|
| Private key block | A private key is written in the code. Anyone who can read the code can use it. | Make a new key, keep it outside the code, and stop using this one. |
| Encrypted private key block | An encrypted private key is written in the code. It does not belong there: its passphrase is often nearby. | Make a new key, keep it outside the code, and stop using this one. |
| Any other key | A secret key is written in the code. Anyone who can read the code can use it. | Make a new key, keep it outside the code, and stop using this one. |

Not every encrypted key says so in a way COVE can read. A review from before COVE told the two apart keeps the sentence for a private key.

### Where the direction comes from

- [NIST IR 8547](https://csrc.nist.gov/pubs/ir/8547/final), Transition to Post-Quantum Cryptography Standards (final, October 2026): which algorithms to move away from, and to which. It also ends the strength of SHA-224 after 2030.
- [FIPS 203](https://csrc.nist.gov/pubs/fips/203/final) is ML-KEM, for key exchange. [FIPS 204](https://csrc.nist.gov/pubs/fips/204/final) is ML-DSA and [FIPS 205](https://csrc.nist.gov/pubs/fips/205/final) is SLH-DSA, both for signatures.
- [NIST IR 8545](https://csrc.nist.gov/pubs/ir/8545/final) and [NIST IR 8413](https://csrc.nist.gov/pubs/ir/8413/upd1/final) report the attacks on SIKE and on Rainbow.
- [RFC 6176](https://www.rfc-editor.org/rfc/rfc6176), [RFC 7568](https://www.rfc-editor.org/rfc/rfc7568) and [RFC 8996](https://www.rfc-editor.org/rfc/rfc8996) forbid SSL 2.0, SSL 3.0, and TLS 1.0 and 1.1.
- [OpenSSH release notes](https://www.openssh.org/releasenotes.html): the SSH key type ssh-mldsa44-ed25519 came with 10.4 (July 2026) as an experiment that is off by default. 10.6 (October 2026) has it on.
- What is weak today comes from COVE’s list of algorithms. The reason column of the CSV names the source where there is one, such as an RFC or NIST SP 800-131A.

The standard of a finding is the post-quantum one its advice names. Advice that names none, such as to use SHA-256, has none.

## Libraries

COVE reads which libraries the project declares, from these files:

| Language | Files |
|---|---|
| JavaScript and TypeScript | `package.json` |
| Python | `requirements*.txt`, `*-requirements.txt`, every `.txt` file in a folder named `requirements`, `pyproject.toml`, `Pipfile` |
| Java and Kotlin | `pom.xml`, `build.gradle`, `build.gradle.kts` |
| Go | `go.mod` |
| .NET | `*.csproj`, `packages.config`, `Directory.Packages.props`, `Directory.Build.props` |

It compares the names with a list (`src/Cove.Connectors/CodeScan/code-libraries.json`, version 2026.12-2) and shows those that do cryptography, in three kinds: those that need a look because they sign, exchange keys, or do sign-in or TLS; those that offer post-quantum algorithms; and those that are not at risk because they only hash or encrypt symmetrically.

The list is COVE’s own. It was written by hand, and no registry stands behind it. A library that is missing from it is not shown, so a review without libraries is no proof that the project uses none. Each review names the version of the list it was made with.

COVE does not look inside a library, and fetches nothing about it. Ask its maker, or review its source. It does not read lock files or Gradle version catalogs, and it does not show libraries that another library brings in, such as the lines marked `// indirect` in `go.mod`. In the list of reviews, "Not read" stands for a review from before COVE read libraries.

When COVE cannot read one of these files, the review says so and is not complete. A review keeps 300 entries at most: first each library once, then the other files that declare it. It says so when there were more.

## What changed

Reviews with the same name are one project. Upper and lower case, and spaces around the name, do not count. A review shows how many findings are new and how many are gone since the one before. Findings match by path, what they are and algorithm, not by line. When one of the two reviews is not complete, or a newer version of COVE read the later one by other rules, the numbers are not exact, and the page and the answer to a pipeline say so. A setting with a very long list of algorithms is compared by the first 200 characters of the list.

## Downloads

Who may read code reviews, and may create and download reports, can download a review:

- **CSV**: one row for each finding, then one for each library. The problem, what to do (`advice`) and the standard have a column each. When the review is not complete, a last row says why.
- **SARIF**: SARIF 2.1.0, which code hosts and editors read to show a finding on its line. See [below](#the-sarif-file).
- **CBOM**, a cryptography list (cryptography bill of materials) that other tools can read: a CycloneDX file, version 1.6 or 1.7, as you choose. It is the file of the [CBOM page](cboms.md) and has the same count: one asset for each algorithm, use and key size with every place it was found, one for each file with a key in it, and one for each kind of use without a name. Each library is a component. What each asset says is in `cove:code:problem`, `cove:code:advice` and `cove:code:standard`. A very long list of algorithms is kept only up to 200 characters. The file counts such lists in `cove:code:listsCut` and says in `cove:code:notComplete` that names are missing. A library that one file declares without a version takes the version another file gives it, as with `Directory.Packages.props`, when there is only one. It holds no line of code. A script can also ask for `/api/v1/code-scans/{id}/export?format=cbom`. That file has one asset for each algorithm, and only counts keys in the code and uses without a name.

Each download is recorded in the audit trail, with its format and the number of findings, or of assets for a CBOM.

### The SARIF file

It has one result for each finding that needs work, with the path, the line and the same words as the page. Like the CSV, it names files and lines and never holds a line of code. What is quantum-safe or not at risk is no result, and libraries are not in the file: they are in the CSV and the CBOM.

| Level | Finding |
|---|---|
| `error` | Weak today, also when it is not quantum-safe as well; or a key in the code |
| `warning` | Not quantum-safe |
| `note` | Not known: COVE could not judge it. It is not a sign that nothing is wrong |

- The tool is `COVE`, and its version is the version of the rules. Each rule that found something is listed once.
- Paths are relative to the root of the zip, so they fit a code host only when the zip has the repository at its root.
- `partialFingerprints` keeps a finding the same one when lines move. It rests on the path, the rule, what it is, the algorithm, and which of several such findings in the file it is. It does not use the line. A file that is moved or renamed, or another finding of the same kind added above it in the file, makes a code host see a new one.
- The line is known and the column is not, so a finding covers its whole line.
- When the review is not complete, the file says why, in `toolExecutionNotifications`. Code hosts do not all show that.
- The tests check the file against the official JSON schema. It has not been uploaded to a real code host.

[A pipeline can hand the file to a code host](code-hosts-and-pipelines.md#4-show-the-findings-in-a-code-host).

## Limits

Set them under `Cove:CodeScan`, or as environment variables.

| Setting | Default | What happens above it |
|---|---|---|
| `MaxUploadBytes` | 50 MB | Refused |
| `MaxEntries` | 20,000 | Refused |
| `MaxUncompressedBytes` | 500 MB | The scan stops. The review shows what was read and says that it is not complete |
| `MaxFileBytes` | 2 MB | That file is skipped and counted |
| `MaxFindings` | 5,000 | The rest are counted, not listed |
| `MaxSeconds` | 60 | The scan stops, as above |

The name of each variable is `Cove__CodeScan__` and the setting, for example `Cove__CodeScan__MaxSeconds`.

The file has to arrive within two minutes. Each API process takes one upload at a time from a person or a pipeline key, and holds four reviews at a time in memory, whether they are uploaded, fetched from a code host or sent by a pipeline. A fifth is refused with 429 before any of it is read, and can be tried again after a minute. Of the four, two are scanned at a time. The others wait up to 30 seconds and are then asked to try again. With several API processes, each counts for itself. Allow each API process four times `MaxUploadBytes`, and about twice `MaxUploadBytes` more for each of the two scans. This is an estimate and has not been measured.

The answer comes when the scan is done. A proxy in front of COVE has to accept a body of `MaxUploadBytes` and wait at least `MaxSeconds` for an answer. The Helm chart has no value for these settings, and none for extra environment variables: with the chart the defaults apply.
