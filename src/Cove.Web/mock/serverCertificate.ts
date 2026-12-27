// Dev and test only. COVE's own certificate and the authorities it trusts. Every name, key and fingerprint is made up.
import type { components } from '../src/api/schema.d.ts';
import { NOW as SAMPLE_NOW, uuid } from './data.ts';

type S = components['schemas'];
type Facts = S['ServerCertificateFacts'];

/** The state to start in: the installer's own certificate, one of the organization's authority, and what can be wrong with either. */
export type OwnCertificate =
  | 'selfSigned'
  | 'fine'
  | 'expiring'
  | 'expired'
  | 'otherAddress'
  | 'unusable'
  | 'waiting'
  | 'ready'
  | 'noHttps'
  | 'authorityEnds';

const ADDRESS = 'cove.example.test';
const DAY = 86_400_000;
const NOW = Date.parse(SAMPLE_NOW);
const at = (days: number) => new Date(NOW + days * DAY).toISOString().replace('.000Z', 'Z');
const print = (n: number) => `${n.toString(16).padStart(2, '0')}5e0c4a`.repeat(8).slice(0, 64);
const pem = (kind: string, n: number) =>
  `-----BEGIN ${kind}-----\n${`Made+up/${n}`.padEnd(64, 'A')}\n${'B'.repeat(64)}\n-----END ${kind}-----\n`;

const ISSUING = {
  subject: 'Example Issuing CA',
  issuer: 'Example Root CA',
  notAfter: at(1400),
  fingerprint: print(90),
};

const facts = (n: number, days: number, own: Partial<Facts> = {}): Facts => ({
  names: [ADDRESS, '10.20.0.8'],
  subject: ADDRESS,
  issuer: 'Example Issuing CA',
  notBefore: at(days - 397),
  notAfter: at(days),
  daysLeft: days,
  keyType: 'ECDSA P-256',
  fingerprint: print(n),
  selfSigned: false,
  judgment: days < 0 ? 'expired' : days < 30 ? 'expiring' : 'fine',
  chain: [ISSUING],
  endsFirst: null,
  ...own,
});

const INSTALLER = facts(1, 800, {
  names: [ADDRESS, 'localhost'],
  issuer: ADDRESS,
  notBefore: at(-25),
  selfSigned: true,
  judgment: 'selfSigned',
  chain: [],
});

type Tools = {
  json: (body: unknown, status?: number) => Response;
  fail: (status: number, code: string, title: string, detail?: string) => Response;
};

export function createServerCertificate(start: OwnCertificate, { json, fail }: Tools) {
  let next = 8600;
  const https = start !== 'noHttps';
  const stored: Omit<S['StoredServerCertificate'], 'inUse'>[] = [];
  let requests: S['ServerCertificateRequest'][] = [];
  let used: string | null = null;
  let before: string | null | undefined;
  const keep = (certificate: Facts, brought = false) => {
    const one = {
      id: uuid((next += 1)),
      certificate,
      brought,
      keyShared: false,
      storedAt: at(0),
      storedBy: 'Rowan Root',
    };
    stored.unshift(one);
    return one;
  };
  if (start === 'fine' || start === 'unusable') used = keep(facts(2, 299)).id;
  if (start === 'expiring') used = keep(facts(3, 12)).id;
  // The certificate itself has 299 days, and the authority above it ends first.
  if (start === 'authorityEnds') {
    const ends = { ...ISSUING, notAfter: at(10) };
    used = keep(facts(6, 299, { daysLeft: 10, judgment: 'expiring', chain: [ends], endsFirst: ends })).id;
  }
  if (start === 'expired') used = keep(facts(4, -3)).id;
  if (start === 'otherAddress')
    used = keep(
      facts(5, 299, { names: ['old.example.test'], subject: 'old.example.test', judgment: 'otherAddress' }),
    ).id;
  if (used) before = null;
  // Put in, and COVE does not answer with it yet. Beside it one that has ended.
  if (start === 'ready') {
    keep(facts(4, -3));
    keep(facts(2, 299));
  }
  if (start === 'waiting' || start === 'fine')
    requests.push({
      id: uuid(8599),
      names: [ADDRESS, '10.20.0.8'],
      keyType: 'ECDSA P-256',
      requestPem: pem('CERTIFICATE REQUEST', 1),
      createdAt: at(-1),
      createdBy: 'Rowan Root',
    });

  const authority = (n: number, subject: string, days: number, own: Partial<S['TrustedAuthority']> = {}) => ({
    id: uuid((next += 1)),
    subject,
    issuer: subject,
    notBefore: at(days - 3650),
    notAfter: at(days),
    daysLeft: days,
    keyType: 'RSA 4096',
    fingerprint: print(n),
    missingIssuer: null,
    addedAt: at(-20),
    addedBy: 'Rowan Root',
    ...own,
  });
  let trusted: S['TrustedAuthority'][] =
    start === 'selfSigned' || start === 'waiting'
      ? []
      : [
          authority(90, 'Example Issuing CA', 21, { issuer: 'Example Root CA' }),
          authority(91, 'Example Root CA', 2900),
          authority(92, 'Partner Issuing CA', 600, { issuer: 'Partner Root CA', missingIssuer: 'Partner Root CA' }),
        ];

  const shown = (one: (typeof stored)[number]): S['StoredServerCertificate'] => ({
    ...one,
    inUse: https && start !== 'unusable' && one.id === used,
  });
  const find = (id: string | null) => stored.find((one) => one.id === id)?.certificate;
  const overview = (): S['ServerCertificate'] => {
    const now = start === 'unusable' ? null : used;
    const inUse = https ? (find(now) ?? INSTALLER) : null;
    return {
      address: ADDRESS,
      answersOnHttps: https,
      source: !https ? null : now ? 'console' : 'installer',
      inUse,
      assignedUnusable: start === 'unusable',
      unusableId: start === 'unusable' ? used : null,
      wayBack:
        !https || before === undefined ? null : { certificateId: before, certificate: find(before) ?? INSTALLER },
      installer: https ? INSTALLER : null,
      suggestedNames: [...new Set([ADDRESS, ...(inUse?.names ?? [])])].filter((name) => name !== 'localhost'),
      requests,
      stored: stored.map(shown),
    };
  };
  const invalid = (code: string, detail: string) => fail(422, code, 'Invalid request.', detail);
  const conflict = (code: string, detail: string) => fail(409, code, 'Conflict.', detail);
  const gone = () => fail(404, 'not_found', 'Not found.');
  const done = () => new Response(null, { status: 204 });

  /** The first look at a pasted text, in the server's own words. The mock does not read certificates. */
  function refusal(text: string): Response | undefined {
    if (text.includes('PRIVATE KEY-----'))
      return invalid(
        'private_key_here',
        'There is a private key in this text. Give only certificates here, and keep the key to yourself.',
      );
    if (text.includes('CERTIFICATE REQUEST-----'))
      return invalid(
        'request_here',
        'This is the certificate request. Send it to your certificate authority, and put in the certificate that comes back.',
      );
    if (!text.includes('-----BEGIN CERTIFICATE-----'))
      return invalid(
        'no_certificate',
        'There is no certificate in this text. A certificate starts with -----BEGIN CERTIFICATE-----.',
      );
    return undefined;
  }

  function own(method: string, [area, id]: string[], body: unknown): Response {
    if (!area) return json(overview());
    if (area === 'requests' && method === 'DELETE') {
      if (!requests.some((one) => one.id === id)) return gone();
      requests = requests.filter((one) => one.id !== id);
      return done();
    }
    if (area === 'requests') {
      const wanted = body as S['ServerCertificateRequestCreate'];
      const bad = wanted.names.find((name) => !/^[a-z0-9.:*-]+$/i.test(name));
      if (bad)
        return invalid(
          'invalid_names',
          `"${bad}" is not a host name or an IP address. Leave out https:// and the port.`,
        );
      const made: S['ServerCertificateRequest'] = {
        id: uuid((next += 1)),
        names: wanted.names,
        keyType: { 'ecdsa-p256': 'ECDSA P-256', 'ecdsa-p384': 'ECDSA P-384', 'rsa-3072': 'RSA 3072' }[wanted.keyType],
        requestPem: pem('CERTIFICATE REQUEST', next),
        createdAt: at(0),
        createdBy: 'Rowan Root',
      };
      requests = [made, ...requests];
      return json(made, 201);
    }
    if (area === 'certificates' && method === 'DELETE') {
      if (id === used) return conflict('in_use', 'This server is set to answer with this certificate. Use another one first.');
      const index = stored.findIndex((one) => one.id === id);
      if (index < 0) return gone();
      stored.splice(index, 1);
      if (before === id) before = undefined;
      return done();
    }
    if (area === 'certificates') {
      const given = body as S['CertificateText'] & S['BroughtCertificate'];
      const refused = given.pkcs12 ? undefined : refusal(given.certificatePem ?? '');
      if (refused) return refused;
      if (id === 'brought') {
        if (given.pkcs12 && !given.passphrase)
          return invalid(
            'unreadable',
            'This file cannot be opened. Either the passphrase is wrong, or it is not a PKCS #12 file (.pfx, .p12).',
          );
        return json({ stored: shown(keep(facts((next += 1) % 80, 365), true)), notes: [] }, 201);
      }
      const answered = requests[0];
      if (!answered)
        return invalid(
          'other_key',
          'This certificate does not match a request made here: its key is not on this server. Make sure that your authority signed the request unchanged. If the key was made elsewhere, use "Bring a certificate and key".',
        );
      requests = requests.slice(1);
      const chained = (given.certificatePem.match(/BEGIN CERTIFICATE-/g) ?? []).length > 1;
      return json(
        {
          stored: shown(keep(facts((next += 1) % 80, 397, chained ? {} : { chain: [] }))),
          notes: chained
            ? []
            : [
                'The certificate of "Example Issuing CA", which signed it, is missing. Most devices need it to trust this server. Add the certificate again with that one after it.',
              ],
        } satisfies S['StoredServerCertificateResult'],
        201,
      );
    }
    if (area === 'assignment') {
      const { certificateId, acceptOtherAddress } = body as S['ServerCertificateAssignment'];
      const wanted = find(certificateId);
      if (certificateId && !wanted) return gone();
      if (wanted?.judgment === 'expired')
        return conflict('expired', 'This certificate has ended, so browsers would refuse this server. The certificate in use stays.');
      if (wanted?.judgment === 'otherAddress' && !acceptOtherAddress)
        return conflict(
          'other_address',
          `This certificate is not for ${ADDRESS}, the address you are using now. Browsers will warn there.`,
        );
      if (certificateId !== used) [before, used] = [used, certificateId];
      return json(overview());
    }
    return gone();
  }

  function trust(method: string, [id]: string[], body: unknown): Response {
    if (method === 'DELETE') {
      if (!trusted.some((one) => one.id === id)) return gone();
      trusted = trusted.filter((one) => one.id !== id);
      return done();
    }
    if (method === 'GET') return json({ items: trusted } satisfies S['TrustedAuthorities']);
    const { certificatePem, confirmed } = body as S['TrustedAuthoritiesAdd'];
    const refused = refusal(certificatePem);
    if (refused) return refused;
    if (certificatePem.includes('server'))
      return invalid(
        'not_an_authority',
        '"files.example.test" is the certificate of one server or person, not of an authority. Add the authority that signed it: "Example Issuing CA". A certificate for this server belongs under "This server\'s certificate".',
      );
    // `openssl req -x509` marks what it makes as an authority.
    if (certificatePem.includes('selfsigned') && !confirmed)
      return conflict(
        'server_certificate',
        '"files.example.test" is a server\'s own certificate, not an authority\'s. Trusting it would let whoever holds its key answer as any system this server calls.',
      );
    if (trusted.some(({ subject }) => subject === 'Added Root CA'))
      return conflict('already_there', 'This authority is already trusted.');
    trusted = [authority(93, 'Added Root CA', 3000, { addedAt: at(0) }), ...trusted];
    return json({ items: trusted, added: 1 } satisfies S['TrustedAuthoritiesAdded'], 201);
  }

  return { own, trust };
}
