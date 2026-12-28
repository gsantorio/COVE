import { getAppearance } from './appearance.ts';

export const NONE = '—';

/** A time in the reader's own zone, with the zone named: "2026-12-02 11:00:00 GMT+1". */
const LOCAL = new Intl.DateTimeFormat('en-US', {
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  hour: '2-digit',
  minute: '2-digit',
  second: '2-digit',
  hourCycle: 'h23',
  timeZoneName: 'short',
});

function local(value: string) {
  const parts = LOCAL.formatToParts(new Date(value));
  const part = (type: string) => parts.find((item) => item.type === type)?.value ?? '';
  return {
    date: `${part('year')}-${part('month')}-${part('day')}`,
    time: `${part('hour')}:${part('minute')}:${part('second')}`,
    zone: part('timeZoneName'),
  };
}

const UTC = /^(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2})(:\d{2})?(\.\d+)?(?:Z|\+00:00)$/;

/**
 * Formats an instant: in UTC, or in the reader's own zone when they chose that under Appearance. The zone is always
 * written. Works on the text so sub-millisecond source precision survives.
 */
export function formatUtc(value: string | null | undefined, precision: 'second' | 'source' = 'second'): string {
  if (!value) return NONE;
  let match = UTC.exec(value);
  if (!match) {
    const parsed = new Date(value);
    if (Number.isNaN(parsed.getTime())) return value;
    match = UTC.exec(parsed.toISOString());
    if (!match) return value;
  }
  const [, date, minute, second = ':00', fraction = ''] = match;
  if (getAppearance().time === 'local') {
    const at = local(value);
    return `${at.date} ${at.time}${precision === 'source' ? fraction : ''} ${at.zone}`;
  }
  return `${date} ${minute}${second}${precision === 'source' ? fraction : ''} UTC`;
}

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/**
 * An instant in a table: "Dec 24 22:15:41", with the year only when it is not this one. The zone is not written, so
 * the column takes its heading from `whenHeading`. In a sentence it is written by `formatMoment`.
 */
export function formatWhen(value: string | null | undefined): string {
  const full = formatUtc(value);
  const match = /^(\d{4})-(\d{2})-(\d{2}) (\S+) /.exec(full);
  if (!match) return full;
  const [, year, month, day, time] = match;
  const inYear = formatUtc(new Date().toISOString()).startsWith(`${year}-`) ? '' : `, ${year}`;
  return `${MONTHS[Number(month) - 1]} ${Number(day)}${inYear} ${time}`;
}

/** An instant in a sentence or beside a label: "Dec 1, 14:41 UTC", or "Jan 5, 2027, 14:41 UTC". */
export function formatMoment(value: string | null | undefined): string {
  const [, minute, zone] = /^\S+ (\d{2}:\d{2}):\S+ (.+)$/.exec(formatUtc(value)) ?? [];
  return minute ? `${formatDayOf(value)}, ${minute} ${zone}` : formatUtc(value);
}

/**
 * The first or last moment of a period: "Jul 1", with the time only when it is not midnight. A period is mostly set by
 * day, and its midnight tells nobody anything.
 */
export const formatDay = (value: string | null | undefined): string => formatWhen(value).replace(/ 00:00:00$/, '');

/** A period whose end is left out: "Dec 1" for one whole day, otherwise "Dec 1 to Dec 8". */
export function formatPeriod(from: string | null, to: string | null): string {
  const [start, end] = [formatDay(from), formatDay(to)];
  const oneDay = from && to && Date.parse(to) - Date.parse(from) === 86_400_000 && !start.includes(':');
  return oneDay ? start : `${start} to ${end}`;
}

/** The clock that instants are shown in. */
export const clockName = () => (getAppearance().time === 'local' ? 'local time' : 'UTC');

/** The heading of a column of instants. It names the clock, once for the whole column: "When (UTC)". */
export const whenHeading = (text = 'When') => `${text} (${clockName()})`;

/** A calendar date carries no time zone and is shown as given. The day of an instant follows the reader's choice. */
export function formatDate(value: string | null | undefined): string {
  if (!value) return NONE;
  if (getAppearance().time === 'local' && value.includes('T') && !Number.isNaN(Date.parse(value)))
    return local(value).date;
  return value.slice(0, 10);
}

/**
 * A date the way people say it: "Dec 1", with the year only when it is not this one ("Jan 1, 2027"). A calendar date is
 * taken as given and never moves with the reader's clock, unlike an instant.
 */
export function formatDayOf(value: string | null | undefined): string {
  const [, year, month, day] = /^(\d{4})-(\d{2})-(\d{2})$/.exec(formatDate(value)) ?? [];
  if (!year) return formatDate(value);
  const inYear = formatDate(new Date().toISOString()).startsWith(`${year}-`) ? '' : `, ${year}`;
  return `${MONTHS[Number(month) - 1]} ${Number(day)}${inYear}`;
}

/** A calendar month, written "2027-02" on the wire: "Feb 2027". */
export const formatMonth = (month: string): string =>
  /^\d{4}-\d{2}$/.test(month) ? `${MONTHS[Number(month.slice(5)) - 1]} ${month.slice(0, 4)}` : month;

export function formatAge(from: string | null | undefined, asOf: string): string {
  if (!from) return 'No evidence';
  const minutes = Math.floor((Date.parse(asOf) - Date.parse(from)) / 60_000);
  if (Number.isNaN(minutes)) return NONE;
  if (minutes < 0) return 'After the cutoff';
  if (minutes < 60) return `${minutes} min old`;
  const hours = Math.floor(minutes / 60);
  if (hours < 48) return `${hours} h old`;
  return `${Math.floor(hours / 24)} days old`;
}

/** A count with thousands separators. */
export const formatCount = (count: number) => count.toLocaleString('en-US');

export const plural = (count: number, one: string, many = `${one}s`) =>
  `${formatCount(count)} ${count === 1 ? one : many}`;

/**
 * A share, count first: "13 of 15" for fewer than 100 things, a whole percent from 100, where one thing no longer
 * moves the figure by a point. A percent never reads 100% while one is missing, nor 0% while one is there. Nothing to
 * count is N/A.
 */
export function formatShare(count: number, total: number): string {
  if (total <= 0) return 'N/A';
  if (total < 100) return `${formatCount(count)} of ${formatCount(total)}`;
  const percent = Math.round((count / total) * 100);
  if (percent >= 100 && count < total) return '>99%';
  if (percent <= 0 && count > 0) return '<1%';
  return `${percent}%`;
}

/** The same, with the counts beside a percent: "13 of 15", or "38% (789 of 2,083)". */
export function formatShareInFull(count: number, total: number): string {
  const share = formatShare(count, total);
  return total < 100 ? share : `${share} (${formatCount(count)} of ${formatCount(total)})`;
}

const LABELS: Record<string, string> = {
  // The same words as the Traffic table, with the kind behind them.
  classical: 'Not quantum-safe (classical)',
  hybrid: 'Quantum-safe (hybrid)',
  postQuantum: 'Quantum-safe (post-quantum)',
  symmetric: 'Symmetric',
  hash: 'Hash',
  unknown: 'Unknown',
  endpointConfirmed: 'Confirmed by the computer or server',
  unconfirmed: 'Unconfirmed',
  failed: 'Failed',
  verified: 'Verified',
  notVerified: 'Not verified',
  matched: 'Matched',
  unresolved: 'No match',
  ambiguous: 'Several possible matches',
  keyEstablishment: 'Key exchange',
  handshakeAuthentication: 'Handshake authentication',
  certificateSubjectKey: 'Certificate subject key',
  issuerSignature: 'Issuer signature',
  identitySignature: 'Sign-in or domain signature',
  identityEncryption: 'Token encryption',
  dataProtection: 'Data protection',
  protocolVersion: 'TLS version',
  sshHostKeys: 'SSH host keys',
  sshCiphers: 'SSH ciphers',
  sshMacs: 'SSH MACs',
  endpointReport: 'Reported by the computer or server',
  controlledTest: 'Controlled test',
  truncated: 'Truncated',
  metadataUnavailable: 'Metadata unavailable',
  partialNegotiation: 'Partial negotiation',
  captureLoss: 'Capture loss',
  resumedSession: 'Resumed session',
  encryptedAuthentication: 'Authentication encrypted',
  processBestEffort: 'Process is best effort',
  executiveViewer: 'Executive viewer',
  helpDesk: 'Help desk',
  serviceOwner: 'Service owner',
  dataSteward: 'Data steward',
  integrationOperator: 'Integration operator',
  platformAdministrator: 'Platform administrator',
  locatorOnly: 'Locator only',
  neverRun: 'Never run',
  inProgress: 'In progress',
  awaitingVerification: 'Awaiting verification',
  verifiedClosed: 'Verified and closed',
  insufficientEvidence: 'Insufficient evidence',
  conflictingEvidence: 'Conflicting evidence',
  notApplicable: 'Not applicable',
  applicabilityPending: 'Applicability pending',
  negative: 'Not offered',
  untested: 'Not tested',
  configurationChange: 'Configuration change',
  riskReview: 'Risk review',
  highValue: 'High-value system',
  longLivedSensitivity: 'Long-lived sensitive data',
  identityDependency: 'Identity dependency',
  affectedServices: 'Affected services',
  deadlineSlack: 'Time to the deadline',
  changeLeadTime: 'Change lead time',
  lateEvidence: 'Late evidence',
  clientAsset: 'Client machine',
  asset: 'Machine',
  endpoint: 'Server address',
  sameAsset: 'Same machine?',
  sameSystem: 'Same system?',
  noResponse: 'No response',
  notSupported: 'Not supported',
  plannedUpgrade: 'Planned upgrade',
  pqcOffered: 'Quantum-safe offered',
  pqcNotOffered: 'Quantum-safe not offered',
  serverLeaf: 'Server certificate',
  intermediate: 'Issuing authority in the chain',
  root: 'Root authority in the chain',
  bom: 'Bill of materials',
  tls: 'TLS',
  serviceClosure: 'Service closure',
  labour: 'Labor',
  cancelled: 'Canceled',
  softwareInstall: 'Installed software',
  buildDependency: 'Build dependency',
  storageProtection: 'Storage protection',
  signingTrust: 'Signing trust',
  dataLifetime: 'Data lifetime',
  changePath: 'Change path',
  productLifecycle: 'Product lifecycle',
  supplierResponse: 'Supplier response',
  segmentResponsibility: 'Path step responsibility',
  moduleValidation: 'Module validation',
  pilotResult: 'Pilot result',
  trainingRequirement: 'Training requirement',
  trainingAttendance: 'Training attendance',
  roleAssignment: 'Role assignment',
  vpnTunnel: 'VPN tunnel',
  cryptographicKey: 'Key in a key service',
  serviceSegment: 'Path step',
  organization: 'Organization',
  sensitivityEndDate: 'Sensitivity end date',
  hsmReference: 'HSM reference',
  hsmModel: 'HSM model',
  latencyMsP50: 'Median latency, ms',
  latencyMsP95: '95th percentile latency, ms',
  baselineLatencyMsP50: 'Baseline median latency, ms',
};

/** Display text for a vocabulary code. Unlisted codes are shown readable, never dropped. */
export function label(code: string): string {
  const known = LABELS[code];
  if (known) return known;
  const spaced = code
    .replace(/([a-z])([A-Z])/g, '$1 $2')
    .replace(/_/g, ' ')
    .toLowerCase();
  return spaced.charAt(0).toUpperCase() + spaced.slice(1);
}

/** An amount with its currency. Amounts in different currencies are never added, so the code is always shown. */
export const formatMoney = (amount: number, currency: string): string =>
  `${amount.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 })} ${currency}`;

export function releaseLabel(key: string): string {
  if (key === 'notShown') return 'Not shown to your role';
  return key === 'unknown' ? 'Unknown release' : key.replace('|', ' ');
}
