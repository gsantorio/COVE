using System.Diagnostics;
using Cove.Connectors.CodeScan;
using static Cove.ConnectorTests.CodeScan.CodeScannerTests;

namespace Cove.ConnectorTests.CodeScan;

/// <summary>Libraries read from dependency files, and the test files a review leaves out by name. All names of projects are made up.</summary>
public sealed class CodeLibraryTests
{
    private static string Say(CodeLibrary l) => $"{l.Name} {l.Version ?? "-"}";

    public static TheoryData<string, string, string, string[]> Formats => new()
    {
        {
            "package.json", "npm",
            """
            { "name": "example", "jose": "1.0.0",
              "dependencies": { "jose": "^5.2.0", "react": "^19.0.0", "bcryptjs": "2.4.3" },
              "devDependencies": { "node-forge": "~1.3.1", "jose": "^5.2.0" },
              "peerDependencies": { "better-auth": "workspace:*" },
              "optionalDependencies": { "@noble/post-quantum": "0.2.1", "tokens": "npm:jsonwebtoken@^9.0.2", "elliptic": 6 },
              "resolutions": { "ssh2": "1.0.0" }, }
            """,
            ["jose ^5.2.0", "bcryptjs 2.4.3", "node-forge ~1.3.1", "better-auth -", "@noble/post-quantum 0.2.1", "jsonwebtoken ^9.0.2", "elliptic -"]
        },
        {
            "requirements-dev.txt", "pypi",
            """
            # PyJWT==1.0
            -r base.txt
            --hash=sha256:00
            pyjwt[crypto]==2.8.0 ; python_version > "3.8"
            Cryptography >= 42.0, < 44  # keys
            requests==2.32.0
            argon2_cffi
            paramiko @ https://example.test/paramiko.zip
            pycryptodome==3.20.0 --hash=sha256:00
            jwcryptolike==1.0
            """,
            ["pyjwt ==2.8.0", "Cryptography >= 42.0, < 44", "argon2_cffi -", "paramiko -", "pycryptodome ==3.20.0"]
        },
        {
            "pyproject.toml", "pypi",
            """
            [build-system]
            requires = ["rsa"]
            [project]
            name = "ecdsa"
            dependencies = [
              "PyNaCl>=1.5", # "paramiko"
              'requests',
            ]
            [project.optional-dependencies]
            sign = ["signxml==3.2.0"]
            [dependency-groups]
            dev = ["trustme"]
            [tool.poetry.dependencies]
            python = "^3.12"
            authlib = "^1.3"
            joserfc = { version = "1.0.0", extras = ["x"] }
            [tool.poetry.dependencies.msal]
            version = "1.28.0"
            optional = true
            [tool.poetry.group.test.dependencies]
            bcrypt = "*"
            cryptography = [{python = "<3.8", version = "^40"}, {python = ">=3.8", version = "^42"}]
            rsa = {git = "https://example.test/rsa.git"}
            [tool.other]
            pyopenssl = "1"
            """,
            ["PyNaCl >=1.5", "signxml ==3.2.0", "trustme -", "authlib ^1.3", "joserfc 1.0.0", "msal 1.28.0", "bcrypt *", "cryptography ^40", "rsa -"]
        },
        {
            "Pipfile", "pypi",
            """
            [[source]]
            url = "https://pypi.example.test/simple"
            [packages]
            pyjwt = "*"
            kyber-py = {version = "==0.3.0", index = "pypi"}
            [dev-packages]
            asyncssh = "==2.14.2"
            [requires]
            rsa = "3.12"
            """,
            ["pyjwt *", "kyber-py ==0.3.0", "asyncssh ==2.14.2"]
        },
        {
            "pom.xml", "maven",
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <groupId>com.auth0</groupId><artifactId>java-jwt</artifactId><version>0</version>
              <dependencyManagement><dependencies><dependency>
                <groupId>org.bouncycastle</groupId><artifactId>bcprov-jdk18on</artifactId><version>${bc.version}</version>
              </dependency></dependencies></dependencyManagement>
              <dependencies>
                <!-- <dependency><groupId>com.jcraft</groupId><artifactId>jsch</artifactId></dependency> -->
                <dependency>
                  <groupId> com.nimbusds </groupId><artifactId>nimbus-jose-jwt</artifactId>
                  <exclusions><exclusion><groupId>org.bouncycastle</groupId><artifactId>bcpkix-jdk18on</artifactId></exclusion></exclusions>
                  <version>9.37.3</version>
                </dependency>
                <dependency><groupId>org.mindrot</groupId><artifactId>jbcrypt</artifactId></dependency>
              </dependencies>
            </project>
            """,
            ["org.bouncycastle:bcprov-jdk18on ${bc.version}", "com.nimbusds:nimbus-jose-jwt 9.37.3", "org.mindrot:jbcrypt -"]
        },
        {
            "build.gradle", "maven",
            """
            dependencies {
                implementation 'org.bouncycastle:bcprov-jdk18on:1.78'
                implementation "com.auth0:java-jwt:$jwtVersion"
                // implementation 'com.jcraft:jsch:0.1.55'
                runtimeOnly group: 'io.jsonwebtoken', name: 'jjwt-impl', version: '0.12.5'
                implementation('org.apache.sshd:sshd-core:2.12.1@jar') { exclude group: 'net.i2p.crypto', module: 'eddsa' }
                implementation 'org.example:bcprov-jdk18on:1.0'
            }
            """,
            ["org.bouncycastle:bcprov-jdk18on 1.78", "com.auth0:java-jwt $jwtVersion", "io.jsonwebtoken:jjwt-impl 0.12.5", "org.apache.sshd:sshd-core 2.12.1"]
        },
        {
            "build.gradle.kts", "maven",
            """
            dependencies {
                implementation("org.conscrypt:conscrypt-openjdk-uber:2.5.2")
                implementation(group = "at.favre.lib", name = "bcrypt", version = "0.10.2")
                implementation("io.ktor:ktor-server-auth-jwt")
            }
            """,
            ["org.conscrypt:conscrypt-openjdk-uber 2.5.2", "at.favre.lib:bcrypt 0.10.2", "io.ktor:ktor-server-auth-jwt -"]
        },
        {
            "go.mod", "go",
            """
            module github.com/coreos/go-oidc

            go 1.24
            require github.com/golang-jwt/jwt/v5 v5.2.1
            require (
            	golang.org/x/crypto v0.31.0 // indirect
            	github.com/crewjam/saml v0.4.14 //indirect; wanted by a test
            	golang.org/x/oauth2 v0.0.0-20220722155217-630584e8d5aa // not indirect
            	// github.com/go-acme/lego v0.1.0
            	github.com/cloudflare/circl v1.3.7
            )
            require github.com/quic-go/quic-go v0.48.2 // indirect
            replace github.com/gliderlabs/ssh => ../ssh
            exclude github.com/crewjam/saml v0.1.0
            """,
            ["github.com/golang-jwt/jwt/v5 v5.2.1", "golang.org/x/oauth2 v0.0.0-20220722155217-630584e8d5aa", "github.com/cloudflare/circl v1.3.7"]
        },
        {
            "Example.csproj", "nuget",
            """
            <Project Sdk="Microsoft.NET.Sdk"><ItemGroup>
              <PackageReference Include="bouncycastle.cryptography" Version="2.4.0" />
              <PackageReference Include="SSH.NET"><PrivateAssets>all</PrivateAssets><Version>2024.1.0</Version></PackageReference>
              <PackageReference Include="BCrypt.Net-Next" />
              <!-- <PackageReference Include="JWT" Version="1" /> -->
              <ProjectReference Include="Fido2" />
            </ItemGroup></Project>
            """,
            ["bouncycastle.cryptography 2.4.0", "SSH.NET 2024.1.0", "BCrypt.Net-Next -"]
        },
        { "packages.config", "nuget", """<?xml version="1.0"?><packages><package id="jose-jwt" version="4.1.0" targetFramework="net48" /><package id="Example" version="1" /></packages>""", ["jose-jwt 4.1.0"] },
        { "Directory.Packages.props", "nuget", """<Project><ItemGroup><PackageVersion Include="Microsoft.Identity.Web" Version="[3.0.0]" /></ItemGroup></Project>""", ["Microsoft.Identity.Web [3.0.0]"] },
        { "Directory.Build.props", "nuget", """<Project><PropertyGroup><Version>7</Version></PropertyGroup><ItemGroup><PackageReference Include="MimeKit" Version="4.8.0" /></ItemGroup></Project>""", ["MimeKit 4.8.0"] },
        { "requirements/base.txt", "pypi", "acme is the authority here\nparamiko\nrsa>=4 # x\npyjwt --hash=sha256:00\n", ["paramiko -", "rsa >=4", "pyjwt -"] },
        { "test-requirements.txt", "pypi", "PyJWT==2.8.0", ["PyJWT ==2.8.0"] },
        { "requirements-lock.txt", "pypi", "PyJWT==2.8.0", ["PyJWT ==2.8.0"] },
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void Each_dependency_file_gives_the_libraries_it_declares_as_written(string file, string ecosystem, string text, string[] expected)
    {
        var result = Scan(Zip(("app/" + file, text)), repository: "https://github.com/example/payroll");
        Assert.Equal(expected.Order(StringComparer.Ordinal), result.Libraries.Select(Say).Order(StringComparer.Ordinal));
        Assert.All(result.Libraries, l => Assert.Equal((ecosystem, "app/" + file), (l.Ecosystem, l.DeclaredIn)));
        Assert.Equal((1, 0, null, CodeLibraries.Current.Version), (result.FilesRead, result.Skipped.Count, result.CutReason, result.LibraryListVersion));
    }

    [Fact]
    public void The_list_is_well_formed_and_covers_each_ecosystem()
    {
        var list = CodeLibraries.Current;
        Assert.Equal(CodeEcosystem.All.Order(), list.All.Keys.Order());
        foreach (var (ecosystem, least) in new[] { (CodeEcosystem.Npm, 25), (CodeEcosystem.PyPi, 25), (CodeEcosystem.Maven, 25), (CodeEcosystem.Go, 15), (CodeEcosystem.NuGet, 15) })
        {
            var entries = list.All[ecosystem];
            Assert.True(entries.Length >= least, ecosystem);
            Assert.Equal(entries.Length, entries.Select(e => CodeLibraries.KeyOf(ecosystem, e.Name)).Distinct().Count());
            // No NuGet package that only offers post-quantum algorithms is certain enough for the list.
            Assert.Equal(CodeLibraryKind.All.Where(k => ecosystem != CodeEcosystem.NuGet || k != CodeLibraryKind.PostQuantum).Order(), entries.Select(e => e.Kind).Distinct().Order());
            foreach (var entry in entries)
            {
                Assert.Matches(ecosystem switch { CodeEcosystem.Npm => @"\A(@[a-z0-9-]+/)?[a-z0-9.-]+\z", CodeEcosystem.Maven => @"\A[a-z0-9._-]+:[a-z0-9._-]+\*?\z", CodeEcosystem.Go => @"\A[a-z.]+/[A-Za-z0-9./-]+\z", _ => @"\A[A-Za-z0-9._-]+\z" }, entry.Name);
                Assert.True(entry.Purpose.Length is >= 3 and <= 80 && !entry.Purpose.EndsWith('.') && entry.Purpose.Trim() == entry.Purpose, entry.Name);
                Assert.Same(entry, list.Find(ecosystem, entry.Name.TrimEnd('*')));
            }
        }
    }

    [Theory]
    [InlineData("npm", "node-jose google-auth-library @fastify/jwt koa-jwt oauth4webapi passport-oauth2 firebase-admin ethers libsodium-wrappers-sumo", "publicKey")]
    [InlineData("npm", "js-sha256 jssha", "notAtRisk")]
    [InlineData("pypi", "azure-identity fabric oscrypto pyHanko service-identity", "publicKey")]
    [InlineData("maven", "org.springframework.security:spring-security-config org.springframework.security:spring-security-oauth2-authorization-server org.apache.shiro:shiro-core com.google.auth:google-auth-library-oauth2-http org.bouncycastle:bcutil-jdk18on com.github.ulisesbocchio:jasypt-spring-boot-starter", "publicKey")]
    [InlineData("maven", "org.springframework.security:spring-security-crypto", "notAtRisk")]
    [InlineData("nuget", "MailKit Microsoft.AspNetCore.DataProtection Microsoft.AspNetCore.Identity.EntityFrameworkCore OpenIddict.Server.AspNetCore Duende.IdentityModel Microsoft.Bcl.Cryptography", "publicKey")]
    public void These_libraries_are_known_by_exactly_this_name(string ecosystem, string names, string kind) =>
        Assert.All(names.Split(' '), name => Assert.Equal((name, kind), CodeLibraries.Current.Find(ecosystem, name) is { } known ? (known.Name, known.Kind) : default));

    [Fact]
    public void What_a_library_is_for_is_said_as_it_is()
    {
        static string? Purpose(string ecosystem, string name) => CodeLibraries.Current.Find(ecosystem, name)?.Purpose;
        Assert.Equal("Fetches the public keys that signed tokens are checked with", Purpose("npm", "jwks-rsa"));
        Assert.Equal("Signs and checks tokens (JWT)", Purpose("maven", "org.springframework.security:spring-security-oauth2-jose"));
        Assert.Contains("ML-KEM and ML-DSA from version 10", Purpose("nuget", "Microsoft.Bcl.Cryptography"));
        // The operator's page names the version of the list.
        Assert.Contains($"version {CodeLibraries.Current.Version})", File.ReadAllText(Path.Combine(Repo.Root, "docs/operations/code-review.md")));
    }

    [Theory]
    [InlineData("requirements.txt", "py-jwt==1")]
    [InlineData("package.json", """{"dependencies":{"Jose":"1","josee":"1"}}""")]
    [InlineData("go.mod", "require golang.org/x/cryptography v1.0.0")]
    [InlineData("build.gradle", "implementation 'org.bouncycastle.example:bcprov-jdk18on:1.0'")]
    public void A_name_that_is_only_alike_is_no_library(string file, string text) => Assert.Empty(Scan(file, text).Libraries);

    [Fact]
    public void A_library_stands_once_for_each_file_and_the_kind_that_needs_a_look_comes_first()
    {
        var result = Scan(Zip(("web/package.json", """{"dependencies":{"bcrypt":"5.1.1","mlkem":"2.3.0","jose":"5.2.0"},"devDependencies":{"jose":"5.2.0"}}"""), ("admin/package.json", """{"dependencies":{"jose":"4.0.0"}}"""),
            ("web/node_modules/x/package.json", """{"dependencies":{"elliptic":"6.0.0"}}"""), ("web/tests/package.json", """{"dependencies":{"ssh2":"1.0.0"}}""")));
        Assert.Equal([("jose", "admin/package.json", "publicKey"), ("jose", "web/package.json", "publicKey"), ("mlkem", "web/package.json", "postQuantum"), ("bcrypt", "web/package.json", "notAtRisk")],
            result.Libraries.Select(l => (l.Name, l.DeclaredIn, l.Kind)));
        Assert.Equal([("libraries", 1), ("tests", 1)], result.Skipped.Select(s => (s.Name, s.Files)));
    }

    [Fact]
    public void A_file_that_was_scanned_before_still_is_and_the_others_are_counted_by_their_own_name()
    {
        var result = Scan(Zip(("package.json", """{"dependencies":{"jose":"5.2.0"},"secretKey":"VALUE"}""".Replace("VALUE", "q1w2e3r4" + "t5y6u7i8o9p0", StringComparison.Ordinal)), ("go.mod", "module example.test/x\n"), ("notes.txt", "x")));
        Assert.Equal(CodeFunction.HardCodedKey, Assert.Single(result.Findings).Function);
        Assert.Equal([("Dependency files", 1), ("JSON and XML", 1)], result.Languages.Select(l => (l.Name, l.Files)));
        Assert.Equal([("otherTypes", 1)], result.Skipped.Select(s => (s.Name, s.Files)));
    }

    [Theory]
    [InlineData("package.json", """{"dependencies":{"jose":"git+https://someone:hunter2@example.test/jose.git"}}""")]
    [InlineData("package.json", """{"dependencies":{"jose":"0123456789abcdef0123456789abcdef01234567"}}""")]
    [InlineData("requirements.txt", "pyjwt @ git+https://someone:hunter2@example.test/pyjwt.git")]
    [InlineData("pom.xml", "<project><dependency><groupId>com.jcraft</groupId><artifactId>jsch</artifactId><version>1&#10;2</version></dependency></project>")]
    public void An_address_or_a_key_is_never_kept_as_a_version(string file, string text) =>
        Assert.Null(Assert.Single(Scan(file, text).Libraries).Version);

    // --- hostile files ---

    [Theory]
    [InlineData("pom.xml", """<!DOCTYPE p [<!ENTITY a "jsch"><!ENTITY b SYSTEM "file:///etc/passwd">]><project><dependency><groupId>com.jcraft</groupId><artifactId>&a;</artifactId><version>&b;</version></dependency></project>""")]
    [InlineData("a.csproj", """<!DOCTYPE p SYSTEM "http://example.test/x.dtd"><Project><PackageReference Include="JWT" Version="1" /></Project>""")]
    [InlineData("a.csproj", "<Project><PackageReference Include=\"JWT\" Version=\"1\" />")]
    [InlineData("package.json", """{"dependencies":{"jose":"1"}""")]
    [InlineData("package.json", """{"dependencies":{"jose":"\ud800"}}""")]
    [InlineData("package.json", "[1]")]
    [InlineData("package.json", """{"dependencies":["jose"]}""")]
    [InlineData("pyproject.toml", "[project]\ndependencies = [\"\"\"never closed")]
    [InlineData("pyproject.toml", "[project]\ndependencies = [\"jose\",")]
    [InlineData("pyproject.toml", "<<<<<<< HEAD\n[tool.poetry.dependencies]\nauthlib = \"1\"")]
    [InlineData("Pipfile", "[packages\npyjwt = \"*\"")]
    [InlineData("package.json", "{\0}")]
    public void A_file_that_is_not_what_it_says_gives_no_library_and_the_review_says_so(string file, string text)
    {
        var result = Scan(Zip((file, text), ("b/requirements.txt", "rsa")));
        Assert.Equal("rsa", Assert.Single(result.Libraries).Name);
        Assert.Equal("1 dependency file could not be read, so libraries can be missing.", result.CutReason);
        Assert.False(CodeScanner.LeftUnread(result.CutReason));
    }

    [Fact]
    public void Every_dependency_file_that_could_not_be_read_counts_and_one_without_libraries_does_not()
    {
        var result = Scan(Zip(("a/package.json", "{"), ("b/pom.xml", "<project>"), ("c/requirements.txt", new string('#', 200)), ("d/package.json", """{"dependencies":[],"devDependencies":null}"""), ("e/tests/package.json", "{")), new() { MaxFileBytes = 100 });
        Assert.Equal("3 dependency files could not be read, so libraries can be missing.", result.CutReason);
        Assert.Null(Scan("pyproject.toml", "a = \"\"\"x\"\"\"\"\nb = \'\'\'\n[\n\'\'\' # don't\n[tool.x] # don't\nc = [ # don't\n 1 ]\n\"d.e\" = 'C:\\'\n").CutReason);
    }

    [Fact]
    public void Every_library_is_kept_before_any_is_kept_twice()
    {
        static string File(params string[] names) => $"{{\"dependencies\":{{{string.Join(',', names.Select(n => $"\"{n}\":\"1.0.0\""))}}}}}";
        var result = Scan(Zip([.. Enumerable.Range(0, 400).Select(i => ($"p{i:000}/package.json", File("jose"))), ("z/package.json", File("jose", "ssh2", "mlkem", "bcrypt"))]));
        Assert.Equal(300, result.Libraries.Count);
        Assert.Equal(["bcrypt", "jose", "mlkem", "ssh2"], result.Libraries.Select(l => l.Name).Distinct().Order());
        Assert.Equal(("jose", "p000/package.json"), (result.Libraries[0].Name, result.Libraries[0].DeclaredIn));
        Assert.Equal("Every library is listed, but not every file that declares it.", result.CutReason);

        // The number in the note is of libraries: each stands in two files here.
        var many = string.Concat(Enumerable.Range(0, 310).Select(i => $"'org.bouncycastle:bcprov-{i}:1'\n"));
        Assert.Equal("This review lists 300 of 310 libraries.", Scan(Zip(("a/build.gradle", many), ("b/build.gradle", many))).CutReason);
    }

    private static string Times(string part, int count) => string.Concat(Enumerable.Repeat(part, count));

    private static readonly Dictionary<string, (string File, string Text)> Hostile = new()
    {
        ["deep JSON"] = ("package.json", Times("{\"dependencies\":", 100_000)),
        ["deep XML"] = ("pom.xml", Times("<dependency>", 150_000)),
        ["many attributes"] = ("a.csproj", "<P " + string.Concat(Enumerable.Range(0, 150_000).Select(i => $"a{i}=\"\" ")) + "/>"),
        ["dots in a table"] = ("pyproject.toml", "[" + Times("a.", 400_000) + "a]\n" + Times("k=1\n", 200_000)),
        ["open lists"] = ("pyproject.toml", Times("a=[\n", 450_000)),
        ["open texts"] = ("Pipfile", Times("a=\"\n'''\n\"\"\"\n", 150_000)),
        ["quotes in Gradle"] = ("build.gradle", Times("\"a:b:", 380_000)),
        ["spaces in Gradle"] = ("build.gradle", Times("group: 'a', name: 'b'" + new string(' ', 200), 8_000)),
        ["open extras"] = ("requirements.txt", Times("rsa[", 480_000)),
        ["one library again and again"] = ("requirements.txt", Times("rsa==4.9\n", 200_000)),
        ["one long word"] = ("go.mod", "require (\n" + new string('a', 1_900_000)),
        ["families"] = ("build.gradle", string.Concat(Enumerable.Range(0, 40_000).Select(i => $"'org.bouncycastle:bcprov-{i}:1'\n"))),
    };
    public static TheoryData<string> HostileNames => [.. Hostile.Keys];

    [Theory]
    [MemberData(nameof(HostileNames))]
    public void No_dependency_file_takes_long(string name)
    {
        var (file, text) = Hostile[name];
        Assert.True(text.Length < 2 * 1024 * 1024, $"{text.Length}");
        var clock = Stopwatch.StartNew();
        var result = Scan(file, text);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"{clock.Elapsed}");
        Assert.InRange(result.Libraries.Count, 0, CodeScanner.MaxLibraries);
        if (name == "families") Assert.Equal("This review lists 300 of 40,000 libraries.", result.CutReason);
    }

    [Fact]
    public void The_time_limit_holds_for_dependency_files_too()
    {
        var one = string.Concat(Enumerable.Range(0, 60_000).Select(i => $"'org.bouncycastle:bcprov-{i}:1'\n"));
        var clock = Stopwatch.StartNew();
        var result = Scan(Zip([.. Enumerable.Range(0, 200).Select(i => ($"p{i}/build.gradle", one))]), new() { MaxSeconds = 1 });
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
        Assert.StartsWith("The scan stopped after 1 seconds", result.CutReason);
        Assert.Contains(result.Skipped, s => s.Name == CodeSkip.NotReached);
    }

    // --- tests by name ---

    [Theory]
    [InlineData("src/hash.test.ts", "src/hashtest.ts")]
    [InlineData("src/hash.spec.js", "src/spec.js")]
    [InlineData("pkg/hash_test.go", "pkg/hashtest.go")]
    [InlineData("app/test_hash.py", "app/testhash.py")]
    [InlineData("app/hash_test.py", "app/latest.py")]
    [InlineData("a/HashTest.java", "a/Latest.java")]
    [InlineData("a/HashTests.java", "a/Contests.java")]
    [InlineData("a/HashTest.kt", "a/HashTester.kt")]
    [InlineData("a/HashTest.cs", "a/TestHash.cs")]
    [InlineData("a/HashTests.cs", "a/HashTestsBase.cs")]
    [InlineData("Example.Tests/Hash.cs", "Example.Testing/Hash.cs")]
    [InlineData("Example.Test/Hash.cs", "Example.Latest/Hash.cs")]
    [InlineData("UnitTests/Hash.cs", "contests/Hash.cs")]
    public void A_test_is_skipped_by_its_name_and_a_name_that_is_only_alike_is_read(string test, string code)
    {
        static string Use(string file) => Path.GetExtension(file) switch { ".py" => "hashlib.md5(x)", ".go" => "md5.Sum(x)", ".cs" => "MD5.Create();", ".java" or ".kt" => "MessageDigest.getInstance(\"MD5\")", _ => "createHash('md5')" };
        var result = Scan(Zip((test, Use(test)), (code, Use(code)), ("README.md", "")));
        Assert.Equal(code, Assert.Single(result.Findings).Path);
        Assert.Equal(1, result.Skipped.Single(s => s.Name == CodeSkip.Tests).Files);
    }

    [Theory]
    [InlineData("portal.test.example.com.conf", "ssl_protocols TLSv1.3;")]
    [InlineData("openapi.spec.yaml", "ssl_protocols: TLSv1.3")]
    [InlineData(".env.test.local", null)]
    [InlineData("tls.test.key", null)]
    [InlineData("tls.test.pem", null)]
    public void A_file_that_is_no_script_is_not_a_test_for_a_test_or_spec_in_its_name(string file, string? text)
    {
        var key = "-----BEGIN " + "PRIVATE KEY-----\n" + string.Concat(Enumerable.Repeat("MIIB0123", 8)) + "\n-----END PRIVATE KEY-----\n";
        var result = Scan("deploy/" + file, text ?? key);
        Assert.Equal((1, 0), (result.FilesRead, result.Skipped.Count));
        if (text is null) Assert.Equal(CodeFunction.HardCodedKey, Assert.Single(result.Findings).Function);
    }

    [Fact]
    public void Every_kind_of_script_is_a_test_by_test_or_spec_in_its_name()
    {
        string[] endings = [".js", ".mjs", ".cjs", ".jsx", ".ts", ".mts", ".cts", ".tsx", ".vue"];
        var result = Scan(Zip([.. endings.SelectMany(e => new[] { ("a.test" + e, "createHash('md5')"), ("a.spec" + e, "createHash('md5')") })]));
        Assert.Equal((0, 18), (result.FilesRead, Assert.Single(result.Skipped).Files));
    }

    [Theory]
    [InlineData("example-payroll-0a1b2c3/src/a.py", "src/a.py", "example-payroll-0a1b2c3")]
    [InlineData("payroll-v7-0123456789abcdef0123456789abcdef01234567/src/a.py", "src/a.py", "payroll-v7-0123456789abcdef0123456789abcdef01234567")]
    [InlineData("example-payroll-0a1b2c/src/a.py", "example-payroll-0a1b2c/src/a.py", null)]
    [InlineData("example-payroll-main/src/a.py", "example-payroll-main/src/a.py", null)]
    [InlineData("src/main/a.py", "src/main/a.py", null)]
    public void A_folder_named_after_a_commit_is_the_wrapping_even_around_one_thing(string name, string path, string? wrapper)
    {
        var result = Scan(Zip((name, "hashlib.md5(x)")), repository: "https://github.com/example/payroll");
        Assert.Equal((path, wrapper), (Assert.Single(result.Findings).Path, result.Wrapper));
    }
}
