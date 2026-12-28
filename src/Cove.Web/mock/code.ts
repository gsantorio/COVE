// Dev and test only. Two made-up code reviews of a made-up payroll project, and the code hosts and pipeline keys around
// them; every path, line, address and key here is fictional.
import type { components } from '../src/api/schema.d.ts';
import { can, eitherRole, rolesWith, type Permission } from '../src/lib/access.ts';
import { uuid } from './data.ts';
import { SYSTEM_NAMES, systemId, type G2Context } from './g2.ts';
import { matchOf } from './match.ts';

type S = components['schemas'];
type Finding = S['CodeFinding'];

export const CODE_SCAN_ID = uuid(9001);
/** The review of the same project before that one. A pipeline sent it. */
export const EARLIER_SCAN_ID = uuid(9090);
const SAMPLE_NAME = 'Payroll';

type Seed = [
  file: string,
  line: number,
  fn: S['CodeFunction'],
  algorithm: string | null,
  classification: S['CryptoClass'] | null,
  text: string | null,
  more?: Partial<Finding>,
];
const VARIABLE: Partial<Finding> = {
  unknownReason: 'The algorithm is in a variable. A review does not follow a value to where it is set.',
};
const VERSION: Partial<Finding> = {
  unknownReason: 'This sets the TLS version. The version alone does not say whether the key exchange is quantum-safe.',
};
const MD5: Partial<Finding> = {
  weakness: 'weak',
  weaknessReason: 'MD5 is broken: two files can be made with the same MD5 value (RFC 6151).',
};
const SHA1: Partial<Finding> = {
  weakness: 'weak',
  weaknessReason: 'SHA-1 is broken for signatures. NIST will end all use of it by the end of 2030.',
};

const SEEDS: Seed[] = [
  [
    'api/src/main/java/example/ApiSecurity.java',
    24,
    'encryption',
    'AES/GCM/NoPadding',
    'symmetric',
    'Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");',
  ],
  [
    'api/src/main/java/example/ApiSecurity.java',
    31,
    'encryption',
    'RSA/ECB/OAEPWithSHA-256AndMGF1Padding',
    'classical',
    'Cipher wrap = Cipher.getInstance("RSA/ECB/OAEPWithSHA-256AndMGF1Padding");',
  ],
  [
    'api/src/main/java/example/ApiSecurity.java',
    47,
    'keyGeneration',
    'EC',
    'classical',
    'KeyPairGenerator keys = KeyPairGenerator.getInstance("EC");',
  ],
  [
    'api/src/main/java/example/ApiSecurity.java',
    62,
    'signature',
    'SHA256withECDSA',
    'classical',
    'Signature signer = Signature.getInstance("SHA256withECDSA");',
  ],
  [
    'api/src/main/java/example/ApiSecurity.java',
    78,
    'signature',
    null,
    'unknown',
    'Signature check = Signature.getInstance(settings.signatureAlgorithm());',
    VARIABLE,
  ],
  [
    'api/src/main/java/example/KeyExchange.java',
    19,
    'keyExchange',
    'ML-KEM-768',
    'postQuantum',
    'KEM kem = KEM.getInstance("ML-KEM-768");',
  ],
  [
    'api/src/main/java/example/KeyExchange.java',
    40,
    'keyExchange',
    'X25519',
    'classical',
    'KeyAgreement agreement = KeyAgreement.getInstance("X25519");',
  ],
  [
    'api/src/main/java/example/PayslipDigest.java',
    15,
    'hash',
    'SHA-256',
    'hash',
    'MessageDigest digest = MessageDigest.getInstance("SHA-256");',
  ],
  ['api/src/main/resources/server.pem', 1, 'hardCodedKey', null, null, null, { ruleId: 'key.private-block' }],
  [
    'deploy/nginx/payroll.conf',
    11,
    'tlsSetting',
    'TLSv1.2, TLSv1.3',
    'unknown',
    'ssl_protocols TLSv1.2 TLSv1.3;',
    VERSION,
  ],
  [
    'deploy/nginx/payroll.conf',
    12,
    'tlsSetting',
    'ECDHE-RSA-AES256-GCM-SHA384',
    'classical',
    'ssl_ciphers ECDHE-RSA-AES256-GCM-SHA384;',
  ],
  ['deploy/nginx/payroll.conf', 13, 'tlsSetting', 'X25519MLKEM768', 'hybrid', 'ssl_ecdh_curve X25519MLKEM768:X25519;'],
  ['deploy/nginx/payroll.conf', 13, 'tlsSetting', 'X25519', 'classical', 'ssl_ecdh_curve X25519MLKEM768:X25519;'],
  [
    'deploy/ssh/sshd_config',
    8,
    'keyExchange',
    'curve25519-sha256',
    'classical',
    'KexAlgorithms curve25519-sha256',
    { ruleId: 'ssh.key-exchange' },
  ],
  [
    'jobs/export/bank_file.py',
    9,
    'keyGeneration',
    'rsa',
    'classical',
    'key = rsa.generate_private_key(public_exponent=65537, key_size=2048)',
    { keyBits: 2048 },
  ],
  [
    'jobs/export/bank_file.py',
    22,
    'signature',
    'RSA',
    'classical',
    'signature = key.sign(body, padding.PKCS1v15(), hashes.SHA256())',
  ],
  [
    'jobs/export/bank_file.py',
    22,
    'hash',
    'SHA256',
    'hash',
    'signature = key.sign(body, padding.PKCS1v15(), hashes.SHA256())',
  ],
  ['jobs/export/bank_file.py', 41, 'encryption', 'AESGCM', 'symmetric', 'box = AESGCM(session)'],
  ['jobs/export/checksum.py', 6, 'hash', 'md5', 'hash', 'name = hashlib.md5(body).hexdigest()', MD5],
  ['jobs/export/settings.py', 14, 'hardCodedKey', null, null, null, { ruleId: 'key.literal' }],
  [
    'jobs/export/transport.py',
    17,
    'tlsSetting',
    'TLSv1_2',
    'unknown',
    'context.minimum_version = ssl.TLSVersion.TLSv1_2',
    VERSION,
  ],
  [
    'portal/src/session.ts',
    12,
    'encryption',
    'aes-256-gcm',
    'symmetric',
    "const cipher = createCipheriv('aes-256-gcm', key, iv);",
  ],
  ['portal/src/session.ts', 28, 'keyExchange', 'prime256v1', 'classical', "const exchange = createECDH('prime256v1');"],
  ['portal/src/session.ts', 35, 'hash', null, 'hash', 'const tag = createHash(options.hash).update(body);', VARIABLE],
  ['portal/src/sign.ts', 10, 'signature', 'RSA-SHA256', 'classical', "const signer = createSign('RSA-SHA256');"],
  ['services/clock/main.go', 33, 'tlsSetting', 'VersionTLS13', 'unknown', 'MinVersion: tls.VersionTLS13,', VERSION],
  [
    'services/clock/main.go',
    34,
    'tlsSetting',
    'X25519MLKEM768',
    'hybrid',
    'CurvePreferences: []tls.CurveID{tls.X25519MLKEM768, tls.CurveP256},',
  ],
  [
    'services/clock/main.go',
    34,
    'tlsSetting',
    'P256',
    'classical',
    'CurvePreferences: []tls.CurveID{tls.X25519MLKEM768, tls.CurveP256},',
  ],
  ['services/clock/main.go', 58, 'hash', 'sha256', 'hash', 'sum := sha256.Sum256(reading)'],
  ['services/clock/sign.go', 21, 'signature', 'ed25519', 'classical', 'signature := ed25519.Sign(private, body)'],
];

/** What the earlier review had and the newer one has no more. */
const GONE: Seed[] = [
  [
    'jobs/export/legacy_sign.py',
    12,
    'keyGeneration',
    'dsa',
    'classical',
    'signer = dsa.generate_private_key(key_size=1024)',
    {
      keyBits: 1024,
      weakness: 'disallowed',
      weaknessReason: 'NIST no longer allows DSA for new signatures (FIPS 186-5).',
      problem:
        'This makes a DSA key. A quantum computer can break keys of this kind, and this one is weak today: NIST no longer allows DSA for new signatures.',
      advice: 'Make an ML-DSA key instead. SLH-DSA also works.',
      standard: 'FIPS 204, FIPS 205',
    },
  ],
  [
    'jobs/export/legacy_sign.py',
    21,
    'keyGeneration',
    'DH',
    'classical',
    'numbers = dh.generate_parameters(2, 2048)',
    { advice: 'Make an ML-KEM key instead, or use the hybrid group X25519MLKEM768.', standard: 'FIPS 203' },
  ],
  ['jobs/export/legacy_sign.py', 30, 'hash', 'sha1', 'hash', 'digest = hashlib.sha1(body).digest()', SHA1],
];
/** What the newer review has and the earlier one did not: a quantum-safe key exchange in three places, and one new signature. */
const isAdded = ([file, , , algorithm]: Seed) =>
  algorithm === 'ML-KEM-768' || algorithm === 'X25519MLKEM768' || file === 'services/clock/sign.go';

type Sentences = Pick<Finding, 'problem' | 'advice' | 'standard'>;
const say = (problem: string, advice: string, standard: string | null = null): Sentences => ({
  problem,
  advice,
  standard,
});

/** The name people use, from the name in the code. */
const SHORT: [RegExp, string][] = [
  [/^ECDHE/i, 'ECDHE'],
  [/ECDSA/i, 'ECDSA'],
  [/ed25519/i, 'Ed25519'],
  [/25519/i, 'X25519'],
  [/prime256v1|P-?256/i, 'P-256'],
  [/RSA/i, 'RSA'],
  [/^EC$/i, 'elliptic-curve'],
  [/^DH$/i, 'Diffie-Hellman'],
];
const shortOf = (algorithm: string) => SHORT.find(([name]) => name.test(algorithm))?.[1] ?? algorithm.toUpperCase();
const an = (name: string) => `${/^([AEFHILMNORSX]|elliptic)/.test(name) ? 'an' : 'a'} ${name}`;

/** In a variable the kind of use is all COVE knows. */
const UNKNOWN: Sentences = say(
  'The algorithm used here is not known: it is set in a variable.',
  'Look up the value. RSA, Diffie-Hellman and elliptic curves need a quantum-safe replacement.',
);
const TLS_VERSION: Sentences = say(
  'This sets the TLS version. It does not show whether the key exchange is quantum-safe.',
  'Check which key exchange groups this server allows.',
);

/** After `CodeAdvice` in src/Cove.Connectors/CodeScan/CodeAdvice.cs, for the findings of the sample. */
function sentencesFor(
  fn: S['CodeFunction'],
  classification: Finding['classification'],
  weak: boolean,
  algorithm: string | null,
  ruleId: string,
  /** A quantum-safe group stands on the same line. */
  offeredToo: boolean,
): Sentences {
  if (fn === 'hardCodedKey')
    return say(
      `${ruleId === 'key.private-block' ? 'A private key' : 'A secret key'} is written in the code. Anyone who can read the code can use it.`,
      'Make a new key, keep it outside the code, and stop using this one.',
    );
  const name = shortOf(algorithm ?? '');
  if (classification === 'hash' && weak)
    return say(
      name === 'MD5'
        ? 'MD5 is broken today: two different files can get the same MD5 value.'
        : 'SHA-1 is broken for signatures. NIST will end all use of it by the end of 2030.',
      'Use SHA-256 or SHA-3.',
    );
  if (classification === 'unknown') return fn === 'tlsSetting' ? TLS_VERSION : UNKNOWN;
  if (classification !== 'classical') return { problem: null, advice: null, standard: null };
  if (offeredToo)
    return say(
      `${name} is still allowed next to a quantum-safe group.`,
      `Remove ${name} once every client supports the quantum-safe group.`,
    );
  if (fn === 'signature')
    return say(
      `This uses ${name} signatures. A quantum computer can forge them.`,
      'Sign with ML-DSA. SLH-DSA also works.',
      'FIPS 204, FIPS 205',
    );
  if (fn === 'encryption')
    return say(
      `This uses ${name} encryption. A quantum computer can break it.`,
      'Agree on a key with ML-KEM, then encrypt with AES-256.',
      'FIPS 203',
    );
  if (fn === 'keyExchange')
    return say(
      `This uses ${name} key exchange. A quantum computer can later read traffic recorded today.`,
      ruleId.startsWith('ssh.')
        ? 'Add the hybrid method mlkem768x25519-sha256. It needs OpenSSH 9.9 or later.'
        : 'Replace it with ML-KEM, or with the hybrid group X25519MLKEM768.',
      'FIPS 203',
    );
  if (fn === 'tlsSetting' && name === 'ECDHE')
    return say(
      'This TLS setting allows ECDHE key exchange, which is not quantum-safe.',
      'Use TLS 1.3 with the hybrid group X25519MLKEM768.',
      'FIPS 203',
    );
  if (fn === 'tlsSetting')
    return say(
      `This TLS setting allows only ${name}, which is not quantum-safe.`,
      'Add the hybrid group X25519MLKEM768. It needs TLS 1.3.',
      'FIPS 203',
    );
  return say(
    `This makes ${an(name)} key. A quantum computer can break keys of this kind.`,
    'Make an ML-KEM key for key exchange or an ML-DSA key for signatures instead.',
    'FIPS 203, FIPS 204',
  );
}

/** Not broken by a quantum computer, and weak today. */
const isWeak = ({ classification, weakness }: Finding) =>
  weakness !== null && classification !== null && classification !== 'classical' && classification !== 'unknown';

// CodeLineAdvice of the server, by hand: a line that already offers a quantum-safe group is not told to offer one.
const isOffer = (fn: string) => fn === 'tlsSetting' || fn === 'keyExchange';
const offered = (seeds: Seed[], path: string, line: number, fn: string, classification: string | null) =>
  classification === 'classical' &&
  isOffer(fn) &&
  seeds.some(([p, l, f, , c]) => p === path && l === line && isOffer(f) && (c === 'hybrid' || c === 'postQuantum'));

/** Without a link and as not new: those depend on the review, and are filled in when a finding is read. */
const findingsOf = (seeds: Seed[], firstId: number): Finding[] =>
  seeds.map(([path, line, fn, algorithm, classification, text, more], index) => ({
    id: uuid(firstId + index),
    path,
    line,
    ruleId: 'sample',
    function: fn,
    algorithm,
    keyBits: null,
    classification,
    weakness: null,
    weaknessReason: null,
    unknownReason: null,
    text,
    ...sentencesFor(
      fn,
      classification,
      !!more?.weakness,
      algorithm,
      more?.ruleId ?? '',
      offered(seeds, path, line, fn, classification),
    ),
    link: null,
    isNew: false,
    ...more,
  }));
export const FINDINGS = findingsOf(SEEDS, 9100);
const byPlace = (a: Seed, b: Seed) => a[0].localeCompare(b[0]) || a[1] - b[1];
/** Without the quantum-safe group that the same line has now. */
const before = ([path, line, fn, algorithm, classification, text, ...more]: Seed): Seed => [
  ...([path, line, fn, algorithm, classification] as const),
  text?.replace(/(tls\.)?X25519MLKEM768(:|, )/, '') ?? null,
  ...more,
];
const EARLIER_SEEDS = [...SEEDS.filter((seed) => !isAdded(seed)).map(before), ...GONE].sort(byPlace);
export const EARLIER_FINDINGS = findingsOf(EARLIER_SEEDS, 9150);

function countsOf(findings: Finding[]): S['CodeCounts'] {
  const count = (wanted: Finding['classification']) => findings.filter((row) => row.classification === wanted).length;
  return {
    classical: count('classical'),
    hybrid: count('hybrid'),
    postQuantum: count('postQuantum'),
    symmetric: count('symmetric'),
    hash: count('hash'),
    unknown: count('unknown'),
    keys: count(null),
    weak: findings.filter(isWeak).length,
    total: findings.length,
  };
}

/** The two reviews before those: more to fix each time, and the first was cut short. */
const OLDER: Seed[] = [
  ['jobs/export/archive.py', 18, 'encryption', 'RSA', 'classical', 'sealed = public.encrypt(key, padding.OAEP(mgf))'],
  ['jobs/export/archive.py', 44, 'signature', 'RSA', 'classical', 'mark = private.sign(sealed, padding.PSS(mgf))'],
  ['portal/src/handshake.ts', 9, 'keyExchange', 'prime256v1', 'classical', "const side = createECDH('prime256v1');"],
  ['portal/src/handshake.ts', 31, 'hardCodedKey', null, null, null, { ruleId: 'key.literal' }],
];
const OCTOBER_FINDINGS = findingsOf([...EARLIER_SEEDS, ...OLDER].sort(byPlace), 9400);
const FIRST_FINDINGS = OCTOBER_FINDINGS.slice(0, 20).map((finding, index) => ({ ...finding, id: uuid(9450 + index) }));

/** The findings of each kind of use, in the order of CodeFunction. */
const FUNCTION_ORDER: S['CodeFunction'][] = [
  'keyExchange',
  'signature',
  'encryption',
  'hash',
  'tlsSetting',
  'keyGeneration',
  'hardCodedKey',
];
const byFunctionOf = (findings: Finding[]): S['CodeFunctionCounts'][] =>
  FUNCTION_ORDER.flatMap((fn) => {
    const rows = findings.filter((finding) => finding.function === fn);
    if (rows.length === 0) return [];
    const { classical, hybrid, postQuantum, symmetric, hash, unknown, keys, weak } = countsOf(rows);
    return [
      {
        function: fn,
        notQuantumSafe: classical + keys,
        weak,
        unknown,
        quantumSafe: hybrid + postQuantum,
        notAtRisk: symmetric + hash - weak,
      },
    ];
  });
/** As `CodeScanner.LeftUnread`: with gaps in its libraries only, the code itself was read in full. */
export const leftUnread = (cutReason: string | null) =>
  !!cutReason
    ?.replace(
      /COVE keeps [^ ]+ libraries of one scan\. It counted (at least )?[^ ]+\.|Every library is listed, but not every file that declares it\.|COVE could not read [^ ]+ dependency files?, so libraries can be missing\.|This review lists [^ ]+ of (at least )?[^ ]+ libraries\.|[^ ]+ dependency files? could not be read, so libraries can be missing\./g,
      '',
    )
    .trim();
const RULE_SET = '2026.12-7';

const pointOf = ({ id, uploadedAt, repository, counts, cutReason }: S['CodeScan']): S['CodeHistoryPoint'] => ({
  id,
  uploadedAt,
  ref: repository?.ref ?? null,
  notQuantumSafe: counts.classical,
  keys: counts.keys,
  weak: counts.weak,
  unknown: counts.unknown,
  total: counts.total,
  complete: !leftUnread(cutReason),
  ruleSetVersion: RULE_SET,
});

const LIBRARIES: S['CodeLibrary'][] = [
  {
    ecosystem: 'maven',
    name: 'com.nimbusds:nimbus-jose-jwt',
    version: '10.0.1',
    declaredIn: 'api/pom.xml',
    kind: 'publicKey',
    purpose: 'Signs and checks tokens (JWT)',
  },
  {
    ecosystem: 'npm',
    name: '@noble/post-quantum',
    version: '0.2.1',
    declaredIn: 'portal/package.json',
    kind: 'postQuantum',
    purpose: 'ML-KEM, ML-DSA and SLH-DSA',
  },
  {
    ecosystem: 'pypi',
    name: 'paramiko',
    version: null,
    declaredIn: 'jobs/requirements.txt',
    kind: 'publicKey',
    purpose: 'SSH client and server',
  },
  {
    ecosystem: 'npm',
    name: 'bcryptjs',
    version: '^3.0.2',
    declaredIn: 'portal/package.json',
    kind: 'notAtRisk',
    purpose: 'Password hashing',
  },
  {
    ecosystem: 'npm',
    name: 'jose',
    version: '^6.0.0',
    declaredIn: 'portal/package.json',
    kind: 'publicKey',
    purpose: 'Signs and checks tokens (JWT)',
  },
];

function libraryCounts(libraries: S['CodeLibrary'][]): S['CodeLibraryCounts'] {
  const count = (kind: S['CodeLibrary']['kind']) => libraries.filter((library) => library.kind === kind).length;
  return { publicKey: count('publicKey'), postQuantum: count('postQuantum'), notAtRisk: count('notAtRisk') };
}

/** As `CodeSarif` of the server: one result for each place that needs work. What is quantum-safe or not at risk is none. */
const sarifOf = (findings: Finding[]) => ({
  version: '2.1.0',
  runs: [
    {
      tool: { driver: { name: 'COVE', version: RULE_SET } },
      results: findings
        .filter((row) => [null, 'classical', 'unknown'].includes(row.classification) || isWeak(row))
        .map((row) => ({
          ruleId: row.ruleId,
          level: row.classification === null || row.weakness ? 'error' : row.classification === 'classical' ? 'warning' : 'note',
          message: { text: [row.problem, row.advice].filter(Boolean).join(' ') },
          locations: [
            {
              physicalLocation: {
                artifactLocation: { uri: row.path, uriBaseId: '%SRCROOT%' },
                region: { startLine: row.line, startColumn: 1, endLine: row.line },
              },
            },
          ],
        })),
    },
  ],
});

type Kept = { scan: S['CodeScan']; findings: Finding[]; libraries: S['CodeLibrary'][]; by: string; none?: boolean };
const sample = (): Kept => ({
  by: 'demo|owner.west',
  findings: FINDINGS,
  libraries: LIBRARIES,
  scan: {
    id: CODE_SCAN_ID,
    name: SAMPLE_NAME,
    fileName: 'example-payroll.zip',
    system: { id: systemId('Payroll'), name: 'Payroll' },
    uploadedBy: 'Dana Whitfield',
    uploadedAt: '2026-12-02T09:12:00Z',
    filesRead: 214,
    filesSkipped: 1386,
    counts: countsOf(FINDINGS),
    cutReason: null,
    mayDelete: false,
    earlier: 0,
    source: 'upload',
    repository: {
      url: 'https://github.com/example/payroll',
      kind: 'github',
      ref: '0123456789abcdef0123456789abcdef01234567',
    },
    libraries: libraryCounts(LIBRARIES),
    libraryListVersion: '2026.12-2',
  },
});

const earlier = (): Kept => {
  // One library fewer than now.
  const libraries = LIBRARIES.filter(({ kind }) => kind !== 'postQuantum');
  return {
    by: `codekey:${PAYROLL_KEY_ID}`,
    findings: EARLIER_FINDINGS,
    libraries,
    scan: {
      ...sample().scan,
      id: EARLIER_SCAN_ID,
      fileName: 'payroll.zip',
      uploadedBy: `Pipeline key ${SAMPLE_NAME}`,
      uploadedAt: '2026-11-18T14:05:00Z',
      filesRead: 209,
      filesSkipped: 1380,
      counts: countsOf(EARLIER_FINDINGS),
      source: 'pipeline',
      repository: { url: 'https://github.com/example/payroll', kind: 'github', ref: 'release-6' },
      libraries: libraryCounts(libraries),
    },
  };
};

const OCTOBER_SCAN_ID = uuid(9091);
/** The first review of the project. COVE did not finish it. */
export const FIRST_SCAN_ID = uuid(9092);
const older = (id: string, findings: Finding[], uploadedAt: string, cutReason: string | null): Kept => {
  const row = earlier();
  return {
    ...row,
    findings,
    scan: {
      ...row.scan,
      id,
      uploadedAt,
      counts: countsOf(findings),
      cutReason,
      repository: { url: 'https://github.com/example/payroll', kind: 'github', ref: 'release-5' },
    },
  };
};
const october = () => older(OCTOBER_SCAN_ID, OCTOBER_FINDINGS, '2026-10-28T10:20:00Z', null);
const first = () =>
  older(
    FIRST_SCAN_ID,
    FIRST_FINDINGS,
    '2026-10-06T08:45:00Z',
    'The scan stopped after 60 seconds, so some files were not read.',
  );

/** A project in languages COVE does not read, from before COVE read libraries. */
export const NOTHING_READ_ID = uuid(9101);
const nothingRead = (): Kept => ({
  by: 'demo|owner.west',
  findings: [],
  libraries: [],
  none: true,
  scan: {
    ...sample().scan,
    id: NOTHING_READ_ID,
    name: 'Shift planner, Ruby',
    fileName: 'example-shifts.zip',
    system: null,
    uploadedAt: '2026-12-01T15:40:00Z',
    filesRead: 0,
    filesSkipped: 74,
    counts: countsOf([]),
    repository: null,
    libraries: libraryCounts([]),
    libraryListVersion: null,
  },
});

// --- where code comes from ------------------------------------------------------------------------

export const GITHUB_HOST_ID = uuid(9201);
/** Has no token, so its test fails and a repository with "private" in its name is refused. */
export const GITLAB_HOST_ID = uuid(9202);
const PAYROLL_KEY_ID = uuid(9301);
export const REVOKED_KEY_ID = uuid(9302);

const sampleHosts = (): S['CodeHost'][] => [
  {
    id: GITHUB_HOST_ID,
    name: 'GitHub',
    kind: 'github',
    baseUrl: 'https://github.com',
    tokenSet: true,
    tokenEnding: 'demo',
    changedBy: 'Pat Lindqvist',
    changedAt: '2026-11-10T08:30:00Z',
  },
  {
    id: GITLAB_HOST_ID,
    name: 'GitLab in the plant',
    kind: 'gitlab',
    baseUrl: 'https://gitlab.example.test',
    tokenSet: false,
    tokenEnding: null,
    changedBy: 'Pat Lindqvist',
    changedAt: '2026-11-12T10:15:00Z',
  },
];

const sampleKeys = (): S['CodeUploadKey'][] => [
  {
    id: PAYROLL_KEY_ID,
    name: SAMPLE_NAME,
    system: { id: systemId('Payroll'), name: 'Payroll' },
    repository: { url: 'https://github.com/example/payroll', kind: 'github', ref: null },
    createdBy: 'Sam Ortiz',
    createdAt: '2026-11-15T09:00:00Z',
    lastUsedAt: '2026-11-18T14:05:00Z',
    revokedAt: null,
  },
  {
    id: REVOKED_KEY_ID,
    name: 'Shift planner, Ruby',
    system: null,
    repository: null,
    createdBy: 'Sam Ortiz',
    createdAt: '2026-10-02T09:00:00Z',
    lastUsedAt: null,
    revokedAt: '2026-10-20T16:45:00Z',
  },
];

/** The address as the server keeps it, or undefined when it would refuse it. Simpler than the server's own check. */
function repositoryAt(address: string, ref: string | null, hosts: S['CodeHost'][]): S['CodeRepository'] | undefined {
  const url = address
    .trim()
    .replace(/\/+$/, '')
    .replace(/\.git$/, '');
  if (!/^https:\/\/[^/@?#\s]+\/[^?#\s]+$/.test(url)) return undefined;
  const { host } = new URL(url);
  const known: Record<string, S['CodeHostKind']> = { 'github.com': 'github', 'gitlab.com': 'gitlab' };
  return { url, kind: known[host] ?? hosts.find(({ baseUrl }) => new URL(baseUrl).host === host)?.kind ?? null, ref };
}

function linkTo(repository: S['CodeRepository'] | null, { path, line }: Finding): string | null {
  if (!repository?.kind) return null;
  return `${repository.url}${repository.kind === 'github' ? '/blob/' : '/-/blob/'}${repository.ref ?? 'HEAD'}/${path}#L${line}`;
}

const GROUPS: Record<S['CodeGroup'], (finding: Finding) => boolean> = {
  attention: ({ classification: c, weakness }) =>
    c === null || c === 'classical' || c === 'unknown' || weakness !== null,
  quantumSafe: ({ classification: c, weakness }) => weakness === null && (c === 'hybrid' || c === 'postQuantum'),
  notAtRisk: ({ classification: c, weakness }) => weakness === null && (c === 'symmetric' || c === 'hash'),
};

const same = (a: Finding) => (b: Finding) =>
  a.path === b.path && a.function === b.function && a.algorithm === b.algorithm;
/** The findings of one review that another has no match for. */
const onlyIn = (row: Kept, other: Kept) => row.findings.filter((finding) => !other.findings.some(same(finding)));

function algorithmsOf(findings: Finding[]): S['CodeScanDetail']['algorithms'] {
  const rows = new Map<string, S['CodeScanDetail']['algorithms'][number]>();
  for (const finding of findings) {
    const { algorithm, classification } = finding;
    if (!algorithm || !classification) continue;
    // Upper and lower case do not count.
    const key = algorithm.toLowerCase();
    const row = rows.get(key) ?? { algorithm, classification, weak: isWeak(finding), count: 0 };
    rows.set(key, { ...row, count: row.count + 1 });
  }
  return [...rows.values()].sort((a, b) => b.count - a.count || a.algorithm.localeCompare(b.algorithm));
}

const invalidRepository = (fail: G2Context['fail']) =>
  fail(
    422,
    'invalid_repository',
    'The request is invalid.',
    'This repository address cannot be used. Check how it is written.',
  );

function systemOf(id: string | undefined): S['CodeScan']['system'] {
  const name = SYSTEM_NAMES.find((candidate) => systemId(candidate) === id);
  return id && name ? { id, name } : null;
}

type Refusal = (permission: Permission, also?: Permission) => Response | undefined;
type Paged = <T>(items: T[], params: URLSearchParams) => { items: T[]; nextCursor: string | null };

export function createCode() {
  const kept: Record<string, Kept[]> = { west: [sample(), nothingRead(), earlier(), october(), first()] };
  const hostsOf: Record<string, S['CodeHost'][]> = { west: sampleHosts() };
  const keysOf: Record<string, S['CodeUploadKey'][]> = { west: sampleKeys() };
  let uploads = 0;
  let made = 0;

  async function codeHosts(
    { request, user, site, segments, json, fail }: G2Context,
    refused: Refusal,
  ): Promise<Response> {
    const hosts = (hostsOf[site.ref.code] ??= []);
    const [, id, child] = segments;
    const shown = (host: S['CodeHost']): S['CodeHost'] => ({
      ...host,
      tokenEnding: can(user, 'connectors.create') ? host.tokenEnding : null,
    });
    if (request.method === 'GET' && !id)
      return refused('code.scan', 'connectors.read') ?? json({ items: hosts.map(shown) });
    const no = refused(child === 'test' ? 'connectors.write' : 'connectors.create');
    if (no) return no;
    const host = hosts.find((candidate) => candidate.id === id);
    if (id && !host) return fail(404, 'not_found', 'Not found');
    if (host && child === 'test')
      return json(
        host.tokenSet
          ? { ok: true, message: `${host.name} answered and took the token.` }
          : { ok: false, message: `${host.name} did not answer. Check the address.` },
      );
    if (host && request.method === 'DELETE') {
      hosts.splice(hosts.indexOf(host), 1);
      return new Response(null, { status: 204 });
    }
    const body = (await request.json()) as S['CodeHostSetUp'];
    const name = body.name.trim();
    const baseUrl = body.baseUrl.trim().replace(/\/+$/, '');
    if (!name) return fail(422, 'invalid_name', 'The request is invalid.', 'Give the connection a name.');
    if (!/^https:\/\/[^/@?#\s]+(\/[^?#\s]*)?$/.test(baseUrl))
      return fail(
        422,
        'invalid_address',
        'The request is invalid.',
        'Give the address as https://, without a user name, a question mark or a #.',
      );
    if (hosts.some((other) => other !== host && other.name.toLowerCase() === name.toLowerCase()))
      return fail(409, 'name_taken', 'Conflict', 'Another connection has this name.');
    if (host?.tokenSet && host.baseUrl !== baseUrl && body.token === undefined)
      return fail(
        422,
        'token_needed',
        'The request is invalid.',
        'The address is new. Give the token again, so that the old one is not sent there by mistake.',
      );
    const token = body.token;
    const next: S['CodeHost'] = {
      id: host?.id ?? uuid(9210 + ++made),
      name,
      kind: body.kind,
      baseUrl,
      tokenSet: token === undefined ? (host?.tokenSet ?? false) : token !== '',
      tokenEnding: token === undefined ? (host?.tokenEnding ?? null) : token.length >= 20 ? token.slice(-4) : null,
      changedBy: user.displayName,
      changedAt: '2026-12-02T12:00:00Z',
    };
    if (host) hosts[hosts.indexOf(host)] = next;
    else hosts.push(next);
    return json(shown(next), host ? 200 : 201);
  }

  async function uploadKeys(
    { request, user, site, segments, json, fail }: G2Context,
    refused: Refusal,
  ): Promise<Response> {
    const keys = (keysOf[site.ref.code] ??= []);
    const [, id, child] = segments;
    const no = refused('code.keys');
    if (no) return no;
    if (request.method === 'GET' && !id) return json({ items: keys });
    if (id) {
      const key = keys.find((candidate) => candidate.id === id);
      if (!key || child !== 'revoke') return fail(404, 'not_found', 'Not found');
      keys[keys.indexOf(key)] = { ...key, revokedAt: key.revokedAt ?? '2026-12-02T12:00:00Z' };
      return new Response(null, { status: 204 });
    }
    const body = (await request.json()) as S['CodeUploadKeyCreate'];
    const name = body.name.trim();
    if (!name) return fail(422, 'invalid_name', 'The request is invalid.', 'Give the project a name.');
    const repository = body.repository ? repositoryAt(body.repository, null, hostsOf[site.ref.code] ?? []) : null;
    if (repository === undefined) return invalidRepository(fail);
    made += 1;
    const item: S['CodeUploadKey'] = {
      id: uuid(9310 + made),
      name,
      system: systemOf(body.systemId),
      repository,
      createdBy: user.displayName,
      createdAt: '2026-12-02T12:00:00Z',
      lastUsedAt: null,
      revokedAt: null,
    };
    keys.unshift(item);
    return json(
      {
        key: `${site.ref.code}.${item.id.replaceAll('-', '')}.made-up-key-${made}`,
        item,
      } satisfies S['CodeUploadKeyCreated'],
      201,
    );
  }

  /** Answers the code review routes. Undefined means the route belongs to someone else. */
  return async (context: G2Context, page: Paged): Promise<Response | undefined> => {
    const { request, user, site, segments, params, json, fail } = context;
    const [resource, id, child] = segments;
    const refused: Refusal = (permission, also) =>
      can(user, permission) || (also && can(user, also))
        ? undefined
        : fail(403, 'forbidden', 'Forbidden.', `This needs the role ${eitherRole(rolesWith(permission))}.`);
    if (resource === 'code-hosts') return codeHosts(context, refused);
    if (resource === 'code-upload-keys') return uploadKeys(context, refused);
    if (resource !== 'code-scans') return undefined;

    if (id === 'systems')
      return (
        refused('code.scan', 'code.keys') ??
        json({ items: [...SYSTEM_NAMES].sort().map((name) => ({ id: systemId(name), name })) })
      );
    const rows = (kept[site.ref.code] ??= []);
    const no = refused(
      request.method === 'POST' ? 'code.scan' : request.method === 'DELETE' ? 'code.delete' : 'code.read',
    );
    if (no) return no;
    const mayDelete = ({ by }: Kept) =>
      can(user, 'code.delete') && (by === user.subject || user.roles.includes('platformAdministrator'));
    const keyOf = ({ scan }: Kept) => scan.name.trim().toLowerCase();
    /** Every review of the same project, newest first. */
    const projectOf = (row: Kept) =>
      rows
        .filter((other) => keyOf(other) === keyOf(row))
        .sort((a, b) => b.scan.uploadedAt.localeCompare(a.scan.uploadedAt));
    const before = (row: Kept) => projectOf(row).slice(projectOf(row).indexOf(row) + 1);
    const shown = (row: Kept): S['CodeScan'] => ({
      ...row.scan,
      mayDelete: mayDelete(row),
      earlier: before(row).length,
    });
    /** The files are not read: every review finds what the sample holds. */
    const add = (scan: Partial<S['CodeScan']>) => {
      uploads += 1;
      const row = sample();
      row.by = user.subject;
      row.scan = {
        ...row.scan,
        id: uuid(9001 + uploads),
        uploadedBy: user.displayName,
        uploadedAt: new Date(Date.UTC(2026, 11, 2, 12, 0, uploads)).toISOString(),
        ...scan,
      };
      rows.unshift(row);
      return json(shown(row), 201);
    };
    const hosts = hostsOf[site.ref.code] ?? [];

    if (request.method === 'POST' && id === 'from-repository') {
      const body = (await request.json()) as S['CodeFromRepository'];
      const host = hosts.find((candidate) => candidate.id === body.codeHostId);
      if (!host) return fail(404, 'unknown_code_host', 'Not found', 'This site has no such connection to GitHub or GitLab.');
      const wanted = body.repository.trim();
      const parts = host.kind === 'github' ? /^[\w.-]+\/[\w.-]+$/ : /^[\w.-]+(\/[\w.-]+){1,19}$/;
      if (!parts.test(wanted)) return invalidRepository(fail);
      if (!host.tokenSet && wanted.includes('private'))
        return fail(
          502,
          'code_host_refused',
          'The code host refused.',
          `${host.name} did not give this repository. Check its name and the branch, tag or commit. If it is private, a platform administrator has to add a token under Connections.`,
        );
      const last = wanted.split('/').at(-1) ?? wanted;
      return add({
        name: body.name?.trim() || last,
        fileName: `${last}.zip`,
        system: systemOf(body.systemId),
        source: 'repository',
        // The server keeps the exact commit it was given.
        repository: {
          url: `${host.baseUrl}/${wanted}`,
          kind: host.kind,
          ref: '89abcdef0123456789abcdef0123456789abcdef',
        },
      });
    }
    if (request.method === 'POST') {
      const form = await request.formData();
      const field = (name: string) => (form.get(name) as string | null)?.trim() || undefined;
      const address = field('repository');
      const repository = address ? repositoryAt(address, field('ref') ?? null, hosts) : null;
      if (repository === undefined) return invalidRepository(fail);
      return add({ name: field('name') ?? 'Uploaded code', system: systemOf(field('systemId')), repository });
    }
    if (!id) {
      const project = params.get('project');
      const wanted = params.get('systemId');
      const tied = rows.filter(({ scan }) => !wanted || scan.system?.id === wanted);
      const one = rows.find(({ scan }) => scan.id === project);
      if (project && !one) return fail(404, 'not_found', 'Not found');
      const items = one
        ? projectOf(one)
            .filter((row) => tied.includes(row))
            .map((row) => ({ ...shown(row), earlier: 0 }))
        : tied.filter((row) => projectOf(row).find((other) => tied.includes(other)) === row).map(shown);
      return json({ items, total: items.length, cut: false });
    }
    const row = rows.find(({ scan }) => scan.id === id);
    if (!row) return fail(404, 'not_found', 'Not found');
    if (request.method === 'DELETE') {
      if (!mayDelete(row))
        return fail(
          403,
          'forbidden',
          'Forbidden.',
          'Only the person who uploaded this review, or a platform administrator, can delete it.',
        );
      rows.splice(rows.indexOf(row), 1);
      return new Response(null, { status: 204 });
    }
    const previous = before(row)[0];
    if (child === 'findings') {
      const classes = params.getAll('classification');
      const group = params.get('group') as S['CodeGroup'] | null;
      const algorithm = params.get('algorithm');
      const [fn, path] = [params.get('function'), params.get('path')?.toLowerCase()];
      const found = row.findings.filter(
        (finding) =>
          (!group || GROUPS[group](finding)) &&
          (classes.length === 0 || classes.includes(finding.classification ?? '')) &&
          (!fn || finding.function === fn) &&
          (!path || finding.path.toLowerCase().includes(path)) &&
          (!algorithm || matchOf(algorithm, finding.algorithm, finding.keyBits) !== 'no'),
      );
      const added = previous ? onlyIn(row, previous) : [];
      const items = found.map((finding) => ({
        ...finding,
        link: linkTo(row.scan.repository, finding),
        isNew: added.includes(finding),
      }));
      return json({ ...page(items, params), total: found.length });
    }
    if (child === 'gone') {
      const gone = previous ? onlyIn(previous, row) : [];
      return json({
        items: gone
          .slice(0, 200)
          .map((finding) => ({
            path: finding.path,
            function: finding.function,
            algorithm: finding.algorithm,
            classification: finding.classification,
            weak: isWeak(finding),
          })),
        total: gone.length,
      } satisfies S['CodeGonePage']);
    }
    if (child === 'export') {
      if (!user.export)
        return fail(
          403,
          'forbidden',
          'Forbidden.',
          'Downloading a code review needs an account that may create and download reports.',
        );
      const format = params.get('format');
      const [type, ending, text] =
        format === 'csv'
          ? [
              'text/csv; charset=utf-8',
              'csv',
              `path,line\n${row.findings.map(({ path, line }) => `${path},${line}`).join('\n')}\n`,
            ]
          : format === 'sarif'
            ? [
                'application/sarif+json',
                'sarif',
                JSON.stringify(sarifOf(row.findings)),
              ]
            : [
                'application/vnd.cyclonedx+json',
                'cdx.json',
                JSON.stringify({
                  bomFormat: 'CycloneDX',
                  specVersion: params.get('specVersion') ?? '1.6',
                  components: [],
                }),
              ];
      return new Response(
        text,
        {
          headers: {
            'Content-Type': type,
            'Content-Disposition': `attachment; filename=cove-code-example.${ending}`,
          },
        },
      );
    }
    const groupsOf = (findings: Finding[]) => ({
      attention: findings.filter(GROUPS.attention).length,
      quantumSafe: findings.filter(GROUPS.quantumSafe).length,
      notAtRisk: findings.filter(GROUPS.notAtRisk).length,
    });
    return json({
      summary: shown(row),
      languages: row.none
        ? []
        : [
            { name: 'Java', files: 121 },
            { name: 'JavaScript and TypeScript', files: 48 },
            { name: 'Python', files: 22 },
            { name: 'Go', files: 14 },
            { name: 'Configuration', files: 9 },
          ],
      skipped: row.none
        ? [
            { name: 'tests', files: 12 },
            { name: 'otherTypes', files: 62 },
          ]
        : [
            { name: 'libraries', files: 1240 },
            { name: 'tests', files: 87 },
            { name: 'minified', files: 6 },
            { name: 'otherTypes', files: 53 },
          ],
      commentLines: row.none ? 0 : 3120,
      findingsKept: row.findings.length,
      algorithms: algorithmsOf(row.findings),
      ruleSetVersion: RULE_SET,
      registryVersion: '2026.12-g7',
      libraries: row.libraries,
      libraryListVersion: row.scan.libraryListVersion,
      previous: previous
        ? {
            id: previous.scan.id,
            uploadedAt: previous.scan.uploadedAt,
            uploadedBy: previous.scan.uploadedBy,
            counts: previous.scan.counts,
          }
        : null,
      change: previous
        ? {
            new: onlyIn(row, previous).length,
            gone: onlyIn(previous, row).length,
            newGroups: groupsOf(onlyIn(row, previous)),
            notQuantumSafe: row.scan.counts.classical - previous.scan.counts.classical,
            inexact: row.scan.cutReason !== null || previous.scan.cutReason !== null,
          }
        : null,
      earlier: before(row).length,
      groups: groupsOf(row.findings),
      byFunction: byFunctionOf(row.findings),
      history: [row, ...before(row)]
        .slice(0, 12)
        .reverse()
        .map(({ scan }) => pointOf(scan)),
    } satisfies S['CodeScanDetail']);
  };
}
