import { describe, expect, it } from 'vitest';
import type { Schemas } from '../api/client';
import { isAuthority, notesOf, systemRows } from './systems';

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
    uses: [{ role, hostname: 'old.example.test', port: 443 }],
  }) as unknown as Schemas['Certificate'];

describe('what a test said beyond its result', () => {
  it('keeps the cause and the advice, and leaves the general caveats to the evidence', () => {
    const notes = notesOf(
      endpoint([
        'result: the server speaks TLSv1.2 at most. Quantum-safe key exchange needs TLS 1.3, so this server cannot accept it until it is upgraded',
        'result: an offer is not evidence that any client negotiated it',
        'key exchange: the server chose AES256-GCM-SHA384, which uses RSA key transport',
        'weak: TLSv1.1 is no longer considered safe, quantum computers aside',
        'advice: upgrade OpenSSH to 9.9 or later.',
        'initiator: any client that can reach this address',
      ]),
    );
    expect(notes.map((note) => note.label)).toEqual(['Why', 'Key exchange', 'Weak today', 'What to do']);
    expect(notes[0]?.text).toMatch(/^The server speaks TLSv1\.2 at most\..*upgraded\.$/);
    expect(notes[3]?.text).toBe('Upgrade OpenSSH to 9.9 or later.');
  });

  it('is empty when the source said nothing', () => {
    expect(notesOf(endpoint([]))).toEqual([]);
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
