// The names of algorithms that the sample holds. The API reads far more spellings, in `CryptoSubject`.
import type { components } from '../src/api/schema.d.ts';

type Match = 'named' | 'notStated' | 'no';
const bare = (text: string) => text.toLowerCase().replace(/[^a-z0-9]/g, '');

/** A subject: its name, how records write it, and names of its kind that do not say which one. */
const SUBJECTS: { name: string; aliases: string[]; is: RegExp; may?: RegExp }[] = [
  { name: 'P-256', aliases: ['secp256r1', 'prime256v1'], is: /p256|prime256v1/, may: /^(ec|ecc|ecdh|ecdhe|ecdsa|idecpublickey)$/ },
  { name: 'P-384', aliases: ['secp384r1'], is: /p384/, may: /^(ec|ecc|ecdh|ecdhe|ecdsa|idecpublickey)$/ },
  { name: 'X25519', aliases: ['curve25519'], is: /x25519|curve25519/, may: /^(ecdh|ecdhe)$/ },
  { name: 'ML-KEM-768', aliases: [], is: /mlkem768/, may: /^mlkem$/ },
  { name: 'X25519MLKEM768', aliases: [], is: /x25519mlkem768/ },
  { name: 'RSA-2048', aliases: [], is: /rsa\D*2048/, may: /rsa(?!\D*\d{4})/ },
  { name: 'RSA', aliases: [], is: /rsa/ },
  { name: 'ECDSA', aliases: [], is: /ecdsa|idecpublickey/ },
  { name: 'SHA-1', aliases: [], is: /sha1(?!\d)/ },
  { name: 'brainpoolP512r1', aliases: [], is: /brainpoolp512/ },
  { name: 'MD5', aliases: [], is: /md5/ },
];

export function subjectOf(asked: string): components['schemas']['WhereUsed']['subject'] {
  const text = bare(asked);
  const known = SUBJECTS.find(({ name, aliases }) => [name, ...aliases].some((one) => bare(one) === text));
  if (known) return { kind: 'algorithm', name: known.name, aliases: known.aliases };
  const version = /^(tls|ssl|ike)v?(\d)(\d?)$/.exec(text);
  if (version)
    return { kind: 'protocol', name: version[1] === 'ike' ? `IKEv${version[2]}` : `${version[1]?.toUpperCase()} ${version[2]}.${version[3] || '0'}`, aliases: [] };
  return { kind: 'name', name: asked.trim(), aliases: [] };
}

export function matchOf(asked: string, used: string | null | undefined, bits?: number | null): Match {
  const subject = subjectOf(asked);
  if (!used) return 'no';
  if (subject.kind === 'name') return used.toLowerCase().includes(subject.name.toLowerCase()) ? 'named' : 'no';
  const text = bare(used) + (bits && !used.includes(String(bits)) && /rsa/i.test(used) ? bits : '');
  if (subject.kind === 'protocol') return text === bare(subject.name) ? 'named' : 'no';
  const known = SUBJECTS.find(({ name }) => name === subject.name);
  if (known?.is.test(text)) return 'named';
  // A key of another size is another curve.
  const size = /^P-(\d+)$/.exec(subject.name)?.[1];
  return known?.may?.test(text) && (!bits || !size || Number(size) === bits) ? 'notStated' : 'no';
}

export function certificateMatch(asked: string, row: components['schemas']['Certificate']): Match {
  if (subjectOf(asked).kind === 'name') return matchOf(asked, row.issuerCommonName);
  const all = [matchOf(asked, row.subjectKeyAlgorithm, row.subjectKeyBits), row.signatureAlgorithm && matchOf(asked, row.signatureAlgorithm) === 'named' ? 'named' : 'no'];
  return all.includes('named') ? 'named' : all.includes('notStated') ? 'notStated' : 'no';
}
