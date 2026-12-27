// Dev and test only. What each fictional server takes to become quantum-safe, shaped as the server answers it.
import type { components } from '../src/api/schema.d.ts';

type S = components['schemas'];
type Basis = S['TakesBasis'];

export const TAKES_READ_ON = '2026-12-27';

/**
 * What runs each server, in the one place: Systems and the software that an answer rests on both read it. The service desk
 * has no software on record, and the two servers of Payroll and Timekeeping are listed as Linux in the inventory.
 */
export const OPERATING_SYSTEMS: Record<string, string | undefined> = {
  'gw-payroll-01': 'Linux',
  'web-time-01': 'Linux',
  'web-hr-01': 'Linux (Ubuntu)',
  'web-int-01': 'Red Hat Enterprise Linux 9.4',
  'srv-arc-01': 'Windows Server 2012 R2 Standard',
};

const basis = (extra: Partial<Basis> & Pick<Basis, 'product' | 'found' | 'verdict' | 'sourceUrl'>): Basis => ({
  version: null,
  where: 'operatingSystem',
  source: 'West CMDB',
  canFrom: null,
  byDefaultFrom: null,
  signaturesFrom: null,
  note: null,
  readOn: TAKES_READ_ON,
  ...extra,
});

const TAKES: Record<string, S['WhatItTakes']> = {
  'web-hr-01': {
    verdict: 'settingOnly',
    step: "OpenSSL 3.5.4 supports quantum-safe key exchange. Look for a list of groups in openssl.cnf or in the server's own configuration, and add X25519MLKEM768 to it.",
    basis: [
      basis({
        product: 'OpenSSL',
        found: 'OpenSSL 3.5.4',
        version: '3.5.4',
        where: 'installed',
        verdict: 'settingOnly',
        canFrom: '3.5.0',
        byDefaultFrom: '3.5.0',
        signaturesFrom: '3.5.0',
        sourceUrl: 'https://github.com/openssl/openssl/blob/openssl-3.5/NEWS.md',
      }),
    ],
  },
  'web-int-01': {
    verdict: 'upgrade',
    step: 'Upgrade to Red Hat Enterprise Linux 9.7 or later. Then turn it on: run update-crypto-policies --set DEFAULT:PQ, then restart the server.',
    basis: [
      basis({
        product: 'Red Hat Enterprise Linux',
        found: OPERATING_SYSTEMS['web-int-01'] ?? '',
        version: '9.4',
        verdict: 'upgrade',
        canFrom: '9.7 or 10.1',
        byDefaultFrom: '10.1',
        sourceUrl: 'https://access.redhat.com/security/pqc/rhel',
      }),
    ],
  },
  'srv-arc-01': {
    verdict: 'replace',
    step: 'Support for Windows Server 2012 ended on October 10, 2023. Move to Windows Server 2025.',
    basis: [
      basis({
        product: 'Windows Server 2012',
        found: OPERATING_SYSTEMS['srv-arc-01'] ?? '',
        verdict: 'replace',
        sourceUrl: 'https://learn.microsoft.com/en-us/lifecycle/products/windows-server-2012-r2',
      }),
    ],
  },
  'srv-desk-01': {
    verdict: 'notKnown',
    step: 'No software on record says what this server runs. Import its installed software.',
    basis: [],
  },
};

/** Nothing before a test, and only the verdict for a role without details. */
export function takesFor(
  asset: string,
  status: S['EndpointCapability']['status'],
  detail: boolean,
): S['WhatItTakes'] | null {
  if (status === 'untested') return null;
  if (status === 'offered') return { verdict: 'quantumSafeNow', step: null, basis: [] };
  const takes = TAKES[asset] ?? { verdict: 'notKnown', step: null, basis: [] };
  return detail ? takes : { ...takes, step: null, basis: [] };
}
