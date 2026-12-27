import type { Schemas } from '../api/client';
import { label } from '../lib/format';
import { Badge, type Tone } from './ui';

type S = Schemas;

/** What each code means. A code that is not listed is a tag: cancelled, retired, revoked. */
const TONES: Record<string, Tone> = {
  // Assessment results
  pass: 'good',
  fail: 'bad',
  insufficientEvidence: 'unknown',
  conflictingEvidence: 'warn',
  notApplicable: 'neutral',
  applicabilityPending: 'unknown',
  // Coverage and capability
  full: 'good',
  partial: 'info',
  stale: 'warn',
  unseen: 'unknown',
  offered: 'good',
  negative: 'warn',
  conflicting: 'warn',
  untested: 'unknown',
  // Lifecycle, policy and decisions
  open: 'neutral',
  assigned: 'info',
  inProgress: 'info',
  awaitingVerification: 'info',
  verifiedClosed: 'good',
  requested: 'info',
  approved: 'good',
  rejected: 'neutral',
  expired: 'warn',
  active: 'good',
  // Migration plan
  draft: 'neutral',
  pending: 'unknown',
  confirmed: 'good',
  planned: 'neutral',
  done: 'good',
  // Jobs and connectors
  queued: 'info',
  ok: 'good',
  running: 'info',
  previewed: 'info',
  succeeded: 'good',
  failing: 'bad',
  rejecting: 'bad',
  failed: 'bad',
  stopped: 'bad',
  neverRun: 'unknown',
};

export type StatusCode =
  | S['AssessmentResult']
  | S['FindingStatus']
  | S['SystemCoverage']['status']
  | S['EndpointCapability']['status']
  | S['Exception']['status']
  | S['PolicyVersion']['status']
  | S['MatchCandidate']['status']
  | S['ConnectorHealth']['status']
  | S['ImportRun']['status']
  | S['ReportJob']['status']
  | S['Obligation']['status']
  | S['ObligationScope']['status']
  | S['MilestoneStatus'];

/** One badge for every status vocabulary, so a code looks the same wherever it appears. */
export const StatusBadge = ({ value, tone }: { value: StatusCode; tone?: Tone }) => (
  <Badge tone={tone ?? TONES[value] ?? 'neutral'}>{value === 'ok' ? 'OK' : label(value)}</Badge>
);

/** A partial import lost rows, which is a warning. Partial coverage is not. */
export const ImportStatus = ({ value }: { value: S['ImportRun']['status'] }) => (
  <StatusBadge value={value} tone={value === 'partial' ? 'warn' : undefined} />
);

/** The demo policy is invented. That is a fact about its results, not a fault in them, so it is a plain tag. */
export const FictionalBadge = () => <Badge>Fictional policy</Badge>;

export const Overdue = () => <Badge tone="bad">Overdue</Badge>;
