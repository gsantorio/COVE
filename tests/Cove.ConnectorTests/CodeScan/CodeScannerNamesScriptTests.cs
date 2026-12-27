using Cove.Connectors.CodeScan;
using static Cove.ConnectorTests.CodeScan.CodeScannerTests;

namespace Cove.ConnectorTests.CodeScan;

/// <summary>Python, JavaScript and TypeScript code that names or chooses an algorithm without calling it. All of it is made up.</summary>
public sealed class CodeScannerNamesScriptTests
{
    /// <summary>The whole text gives this one finding: a second one would count the same use twice.</summary>
    [Theory]
    // Hashes and HMAC in Python
    [InlineData("py.hashlib", "a.py", "DIGEST = hashlib.sha384", 1, "hash", "sha384", "hash")]
    [InlineData("py.hashlib", "a.py", "x = hashlib.md5(data)", 1, "hash", "md5", "hash")]
    [InlineData("py.hashlib-name", "a.py", "from hashlib import sha1\nx = sha1(data)", 2, "hash", "sha1", "hash")]
    [InlineData("py.hashlib-name", "a.py", "from hashlib import (\n    md5,\n    sha256,\n)\nTABLE = {'size': sha256}", 5, "hash", "sha256", "hash")]
    [InlineData("py.hashlib-new", "a.py", "h = getattr(hashlib, 'sha512')", 1, "hash", "sha512", "hash")]
    [InlineData("py.hmac", "a.py", "x = hmac.new(key, data, hashlib.sha1)", 1, "hash", "HMAC-sha1", "hash")]
    [InlineData("py.hmac", "a.py", "x = hmac.new(\n    key.encode(),\n    data,\n    hashlib.sha256,\n)", 1, "hash", "HMAC-sha256", "hash")]
    [InlineData("py.hmac", "a.py", "x = hmac.new(key, msg=data, digestmod='md5')", 1, "hash", "HMAC-md5", "hash")]
    [InlineData("py.hmac", "a.py", "from hashlib import sha256\nx = hmac.new(key, data, sha256).digest()", 2, "hash", "HMAC-sha256", "hash")]
    [InlineData("py.hmac", "a.py", "x = HMAC(key, data, 'sha1')", 1, "hash", "HMAC-sha1", "hash")]
    [InlineData("py.hmac", "a.py", "x = hmac.new(key, data, chosen)", 1, "hash", null, "hash")]
    [InlineData("py.hmac", "a.py", "x = HMAC(key, hashes.SHA256(), backend)", 1, "hash", "HMAC-SHA256", "hash")]
    [InlineData("py.pbkdf2", "a.py", "k = hashlib.pbkdf2_hmac('sha256', password, salt, 1000)", 1, "hash", "HMAC-sha256", "hash")]
    [InlineData("py.hashes", "a.py", "SHA512 = hashes.SHA512", 1, "hash", "SHA512", "hash")]
    [InlineData("py.hashes-name", "a.py", "from cryptography.hazmat.primitives.hashes import SHA256\nh = SHA256()", 2, "hash", "SHA256", "hash")]
    // Keys, curves and signatures in Python
    [InlineData("py.curve", "a.py", "CURVES = {'small': ec.SECP256R1}", 1, "keyGeneration", "SECP256R1", "classical")]
    [InlineData("py.curve-name", "a.py", "from cryptography.hazmat.primitives.asymmetric.ec import SECP384R1\nCURVE = SECP384R1()", 2, "keyGeneration", "SECP384R1", "classical")]
    [InlineData("py.ecdsa-curve", "a.py", "curve = ecdsa.curves.NIST256p", 1, "keyGeneration", "NIST256p", "classical")]
    [InlineData("py.ecdsa", "a.py", "scheme = ec.ECDSA", 1, "signature", "ECDSA", "classical")]
    [InlineData("py.ecdsa-name", "a.py", "from cryptography.hazmat.primitives.asymmetric.ec import ECDSA\nk.sign(d, ECDSA(h))", 2, "signature", "ECDSA", "classical")]
    [InlineData("py.key-load", "a.py", "k = Ed25519PublicKey.from_public_bytes(raw)", 1, "signature", "Ed25519", "classical")]
    [InlineData("py.key-load-exchange", "a.py", "k = X25519PrivateKey.from_private_bytes(raw)", 1, "keyExchange", "X25519", "classical")]
    [InlineData("py.rsa-numbers", "a.py", "k = rsa.RSAPublicNumbers(e, n)", 1, "keyGeneration", "RSA", "classical")]
    [InlineData("py.rsa-signature", "a.py", "k.verify(s, d, padding.PKCS1v15(), chosen)", 1, "signature", "RSA", "classical")]
    [InlineData("py.rsa-signature", "a.py", "pad = padding.PSS(mgf=m, salt_length=32)", 1, "signature", "RSA", "classical")]
    [InlineData("py.rsa-padding", "a.py", "x = k.decrypt(d, padding.PKCS1v15())", 1, "encryption", "RSA", "classical")]
    [InlineData("py.sign-hash-name", "a.py", "cert.sign(key, 'sha256')", 1, "signature", "sha256", "unknown")]
    // Ciphers in Python
    [InlineData("py.cipher", "a.py", "TABLE = {'class': algorithms.AES}", 1, "encryption", "AES", "symmetric")]
    [InlineData("py.cipher-name", "a.py", "from cryptography.hazmat.primitives.ciphers.algorithms import AES\nc = Cipher(AES(key), mode)", 2, "encryption", "AES", "symmetric")]
    [InlineData("py.aead", "a.py", "kind = aead.AESGCM", 1, "encryption", "AESGCM", "symmetric")]
    [InlineData("py.ssl-ciphers", "a.py", "ctx.set_ciphers('ECDHE-RSA-AES128-GCM-SHA256')", 1, "tlsSetting", "ECDHE-RSA-AES128-GCM-SHA256", "classical")]
    [InlineData("script.tls-suites", "a.py", "CIPHERS = ':'.join([\n    'ECDHE-RSA-AES128-GCM-SHA256',\n    'ECDHE-RSA-AES256-GCM-SHA384',\n])", 1, "tlsSetting", "ECDHE-RSA-AES128-GCM-SHA256, ECDHE-RSA-AES256-GCM-SHA384", "classical")]
    // Node.js, Web Crypto, forge and noble
    [InlineData("node.hash-direct", "a.js", "const id = crypto.hash('sha256', text)", 1, "hash", "sha256", "hash")]
    [InlineData("node.hkdf", "a.js", "const k = hkdfSync('sha256', secret, salt, info, 32)", 1, "hash", "HMAC-sha256", "hash")]
    [InlineData("node.sign-direct", "a.js", "const s = sign('RSA-SHA256', data, key)", 1, "signature", "RSA-SHA256", "classical")]
    [InlineData("webcrypto.name-signature", "a.ts", "const kind = { name: 'ECDSA' }", 1, "signature", "ECDSA", "classical")]
    [InlineData("webcrypto.name-signature", "a.ts", "await crypto.subtle.importKey('raw', bytes, 'Ed25519', true, ['verify'])", 1, "signature", "Ed25519", "classical")]
    [InlineData("webcrypto.name-exchange", "a.ts", "const kind = { name: 'X25519', public: peer }", 1, "keyExchange", "X25519", "classical")]
    [InlineData("webcrypto.name-encryption", "a.ts", "const kind = { name: 'RSA-OAEP' }", 1, "encryption", "RSA-OAEP", "classical")]
    [InlineData("webcrypto.name-hash", "a.ts", "const kind = { hash: { name: 'SHA-1' } }", 1, "hash", "SHA-1", "hash")]
    [InlineData("forge.hmac", "a.js", "hmac.start('sha1', key)", 1, "hash", "HMAC-sha1", "hash")]
    [InlineData("forge.rsa-crypt", "a.js", "const x = key.encrypt(bytes, 'RSA-OAEP')", 1, "encryption", "RSA-OAEP", "classical")]
    [InlineData("noble.hash", "a.ts", "import { sha256 } from '@noble/hashes/sha2'\nconst x = sha256(bytes)", 2, "hash", "sha256", "hash")]
    [InlineData("noble.signature", "a.ts", "import { secp256k1 } from '@noble/curves/secp256k1'\nconst s = secp256k1.sign(h, k)", 2, "signature", "secp256k1", "classical")]
    [InlineData("noble.exchange", "a.ts", "import { x25519 } from '@noble/curves/ed25519'\nconst s = x25519.getSharedSecret(k, p)", 2, "keyExchange", "x25519", "classical")]
    [InlineData("noble.key", "a.ts", "const { ed25519 } = require('@noble/curves/ed25519')\nconst p = ed25519.getPublicKey(k)", 2, "keyGeneration", "ed25519", "classical")]
    // Names of JSON Web Tokens
    [InlineData("jose.signature", "a.py", "t = jwt.encode(claims, key, algorithm='RS256')", 1, "signature", "RS256", "classical")]
    [InlineData("jose.signature", "a.py", "t = jwt.decode(token, key, ['ES256'])", 1, "signature", "ES256", "classical")]
    [InlineData("jose.signature", "a.py", "DEFAULT_ALGORITHM = Algorithms.PS512", 1, "signature", "PS512", "classical")]
    [InlineData("jose.signature", "a.ts", "const ALGORITHM_MAIN: Algorithm = 'ES384' as const;", 1, "signature", "ES384", "classical")]
    [InlineData("jose.signature", "a.js", "idTokenSigningAlgValues: ['RS256', 'EdDSA'],", 1, "signature", "RS256, EdDSA", "classical")]
    [InlineData("jose.hmac", "a.js", "const header = { alg: 'HS256', typ: 'JWT' }", 1, "hash", "HS256", "hash")]
    [InlineData("jose.encryption", "a.js", "new Encrypter().setHeader({ alg: 'RSA-OAEP-256' })", 1, "encryption", "RSA-OAEP-256", "classical")]
    [InlineData("jose.exchange", "a.js", "new Encrypter().setHeader({ alg: 'ECDH-ES' })", 1, "keyExchange", "ECDH-ES", "classical")]
    // Settings
    [InlineData("script.hash-setting", "a.py", "def token(text, hash_type='sha1'):", 1, "hash", "sha1", "hash")]
    [InlineData("script.hash-setting", "a.js", "const options = { hashAlgorithm: 'md5' }", 1, "hash", "md5", "hash")]
    [InlineData("script.hash-argument", "a.js", "const h = await service.hash(text, 'sha256')", 1, "hash", "sha256", "hash")]
    [InlineData("script.hmac-argument", "a.js", "const k = pbkdf2Sync(password, salt, 1000, 64, 'sha512')", 1, "hash", "HMAC-sha512", "hash")]
    [InlineData("script.hmac-argument", "a.py", "t = salted_hmac('site', value, algorithm='sha256')", 1, "hash", "HMAC-sha256", "hash")]
    // SSH libraries
    [InlineData("ssh.code-key-exchange", "a.js", "connect({ algorithms: { kex: ['curve25519-sha256', 'ecdh-sha2-nistp256'] } })", 1, "keyExchange", "curve25519-sha256, ecdh-sha2-nistp256", "classical")]
    [InlineData("ssh.code-signatures", "a.py", "await connect(host, server_host_key_algs=['ssh-ed25519', 'ssh-rsa'])", 1, "signature", "ssh-ed25519, ssh-rsa", "classical")]
    [InlineData("ssh.code-ciphers", "a.py", "await connect(host, encryption_algs=['aes128-ctr', '3des-cbc'])", 1, "encryption", "aes128-ctr, 3des-cbc", "symmetric")]
    public void A_name_is_found_once(string rule, string file, string code, int line, string function, string? algorithm, string classification)
    {
        var found = Assert.Single(Scan(file, code + "\n").Findings);
        Assert.Equal((rule, line, function, algorithm, classification), (found.RuleId, found.Line, found.Function, found.Algorithm, found.Classification));
    }

    [Theory]
    // An import alone, and a variable that is only named like an algorithm
    [InlineData("a.py", "from hashlib import sha1, md5")]
    [InlineData("a.py", "sha1 = commit[:12]\nprint(sha1)")]
    [InlineData("a.py", "from hashlib import sha256\nsha1 = commit[:12]\nprint('sha256', row.sha256)")]
    [InlineData("a.py", "from cryptography.hazmat.primitives.asymmetric.ec import SECP384R1, ECDSA")]
    [InlineData("a.py", "from cryptography.hazmat.primitives.ciphers.algorithms import AES")]
    [InlineData("a.py", "from cryptography.hazmat.primitives.hashes import SHA256")]
    [InlineData("a.py", "from shapes import ECDSA, AES, SHA256, SECP384R1\nx = [ECDSA(1), AES(2), SHA256(3), SECP384R1(4)]")]
    [InlineData("a.ts", "import { sha256, secp256k1, x25519 } from '@noble/all'")]
    [InlineData("a.ts", "import { sha256, ed25519, x25519 } from './own'\nsha256(b); ed25519.sign(m, k); x25519.getSharedSecret(k, p); ed25519.getPublicKey(k)")]
    // What only asks which kind something is
    [InlineData("a.py", "if isinstance(h, hashes.SHA256): pass")]
    [InlineData("a.py", "if isinstance(curve, (ec.SECP256R1, ec.SECP384R1)): pass")]
    [InlineData("a.py", "if isinstance(c, algorithms.AES): pass")]
    [InlineData("a.py", "size = algorithms.AES.block_size")]
    [InlineData("a.py", "size = aead.AESGCM.key_size")]
    [InlineData("a.py", "if curve == 'NIST256p': pass")]
    [InlineData("a.py", "def load(key: Ed25519PublicKey, other: X25519PrivateKey, numbers: RSAPublicNumbers): pass")]
    // Names in messages
    [InlineData("a.py", "raise ValueError('Use RS256, or sha256 from hashlib')")]
    [InlineData("a.js", "throw new Error('alg must be RS256 or RSA-OAEP')")]
    [InlineData("a.js", "log('The hash sha256 and the curve P-256 are allowed')")]
    // Other calls and settings with names that look alike
    [InlineData("a.py", "x = registry.new(key, data, chosen)\ny = padding.PKCS1v15()\ndocument.sign(name, 'today')")]
    [InlineData("a.py", "key.pbkdf2_hmac(chosen, password)")]
    [InlineData("a.py", "ctx.set_ciphers()\nCIPHERS = ['first', 'second']")]
    [InlineData("a.js", "page.hash('top', 1); sign('hello', data, key); hmac.start(kind, key); box.encrypt(bytes, 'fast')")]
    [InlineData("a.js", "function createCipher(config) {}\nthis.createCipher(request)\nasync function generateKeyPair(kind) {}")]
    [InlineData("a.js", "const person = { name: 'Ed' }, tag = { hash: 'top' }, bend = { curve: 'smooth' }, algorithm = 'quick'")]
    [InlineData("a.js", "const KEX = ['first']; const hostKeys = ['front-door']; const cipherNames = ['rot13']; openPage('sha', 'top')")]
    // Types, which choose nothing
    [InlineData("a.ts", "interface Head {\n  alg: 'RS256';\n  hash: { name: 'SHA-256' };\n  namedCurve: 'P-256';\n  algorithm: 'sha256';\n}")]
    [InlineData("a.ts", "type Secret = string | { digest: string; algorithm: 'sha-256' };")]
    [InlineData("a.ts", "make(kind: string | { name: 'Ed25519' }, other: boolean): void;")]
    public void What_uses_nothing_is_not_found(string file, string code) => Assert.Empty(Scan(file, code + "\n").Findings);

    [Fact]
    public void An_imported_name_counts_only_in_the_file_that_imports_it()
    {
        var found = Assert.Single(Scan(Zip(("a.py", "from hashlib import sha256\nx = sha256(b)\n"), ("b.py", "x = sha256(b)\n"))).Findings);
        Assert.Equal(("a.py", 2), (found.Path, found.Line));
    }

    [Fact]
    public void A_list_with_two_kinds_gives_one_finding_for_each()
    {
        var found = Scan("a.js", "const algorithms = ['HS256', 'RS256']\n").Findings;
        Assert.Equal([("hash", "HS256"), ("signature", "RS256")], found.Select(f => (f.Function, f.Algorithm!)).Order());
        Assert.All(found, f => Assert.Contains("'RS256'", f.Text));
    }

    /// <summary>Each name of a rule, and names one character or one word away from it.</summary>
    [Theory]
    [InlineData("py.hashlib", "a.py", "D = hashlib.{0}", new[] { "md5", "sha1", "sha224", "sha256", "sha384", "sha512", "sha3_256", "shake_128", "blake2b", "blake2s" }, new[] { "md4", "sha25", "sha2567", "sha3_", "blake2", "blake2bp", "new" })]
    [InlineData("py.hashlib", "a.py", "D = {0}", new[] { "hashlib.sha1" }, new[] { "hashlibs.sha1", "myhashlib.sha1", "hashlib_sha1" })]
    [InlineData("py.hashlib-name", "a.py", "from hashlib import {0}\nD = [{0}]", new[] { "md5", "sha1", "sha224", "sha256", "sha384", "sha512", "sha3_512", "shake_256", "blake2b", "blake2s" }, new[] { "md4", "sha1x", "new", "blake2" })]
    [InlineData("py.hmac", "a.py", "x = hmac.new(k, m, hashlib.{0})", new[] { "md5", "sha1", "sha224", "sha256", "sha384", "sha512", "sha3_256", "blake2b", "blake2s" }, new string[0])]
    [InlineData("py.hmac", "a.py", "x = hmac.new(k, m, '{0}')", new[] { "md5", "sha1", "SHA-256", "sha3_256", "sha512_256", "blake2s", "ripemd160" }, new[] { "md4", "fast" })]
    [InlineData("py.hmac", "a.py", "x = {0}(k, m, 'sha1')", new[] { "hmac.new", "hmac.digest", "hmac.HMAC", "HMAC.new", "HMAC" }, new[] { "hmac.compare", "HMACS", "mac.new" })]
    [InlineData("py.pbkdf2", "a.py", "k = pbkdf2_hmac('{0}', p, s, 1)", new[] { "md5", "sha1", "sha512", "ripemd160" }, new[] { "md4", "md5x" })]
    [InlineData("py.hmac-argument", "a.py", "k = {0})", new[] { "PBKDF2HMAC(hashes.MD5()", "HKDF(algorithm=hashes.SM3()", "hmac_once(k, m, hashlib.md5", "hkdf_expand(k, digest=hashlib.blake2s" }, new[] { "CMAC(hashes.MD5()", "cmac_once(k, m, hashlib.md5", "hmac_once(k, m, hashlib.md4" })]
    [InlineData("py.hashlib-new", "a.py", "h = {0}'md5')", new[] { "hashlib.new(", "getattr(hashlib, " }, new[] { "hashlib.news(", "getattr(hash, " })]
    [InlineData("py.hashes", "a.py", "D = hashes.{0}", new[] { "MD5", "SHA1", "SHA224", "SHA256", "SHA384", "SHA512", "SHA512_256", "SHA3_256", "SHAKE128", "BLAKE2b", "BLAKE2s", "SM3" }, new[] { "MD4", "SHA2", "SHA256x", "SM4", "SHA256.name", "HashAlgorithm" })]
    [InlineData("py.hashes-name", "a.py", "from cryptography.hazmat.primitives.hashes import {0}\nD = {0}", new[] { "MD5", "SHA1", "SHA512_256", "BLAKE2s", "SM3" }, new[] { "MD4", "SHA2", "SM4" })]
    [InlineData("py.curve", "a.py", "C = ec.{0}", new[] { "SECP256R1", "SECP256K1", "SECT571K1", "BrainpoolP384R1" }, new[] { "SECP", "EllipticCurve", "SECP256R1.name" })]
    [InlineData("py.curve-name", "a.py", "from cryptography.hazmat.primitives.asymmetric.ec import {0}\nC = f({0})", new[] { "SECP256R1", "SECT571K1", "BrainpoolP512R1" }, new[] { "EllipticCurve", "XSECP256R1" })]
    [InlineData("py.ecdsa-curve", "a.py", "C = ecdsa.{0}", new[] { "NIST192p", "NIST521p", "curves.NIST256p", "SECP256k1" }, new[] { "NIST256", "SECP256k", "curve.NIST256p", "util" })]
    [InlineData("py.ecdsa", "a.py", "S = {0}", new[] { "ec.ECDSA" }, new[] { "ec.ECDSAx", "sec.ECDSA", "ec.ECDH" })]
    [InlineData("py.ecdsa-name", "a.py", "from cryptography.hazmat.primitives.asymmetric.ec import {0}\nS = {0}", new[] { "ECDSA" }, new[] { "ECDH", "ECDSAx" })]
    [InlineData("py.key-load", "a.py", "k = {0}(b)", new[] { "Ed25519PrivateKey.from_private_bytes", "Ed448PublicKey.from_public_bytes", "MLDSA65PublicKey.from_public_bytes" }, new[] { "X25519PublicKey.public_bytes", "Ed25519PublicKey.public_bytes", "Ed2551PublicKey.from_public_bytes" })]
    [InlineData("py.key-load-exchange", "a.py", "k = {0}(b)", new[] { "X25519PrivateKey.from_private_bytes", "X448PublicKey.from_public_bytes", "MLKEM768PublicKey.from_public_bytes" }, new[] { "X25519PublicKey.public_bytes", "X2551PublicKey.from_public_bytes" })]
    [InlineData("py.rsa-numbers", "a.py", "k = {0}(e, n)", new[] { "RSAPrivateNumbers", "RSAPublicNumbers" }, new[] { "RSAPublicNumber", "DSAPublicNumbers" })]
    [InlineData("py.rsa-signature", "a.py", "k.{0})", new[] { "sign(d, padding.PKCS1v15()", "verify(s, d, PSS(mgf=m)", "check(padding.PSS(mgf=m)" }, new[] { "sign(d, padding.MGF1()", "signed(d, PKCS1v15()" })]
    [InlineData("py.rsa-padding", "a.py", "k.{0})", new[] { "encrypt(d, padding.PKCS1v15()", "decrypt(d, PKCS1v15()", "f(padding.OAEP(m)" }, new[] { "crypt(d, padding.PKCS1v15()", "f(OAEP(m)" })]
    [InlineData("py.sign-hash-name", "a.py", "c.sign(k, '{0}')", new[] { "sha1", "SHA-256", "md5" }, new[] { "sha", "md6", "sha256 " })]
    [InlineData("py.cipher", "a.py", "C = algorithms.{0}", new[] { "AES", "AES128", "AES256", "TripleDES", "ARC4", "Blowfish", "ChaCha20", "IDEA", "CAST5", "SEED", "SM4", "Camellia" }, new[] { "AES12", "SM3", "AES.block_size", "Camellia2" })]
    [InlineData("py.cipher-name", "a.py", "from cryptography.hazmat.primitives.ciphers.algorithms import {0}\nC = f({0})", new[] { "AES", "TripleDES", "SM4", "Camellia" }, new[] { "AES12", "SM3", "Camellia2" })]
    [InlineData("py.aead", "a.py", "C = aead.{0}", new[] { "AESGCM", "AESCCM", "AESSIV", "AESGCMSIV", "AESOCB3", "ChaCha20Poly1305" }, new[] { "AESGCM2", "AESOCB", "AESGCM.key_size" })]
    [InlineData("py.ssl-ciphers", "a.py", "c.{0}'ECDHE-RSA-AES128-GCM-SHA256')", new[] { "set_ciphers(", "set_cipher_list(b" }, new[] { "set_cipher(", "set_cipher_lists(" })]
    [InlineData("node.hash-direct", "a.js", "x = crypto.{0}", new[] { "hash('md5', t)", "hash('sha3-256', t)", "hash('blake2b', t)", "hash('ripemd160', t)" }, new[] { "hash('md4', t)", "hashes('md5', t)" })]
    [InlineData("node.hkdf", "a.js", "x = {0}, s, t, i, 32)", new[] { "hkdf('sha1'", "hkdfSync('sha512'" }, new[] { "hkdfAsync('sha1'", "hkdf('md4'" })]
    [InlineData("node.sign-direct", "a.js", "x = {0}, d, k)", new[] { "sign('sha256'", "verify('RSA-SHA512'", "signSync('SHA-1'" }, new[] { "design('sha256'", "sign('sha'", "signs('sha256'" })]
    [InlineData("webcrypto.name-signature", "a.ts", "const a = { name: '{0}' }", new[] { "RSASSA-PKCS1-v1_5", "RSA-PSS", "ECDSA", "Ed25519", "Ed448", "ML-DSA-65" }, new[] { "RSASSA-PKCS1-v1_6", "RSA-PS", "ECDSAs", "Ed", "ML-DSA-" })]
    [InlineData("webcrypto.name-exchange", "a.ts", "const a = { name: '{0}' }", new[] { "ECDH", "X25519", "X448", "ML-KEM-768" }, new[] { "ECDHE", "X255", "ML-KEM" })]
    [InlineData("webcrypto.name-encryption", "a.ts", "const a = { name: '{0}' }", new[] { "RSA-OAEP", "AES-GCM", "AES-CBC", "AES-CTR", "AES-KW" }, new[] { "RSA-OAE", "AES-GC", "AES", "AES-KWP" })]
    [InlineData("webcrypto.name-hash", "a.ts", "const a = { hash: '{0}' }", new[] { "SHA-1", "sha512", "MD5" }, new[] { "SHA", "MD", "sha-", "SHA-1x" })]
    [InlineData("forge.hmac", "a.js", "h.hmac.{0}, k)", new[] { "start('md5'", "start('ripemd160'" }, new[] { "starts('md5'", "start('md4'" })]
    [InlineData("forge.rsa-crypt", "a.js", "x = k.{0})", new[] { "encrypt(b, 'RSA-OAEP'", "decrypt(b, 'RSAES-PKCS1-V1_5'" }, new[] { "encrypt(b, 'RSA-OAE'", "crypt(b, 'RSA-OAEP'" })]
    [InlineData("noble.hash", "a.ts", "import { {0} } from '@noble/hashes/x'\nconst x = {0}(b)", new[] { "md5", "sha1", "sha224", "sha256", "sha384", "sha512", "sha512_256", "sha3_256", "keccak_256", "blake2b", "blake2s", "blake3", "ripemd160" }, new[] { "md4", "sha25", "blake2", "ripemd" })]
    [InlineData("noble.signature", "a.ts", "import { {0} } from '@noble/curves/x'\nconst x = {0}.sign(m, k)", new[] { "ed25519", "ed448", "secp256k1", "secp256r1", "p256", "p384", "p521" }, new[] { "ed2551", "p25", "p512", "bls12" })]
    [InlineData("noble.signature", "a.ts", "import { p256 } from '@noble/curves/x'\nconst x = p256.{0}(m, k)", new[] { "sign", "verify", "recoverPublicKey" }, new[] { "signs", "aVerify", "hash" })]
    [InlineData("noble.exchange", "a.ts", "import { {0} } from '@noble/curves/x'\nconst x = {0}.getSharedSecret(m, k)", new[] { "x25519", "x448", "ed25519", "p521" }, new[] { "x2551", "p512" })]
    [InlineData("noble.key", "a.ts", "import { {0} } from '@noble/curves/x'\nconst x = {0}.getPublicKey(k)", new[] { "x25519", "x448", "ed25519", "p521" }, new[] { "x2551", "p512" })]
    [InlineData("noble.key", "a.ts", "import { p256 } from '@noble/curves/x'\nconst x = p256.{0}(k)", new[] { "keygen", "getPublicKey", "utils.randomSecretKey" }, new[] { "keygens", "getPublicKeys", "utils.isValid" })]
    [InlineData("jose.signature", "a.py", "t = jwt.encode(c, k, algorithm='{0}')", new[] { "RS256", "RS384", "RS512", "PS256", "PS512", "ES256", "ES512", "ES256K", "EdDSA", "Ed25519", "Ed448", "ML-DSA-65" }, new[] { "RS25", "RS1", "ES512K", "Ed", "ML-DSA", "none" })]
    [InlineData("jose.signature", "a.js", "const o = { {0}: 'ES256' }", new[] { "alg", "algorithm", "algorithms", "signingAlg", "id_token_signing_alg_values_supported", "jwtSignatureAlgorithm", "'alg'" }, new[] { "al", "logarithms", "size", "alg_RS256" })]
    [InlineData("jose.hmac", "a.py", "t = jwt.encode(c, k, '{0}')", new[] { "HS256", "HS384", "HS512" }, new[] { "HS25", "HS1", "HS2567" })]
    [InlineData("jose.encryption", "a.js", "const o = { alg: '{0}' }", new[] { "RSA-OAEP", "RSA-OAEP-512", "RSA1_5" }, new[] { "RSA-OAE", "RSA1_6", "dir" })]
    [InlineData("jose.exchange", "a.js", "const o = { alg: '{0}' }", new[] { "ECDH-ES", "ECDH-ES+A128KW", "ECDH-ES+A256KW" }, new[] { "ECDH-E", "ECDH-ES+A128", "ECDH" })]
    [InlineData("script.hash-setting", "a.js", "const o = { {0}: 'sha256' }", new[] { "algorithm", "hashType", "hash_name", "digest", "digestmod", "oaepHash" }, new[] { "hashes", "size", "fingerprintAlgorithm", "digested" })]
    [InlineData("script.hash-setting", "a.js", "const o = { hash_type: '{0}' }", new[] { "md5", "SHA-1", "sha512", "sha3-256" }, new[] { "md", "sha", "sha-256 of x" })]
    [InlineData("script.hash-argument", "a.js", "x = {0})", new[] { "s.hash(t, 'md5'", "myHash(t, 'sha-512'", "s.hashOf(t, 'sha256'" }, new[] { "s.has(t, 'md5'", "s.hash(t, 'sha'", "s.hash('sha256'" })]
    [InlineData("script.hmac-argument", "a.js", "x = {0})", new[] { "s.hmac(t, 'md5'", "pbkdf2(p, s, 1, 32, 'sha512'", "s.hkdfExpand(k, 'sha256'" }, new[] { "s.mac(t, 'md5'", "pbkdf(p, s, 'sha1'", "s.hmac(t, 'sha'" })]
    [InlineData("script.tls-suites", "a.py", "{0}'ECDHE-RSA-AES128-GCM-SHA256', 'AES128-SHA'])", new[] { "ciphers = ':'.join([", "c.set_ciphers(':'.join([", "SSL_CIPHERS = ':'.join([" }, new[] { "cipher = f([", "names = ':'.join([" })]
    [InlineData("script.tls-suites", "a.js", "x = { ciphers: ['{0}'].join(':') }", new[] { "TLS_AES_128_GCM_SHA256", "ECDHE-RSA-AES128-GCM-SHA256", "DHE-RSA-AES128-GCM-SHA256" }, new[] { "RSA", "TLS", "ECDH" })]
    [InlineData("ssh.code-key-exchange", "a.js", "x = { kex: ['{0}'] }", new[] { "curve25519-sha256", "ecdh-sha2-nistp256", "diffie-hellman-group14-sha256", "mlkem768x25519-sha256", "sntrup761x25519-sha512" }, new[] { "curve", "ecdh", "none" })]
    [InlineData("ssh.code-signatures", "a.js", "x = { serverHostKey: ['{0}'] }", new[] { "ssh-rsa", "ssh-dss", "ssh-ed25519", "ecdsa-sha2-nistp256", "rsa-sha2-512" }, new[] { "ssh", "rsa", "ssh-key" })]
    [InlineData("ssh.code-ciphers", "a.js", "x = { cipher: ['{0}'] }", new[] { "aes128-ctr", "aes256-cbc", "aes256-gcm@openssh.com", "3des-cbc", "arcfour", "blowfish-cbc", "cast128-cbc", "chacha20-poly1305@openssh.com" }, new[] { "aes", "des-cbc", "none" })]
    public void Each_name_of_a_rule_is_found_and_none_beside_it(string rule, string file, string code, string[] found, string[] not)
    {
        List<string> Rules(string name) => [.. Scan(file, code.Replace("{0}", name, StringComparison.Ordinal) + "\n").Findings.Select(f => f.RuleId)];
        Assert.All(found, name => Assert.Equal([rule], Rules(name)));
        Assert.All(not, name => Assert.DoesNotContain(rule, Rules(name)));
    }

    [Theory]
    // Compared, asked for or refused, and not used
    [InlineData("a.py", "if h == hashlib.sha256:\n    pass")]
    [InlineData("a.py", "if hashlib.sha256 != h:\n    pass")]
    [InlineData("a.py", "if type(h) == hashes.SHA1:\n    pass")]
    [InlineData("a.py", "if curve is ec.SECP256R1:\n    pass")]
    [InlineData("a.py", "ok = curve is not ec.SECP256R1")]
    [InlineData("a.py", "if algorithm in [algorithms.AES]:\n    pass")]
    [InlineData("a.py", "if algorithm not in (hashes.MD5, hashes.SHA1):\n    pass")]
    [InlineData("a.py", "raise UnsupportedAlgorithm(hashes.SHA1)")]
    [InlineData("a.py", "raise Unsupported(\n    'no', hashlib.md5)")]
    [InlineData("a.ts", "throw new Refused({ alg: 'RS256' })")]
    [InlineData("a.ts", "if (options.alg === 'RS256') {}")]
    [InlineData("a.py", "UNSUPPORTED_HASHES = [hashlib.md5, hashlib.sha1]")]
    [InlineData("a.py", "forbid_algorithms([hashes.MD5, hashes.SHA1])")]
    [InlineData("a.py", "weak = {hashes.MD5, hashes.SHA1}")]
    [InlineData("a.js", "const disallowedAlgorithms = ['RS256', 'HS256']")]
    [InlineData("a.ts", "const blacklist: string[] = [Algorithm.RS256]; const removedAlgs = new Set(['RS256'])")]
    [InlineData("a.py", "blocked = [hashes.MD5]; hash_blocklist = [hashes.SHA1]; blockAlgorithms([hashlib.md5])")]
    [InlineData("a.py", "rows = Provider.objects.using(db).filter(jwt_alg=Algorithms.RS256)")]
    // Printed or logged
    [InlineData("a.py", "from hashlib import sha1\nprint(sha1)")]
    [InlineData("a.py", "logger.info('uses', hashlib.sha256)\nlogging.warning(hashes.SHA1)")]
    [InlineData("a.js", "console.log({ alg: 'RS256' }); log.debug({ hash: 'sha256' })")]
    // Types of parameters, of what a function gives back and of fields
    [InlineData("a.py", "def f(h: hashes.SHA256, c: algorithms.AES):\n    pass")]
    [InlineData("a.py", "def f(\n    h: hashes.SHA256,\n    c: Optional[algorithms.AES] = None,\n) -> ec.SECP256R1:\n    pass")]
    [InlineData("a.py", "class A:\n    h: hashes.SHA256\n    c: hashes.SHA1 | hashes.MD5 = None")]
    [InlineData("a.ts", "type Head = { alg: 'RS256', hash: 'SHA-256' }")]
    [InlineData("a.ts", "type Kind =\n  | { name: 'ECDSA', hash: 'SHA-256' }\n  | { name: 'Ed25519' }")]
    [InlineData("a.ts", "export interface Head<T> extends Base {\n  alg: 'RS256'\n  key: { name: 'ECDSA' }\n}")]
    [InlineData("a.ts", "const x = read(y) as { alg: 'RS256' }; const z = make<{ alg: 'ES256' }>(y)")]
    [InlineData("a.ts", "class Head { readonly alg: 'RS256' }")]
    // Tables of names, and examples
    [InlineData("a.py", "ALGORITHMS = ['RS256', 'ES256', 'HS256']")]
    [InlineData("a.js", "const algorithms = ['HS256', 'RS256', 'ES256', 'none']")]
    [InlineData("a.js", "const meta = { id_token_signing_alg_values_supported: ['RS256', 'ES256', 'PS256'] }")]
    [InlineData("a.ts", "const TABLE = {\n  '1.2.3': { name: 'ECDSA', namedCurve: 'P-256' },\n  'RS256': { name: 'RSASSA-PKCS1-v1_5', hash: 'SHA-256' },\n}")]
    [InlineData("a.ts", "const TABLE = {\n  [Kind.SMALL]: { hash: 'sha256', size: 32 },\n  [Kind.LARGE]: {\n    nodeHash: 'sha512'\n  },\n}")]
    [InlineData("a.py", "KEX = ['curve25519-sha256', 'ecdh-sha2-nistp256', 'ecdh-sha2-nistp384']")]
    [InlineData("a.py", "CIPHERS = ['ECDHE-RSA-AES128-GCM-SHA256', 'ECDHE-RSA-AES256-GCM-SHA384']")]
    [InlineData("a.ts", "@Field({ example: { alg: 'RS256' } }) head: string; const examples = [{ alg: 'ES256' }]")]
    // A curve in a setting: the call that makes the key is the use
    [InlineData("a.js", "const options = { namedCurve: 'P-384' }; let curveName = 'P-256'")]
    [InlineData("a.py", "row = {'crv': 'P-256', 'curve': 'secp256r1'}")]
    // An imported name that the file sets again, or that has another name here
    [InlineData("a.py", "from hashlib import sha1\nsha1 = commit[:12]\nprint(sha1)\nsave(sha1)")]
    [InlineData("a.py", "from hashlib import sha1\nfor sha1 in commits:\n    save(sha1)")]
    [InlineData("a.py", "from hashlib import sha256 as fast\nsha256 = 1\nsave(sha256, fast)")]
    [InlineData("a.py", "from hashlib import sha256 as fast, md5\nsave(sha256)")]
    public void A_line_that_chooses_nothing_is_not_found(string file, string code) => Assert.Empty(Scan(file, code + "\n").Findings);

    /// <summary>What stands beside a comparison, an error or a refused list and is a use all the same.</summary>
    [Theory]
    [InlineData("a.py", "x = hmac.new(key, hashlib.md5(body).digest(), hashlib.sha256)", "HMAC-sha256, md5")]
    [InlineData("a.py", "x = hmac.new(hashlib.sha1(secret).digest(), body, hashlib.sha256)", "HMAC-sha256, sha1")]
    [InlineData("a.py", "from hashlib import md5, sha256\nx = hmac.new(key, md5(body).digest(), sha256)", "HMAC-sha256, md5")]
    [InlineData("a.py", "assert isinstance(hashlib.md5(x), str)", "md5")]
    [InlineData("a.py", "ok = isinstance(make(hashes.SHA1), hashes.SHA256)", "SHA1")]
    [InlineData("a.py", "if hashlib.sha256(x).hexdigest() == known:\n    pass", "sha256")]
    [InlineData("a.py", "if known == hashlib.sha1(x).hexdigest():\n    pass", "sha1")]
    [InlineData("a.py", "raise Different(hashlib.md5(x).hexdigest())", "md5")]
    [InlineData("a.py", "from hashlib import sha1\nprint(sha1(x).hexdigest())", "sha1")]
    [InlineData("a.py", "from hashlib import sha1\nx = f(sha1, 1)\ny = [g,sha1]", "sha1, sha1")]
    [InlineData("a.py", "def f(data, kind: Hasher = hashlib.sha256) -> bytes:\n    pass", "sha256")]
    [InlineData("a.py", "def f(\n    h: Kind,\n    d: Kind = hashes.SHA384,\n): pass", "SHA384")]
    [InlineData("a.ts", "const kind = table[id] || { name: 'ECDSA', hash: 'SHA-256' }", "ECDSA, SHA-256")]
    [InlineData("a.py", "block_ciphers = [algorithms.AES]", "AES")]
    [InlineData("a.ts", "const legacyOptions = { hash: 'sha1' }", "sha1")]
    [InlineData("a.js", "const settings = { 'jwt': { algorithm: 'HS256' } }", "HS256")]
    public void A_use_beside_one_that_is_none_is_still_found(string file, string code, string algorithms) =>
        Assert.Equal(algorithms, string.Join(", ", Scan(file, code + "\n").Findings.Select(f => f.Algorithm).Order(StringComparer.Ordinal)));
}
