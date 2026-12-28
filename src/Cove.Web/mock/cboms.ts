// Dev and test only. Made-up cryptography lists (CBOMs) of the made-up payroll estate; every name and address here is
// fictional.
import type { components } from '../src/api/schema.d.ts';
import { can, eitherRole, rolesWith } from '../src/lib/access.ts';
import { CODE_SCAN_ID, EARLIER_FINDINGS, EARLIER_SCAN_ID, FINDINGS } from './code.ts';
import { NOW, PAYROLL, TIMEKEEPING, uuid } from './data.ts';
import type { G2Context } from './g2.ts';

type S = components['schemas'];
type Asset = S['CbomAsset'];
type Kind = S['CbomKind'];

/** The bill on Suppliers, and the one of the version before. */
export const BILL_ID = uuid(1301);
export const EARLIER_BILL_ID = uuid(1302);
export const WAREHOUSE_ID = uuid(151);

const KINDS: Kind[] = ['supplier', 'code', 'system'];
const NEEDS = { supplier: 'detail.read', code: 'code.read', system: 'detail.read' } as const;

/** The server's reason for each of these. */
const PROTOCOL = 'This names a protocol version. It does not say which algorithms are used.';

// One asset has one key in every list, so a use has one word in it, and a protocol version none. As `Cbom` of the server.
const USES: Record<string, string> = {
  keyEstablishment: 'keyExchange',
  handshakeAuthentication: 'signature',
  issuerSignature: 'signature',
  dataProtection: 'encryption',
};
const keyOf = (assetType: string, name: string, use: string | null) =>
  [assetType, name.toLowerCase().replace(/[^a-z0-9.]/g, ''), use ? (USES[use] ?? use) : ''].join(':');

const asset = (
  assetType: Asset['assetType'],
  name: string,
  use: string | null,
  classification: Asset['classification'],
  where: string,
  more: Partial<Asset> = {},
): Asset => ({
  key: keyOf(assetType, name, use),
  assetType,
  name,
  function: use,
  classification,
  weak: false,
  evidenceState: 'declared',
  origin: 'supplier',
  where,
  places: 1,
  firstSeen: null,
  lastSeen: null,
  unknownReason: null,
  source: null,
  ...more,
});

// --- a supplier's product, in two versions ----------------------------------------------------------

/** The component of the bill that provides them all. */
const COMPONENT = 'ExampleTLS 3.2';
const BOTH_VERSIONS = [
  asset('algorithm', 'RSA-2048', 'signature', 'classical', COMPONENT),
  asset('algorithm', 'X25519', 'keyEstablishment', 'classical', COMPONENT),
  asset('algorithm', 'AES-256-GCM', 'dataProtection', 'symmetric', COMPONENT),
  asset('algorithm', 'SHA-256', 'hash', 'hash', COMPONENT),
  asset('protocol', 'TLS 1.3', null, 'unknown', COMPONENT, {
    unknownReason: PROTOCOL,
  }),
];
const BILL = [
  ...BOTH_VERSIONS,
  asset('algorithm', 'ML-KEM-768', 'keyEstablishment', 'postQuantum', COMPONENT),
  asset('algorithm', 'X25519MLKEM768', 'keyEstablishment', 'hybrid', COMPONENT),
];
const EARLIER_BILL = [
  ...BOTH_VERSIONS,
  asset('algorithm', '3DES', 'dataProtection', 'symmetric', COMPONENT, { weak: true }),
  asset('protocol', 'TLS 1.2', null, 'unknown', COMPONENT, {
    unknownReason: PROTOCOL,
  }),
];

// --- a project, in two reviews ----------------------------------------------------------------------

/** Each asset comes from the findings of the review itself, so the two pages cannot disagree about a place or a count. */
const PROTOCOLS: Record<string, string> = { 'TLSv1.2': 'TLS 1.2', 'TLSv1.3': 'TLS 1.3', TLSv1_2: 'TLS 1.2', VersionTLS13: 'TLS 1.3' };
function assetsOf(findings: S['CodeFinding'][]): Asset[] {
  const assets = new Map<string, Asset>();
  for (const { path, line, function: use, algorithm, keyBits, classification, weakness, unknownReason } of findings) {
    const key = use === 'hardCodedKey';
    // As `CodeBom` of the server: a line that names several is one use of each, and the keys in one file are one asset.
    for (const written of key ? ['Key written in the code'] : (algorithm?.split(', ') ?? ['Algorithm not named'])) {
      const protocol = PROTOCOLS[written];
      const name = protocol ?? (keyBits ? `${written} (${keyBits} bits)` : written);
      const made = asset(
        key ? 'key' : protocol ? 'protocol' : 'algorithm',
        name,
        protocol ? null : use,
        key ? null : (classification ?? 'unknown'),
        `${path}:${line}`,
        { origin: 'code', weak: weakness !== null, unknownReason },
      );
      if (key) made.key = keyOf('key', path, use);
      const known = assets.get(made.key);
      if (known) known.places += 1;
      else assets.set(made.key, made);
    }
  }
  return [...assets.values()];
}
const REVIEW = assetsOf(FINDINGS);
const EARLIER_REVIEW = assetsOf(EARLIER_FINDINGS);

// --- what was seen on the systems -------------------------------------------------------------------

const seen = (
  first: string,
  last: string,
  ...[type, name, use, classification, where, more]: Parameters<typeof asset>
) =>
  asset(type, name, use, classification, where, {
    origin: 'observed',
    evidenceState: 'observed',
    firstSeen: first,
    lastSeen: last,
    ...more,
  });
const LAST = '2026-12-01T18:02:11Z';
const GATEWAY = 'payroll.example.test:443';
const TIME = 'timekeeping.example.test:443';

const SEEN: Record<string, Asset[]> = {
  [PAYROLL.id]: [
    seen('2026-08-14T06:00:00Z', LAST, 'algorithm', 'X25519', 'keyEstablishment', 'classical', GATEWAY, { places: 2 }),
    seen('2026-08-14T06:00:00Z', LAST, 'certificate', 'payroll.example.test', null, 'classical', GATEWAY),
    seen('2026-08-14T06:00:00Z', LAST, 'protocol', 'TLS 1.3', null, 'unknown', GATEWAY, {
      places: 2,
      unknownReason: PROTOCOL,
    }),
    seen('2026-11-20T06:00:00Z', LAST, 'algorithm', 'X25519MLKEM768', 'keyEstablishment', 'hybrid', GATEWAY),
    seen('2026-11-20T06:00:00Z', LAST, 'algorithm', 'X25519MLKEM768', 'keyEstablishment', 'hybrid', GATEWAY, {
      evidenceState: 'offered',
    }),
    seen('2026-08-14T06:00:00Z', LAST, 'algorithm', 'AES-256-GCM', 'dataProtection', 'symmetric', GATEWAY, { places: 2 }),
    // The gateway was changed on that day, so a window after it does not have this one.
    seen('2026-08-14T06:00:00Z', '2026-11-20T06:00:00Z', 'algorithm', 'RSA', 'keyEstablishment', 'classical', GATEWAY),
  ],
  [TIMEKEEPING.id]: [
    // The last connection to it that the sample holds, the one its finding is about.
    seen('2026-09-02T06:00:00Z', '2026-11-19T15:22:40Z', 'algorithm', 'X25519', 'keyEstablishment', 'classical', TIME),
    seen('2026-11-20T06:00:00Z', LAST, 'algorithm', 'X25519MLKEM768', 'keyEstablishment', 'hybrid', TIME, {
      evidenceState: 'offered',
    }),
    seen('2026-09-02T06:00:00Z', LAST, 'certificate', 'timekeeping.example.test', null, 'postQuantum', TIME),
    seen('2026-09-02T06:00:00Z', LAST, 'algorithm', 'AES-128-GCM', 'dataProtection', 'symmetric', TIME),
  ],
  // More than one answer holds, so that the cut can be seen.
  [WAREHOUSE_ID]: Array.from({ length: 2300 }, (_, index) => {
    const name = `scanner-${String(index + 1).padStart(4, '0')}.example.test`;
    return seen('2026-10-01T06:00:00Z', LAST, 'certificate', name, null, index < 1800 ? 'classical' : 'postQuantum', `${name}:443`);
  }),
};
const LIMIT = 2000;

// --- the lists --------------------------------------------------------------------------------------

type Kept = {
  kind: Kind;
  id: string;
  site: string;
  name: string;
  version: string | null;
  supplierName: string | null;
  system: { id: string; name: string } | null;
  asOf: string;
  assets: Asset[];
  /** The other versions of the same thing share it. */
  thing: string;
};
const payroll = { id: PAYROLL.id, name: PAYROLL.name };
const bill = { kind: 'supplier', site: 'west', name: 'Payroll Backend', supplierName: 'Example Software Ltd (fictional)', system: payroll, thing: 'backend' } as const;
const review = { kind: 'code', site: 'west', name: 'Payroll', supplierName: null, system: payroll, thing: 'payroll' } as const;
const KEPT: Kept[] = [
  { ...review, id: CODE_SCAN_ID, version: '0123456789abcdef0123456789abcdef01234567', asOf: '2026-12-02T09:12:00Z', assets: REVIEW },
  { ...bill, id: BILL_ID, version: '7.3.0', asOf: '2026-12-01T04:12:30Z', assets: BILL },
  { ...review, id: EARLIER_SCAN_ID, version: 'release-6', asOf: '2026-11-18T14:05:00Z', assets: EARLIER_REVIEW },
  { ...bill, id: EARLIER_BILL_ID, version: '7.2.0', asOf: '2026-08-30T10:00:00Z', assets: EARLIER_BILL },
];
const SYSTEMS = [
  { id: PAYROLL.id, site: 'west', name: PAYROLL.name },
  { id: TIMEKEEPING.id, site: 'west', name: TIMEKEEPING.name },
  { id: WAREHOUSE_ID, site: 'east', name: 'Warehouse' },
];

const isKeyInCode = ({ assetType, origin }: Asset) => assetType === 'key' && origin === 'code';

const RANK = (row: Asset) => {
  if (isKeyInCode(row)) return -1;
  if (row.classification === 'classical') return 0;
  if (row.weak) return 1;
  if (row.classification === 'unknown') return 2;
  return row.classification === 'hybrid' || row.classification === 'postQuantum' ? 3 : 4;
};

/** As the server: the same asset from two origins is two rows, and two assets. */
function countsOf(assets: Asset[]) {
  const count = (rank: number) => assets.filter((row) => RANK(row) === rank).length;
  return { assets: assets.length, notQuantumSafe: count(0), weak: count(1), keys: assets.filter(isKeyInCode).length, unknown: count(2), quantumSafe: count(3) };
}

export function createCboms() {
  /** Answers the CBOM routes. Undefined means the route belongs to someone else. */
  return ({ user, site, segments, params, window, json, fail }: G2Context): Response | undefined => {
    const [resource, first, id, child] = segments;
    if (resource !== 'cboms') return undefined;
    const kinds = KINDS.filter((kind) => can(user, NEEDS[kind]));
    const missing = () => fail(404, 'not_found', 'Not found');
    if (kinds.length === 0)
      return fail(403, 'forbidden', 'Forbidden.', `This needs the role ${eitherRole(rolesWith('code.read'))}.`);

    type Made = Kept & { leftOut: S['CbomOrigin'][]; window: S['CbomDetail']['window'] };
    const time = (value: string) => Date.parse(value);
    // An empty list would read as an answer.
    if (window.from && time(window.from) >= time(window.to ?? NOW))
      return fail(
        422,
        'invalid_window',
        'The request is invalid.',
        'from must be before the end of the window, and before asOf when no end is given.',
      );

    /** What COVE knew of a system at one moment, seen in the window. */
    function systemList({ id: of, name, site: code }: (typeof SYSTEMS)[number], asOf: string | null): Made {
      const until = time(asOf ?? NOW);
      // As the server: a window that goes on after the date ends there and keeps its length.
      const end = time(window.to ?? NOW);
      const back = Math.max(0, end - until);
      const from = window.from ? time(window.from) - back : -Infinity;
      const to = end - back;
      const own = (SEEN[of] ?? []).filter(
        ({ firstSeen, lastSeen }) =>
          time(firstSeen ?? '') <= until && time(firstSeen ?? '') < to && time(lastSeen ?? '') >= from,
      );
      const known = KEPT.filter(({ system, asOf: at }) => system?.id === of && time(at) <= until);
      const newest = (kind: Kind) => known.find((row) => row.kind === kind);
      const declared = (['code', 'supplier'] as const).flatMap((kind) => {
        const row = newest(kind);
        if (!row) return [];
        const source = { kind, id: row.id, name: [row.name, kind === 'supplier' && row.version].filter(Boolean).join(' ') };
        return [{ kind, row, assets: row.assets.map((item): Asset => ({ ...item, source })) }];
      });
      const readable = declared.filter(({ kind }) => can(user, NEEDS[kind]));
      const at = [...own.map(({ lastSeen }) => lastSeen ?? ''), ...readable.map(({ row }) => row.asOf)].sort().at(-1);
      const newestAt = at === undefined || time(at) > until ? new Date(until).toISOString() : at;
      return {
        kind: 'system',
        id: of,
        site: code,
        name,
        version: null,
        supplierName: null,
        system: { id: of, name },
        asOf: newestAt,
        thing: of,
        assets: [...own, ...readable.flatMap(({ assets }) => assets)],
        leftOut: declared.filter((row) => !readable.includes(row)).map(({ kind }) => kind),
        window: window.from ? { from: new Date(from).toISOString(), to: new Date(to).toISOString() } : null,
      };
    }

    function find(kind: string | null, wanted: string | null | undefined, asOf: string | null): Made | undefined {
      if (!kinds.includes(kind as Kind)) return undefined;
      if (kind === 'system') {
        const system = SYSTEMS.find((row) => row.id === wanted && row.site === site.ref.code);
        return system && systemList(system, asOf);
      }
      const kept = KEPT.find((row) => row.kind === kind && row.id === wanted && row.site === site.ref.code);
      return kept && { ...kept, leftOut: [], window: null };
    }

    const summary = (row: Made | Kept): S['Cbom'] => ({
      kind: row.kind,
      id: row.id,
      name: row.name,
      version: row.version,
      supplierName: row.supplierName,
      system: row.system,
      ...countsOf(row.assets),
      asOf: row.asOf,
      complete: true,
      mayExport: user.export ?? false,
      origins: (['observed', 'code', 'supplier', 'identity', 'stated'] as const).filter((origin) =>
        row.assets.some((item) => item.origin === origin),
      ),
    });
    const ofThing = (row: Kept) => KEPT.filter(({ kind, thing }) => kind === row.kind && thing === row.thing);

    if (!first) {
      const [kind, about, search] = [params.get('kind'), params.get('serviceId'), params.get('search')?.toLowerCase()];
      const items = [
        // Of a project only its newest review.
        ...KEPT.filter((row) => row.site === site.ref.code && (row.kind !== 'code' || ofThing(row)[0] === row)),
        ...SYSTEMS.filter((row) => row.site === site.ref.code)
          .map((row) => systemList(row, params.get('asOf')))
          .filter(({ assets }) => assets.length > 0),
      ]
        .filter(
          (row) =>
            kinds.includes(row.kind) &&
            (!kind || row.kind === kind) &&
            (!about || row.system?.id === about) &&
            (!search || row.name.toLowerCase().includes(search)),
        )
        .map(summary)
        .sort((a, b) => b.asOf.localeCompare(a.asOf));
      return json({ items, total: items.length, cut: false, kinds });
    }

    if (first === 'compare') {
      const [left, right] = ['left', 'right'].map((side) =>
        find(params.get(`${side}Kind`), params.get(`${side}Id`), params.get(`${side}AsOf`)),
      );
      if (!left || !right) return missing();
      const onlyIn = (one: Made, other: Made) =>
        one.assets.filter(({ key }) => !other.assets.some((item) => item.key === key)).sort((a, b) => RANK(a) - RANK(b));
      const [added, gone] = [onlyIn(right, left), onlyIn(left, right)];
      return json({
        left: summary(left),
        right: summary(right),
        leftWindow: left.window,
        rightWindow: right.window,
        added: added.slice(0, LIMIT),
        gone: gone.slice(0, LIMIT),
        same: right.assets.length - added.length,
        cut: Math.max(added.length, gone.length) > LIMIT,
        readDifferently: false,
      } satisfies S['CbomComparison']);
    }

    const found = find(first, id, params.get('asOf'));
    if (!found) return missing();
    if (child === 'export')
      return user.export
        ? new Response(JSON.stringify({ bomFormat: 'CycloneDX', specVersion: params.get('specVersion') ?? '1.6', components: [] }), {
            headers: {
              'Content-Type': 'application/vnd.cyclonedx+json',
              'Content-Disposition': 'attachment; filename=cove-cbom-example.cdx.json',
            },
          })
        : fail(403, 'forbidden', 'Forbidden.', 'Downloading a CBOM needs an account that may create and download reports.');
    if (child) return missing();
    return json({
      summary: summary(found),
      assets: [...found.assets].sort((a, b) => RANK(a) - RANK(b) || a.name.localeCompare(b.name)).slice(0, LIMIT),
      cut: found.assets.length > LIMIT,
      versions:
        found.kind === 'system'
          ? []
          : ofThing(found)
              .filter((row) => row.id !== found.id)
              .map((row) => ({ kind: row.kind, id: row.id, version: row.version, asOf: row.asOf })),
      leftOut: found.leftOut,
      window: found.window,
    } satisfies S['CbomDetail']);
  };
}
