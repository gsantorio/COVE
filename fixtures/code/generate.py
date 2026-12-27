"""Writes two versions of a small made-up project for the demo's code reviews: example-payroll-earlier.zip, and example-payroll.zip
as it is now. No line in them holds a key or a password.

    python3 fixtures/code/generate.py

The clock is fixed and nothing is packed, so the same bytes come out every time. Edit this file, never a zip.
"""
import pathlib
import zipfile

FILES = {
    "api/src/main/java/example/payroll/PaymentSecurity.java": """package example.payroll;

// Made-up code. It is read by COVE and never compiled.
final class PaymentSecurity {
    byte[] seal(SecretKey key, byte[] text) throws Exception {
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, key);
        return cipher.doFinal(text);
    }

    Cipher wrap() throws Exception {
        return Cipher.getInstance("RSA/ECB/OAEPWithSHA-256AndMGF1Padding");
    }

    Signature signer() throws Exception {
        return Signature.getInstance("SHA256withECDSA");
    }

    KEM exchange() throws Exception {
        return KEM.getInstance("ML-KEM-768");
    }

    Signature configured(String name) throws Exception {
        return Signature.getInstance(name);
    }
}
""",
    "services/clock/main.go": """package main

func fingerprint(body []byte) [32]byte {
	return sha256.Sum256(body)
}

func device() (*ecdsa.PrivateKey, error) {
	return ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
}
""",
    "tools/checksum.py": """import hashlib


def checksum(data):
    return hashlib.md5(data).hexdigest()
""",
    "deploy/nginx.conf": """server {
    listen 443 ssl;
    server_name payroll.example.test;
    ssl_protocols TLSv1.3;
    ssl_ecdh_curve X25519MLKEM768:X25519;
}
""",
    "web/node_modules/example-library/index.js": "module.exports = require('crypto').createHash('sha1');\n",
    "web/src/session.test.ts": "expect(createHash('md5').update('a').digest('hex')).toHaveLength(32);\n",
    "api/pom.xml": """<project xmlns="http://maven.apache.org/POM/4.0.0">
  <groupId>example.payroll</groupId>
  <artifactId>api</artifactId>
  <version>7</version>
  <dependencies>
    <dependency>
      <groupId>org.bouncycastle</groupId>
      <artifactId>bcprov-jdk18on</artifactId>
      <version>1.78.1</version>
    </dependency>
  </dependencies>
</project>
""",
    "services/clock/go.mod": """module example.test/payroll/clock

go 1.24

require golang.org/x/crypto v0.31.0
""",
    "web/package.json": """{
  "name": "example-payroll-web",
  "private": true,
  "dependencies": {
    "@noble/post-quantum": "0.2.1",
    "bcryptjs": "^2.4.3",
    "jose": "^5.9.6",
    "react": "^19.0.0"
  }
}
""",
    "docs/README.md": "A made-up project for the COVE demo.\n",
}

# What was different before: no quantum-safe key exchange yet, neither in the code nor in the web server.
EARLIER = FILES | {
    "api/src/main/java/example/payroll/PaymentSecurity.java": FILES["api/src/main/java/example/payroll/PaymentSecurity.java"].replace(
        """    KEM exchange() throws Exception {
        return KEM.getInstance("ML-KEM-768");
""",
        """    KeyAgreement exchange() throws Exception {
        return KeyAgreement.getInstance("ECDH");
""",
    ),
    "deploy/nginx.conf": FILES["deploy/nginx.conf"].replace("X25519MLKEM768:X25519", "X25519"),
    "web/package.json": FILES["web/package.json"].replace('    "@noble/post-quantum": "0.2.1",\n', ""),
}


def write(name, commit, files):
    """The folder around the project is named as GitHub names it, with a made-up commit, so that COVE links to that version."""
    with zipfile.ZipFile(pathlib.Path(__file__).with_name(name), "w", zipfile.ZIP_STORED) as archive:
        for path, text in files.items():
            entry = zipfile.ZipInfo(f"example-payroll-{commit}/{path}", (2026, 12, 1, 0, 0, 0))
            entry.external_attr = 0o644 << 16
            entry.create_system = 3
            archive.writestr(entry, text)


write("example-payroll-earlier.zip", "01d0" * 10, EARLIER)
write("example-payroll.zip", "c0de" * 10, FILES)
