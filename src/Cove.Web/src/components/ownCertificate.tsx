import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { serverCertificateQuery } from '../api/queries';
import { useAccount } from '../lib/account';
import { formatDayOf, plural } from '../lib/format';
import { useScopedLink } from '../lib/scope';
import { Badge } from './ui';

export type Facts = Schemas['ServerCertificateFacts'];

/** From here on a certificate that ends is worth a word, on the server as well. */
export const SOON_DAYS = 30;

export const daysLeft = (days: number) =>
  days < 0 ? 'It has ended' : days < 1 ? 'Less than a day' : plural(days, 'day');

/** The day from which browsers refuse it: its own end, or that of an authority above it which ends first. */
export const lastDay = ({ endsFirst, notAfter }: Facts) => formatDayOf((endsFirst ?? { notAfter }).notAfter);

/** What to think of a certificate, for someone who opens COVE at this address. `use` is for the one in use now. */
export function verdict(of: Facts, address: string): { title: string; text: string; tone: 'neutral' | 'warn' | 'bad' } {
  const { judgment, issuer, names, notBefore, endsFirst, daysLeft: days } = of;
  // With an authority that ends first, the same certificate again does not help: its chain has to be a new one.
  const what = endsFirst ? `The authority “${endsFirst.subject}”` : 'This certificate';
  const next = endsFirst ? 'Get a new certificate with a new chain.' : 'Get the next one now.';
  switch (judgment) {
    case 'expired':
      return {
        title: `${what} ended on ${lastDay(of)}`,
        text: endsFirst ? `Browsers refuse the certificate with it. ${next}` : 'Browsers refuse it.',
        tone: 'bad',
      };
    case 'notYetValid':
      return {
        title: `This certificate starts on ${formatDayOf(notBefore)}`,
        text: 'Until then, browsers refuse it.',
        tone: 'bad',
      };
    case 'otherAddress':
      return {
        title: `This certificate is not for ${address}`,
        text: `That is the address you use now, so browsers warn. It is for ${names.join(', ')}.`,
        tone: 'warn',
      };
    case 'selfSigned':
      return {
        title: 'Browsers warn about this certificate',
        text: `It is self-signed: no certificate authority stands behind it.${days < SOON_DAYS ? ` It also ends in ${daysLeft(days).toLowerCase()}.` : ''}`,
        tone: 'warn',
      };
    case 'expiring':
      return {
        title: `${what} ends in ${daysLeft(days).toLowerCase()}`,
        text: `After that, browsers refuse the certificate. ${next}`,
        tone: 'warn',
      };
    default:
      return {
        title: 'This certificate is in order',
        text: `Browsers that trust ${issuer} open COVE without a warning.`,
        tone: 'neutral',
      };
  }
}

/** One line for those who can do something about it, and for nobody else. */
export function OwnCertificateNotice() {
  const administrator = !!useAccount()?.instanceAdministrator;
  const scoped = useScopedLink();
  const { data } = useQuery({ ...serverCertificateQuery, enabled: administrator });
  const used = data?.inUse;
  if (!administrator || !used || !(used.selfSigned || used.daysLeft < SOON_DAYS)) return null;
  const pressing = used.daysLeft < SOON_DAYS;
  const what = used.endsFirst ? 'An authority above COVE’s own certificate' : 'COVE’s own certificate';
  return (
    <p className="no-print flex flex-wrap items-baseline gap-x-2 gap-y-1 text-sm text-muted">
      <Badge tone={pressing ? 'warn' : 'neutral'}>{pressing ? 'Needs attention' : 'To do'}</Badge>
      <span>
        {used.daysLeft < 0
          ? `${what} has ended.`
          : pressing
            ? `${what} ends in ${daysLeft(used.daysLeft).toLowerCase()}.`
            : 'COVE’s own certificate is self-signed, so browsers warn.'}{' '}
        <Link to={scoped('/server-certificate')}>Server certificate</Link>
      </span>
    </p>
  );
}
