// The names of algorithms that the sample holds, by the rules of `CryptoSubject` in Cove.Domain, which reads far more spellings.
import type { components } from '../src/api/schema.d.ts';

type Match = 'named' | 'notStated' | 'no';
type Use = 'keyExchange' | 'signature' | 'encryption' | 'hash';
/** The version that a record names, also as a program writes it: TLSv1_2, VersionTLS13. */
const versionIn = (text: string) => /^(?:version|protocol)?(tls|ssl|ike)v?(\d)(\d?)$/.exec(text);
const bare = (text: string) => text.toLowerCase().replace(/[^a-z0-9]/g, '');

const CURVE_NOT_NAMED = /^(ec|ecc|ecdh|ecdhe|ecdsa|idecpublickey)$/;
/** A curve of NIST, also as SSH, TLS and IKE write it. Not secp256k1 and not brainpoolP256r1, which have the same size. */
const nist = (size: number, group: number) => new RegExp(`(?<!brainpool)p${size}(?!k|bp)|^prime${size}v1|^(dh)?(group)?${group}$`);

/** A subject: its name, how records write it, and names of its kind that do not say which one. */
const SUBJECTS: { name: string; aliases: string[]; as: Use; is: RegExp; may?: RegExp }[] = [
  { name: 'P-256', aliases: ['secp256r1', 'prime256v1', 'nistp256'], as: 'keyExchange', is: nist(256, 19), may: CURVE_NOT_NAMED },
  { name: 'P-384', aliases: ['secp384r1', 'nistp384'], as: 'keyExchange', is: nist(384, 20), may: CURVE_NOT_NAMED },
  { name: 'P-521', aliases: ['secp521r1', 'nistp521'], as: 'keyExchange', is: nist(521, 21), may: CURVE_NOT_NAMED },
  { name: 'X25519', aliases: ['curve25519'], as: 'keyExchange', is: /x25519|curve25519|^(dh)?(group)?31$/, may: /^(ecdh|ecdhe)$/ },
  { name: 'ML-KEM-768', aliases: ['MLKEM768'], as: 'keyExchange', is: /mlkem768/, may: /^mlkem$/ },
  { name: 'X25519MLKEM768', aliases: [], as: 'keyExchange', is: /x25519mlkem768/ },
  { name: 'DH-2048', aliases: ['ffdhe2048', 'group14', 'MODP-2048'], as: 'keyExchange', is: /^(ff)?dhe?2048$|modp2048|^(dh)?(group)?14$/, may: /^(ff)?dhe?$/ },
  { name: 'DH', aliases: ['Diffie-Hellman', 'FFDHE', 'MODP'], as: 'keyExchange', is: /^(ff)?dhe?(\d{3,5})?$|modp|^(dh)?(group)?([125]|1[4-8]|2[234])$/ },
  { name: 'RSA-2048', aliases: [], as: 'signature', is: /rsa\D*2048/, may: /rsa(?!\D*\d{4})/ },
  { name: 'RSA', aliases: [], as: 'signature', is: /rsa/ },
  { name: 'ECDSA', aliases: [], as: 'signature', is: /ecdsa|idecpublickey/ },
  { name: 'Ed25519', aliases: [], as: 'signature', is: /ed25519/ },
  { name: 'AES-128', aliases: [], as: 'encryption', is: /aes128/, may: /^aes(gcm|cbc|ctr)?$/ },
  { name: 'AES-256', aliases: [], as: 'encryption', is: /aes(gcm|cbc|ctr|kw|xts)?256/, may: /^aes(gcm|cbc|ctr)?$/ },
  { name: 'AES', aliases: [], as: 'encryption', is: /aes/ },
  { name: '3DES', aliases: ['Triple DES'], as: 'encryption', is: /3des|tripledes/ },
  { name: 'SHA-1', aliases: [], as: 'hash', is: /sha1(?!\d)/ },
  { name: 'brainpoolP512r1', aliases: [], as: 'keyExchange', is: /brainpoolp512/ },
  { name: 'MD5', aliases: [], as: 'hash', is: /md5/ },
];
const knownOf = (name: string) => SUBJECTS.find((subject) => subject.name === name);

/** What a record has to report before its silence about a subject means anything. */
export const usedAs = (name: string): Use => knownOf(name)?.as ?? 'signature';

export function subjectOf(asked: string): components['schemas']['WhereUsed']['subject'] {
  const text = bare(asked);
  const known = SUBJECTS.find(({ name, aliases }) => [name, ...aliases].some((one) => bare(one) === text));
  if (known) return { kind: 'algorithm', name: known.name, aliases: known.aliases };
  const version = versionIn(text);
  if (version)
    return { kind: 'protocol', name: version[1] === 'ike' ? `IKEv${version[2]}` : `${version[1]?.toUpperCase()} ${version[2]}.${version[3] || '0'}`, aliases: [] };
  return { kind: 'name', name: asked.trim(), aliases: [] };
}

export function matchOf(asked: string, used: string | null | undefined, bits?: number | null): Match {
  const subject = subjectOf(asked);
  if (!used) return 'no';
  if (subject.kind === 'name') return used.toLowerCase().includes(subject.name.toLowerCase()) ? 'named' : 'no';
  if (subject.kind === 'protocol') {
    // A setting can name several versions.
    return used.split(',').some((one) => subjectOf(one).name === subject.name) ? 'named' : 'no';
  }
  const text = bare(used) + (bits && !used.includes(String(bits)) && /rsa/i.test(used) ? bits : '');
  const known = knownOf(subject.name);
  if (known?.is.test(text)) return 'named';
  // A key of another size is another curve.
  const size = /^P-(\d+)$/.exec(subject.name)?.[1];
  return known?.may?.test(text) && (!bits || !size || Number(size) === bits) ? 'notStated' : 'no';
}

/** The names of one place that answer the question: those that name the subject, or else those that may be it. */
export function best(asked: string, uses: { as: string; name: string }[]): { match: Match; uses: string[] } {
  const match = (['named', 'notStated'] as const).find((one) => uses.some(({ name }) => matchOf(asked, name) === one)) ?? 'no';
  return { match, uses: match === 'no' ? [] : uses.filter(({ name }) => matchOf(asked, name) === match).map(({ as, name }) => `${as} ${name}`) };
}

export function certificateMatch(asked: string, row: components['schemas']['Certificate']): Match {
  if (subjectOf(asked).kind === 'name') return matchOf(asked, row.issuerCommonName);
  const all = [matchOf(asked, row.subjectKeyAlgorithm, row.subjectKeyBits), row.signatureAlgorithm && matchOf(asked, row.signatureAlgorithm) === 'named' ? 'named' : 'no'];
  return all.includes('named') ? 'named' : all.includes('notStated') ? 'notStated' : 'no';
}
