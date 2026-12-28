import type { Schemas } from '../api/client';
import { formatDayOf, formatMoment, label } from './format';

type Event = Schemas['AuditEvent'];

export const AUDIT_KINDS: Record<Schemas['AuditKind'], string> = {
  evidence: 'Opened source records',
  exports: 'Reports and exports',
  sources: 'Connections and deliveries',
  decisions: 'Findings, policies and matching',
  planning: 'Plan',
  alerts: 'Certificate alerts',
  retention: 'Old records deleted',
};

/** Every action about accounts, sign-in and sites. The type fails to compile when the server has one that has no words. */
const ACCOUNT_SENTENCES: Record<Schemas['AccountAuditAction'], string> = {
  'setup.code_made': 'Made a setup code',
  'setup.completed': 'Set up COVE and made the root administrator',
  'session.signed_in': 'Signed in',
  'session.signed_out': 'Signed out',
  'session.failed': 'Failed to sign in',
  'session.refused': 'Was refused at sign-in',
  'session.demo_login': 'Signed in to a sample account',
  'session.all_ended': 'Ended every session of every account',
  'account.created': 'Added an account',
  'account.changed': 'Changed an account',
  'account.enabled': 'Switched an account on',
  'account.disabled': 'Switched an account off',
  'account.deleted': 'Deleted an account',
  'account.password_changed': 'Changed their password',
  'account.password_reset': 'Reset the password of an account',
  'account.wait_cleared': 'Ended the wait after failed sign-ins',
  'twoStep.switched_on': 'Switched two-step sign-in on',
  'twoStep.switched_off': 'Switched two-step sign-in off',
  'twoStep.reset': 'Reset the two-step sign-in of an account',
  'twoStep.recovery_code_used': 'Used a recovery code',
  'twoStep.recovery_codes_made': 'Made new recovery codes',
  'role.granted': 'Gave a role',
  'role.changed': 'Changed what comes with a role',
  'role.removed': 'Took a role away',
  'signInPolicy.changed': 'Changed the rules for passwords',
  'provider.created': 'Added a sign-in provider',
  'provider.changed': 'Changed a sign-in provider',
  'provider.removed': 'Removed a sign-in provider',
  'site.created': 'Created a site',
  'site.renamed': 'Renamed a site',
  'serverCertificate.requested': 'Made a certificate request for this server',
  'serverCertificate.request_discarded': 'Discarded a certificate request',
  'serverCertificate.stored': 'Put in a signed certificate for this server',
  'serverCertificate.brought': 'Brought a certificate and key for this server',
  'serverCertificate.assigned': 'Changed the certificate this server answers with',
  'serverCertificate.removed': 'Removed a certificate of this server and its key',
  'serverCertificate.reset': 'Went back to the installer’s certificate, from the server',
  'trustedAuthority.added': 'Trusted a certificate authority',
  'trustedAuthority.removed': 'Stopped trusting a certificate authority',
};

/** Actions whose sentence is not simply a verb and a noun. */
const SENTENCES: Record<string, string> = {
  ...ACCOUNT_SENTENCES,
  'evidence.read': 'Opened a source record',
  'workItem.transition': 'Moved a work item',
  'asset.merged': 'Merged two machine records',
  'asset.mergeReversed': 'Undid a merge of two machine records',
  'match.confirm': 'Confirmed which system a connection belongs to',
  'match.reject': 'Rejected a suggested match',
  'match.reverse': 'Took back a matching decision',
  'obligation.scopeProposed': 'Proposed what an obligation covers',
  'obligation.scopeDecided': 'Decided what an obligation covers',
  'responsibility.reassigned': 'Changed who is responsible',
  'priority.overridden': 'Changed the priority of a finding',
  'priority.overrideEnded': 'Ended a changed priority',
  'milestone.linked': 'Linked two milestones',
  'upgrade.consumerSet': 'Set which service needs an upgrade',
  'budget.lineAdded': 'Added a budget line',
  'budget.lineWithdrawn': 'Withdrew a budget line',
  'threatDate.set': 'Set the threat date',
  'supplier.followUpSet': 'Changed when to ask a supplier again',
  'threatDate.removed': 'Removed the threat date',
  'notices.raised': 'Raised planning notices',
  'connector.run_requested': 'Asked a connection to run',
  'import.commit_requested': 'Asked to publish a checked file',
  'import.accepted': 'Received a delivery',
  'import.requeued': 'Put an import back in the queue, from the server',
  'report.requeued': 'Put a report back in the queue, from the server',
  'import.published': 'Took a delivery into the figures',
  'notification.sent': "Sent an alert to the operator's address",
  'discovery.dismissed': 'Removed something that traffic had added',
  'diver.requested': 'Added a diver',
  'diver.enrolled': 'Connected a diver',
  'diver.install_reissued': 'Issued a new install command for a diver',
  'exception.expired': 'An exception ran out',
  'scopeExclusion.expired': 'A scope exclusion ran out',
  'policy.drafted': 'Wrote a draft policy version',
  'policy.retireRequested': 'Asked to retire the active policy version',
  'policy.kept': 'Kept the active policy version',
  'traffic.exported': 'Downloaded a list of connections',
  'where.exported': 'Downloaded where an algorithm, a library or an authority is used',
  'events.exported': 'Read findings and changes as JSON lines',
  'offline.accepted': 'Accepted an offline package',
  'offline.refused': 'Refused an offline package',
  'report.schedule_created': 'Created a report schedule',
  'report.schedule_deleted': 'Deleted a report schedule',
  'report.schedule_paused': 'Paused a report schedule',
  'report.schedule_resumed': 'Resumed a report schedule',
  'report.schedule_stopped': 'Stopped a report schedule',
  'assistant.configured': 'Set up or changed COVE AI',
  'assistant.removed': 'Removed COVE AI',
  'assistant.tested': 'Tested COVE AI',
  'assistant.asked': 'Asked COVE AI a question',
  'assistant.drafted': 'Asked COVE AI to draft a ticket',
  'codeScan.uploaded': 'Uploaded source code for a code review',
  'codeScan.fetch_refused': 'Tried to fetch a repository for a code review',
  'codeScan.deleted': 'Deleted a code review',
  'codeScan.exported': 'Downloaded a code review',
  'cbom.exported': 'Downloaded a cryptography list (CBOM)',
  'codeHost.created': 'Connected GitHub or GitLab',
  'codeHost.updated': 'Changed a connection to GitHub or GitLab',
  'codeHost.removed': 'Removed a connection to GitHub or GitLab',
  'codeHost.tested': 'Tested a connection to GitHub or GitLab',
  'codeUploadKey.created': 'Made a pipeline key',
  'codeUploadKey.revoked': 'Revoked a pipeline key',
  'retention.purged': 'Deleted old records',
};

const NOUNS: Record<string, string> = {
  workItem: 'a work item',
  exception: 'an exception',
  scopeExclusion: 'a scope exclusion',
  policy: 'a policy version',
  snapshot: 'a snapshot',
  obligation: 'an obligation',
  goal: 'a goal',
  milestone: 'a milestone',
  upgrade: 'an upgrade',
  connector: 'a connection',
  diver: 'a diver',
  import: 'a delivery',
  report: 'a report',
  bom: 'a bill of materials',
  plan: 'the plan',
  certificate_alert: 'a certificate alert',
};

const VERBS: Record<string, string> = {
  approve: 'approved',
  activate: 'activated',
  retire: 'retired',
  failed: 'could not finish',
  expired: 'closed on its end date',
};

/** What was done, in words. An action nobody has worded yet is shown readable, never dropped. */
export function actionText(action: string): string {
  const sentence = SENTENCES[action];
  if (sentence) return sentence;
  const [area = '', verb = ''] = action.split('.');
  return `${label(VERBS[verb] ?? verb)} ${NOUNS[area] ?? label(area).toLowerCase()}`;
}

/** Records the console calls by another name than the API does. */
const RECORDS: Record<string, string> = {
  role: 'Role',
  connector: 'Connection',
  evidence: 'Source record',
  import: 'Delivery',
  bom: 'Bill of materials',
  assistant: 'COVE AI',
  codeScan: 'Code review',
  cbom: 'CBOM',
  codeHost: 'GitHub or GitLab',
  codeUploadKey: 'Pipeline key',
  threatDate: 'Threat date',
  supplier: 'Supplier',
  session: '',
  provider: 'Sign-in provider',
  signInPolicy: '',
  serverCertificate: 'Server certificate',
  trustedAuthority: 'Certificate authority',
  twoStep: 'Account',
  setup: '',
};

/** What it was done to: the name people know it by, else what the event itself recorded, else its identifier. */
export function targetText({ resourceKind, resourceName, resourceId, details }: Event): string {
  const named = ['name', 'username', 'code', 'report', 'dataClass'].map(
    (key) => details.find(({ name }) => name === key)?.value,
  );
  return `${RECORDS[resourceKind] ?? label(resourceKind)} ${resourceName ?? named.find(Boolean) ?? resourceId ?? ''}`.trim();
}

const INSTANT = /^\d{4}-\d{2}-\d{2}T/;
const DAY = /^\d{4}-\d{2}-\d{2}$/;

/** Names the console uses in place of the API's. */
const DETAILS: Record<string, string> = { codeHost: 'Connection' };

/** Why a fetch from GitHub or GitLab came to nothing. Other codes are shown as they are. */
const PROBLEMS: Record<string, string> = {
  code_host_refused: 'GitHub or GitLab refused',
  code_host_unreachable: 'GitHub or GitLab did not answer',
  code_host_redirect_refused: 'sent on to an address that is not allowed',
  code_scan_busy: 'too many reviews at once',
  canceled: 'the person left',
};

export function detailText({ name, value }: Event['details'][number]): string {
  const words: Record<string, string> = { true: 'yes', false: 'no' };
  const text = name === 'problem' ? (PROBLEMS[value] ?? label(value).toLowerCase()) : (words[value] ?? value);
  return `${DETAILS[name] ?? label(name)}: ${INSTANT.test(value) ? formatMoment(value) : DAY.test(value) ? formatDayOf(value) : text}`;
}
