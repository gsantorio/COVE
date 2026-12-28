import type { Schemas } from '../api/client';
import { formatCount, formatDayOf, plural } from './format';
import { isAuthority, isSeen } from './systems';

type Certificate = Schemas['Certificate'];

/** Days a certificate was issued for, when both ends of its life are known. */
export const issuedFor = (certificate: Certificate) =>
  certificate.notBefore && certificate.notAfter
    ? (Date.parse(certificate.notAfter) - Date.parse(certificate.notBefore)) / 86_400_000
    : undefined;

/** A source saw it presented after its end date: whatever renews it has stopped. */
const seenAfterEnd = (certificate: Certificate) =>
  certificate.notAfter != null &&
  certificate.uses.some(
    (use) =>
      isSeen(use) && use.observedAt != null && Date.parse(use.observedAt) > Date.parse(certificate.notAfter ?? ''),
  );

/**
 * Days it was issued for, when that is ten or fewer and it has not been seen in use past its end. Software renews
 * such a certificate, not a person, so "expires today" is its normal state and nothing to act on.
 */
export function renewsItself(certificate: Certificate | undefined): number | undefined {
  const days = certificate && issuedFor(certificate);
  return certificate && days !== undefined && days <= 10 && !seenAfterEnd(certificate)
    ? Math.max(1, Math.round(days))
    : undefined;
}

/** Certificates still on a server or still to be deployed. One that a newer certificate replaced is history. */
export const inUse = (certificates: readonly Certificate[]) =>
  certificates.filter((certificate) => !certificate.replaced);

/** Links to the row of one certificate, with what to renew there open. */
export const certificateHash = (id: string) => `#certificate-${id}`;

/**
 * Time left, in the order a person worries about it, then the ones nobody has to renew. Time that is fine is gray,
 * never teal: teal means quantum-safe, and a certificate with years left is usually not. The urgent stretch ends where
 * EXPIRY_WARNING_DAYS does (lib/systems.ts), so a chart and "To fix" never disagree about one certificate.
 */
export const TIME_LEFT = [
  { id: 'expired', name: 'Expired', urgent: true, has: (days: number) => days < 0 },
  { id: 'month', name: '30 days or less', urgent: true, has: (days: number) => days >= 0 && days <= 30 },
  { id: 'quarter', name: '31 to 90 days', urgent: false, has: (days: number) => days > 30 && days <= 90 },
  { id: 'year', name: '91 days to 1 year', urgent: false, has: (days: number) => days > 90 && days < 365 },
  { id: 'later', name: 'Over 1 year', urgent: false, has: (days: number) => days >= 365 },
  { id: 'renews', name: 'Renew themselves', urgent: false, has: () => false },
] as const;

export type TimeLeft = (typeof TIME_LEFT)[number]['id'];

export const timeLeftOf = (certificate: Certificate): TimeLeft | undefined =>
  certificate.daysToExpiry == null
    ? undefined
    : renewsItself(certificate) !== undefined
      ? 'renews'
      : TIME_LEFT.find((bucket) => bucket.has(certificate.daysToExpiry ?? 0))?.id;

/** Counts the certificates in use. Replaced ones belong to no stretch of time. */
export const countByTimeLeft = (certificates: readonly Certificate[]) =>
  TIME_LEFT.map((bucket) => ({
    ...bucket,
    count: inUse(certificates).filter((certificate) => timeLeftOf(certificate) === bucket.id).length,
  }));

/**
 * Servers' own certificates by who issued them, and those whose successor has to be shorter. None of it is a fault: a
 * certificate issued before a limit changed stays valid.
 */
export const BY_ISSUER = [
  { id: 'public', name: 'From a public authority', has: (row: Certificate) => row.issuer?.kind === 'public' },
  { id: 'own', name: 'Your own, or not public', has: (row: Certificate) => row.issuer?.kind === 'own' },
  { id: 'unknown', name: 'Not known if public', has: (row: Certificate) => (row.issuer?.kind ?? 'unknown') === 'unknown' },
  { id: 'shorter', name: 'Next one must be shorter', has: (row: Certificate) => row.renewalLimitDays != null },
] as const;

/** A program such as a browser stops trusting it, for an authority above it, before it would end by itself. */
export const stopsEarly = ({ chainDistrust: chain }: Certificate) => chain?.answer === 'affected' && chain.beforeEnd;

/** Certificates in use by whether a P-256 authority above them makes them fail before their end. Unknown is never counted as fine. */
export const BY_CHAIN = [
  { id: 'affected', name: 'Stop being trusted before they end', has: stopsEarly },
  {
    id: 'unknown',
    name: 'Could not judge',
    has: ({ chainDistrust: chain }: Certificate) => chain?.answer === 'unknown' && chain.beforeEnd,
  },
] as const;

/** "stops being trusted March 15, 2027", the badge of the list and of "To fix". */
export const distrustText = ({ date, days }: { date?: string | null; days?: number | null }) =>
  `${(days ?? 0) < 0 ? 'stopped' : 'stops'} being trusted ${formatDayOf(date)}`;

/** The count, on Home and on Certificates. */
export function earlyText(early: readonly Certificate[]) {
  const [some, one] = [plural(early.length, 'certificate'), early.length === 1];
  return early.length > 0 && early.every(({ chainDistrust }) => (chainDistrust?.days ?? 0) < 0)
    ? `${some} stopped being trusted before ${one ? 'its' : 'their'} end`
    : `${some} ${one ? 'stops' : 'stop'} being trusted before ${one ? 'it ends' : 'they end'}`;
}

export const NEW_CHAIN =
  'Get a new certificate from a chain without a P-256 authority. Renewing from the same authority does not help.';

/** An authority's certificate: servers sent it above their own, or another certificate names it. */
export const isIssuing = (certificate: Certificate) => isAuthority(certificate) || (certificate.issuer?.isAuthority ?? false);

export const countByIssuer = (certificates: readonly Certificate[]) => {
  const own = inUse(certificates).filter((certificate) => !isIssuing(certificate));
  return BY_ISSUER.map((group) => ({ ...group, count: own.filter(group.has).length }));
};

/** In a few words, for the list. What rests on a name only "appears". */
export function issuerText({ issuer }: Certificate): string {
  if (issuer?.kind === 'public') return issuer.certain ? 'Public' : 'Appears public';
  if (issuer?.kind === 'own') return issuer.certain ? 'Your own' : 'Appears not public';
  return 'Not known if public';
}

/**
 * The one thing to do about a certificate that is not quantum-safe. No source says what a certificate is for (its key usage), and the
 * rules for email certificates differ, so what is said of a public one is said of TLS server certificates. For those: Baseline Requirements 2.3.2,
 * section 6.1.5, allow RSA and the curves P-256, P-384 and P-521 and "no other algorithms", read on 2026-12-27:
 * https://cabforum.org/working-groups/server/baseline-requirements/requirements/. It says nothing of what is on sale.
 */
export function adviceOn(certificate: Certificate): string | undefined {
  if (isIssuing(certificate) || quantumState(certificate) !== 'classical') return undefined;
  if (certificate.issuer?.kind === 'public')
    return `A quantum-safe TLS server certificate has to wait: the public rules allow only RSA and elliptic-curve keys (read ${formatDayOf('2026-12-27')}). Keep key exchange quantum-safe, and automate renewal.`;
  if (certificate.issuer?.kind === 'own')
    return `${certificate.issuer.certain ? 'Your own authority' : 'If this authority is yours, it'} can issue ML-DSA certificates once its software supports them. Test that, and plan the new hierarchy.`;
  return 'Ask whoever issued it whether and when they can issue a quantum-safe one.';
}

/** What to call a certificate: its subject, else a name it was issued for, else where it was seen. */
export const nameOf = (
  subject: string | null | undefined,
  alternatives: readonly string[],
  addresses: readonly string[],
) => subject ?? alternatives[0] ?? (addresses[0] ? `Certificate on ${addresses[0]}` : 'Unnamed certificate');

/** Where the certificate is, as host:port: seen there, or declared by an export (`declaredOnly`). */
export const addressesOf = (certificate: Certificate) => [
  ...new Set(
    certificate.uses.flatMap((use) => (use.hostname && use.port != null ? [`${use.hostname}:${use.port}`] : [])),
  ),
];

/** The addresses that only an export puts it at. Nobody saw it in use there, so they never read as presented. */
export function declaredOnly(certificate: Certificate): ReadonlySet<string> {
  const seen = { ...certificate, uses: certificate.uses.filter(isSeen) };
  const at = new Set(addressesOf(seen));
  return new Set(addressesOf(certificate).filter((address) => !at.has(address)));
}

/** A list that reached its limit lost the certificates whose end is farthest from today, so a figure from it says what it counts. */
export const cutText = (listed: number) =>
  `Only the ${formatCount(listed)} closest to their end date are counted. More certificates are on record.`;

/** Quantum-safe needs both: its own key, and the signature its issuer put on it. Counts the certificates in use. */
export function certificateTally(held: readonly Certificate[]) {
  const certificates = inUse(held);
  const states = certificates.map(quantumState);
  const count = (state: ReturnType<typeof quantumState>) => states.filter((candidate) => candidate === state).length;
  return { total: certificates.length, safe: count('safe'), unknown: count('unknown') };
}

type Kind = Certificate['subjectKeyClassification'];

/** The class that counts, as on the server: a withdrawn draft or a broken scheme counts as not quantum-safe. */
export const verdictOf = (kind: Kind, weakness?: string | null): Kind =>
  weakness && isSafe(kind) ? 'classical' : kind;

const partsOf = (certificate: Certificate): [Kind, Kind] => [
  verdictOf(certificate.subjectKeyClassification, certificate.subjectKeyWeaknessReason),
  verdictOf(certificate.signatureClassification, certificate.signatureWeaknessReason),
];

export function quantumState(certificate: Certificate): 'safe' | 'classical' | 'unknown' {
  const parts = partsOf(certificate);
  if (parts.includes('classical')) return 'classical';
  return parts.every(isSafe) ? 'safe' : 'unknown';
}

/** What a key is called by the tools that report it, in words. Names that are not here are shown as they came. */
const KEY_NAMES: [RegExp, string][] = [
  [/^(id-)?(ec-?public-?key|ecc?|ecdsa)$/i, 'Elliptic curve'],
  [/^(id-)?rsa(-?encryption)?$/i, 'RSA'],
];

const isSafe = (part: Kind) => part === 'postQuantum' || part === 'hybrid';

/** "Elliptic curve, 256-bit" for `id-ecPublicKey 256`. A quantum-safe key keeps its standard name, which says its size. */
export function keyName({
  subjectKeyAlgorithm: name,
  subjectKeyBits: bits,
  subjectKeyClassification: kind,
}: Pick<Certificate, 'subjectKeyAlgorithm' | 'subjectKeyBits' | 'subjectKeyClassification'>): string {
  if (!name) return 'Unknown';
  if (isSafe(kind)) return name;
  const plain = KEY_NAMES.find(([reported]) => reported.test(name))?.[1] ?? name;
  return bits ? `${plain}, ${bits}-bit` : plain;
}

/** Which part is to blame, in words, when the certificate's own key and its issuer's signature differ. */
export function partsApart(certificate: Certificate): string | undefined {
  const [key, signature] = partsOf(certificate);
  const says = (part: Kind) => (isSafe(part) ? 'safe' : part === 'classical' ? 'unsafe' : 'unknown');
  const [own, issued] = [says(key), says(signature)];
  if (own === issued) return undefined;
  if (own === 'safe')
    return `Key is quantum-safe; the issuer’s signature is ${issued === 'unsafe' ? 'not' : 'not known'}`;
  if (issued === 'safe')
    return `The issuer’s signature is quantum-safe; the key is ${own === 'unsafe' ? 'not' : 'not known'}`;
  return own === 'unsafe'
    ? 'Key is not quantum-safe; the issuer’s signature is not known'
    : 'The issuer’s signature is not quantum-safe; the key is not known';
}

/** The certificates a year axis shows: in use, with an end date, and not of the kind that software renews. */
export function endings(held: readonly Certificate[]) {
  const certificates = inUse(held);
  const own = certificates.filter((certificate) => renewsItself(certificate) === undefined);
  return {
    drawn: own
      .flatMap((certificate) => (certificate.notAfter ? [{ certificate, end: certificate.notAfter }] : []))
      .sort((a, b) => Date.parse(a.end) - Date.parse(b.end)),
    renewing: certificates.length - own.length,
    undated: own.filter((certificate) => !certificate.notAfter).length,
  };
}

/** Still valid once the site's threat date has come. */
export const endsAfter = (end: string, threat: string) => Date.parse(end) > Date.parse(threat);

type Firing = Schemas['CertificateAlert']['firing'][number] & { alerts: string[] };

/** Days until it fails: its end, or the earlier day on which it stops being trusted. */
const dueIn = (hit: Schemas['CertificateAlert']['firing'][number]) => hit.daysToDistrust ?? hit.daysToExpiry;

/** Each firing certificate once, soonest to expire first, with the alerts that name it. */
export function firingOnce(alerts: readonly Schemas['CertificateAlert'][]): Firing[] {
  const byId = new Map<string, Firing>();
  for (const alert of alerts)
    for (const hit of alert.firing) {
      const known = byId.get(hit.certificateId);
      if (known) {
        known.alerts.push(alert.name);
        // An alert with more notice can fire for the day trust ends where the other fires for the end only.
        if (hit.stopsBeingTrustedOn)
          Object.assign(known, { stopsBeingTrustedOn: hit.stopsBeingTrustedOn, daysToDistrust: hit.daysToDistrust });
      } else byId.set(hit.certificateId, { ...hit, alerts: [alert.name] });
    }
  return [...byId.values()].sort((a, b) => dueIn(a) - dueIn(b));
}
