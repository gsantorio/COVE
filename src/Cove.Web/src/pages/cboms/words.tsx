import type { ReactNode } from 'react';
import { Link } from 'react-router';
import type { Schemas } from '../../api/client';
import type { CbomKind, CbomSide } from '../../api/cboms';
import { Badge } from '../../components/ui';
import { formatCount, label, plural } from '../../lib/format';
import { useScopedLink } from '../../lib/scope';
import { ClassWord, dayText, FUNCTIONS } from '../code/words';

type S = Schemas;
type Asset = S['CbomAsset'];

export const WHAT = 'A CBOM is a cryptography list: the algorithms, certificates and protocols a thing uses.';

/** Where a list came from. */
export const SOURCES: Record<CbomKind, string> = {
  supplier: 'Sent by a supplier',
  code: 'From a code review',
  system: 'Made from what was seen',
};
export const isKind = (value: string | null | undefined): value is CbomKind => !!value && Object.hasOwn(SOURCES, value);

/** Where one asset of a system's list came from. */
export const ORIGINS: Record<S['CbomOrigin'], string> = {
  observed: 'Seen on its servers',
  code: 'Found in its code',
  supplier: 'Declared by a supplier',
  identity: 'Stated in a sign-in or domain file',
  stated: 'Stated by an owner or listed by a key service',
};
/** The same for one asset. An inventory can name a certificate on a server that nobody has seen in use. */
export const originOf = ({ origin, evidenceState }: Asset) =>
  origin === 'observed' && evidenceState === 'declared' ? 'Named by an inventory' : ORIGINS[origin];

/** What a list lacks for this reader, and why. */
export const LEFT_OUT: Record<S['CbomOrigin'], string> = {
  observed: 'What was seen on the servers is left out: your role does not include it.',
  code: 'Assets from code reviews are left out: your role does not include code reviews.',
  supplier: 'Assets that suppliers declared are left out: your role does not include suppliers.',
  identity: 'Sign-in and domain files are left out: your role does not include them.',
  stated: 'What owners stated is left out: your role does not include it.',
};

const ASSET_TYPES: Record<Asset['assetType'], string> = {
  algorithm: 'Algorithm',
  certificate: 'Certificate',
  protocol: 'Protocol',
  key: 'Key',
};
export const typeText = ({ assetType }: Asset) => ASSET_TYPES[assetType];

/** Connections and bills have words of their own for a use. One table says each use in one way: as a code review does. */
const USES: Record<string, string> = {
  ...FUNCTIONS,
  keyEstablishment: FUNCTIONS.keyExchange,
  handshakeAuthentication: FUNCTIONS.signature,
  issuerSignature: FUNCTIONS.signature,
  dataProtection: FUNCTIONS.encryption,
  identitySignature: FUNCTIONS.signature,
  identityEncryption: FUNCTIONS.encryption,
};
export const usedFor = ({ function: use }: Pick<Asset, 'function'>) => (use === null ? undefined : (USES[use] ?? label(use)));

// A full commit is known by its first characters.
export const versionText = (version: string | null) =>
  version && /^[0-9a-f]{40}$/.test(version) ? version.slice(0, 7) : version;
export const nameOf = ({ name, version }: Pick<S['Cbom'], 'name' | 'version'>) =>
  [name, versionText(version)].filter(Boolean).join(' ');

/** Under "Made from what was seen": what else is in the list, or that nothing was seen. */
export function alsoFrom(origins: readonly S['CbomOrigin'][]): string | undefined {
  const [code, supplier, identity] = [origins.includes('code'), origins.includes('supplier'), origins.includes('identity')];
  const all = [code && 'its code', supplier && 'its suppliers', identity && 'its sign-in and domain files'].filter(Boolean);
  const declared = all.length > 2 ? `${all.slice(0, -1).join(', ')} and ${all.at(-1)}` : all.join(' and ');
  const others = [
    declared && `what ${declared} ${supplier || identity ? 'declare' : 'declares'}`,
    origins.includes('stated') && 'what its owners state',
  ].filter(Boolean);
  if (others.length === 0) return undefined;
  const what = others.join(' and ');
  return origins.includes('observed') ? `And ${what}` : `Nothing seen in this time window, only ${what}`;
}

// --- verdicts ---------------------------------------------------------------------------------------

/** A key in the code is wrong whatever its algorithm. */
export const isKeyInCode = ({ assetType, origin }: Asset) => assetType === 'key' && origin === 'code';

export function Verdict({ asset }: { asset: Asset }) {
  const { classification, weak, unknownReason } = asset;
  return (
    <>
      {weak && classification !== 'classical' && !isKeyInCode(asset) ? (
        <Badge tone="warn">Weak today</Badge>
      ) : (
        <ClassWord value={classification} weak={weak} />
      )}
      {unknownReason && <div className="mt-1 max-w-[16rem] text-xs text-muted">{unknownReason}</div>}
    </>
  );
}

type Counts = Pick<S['Cbom'], 'assets' | 'notQuantumSafe' | 'weak' | 'keys' | 'unknown' | 'quantumSafe'>;
export type Part = { text: string; count: number; fill: string };

/** The assets by verdict, in the one order every bar of the console has. Each asset is in one of them. */
export function partsOf({ assets, notQuantumSafe, weak, keys, unknown, quantumSafe }: Counts): Part[] {
  return [
    { text: 'Quantum-safe', count: quantumSafe, fill: 'bg-teal' },
    { text: keys === 1 ? 'Key in the code' : 'Keys in the code', count: keys, fill: 'bg-bad' },
    { text: 'Not quantum-safe', count: notQuantumSafe, fill: 'bg-classic' },
    { text: 'Weak today', count: weak, fill: 'fill-weak' },
    { text: 'Not known', count: unknown, fill: 'fill-unknown' },
    { text: 'Not at risk', count: assets - notQuantumSafe - weak - keys - unknown - quantumSafe, fill: 'bg-track' },
  ].filter(({ count }) => count > 0);
}

/** The same for a part of a list, such as the rows of one origin. As the server counts: each row once, the first that fits. */
export function countRows(rows: readonly Asset[]): Counts {
  const count = (is: (row: Asset) => boolean) => rows.filter(is).length;
  const weak = (row: Asset) => row.weak && row.classification !== 'classical' && !isKeyInCode(row);
  return {
    assets: rows.length,
    notQuantumSafe: count((row) => row.classification === 'classical'),
    weak: count(weak),
    keys: count(isKeyInCode),
    unknown: count((row) => row.classification === 'unknown' && !weak(row)),
    quantumSafe: count((row) => (row.classification === 'hybrid' || row.classification === 'postQuantum') && !weak(row)),
  };
}

const NOUN = ['cryptographic asset', 'cryptographic assets'] as const;
export const assetsText = (count: number) => plural(count, ...NOUN);

/** The answer of one list, with what needs work first. */
export function headline({ assets, notQuantumSafe, keys, unknown, weak, quantumSafe }: Counts): string {
  if (assets === 0) return 'No cryptographic assets found';
  const of = (count: number, what: string) =>
    `${formatCount(count)} of ${assetsText(assets)} ${count === 1 ? 'is' : 'are'} ${what}`;
  const inCode = `${plural(keys, 'key is', 'keys are')} written in the code`;
  if (notQuantumSafe > 0) return `${keys > 0 ? `${inCode}, and ` : ''}${of(notQuantumSafe, 'not quantum-safe')}`;
  if (keys > 0) return inCode;
  if (weak > 0) return of(weak, 'weak today');
  if (unknown > 0) return of(unknown, 'not known');
  if (quantumSafe === assets) return assets === 1 ? 'The one cryptographic asset is quantum-safe' : `All ${assetsText(assets)} are quantum-safe`;
  return assets === 1 ? 'The one cryptographic asset is not at risk' : `None of ${assetsText(assets)} is at risk`;
}

/** The status of a row of the list: keys in the code, and the first other thing that needs work. The rest is on its page. */
export function MostUrgent({ of: { notQuantumSafe, keys, unknown, weak } }: { of: Counts }) {
  return (
    <>
      {keys > 0 && <Badge tone="bad">{plural(keys, 'key', 'keys')} in the code</Badge>}
      {notQuantumSafe > 0 ? (
        <Badge tone="warn">{formatCount(notQuantumSafe)} not quantum-safe</Badge>
      ) : weak > 0 ? (
        <Badge tone="warn">{formatCount(weak)} weak today</Badge>
      ) : (
        unknown > 0 && <Badge tone="unknown">{formatCount(unknown)} not known</Badge>
      )}
    </>
  );
}

// --- links and sides --------------------------------------------------------------------------------

export function SystemLink({ system, none = 'None known' }: { system: S['Cbom']['system']; none?: ReactNode }) {
  const scoped = useScopedLink();
  if (!system) return none;
  return (
    <Link className="link" to={scoped(`/services/${system.id}`)}>
      {system.name}
    </Link>
  );
}

/** The parameters of the comparison page. */
export const compareParams = (left: CbomSide, right: CbomSide): Record<string, string | undefined> => ({
  leftKind: left.kind,
  leftId: left.id,
  leftAsOf: left.asOf,
  rightKind: right.kind,
  rightId: right.id,
  rightAsOf: right.asOf,
});

export { dayText };
