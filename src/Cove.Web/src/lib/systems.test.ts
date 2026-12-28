import { describe, expect, it } from 'vitest';
import type { Schemas } from '../api/client';
import {
  encryptedOf,
  exchangeText,
  isAuthority,
  notesOf,
  proofLine,
  proofText,
  sshLists,
  systemRows,
  trafficBySystem,
  weakSshLine,
} from './systems';

const endpoint = (notes: string[]): Schemas['EndpointCapability'] =>
  ({
    endpointId: 'e1',
    hostname: 'old.example.test',
    port: 443,
    assetName: 'old',
    serviceName: null,
    systemName: 'Old portal',
    status: 'negative',
    offeredGroups: [],
    reason: '',
    evidence: [{ id: 's1', notes }],
  }) as unknown as Schemas['EndpointCapability'];

const certificate = (name: string, role: string): Schemas['Certificate'] =>
  ({
    id: name,
    subjectCommonName: name,
    uses: [{ role, hostname: 'old.example.test', port: 443, evidenceState: 'observed' }],
  }) as unknown as Schemas['Certificate'];

describe('what a test said beyond its result', () => {
  it('keeps the cause and the advice, and leaves the general caveats to the evidence', () => {
    const notes = notesOf(
      endpoint([
        'result: the server speaks TLSv1.2 at most. Quantum-safe key exchange needs TLS 1.3, so this server cannot accept it the way it runs now',
        'result: an offer is not evidence that any client negotiated it',
        'key exchange: the server chose AES256-GCM-SHA384, which uses RSA key transport',
        'weak: TLSv1.1 is no longer considered safe, quantum computers aside',
        'advice: upgrade OpenSSH to 9.9 or later.',
        'initiator: any client that can reach this address',
      ]),
    );
    expect(notes.map((note) => note.label)).toEqual(['Why', 'Key exchange', 'Weak today', 'What to do']);
    expect(notes[0]?.text).toMatch(/^The server speaks TLSv1\.2 at most\..*runs now\.$/);
    expect(notes[3]?.text).toBe('Upgrade OpenSSH to 9.9 or later.');
  });

  it('is empty when the source said nothing', () => {
    expect(notesOf(endpoint([]))).toEqual([]);
  });
});

describe('what is weak today on an SSH server', () => {
  it('is one line that names it and says what to do, with the reasons left to the notes', () => {
    const weak = endpoint([
      'weak: cipher aes128-cbc, 3des-cbc. CBC mode is unsafe in SSH. Off by default. Also arcfour. RC4 is broken.',
      'weak: MAC hmac-md5. MACs that use MD5 are off by default since OpenSSH 7.2.',
    ]);
    expect(weakSshLine(weak)).toBe('Ciphers aes128-cbc, 3des-cbc, arcfour; MAC hmac-md5. Switch them off.');
    expect(notesOf(weak).map(({ reason }) => reason)).toEqual([true, true]);
    expect(notesOf(weak)[0]?.text).toMatch(/CBC mode is unsafe in SSH.*RC4 is broken\.$/);
  });

  it('counts the names that make no short line', () => {
    const old = 'weak: the server still offers a1, b2, c3, d4, e5, which rest on SHA-1 and should be switched off whatever else is done';
    expect(weakSshLine(endpoint([old]))).toBe('Key exchange methods a1, b2, c3 and 2 more. Switch them off.');
    expect(weakSshLine(endpoint(['weak: host key method ssh-rsa. It signs with SHA-1.']))).toBe(
      'Host key method ssh-rsa. Switch it off.',
    );
  });

  it('leaves a weakness of another kind in its own words, in sight', () => {
    const tls = endpoint(['weak: TLSv1.1 is no longer considered safe, quantum computers aside']);
    expect(weakSshLine(tls)).toBeUndefined();
    expect(notesOf(tls)).toMatchObject([{ label: 'Weak today', reason: false }]);
  });
});

describe('the connections to a system', () => {
  it('are those of all its services, with the unread ones in the total', () => {
    const group = (systemName: string | null, quantumSafe: number, notQuantumSafe: number, unreadable: number) =>
      ({ systemName, quantumSafe, notQuantumSafe, unreadable, notEncrypted: 0, connections: 0 }) as Schemas['TrafficGroup'];
    const used = trafficBySystem([group('Payroll', 6, 3, 1), group(null, 5, 5, 5), group('Payroll', 1, 1, 0)]);
    expect([...used.keys()]).toEqual(['Payroll']);
    expect(used.get('Payroll')).toMatchObject({ quantumSafe: 7, notQuantumSafe: 4, unreadable: 1 });
    expect(encryptedOf(group('Payroll', 6, 3, 1))).toBe(10);
  });
});

describe('the certificates a server sends', () => {
  it('gives the address its own certificate, not an authority from its chain', () => {
    const own = certificate('old.example.test', 'serverLeaf');
    const root = certificate('Example Root CA', 'root');
    const [row] = systemRows([endpoint([])], [own, root]);
    expect(row?.endpoints[0]?.certificate?.subjectCommonName).toBe('old.example.test');
    expect(isAuthority(root)).toBe(true);
    expect(isAuthority(own)).toBe(false);
  });
});

describe('how a server proves who it is', () => {
  type Proof = NonNullable<Schemas['EndpointCapability']['authentication']>['state'];
  const server = (state: Proof | null, over: Partial<Schemas['EndpointCapability']> = {}) => ({
    ...endpoint([]),
    status: 'offered' as const,
    authentication: state && { state },
    ...over,
  });

  const read = (lists: Partial<Schemas['ScanEvidence']>) => ({ id: 's1', notes: [], ...lists }) as unknown as Schemas['ScanEvidence'];

  it('counts the servers with quantum-safe key exchange whose certificate is not, and names what is not known', () => {
    expect(proofLine([server('notQuantumSafe'), server('notQuantumSafe'), server('quantumSafe'), server(null)])).toBe(
      '2 of 4 TLS servers with quantum-safe key exchange still need a quantum-safe certificate. 1 not known.',
    );
    expect(proofLine([server('quantumSafe'), server('unknown')])).toBe(
      '1 of 2 TLS servers with quantum-safe key exchange also has a quantum-safe certificate. 1 not known.',
    );
  });

  it('says nothing without a server that accepts it, or when no certificate is known', () => {
    expect(proofLine([endpoint([])])).toBeUndefined();
    expect(proofLine([server(null), server('unknown')])).toBeUndefined();
    expect(proofLine([server('notQuantumSafe', { protocol: 'SSH', evidence: [read({})] })])).toBeUndefined();
  });

  it('never lets the state of the key exchange stand for the certificate', () => {
    expect(exchangeText(server('notQuantumSafe'))).toBe('Quantum-safe key exchange');
    expect(proofText(server('notQuantumSafe'))).toBe('Not quantum-safe yet');
    expect(proofText(server('unknown'))).toBe('Not known if quantum-safe');
    expect(proofText(server(null))).toBeFalsy();
  });

  it('gives the lists of an SSH server, and empty ones for a result of an older scan', () => {
    const ssh = server(null, { protocol: 'SSH', evidence: [read({ ciphers: ['aes128-cbc'], macs: ['hmac-md5'] })] });
    expect(sshLists(ssh)).toEqual({ hostKeys: [], ciphers: ['aes128-cbc'], macs: ['hmac-md5'] });
    expect(sshLists(server(null, { protocol: 'SSH', evidence: [read({})] }))).toEqual({ hostKeys: [], ciphers: [], macs: [] });
  });
});
