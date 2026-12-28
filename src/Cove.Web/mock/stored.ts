// Stored data, signers and keys, as GET /stored-protection answers. The statements are those of fixtures/facts/west/facts.json
// and the keys those of fixtures/key-lists. Verdicts are written out here: the API works them out, the mock only shows them.
import type { Schemas } from '../src/api/client';

type S = Schemas;
type Part = S['StoredPart'];
type Item = S['StoredItem'];

const id = (n: number) => `00000000-0000-4000-8000-0000057000${String(n).padStart(2, '0')}`;
const REASONS = {
  cipher: ['A quantum computer breaks this encryption.', 'A quantum computer does not break this cipher.', 'Nobody stated which cipher protects the data.'],
  keyWrapping: ['A quantum computer opens the key that protects the data, whatever the cipher.', 'A quantum computer does not open the key this way.', 'Nobody stated how the key itself is protected.'],
  signature: ['A quantum computer can forge this signature.', 'A quantum computer cannot forge this signature.', 'Nobody stated how it is signed.'],
  trustAnchor: ['A quantum computer can sign in place of this trust anchor.', 'A quantum computer cannot sign in place of this trust anchor.', 'Nobody stated the algorithm of the trust anchor.'],
  key: ['A quantum computer breaks this key.', 'A quantum computer does not break this key.', 'The list does not say what type of key this is.'],
} as const;
const part = (name: Part['part'], stated: string | null, classification: Part['classification']): Part => {
  const result = stated === null || classification === 'unknown' ? 'notKnown' : classification === 'classical' ? 'notQuantumSafe' : classification === 'symmetric' || classification === 'hash' ? 'notAtRisk' : 'quantumSafe';
  return { part: name, stated, algorithm: stated, classification, result, reason: REASONS[name][result === 'notQuantumSafe' ? 0 : result === 'quantumSafe' || result === 'notAtRisk' ? 1 : 2] };
};
const RANK: S['StoredResult'][] = ['notQuantumSafe', 'weakToday', 'notKnown', 'quantumSafe', 'notAtRisk'];
const item = (n: number, kind: Item['kind'], name: string | null, about: string | null, places: Item['places'], parts: Part[], more: Partial<Item> = {}): Item => ({
  id: id(n),
  kind,
  name,
  about,
  places,
  result: RANK.find((result) => parts.some((one) => one.result === result)) ?? 'notKnown',
  parts,
  protectUntil: null,
  secretAfterThreat: null,
  keyReference: null,
  anchorUpdatable: null,
  updatePath: null,
  key: null,
  evidenceState: kind === 'key' ? 'configured' : 'declared',
  ...more,
});
const key = (provider: S['StoredKey']['provider'], keySpec: string | null, more: Partial<S['StoredKey']> = {}): Pick<Item, 'key'> => ({
  key: { provider, keyId: 'made-up', keySpec, usage: null, state: 'Enabled', createdAt: '2025-03-04T10:15:30Z', rotation: null, nextRotationAt: null, protection: null, inHsm: null, ...more },
});

export function storedProtection(payroll: { service: string; system: string }, threat: S['ThreatDate'] | null, serviceId: string | null, detail: boolean): S['StoredProtection'] {
  const system = [{ subjectType: 'system' as const, name: 'Payroll', systemId: payroll.system, serviceId: null, assetId: null }];
  const product = (name: string) => [{ subjectType: 'product' as const, name, systemId: null, serviceId: null, assetId: null }];
  const secret = { protectUntil: '2041-12-31', secretAfterThreat: threat?.date ? '2041-12-31' > threat.date : null };
  const all: Item[] = [
    item(1, 'storage', 'Payroll ledger', 'database', system, [part('cipher', 'AES-256-XTS', 'symmetric'), part('keyWrapping', 'RSA-OAEP-3072', 'classical')], secret),
    item(2, 'storage', 'Payroll ledger', 'backup', system, [part('cipher', 'AES-256-GCM', 'symmetric'), part('keyWrapping', 'AES-KW-256', 'symmetric')], secret),
    item(3, 'storage', 'Report archive', 'file share', [{ subjectType: 'asset', name: 'app-legacy-01', systemId: null, serviceId: null, assetId: id(90) }], [part('cipher', null, 'unknown'), part('keyWrapping', null, 'unknown')]),
    item(4, 'signing', 'Example Test Issuing CA', 'identity', system, [part('signature', 'sha256WithRSAEncryption', 'classical'), part('trustAnchor', 'RSA-4096', 'classical')], { anchorUpdatable: true, updatePath: 'Group policy' }),
    item(5, 'signing', 'Example Gateway Vendor', 'firmware', product('Example Gateway Appliance'), [part('signature', 'RSA-2048-SHA256', 'classical'), part('trustAnchor', 'RSA-2048', 'classical')], { anchorUpdatable: false, updatePath: 'Hardware replacement' }),
    item(6, 'key', 'payroll-backup', 'wrapKey, unwrapKey', system, [part('key', 'RSA-HSM 3072', 'classical')], key('azure', 'RSA-HSM 3072', { inHsm: true })),
    item(7, 'key', 'alias/payroll-ledger', 'ENCRYPT_DECRYPT', [], [part('key', 'SYMMETRIC_DEFAULT', 'symmetric')], key('aws', 'SYMMETRIC_DEFAULT', { rotation: '365' })),
    item(8, 'key', 'exchange', 'KEY_ENCAPSULATION', [], [part('key', 'KEM_XWING', 'hybrid')], key('google', 'KEM_XWING', { rotation: 'off', inHsm: false })),
    item(9, 'key', 'only-listed', null, [], [part('key', null, 'unknown')], key('azure', null)),
  ];
  const items = serviceId === null ? all : serviceId === payroll.service ? all.filter(({ places }) => places.some(({ systemId }) => systemId !== null)) : [];
  const count = (kind: Item['kind']): S['StoredCount'] => {
    const of = items.filter((one) => one.kind === kind);
    const has = (result: S['StoredResult']) => of.filter((one) => one.result === result).length;
    return { total: of.length, notQuantumSafe: has('notQuantumSafe'), weakToday: has('weakToday'), notKnown: has('notKnown'), quantumSafe: has('quantumSafe'), notAtRisk: has('notAtRisk') };
  };
  return {
    items: detail ? items : [],
    total: items.length,
    cut: false,
    threatDate: threat,
    summary: {
      storage: count('storage'),
      signing: count('signing'),
      keys: count('key'),
      secretAfterThreat: items.filter((one) => one.result === 'notQuantumSafe' && one.secretAfterThreat).length,
      anchorsFixed: items.filter((one) => one.result === 'notQuantumSafe' && one.anchorUpdatable === false).length,
      keysNotPlaced: items.filter((one) => one.kind === 'key' && one.places.length === 0).length,
      systemsNotStated: serviceId === null ? 5 : null,
    },
    detailHidden: !detail,
  };
}
