import type { Schemas } from '../api/client';
import { renewsItself } from './certificates';
import { formatCount, plural } from './format';

type Endpoint = Schemas['EndpointCapability'];
type Certificate = Schemas['Certificate'];
type TrafficGroup = Schemas['TrafficGroup'];

export type SystemEndpoint = { endpoint: Endpoint; address: string; certificate: Certificate | undefined };
/** What a test says about key exchange, for one address or a whole system. */
export type State = 'safe' | 'unsafe' | 'untested';
export type SystemRow = {
  name: string;
  state: State;
  endpoints: SystemEndpoint[];
  safe: number;
  soonest: Certificate | undefined;
  /** What the machine runs, when a source stated it. From a scan it is what its SSH server says. */
  operatingSystem: string | undefined;
};

/** Certificates this close to expiry are worth saying out loud. */
export const EXPIRY_WARNING_DAYS = 30;

/** Without a host name the machine stands in for it. A role that may not see machines gets an empty name. */
export const addressOf = ({ hostname, assetName, port }: Endpoint) =>
  hostname || assetName ? `${hostname ?? assetName}:${port}` : `Port ${port}, no host name`;

/** What a server is listed under: its system, or else its machine, or what a role without machines may know it by. */
export const listedAs = ({ systemName, assetName, serviceName, hostname }: Endpoint) =>
  systemName ?? (assetName || serviceName || hostname || 'A server without a host name');

/** One that renews itself is not worth saying: its last day is every day. */
export const expiring = (certificate: Certificate | undefined) =>
  certificate?.daysToExpiry != null &&
  certificate.daysToExpiry <= EXPIRY_WARNING_DAYS &&
  renewsItself(certificate) === undefined;

export function expiryText(days: number): string {
  if (days < 0) return `expired ${formatCount(-days)} ${days === -1 ? 'day' : 'days'} ago`;
  if (days === 0) return 'expires today';
  return `expires in ${formatCount(days)} ${days === 1 ? 'day' : 'days'}`;
}

/** The kind of badge a close end gets, on every page: act now with 30 days or less, or once past, needs attention before. */
export const expiryTone = (days: number): 'bad' | 'warn' => (days <= EXPIRY_WARNING_DAYS ? 'bad' : 'warn');

/** The same words with a capital, for where they stand alone and not inside a sentence. */
export const standalone = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/** When a certificate ends, in words. One that renews itself says so, because its end is not a deadline for anyone. */
export function endText(certificate: Certificate): string {
  const days = certificate.daysToExpiry ?? 0;
  if (renewsItself(certificate) === undefined) return expiryText(days);
  return days < 0 ? 'ended after the last scan, renews itself' : `${expiryText(days)}, renews itself`;
}

/** An endpoint whose only tests are too old to count: it was tested, so it is not "never tested". */
export const staleSince = (endpoint: Endpoint) => (endpoint.status === 'untested' ? endpoint.lastTestedAt : undefined);

/** SSH is a remote login service, not a web one: it has no web certificate, and its key exchange has its own names. */
export const isSsh = (endpoint: Endpoint) => endpoint.protocol === 'SSH';

/** A server whose only quantum-safe method is a withdrawn draft has to be changed, so it does not count as ready. */
export const stateOf = (endpoint: Endpoint): State =>
  endpoint.status === 'untested'
    ? 'untested'
    : endpoint.status === 'offered' && endpoint.standard !== 'obsolete'
      ? 'safe'
      : 'unsafe';

/** What one test result means, in a few words. */
export function keyExchangeText(endpoint: Endpoint): string {
  if (staleSince(endpoint)) return 'Test out of date';
  if (endpoint.status === 'untested') return 'Not tested';
  if (endpoint.status === 'conflicting') return 'Scans disagree';
  if (endpoint.status === 'negative') return 'Not quantum-safe';
  if (endpoint.standard === 'obsolete') return 'Old draft only';
  return 'Quantum-safe';
}

/** The same where no heading says that this is about key exchange: the certificate is another matter. */
export const exchangeText = (endpoint: Endpoint) =>
  stateOf(endpoint) === 'safe' ? 'Quantum-safe key exchange' : keyExchangeText(endpoint);

const PROOF = { quantumSafe: 'Quantum-safe', notQuantumSafe: 'Not quantum-safe yet', unknown: 'Not known if quantum-safe' };

/** How a server proves who it is, in a few words. Undefined when nothing is known of it. */
export const proofText = ({ authentication }: Endpoint) => authentication && PROOF[authentication.state];

export function proofTally(endpoints: readonly Endpoint[]) {
  const ready = endpoints.filter((endpoint) => stateOf(endpoint) === 'safe' && !isSsh(endpoint));
  const count = (state: string) => ready.filter(({ authentication }) => authentication?.state === state).length;
  return { ready, safe: count('quantumSafe'), unsafe: count('notQuantumSafe') };
}

/**
 * The servers that keep recorded traffic secret, by how they prove who they are. SSH is left out: it has no certificate.
 * Undefined when there is none, or when nothing is known of any.
 */
export function proofLine(endpoints: readonly Endpoint[]): string | undefined {
  const { ready, safe, unsafe } = proofTally(endpoints);
  if (safe + unsafe === 0) return undefined;
  const servers = `${plural(ready.length, 'TLS server')} with quantum-safe key exchange`;
  const unknown = ready.length - safe - unsafe;
  const rest = unknown > 0 ? ` ${formatCount(unknown)} not known.` : '';
  if (unsafe === 0) return `${formatCount(safe)} of ${servers} also ${safe === 1 ? 'has' : 'have'} a quantum-safe certificate.${rest}`;
  return `${formatCount(unsafe)} of ${servers} still ${unsafe === 1 ? 'needs' : 'need'} a quantum-safe certificate.${rest}`;
}

/** The lists of an SSH server that the newest test read, beside its key exchange methods. */
export function sshLists(endpoint: Endpoint) {
  const read = isSsh(endpoint) ? endpoint.evidence[0] : undefined;
  return { hostKeys: read?.hostKeys ?? [], ciphers: read?.ciphers ?? [], macs: read?.macs ?? [] };
}

/**
 * How the test found the methods, as a sentence for the opened row. A TLS server accepted a test connection; an SSH
 * server only sent its list, because COVE hangs up before anything is agreed.
 */
export function methodText(endpoint: Endpoint): string | undefined {
  const methods = endpoint.offeredGroups.join(', ');
  if (!methods && stateOf(endpoint) !== 'safe') return undefined;
  const named = methods || 'quantum-safe key exchange';
  const kind = methods && endpoint.standard ? `: ${STANDARD[endpoint.standard]}` : '';
  return isSsh(endpoint)
    ? `Offers ${named}${kind}. The test only read the server’s list.`
    : `Accepted a test connection with ${named}${kind}.`;
}

/** Whether it accepts classical key exchange too, in a few words. Undefined where it accepts nothing quantum-safe. */
export function classicalText({ classical }: Endpoint): string | undefined {
  if (!classical) return undefined;
  if (classical.state === 'required') return 'Requires quantum-safe';
  if (classical.state === 'alsoClassical') return 'Still accepts classical';
  return classical.refused.length > 0 ? 'Refuses classical in TLS 1.3, TLS 1.2 not tested' : 'Classical not tested';
}

/** The same for all addresses of a system. Where they differ, how many still accept it. */
export function classicalSummary(endpoints: readonly Endpoint[]): string | undefined {
  const said = new Set(endpoints.map(classicalText));
  if (said.size === 1) return [...said][0];
  const also = endpoints.filter(({ classical }) => classical?.state === 'alsoClassical').length;
  return also > 0 ? `${formatCount(also)} of ${endpoints.length} still accept classical` : 'See each address';
}

/** The quantum-safe servers by whether they accept classical key exchange too. The three add up to `safe`. */
export function classicalTally(endpoints: readonly Endpoint[]) {
  const safe = endpoints.filter((endpoint) => stateOf(endpoint) === 'safe');
  const count = (state: string) => safe.filter(({ classical }) => classical?.state === state).length;
  const [also, required] = [count('alsoClassical'), count('required')];
  return { also, required, notKnown: safe.length - also - required };
}

/** "Of these, 2 still accept classical, 1 requires quantum-safe, 1 not known." Undefined where there is nothing to split. */
export function classicalLine(endpoints: readonly Endpoint[]): string | undefined {
  const { also, required, notKnown } = classicalTally(endpoints);
  const parts = [
    also > 0 && `${formatCount(also)} still ${also === 1 ? 'accepts' : 'accept'} classical`,
    required > 0 && `${formatCount(required)} ${required === 1 ? 'requires' : 'require'} quantum-safe`,
    notKnown > 0 && `${formatCount(notKnown)} not known`,
  ].filter(Boolean);
  return parts.length === 0 ? undefined : `Of the quantum-safe ones, ${parts.join(', ')}.`;
}

export const STANDARD: Record<NonNullable<Endpoint['standard']>, string> = {
  nist: 'ML-KEM, a NIST standard',
  other: 'not a NIST standard',
  obsolete: 'a withdrawn draft, so it does not count',
};

/** With half of the tests out of date a figure would read as a result. */
export const outdated = ({ total, stale }: { total: number; stale: number }) => stale > 0 && stale * 2 >= total;

/** Whether tests give a figure at all: there is a current one, and not half of them are out of date. */
export const isKnown = (counts: { total: number; untested: number; stale: number }) =>
  counts.total > counts.untested && !outdated(counts);

/** Why there is no figure: "2 of 4 tests are out of date", or "4 server addresses, none tested". */
export const notKnownText = ({ total, stale }: { total: number; stale: number }) =>
  outdated({ total, stale })
    ? `${formatCount(stale)} of ${plural(total, 'test')} ${stale === 1 ? 'is' : 'are'} out of date`
    : `${plural(total, 'server address', 'server addresses')}, none ${stale > 0 ? 'with a current test' : 'tested'}`;

/** Every figure about servers, counted once, so Home, All figures and Compare sites cannot disagree. */
export function tally(endpoints: readonly Endpoint[]) {
  const is = (state: State) => endpoints.filter((endpoint) => stateOf(endpoint) === state);
  const safe = is('safe');
  const untested = is('untested');
  const stale = untested.filter((endpoint) => staleSince(endpoint));
  const known = (of: readonly Endpoint[]) =>
    isKnown({
      total: of.length,
      untested: of.filter((endpoint) => stateOf(endpoint) === 'untested').length,
      stale: of.filter((endpoint) => staleSince(endpoint)).length,
    });
  const kind = (ssh: boolean) => {
    const own = safe.filter((endpoint) => isSsh(endpoint) === ssh);
    const nist = own.filter((endpoint) => endpoint.standard === 'nist').length;
    const other = own.filter((endpoint) => endpoint.standard === 'other').length;
    return {
      total: endpoints.filter((endpoint) => isSsh(endpoint) === ssh).length,
      known: known(endpoints.filter((endpoint) => isSsh(endpoint) === ssh)),
      safe: own.length,
      nist,
      other,
      unnamed: own.length - nist - other,
    };
  };
  return {
    total: endpoints.length,
    /** False when the shares below would read as a result and are none. */
    known: known(endpoints),
    safe: safe.length,
    unsafe: is('unsafe').length,
    untested: untested.length,
    stale: stale.length,
    never: untested.length - stale.length,
    obsolete: endpoints.filter((endpoint) => endpoint.status === 'offered' && endpoint.standard === 'obsolete').length,
    lastTest: stale
      .map((endpoint) => endpoint.lastTestedAt ?? '')
      .sort()
      .at(-1),
    rate: {
      numerator: safe.length,
      denominator: endpoints.length,
      rate: endpoints.length === 0 ? null : safe.length / endpoints.length,
    },
    tls: kind(false),
    ssh: kind(true),
  };
}

const WORST_FIRST: Record<State, number> = { unsafe: 0, untested: 1, safe: 2 };

/** The labels of notes that tell an owner why an address is in its state or what to do. The others are caveats. */
const NOTE_LABELS: Record<string, string> = {
  advice: 'What to do',
  weak: 'Weak today',
  'key exchange': 'Key exchange',
  preference: 'Preference',
};

/** More names than this make no short line. The rest are counted here and named in the reason. */
const NAMES_SAID = 3;

/** The weak methods an SSH server still offers: "cipher aes128-cbc". Undefined for a weakness of another kind. */
function weakMethods(note: string): { kind: string; names: string[] } | undefined {
  const offered = /^weak: the server still offers (.+?), which rest on SHA-1/.exec(note)?.[1];
  if (offered) return { kind: 'key exchange method', names: offered.split(', ') };
  const [, kind, list] = /^weak: (host key method|cipher|MAC) (.+)$/.exec(note) ?? [];
  // "cipher a, b. Why. Also c. Why.": each part starts with its names.
  if (!kind || !list) return undefined;
  return { kind, names: list.split('. Also ').flatMap((part) => part.split('. ')[0]?.split(', ') ?? []) };
}

/** Every weak SSH method in one line that says what to do. The reasons stay with the notes. */
export function weakSshLine(endpoint: Endpoint): string | undefined {
  const weak = (endpoint.evidence[0]?.notes ?? []).flatMap((note) => weakMethods(note) ?? []);
  if (weak.length === 0) return undefined;
  const lists = weak.map(({ kind, names }) => {
    const more = names.length - NAMES_SAID;
    const said = names.slice(0, NAMES_SAID).join(', ') + (more > 0 ? ` and ${formatCount(more)} more` : '');
    return `${kind}${names.length === 1 ? '' : 's'} ${said}`;
  });
  const one = weak.flatMap(({ names }) => names).length === 1;
  return `${standalone(lists.join('; '))}. Switch ${one ? 'it' : 'them'} off.`;
}

/**
 * What the newest test said beyond its result, for the person who has to fix the server. A note that explains a
 * negative ("speaks TLS 1.2 at most") is kept; the general caveats every result carries are left to the evidence.
 * `reason` marks what explains a verdict or a line of advice, and so can wait until someone asks.
 */
export function notesOf(endpoint: Endpoint): { label: string; text: string; reason: boolean }[] {
  const notes = endpoint.evidence[0]?.notes ?? [];
  return notes.flatMap((note) => {
    const at = note.indexOf(': ');
    const [key, text] = at < 0 ? ['', note] : [note.slice(0, at), note.slice(at + 2)];
    const sentence = text.charAt(0).toUpperCase() + text.slice(1) + (/[.!?]$/.test(text) ? '' : '.');
    if (NOTE_LABELS[key]) {
      const reason = key === 'weak' ? weakMethods(note) !== undefined : key !== 'advice';
      return [{ label: NOTE_LABELS[key], text: sentence, reason }];
    }
    return key === 'result' && /at most|could not offer|was not read/.test(text)
      ? [{ label: 'Why', text: sentence, reason: true }]
      : [];
  });
}

/** The places in a chain held by a certificate authority, not by the server itself. */
export const AUTHORITY_ROLES: ReadonlySet<string> = new Set(['intermediate', 'root']);

/** True when every place a certificate was seen is an authority's place in some server's chain. */
export const isAuthority = (certificate: Certificate) =>
  certificate.uses.length > 0 && certificate.uses.every((use) => AUTHORITY_ROLES.has(use.role));

/** Whether a source saw the certificate at this place. An export only says where it should be. */
export const isSeen = ({ evidenceState }: Certificate['uses'][number]) =>
  evidenceState === 'observed' || evidenceState === 'tested';

/** The certificate each address presented last, by "host:port" in small letters. The same rule as `CertificateSightings` on the server. */
export function presentedAt(certificates: readonly Certificate[]): Map<string, Certificate> {
  const presented = new Map<string, { certificate: Certificate; at: string }>();
  for (const certificate of certificates) {
    // What a newer certificate replaced is no longer what the endpoint presents.
    if (certificate.replaced) continue;
    for (const use of certificate.uses) {
      // A server also sends the authorities above its own certificate. Only its own one is the endpoint's.
      if (!use.hostname || use.port == null || AUTHORITY_ROLES.has(use.role)) continue;
      if (!isSeen(use)) continue;
      const address = `${use.hostname.toLowerCase()}:${use.port}`;
      const at = use.observedAt ?? '';
      if (at >= (presented.get(address)?.at ?? '')) presented.set(address, { certificate, at });
    }
  }
  return new Map([...presented].map(([address, { certificate }]) => [address, certificate]));
}

/**
 * Systems as a person thinks of them: each with its endpoints, and the certificate each endpoint presented.
 * A certificate belongs to an endpoint only where a source saw it presented there.
 */
export function systemRows(endpoints: readonly Endpoint[], certificates: readonly Certificate[]): SystemRow[] {
  const presented = presentedAt(certificates);
  const rows = new Map<string, SystemRow>();
  for (const endpoint of endpoints) {
    const name = listedAs(endpoint);
    const row: SystemRow = rows.get(name) ?? {
      name,
      state: 'safe',
      endpoints: [],
      safe: 0,
      soonest: undefined,
      operatingSystem: undefined,
    };
    row.operatingSystem ??= endpoint.operatingSystem ?? undefined;
    const address = addressOf(endpoint);
    const certificate = presented.get(address.toLowerCase());
    row.endpoints.push({ endpoint, address, certificate });
    const state = stateOf(endpoint);
    if (state === 'safe') row.safe += 1;
    if (WORST_FIRST[state] < WORST_FIRST[row.state]) row.state = state;
    if (
      certificate?.daysToExpiry != null &&
      (row.soonest?.daysToExpiry == null || certificate.daysToExpiry < row.soonest.daysToExpiry)
    )
      row.soonest = certificate;
    rows.set(name, row);
  }
  // Worst first: known to be unsafe, then not tested, then by the share that is quantum-safe, then by name.
  return [...rows.values()].sort(
    (a, b) =>
      WORST_FIRST[a.state] - WORST_FIRST[b.state] ||
      a.safe / a.endpoints.length - b.safe / b.endpoints.length ||
      a.name.localeCompare(b.name),
  );
}

/** The connections whose encryption counts: one whose method was not read is in the total, never among the safe. */
export const encryptedOf = (counts: Pick<TrafficGroup, 'quantumSafe' | 'notQuantumSafe' | 'unreadable'>) =>
  counts.quantumSafe + counts.notQuantumSafe + counts.unreadable;

/** What connections to each system came to. A system has a group per service, and all of them count. */
export function trafficBySystem(groups: readonly TrafficGroup[]): Map<string, TrafficGroup> {
  const used = new Map<string, TrafficGroup>();
  for (const group of groups) {
    if (!group.systemName) continue;
    const sum = used.get(group.systemName);
    used.set(
      group.systemName,
      sum
        ? {
            ...sum,
            connections: sum.connections + group.connections,
            quantumSafe: sum.quantumSafe + group.quantumSafe,
            notQuantumSafe: sum.notQuantumSafe + group.notQuantumSafe,
            unreadable: sum.unreadable + group.unreadable,
            notEncrypted: sum.notEncrypted + group.notEncrypted,
          }
        : group,
    );
  }
  return used;
}

/** The owner on record per system. The coverage figures carry it for every role that may open the console. */
export const ownersOf = (coverage: Schemas['Coverage'] | undefined) =>
  new Map((coverage?.systems ?? []).flatMap(({ name, owner }) => (owner ? [[name, owner.name] as const] : [])));

/** True when any of the texts holds what the reader typed, whatever the capitals. */
export const contains = (wanted: string, ...texts: readonly (string | null | undefined)[]) =>
  texts.some((text) => text?.toLowerCase().includes(wanted.trim().toLowerCase()));
