import { useState } from 'react';
import { useLocation } from 'react-router';
import { Notice } from './ui';

type Word = {
  word: string;
  text: string;
  /** Other spellings people may search for. They are not shown. */
  also?: string;
};

/** What each word means in COVE, not in general. Change an entry together with the label it explains. */
export const WORDS: readonly Word[] = [
  {
    word: ':443, :22 and other numbers after a name',
    text: 'The port, which says which service on that server is meant. 443 is the usual port for secure web traffic (HTTPS), 22 for SSH.',
    also: 'port',
  },
  {
    word: 'Bill of materials (BOM)',
    text: 'A supplier’s list of what is inside a product, including its cryptography. It does not show what is running. See the Suppliers page.',
    also: 'BOMs SBOM CBOM CycloneDX',
  },
  {
    word: 'CBOM (cryptography list)',
    text: 'A list of the algorithms, certificates and protocols a thing uses. The CBOMs page holds those from suppliers, one for each code review, and one for each system from what was seen of it.',
    also: 'cryptography bill of materials CycloneDX crypto inventory',
  },
  {
    word: 'Certificate',
    text: 'A file that a server shows to prove its name. After its end date, programs may refuse to connect; a classical certificate that is valid past the threat date needs replacing first.',
    also: 'expiry expires',
  },
  {
    word: 'Classical',
    text: 'The encryption methods most systems have used until now, such as RSA and elliptic curves. They are safe against today’s computers, but a large enough quantum computer is expected to break them.',
    also: 'RSA ECDSA X25519',
  },
  {
    word: 'CNSA 2.0',
    text: 'The rules of the NSA for US national security systems. They allow only the strongest sizes, such as ML-KEM-1024 and ML-DSA-87.',
    also: 'NSA national security',
  },
  {
    word: 'Code review',
    text: 'A search of source code for the places that use cryptography. Each place is kept, with its line of code but without quoted text or lines that hold a key; the source code itself is not. See the Code page.',
    also: 'source scan',
  },
  {
    word: 'Confirmed connection',
    text: 'A connection that the computer or the server itself reported as completed. For the others, only the start was seen.',
    also: 'completed handshake',
  },
  {
    word: 'Connection (network traffic)',
    text: 'On the Traffic and Systems pages: one time a computer or program talked to a server. “3 of 11 connections not quantum-safe” counts these.',
  },
  {
    word: 'Connection to COVE',
    text: 'On the Connections page: one place that information comes from, such as a network scan, a sensor or a file someone uploads.',
    also: 'source data feed',
  },
  {
    word: 'Delivery',
    text: 'What a connection sends at one time, such as a file or the results of one scan.',
    also: 'report import upload',
  },
  {
    word: 'Diver',
    text: 'A small script that a platform administrator asks for here and a person runs on a computer. It sends information back; COVE never signs in to that computer.',
    also: 'collector agent',
  },
  {
    word: 'Encrypted, method not read',
    text: 'The connection was encrypted, but the sensor could not see which method it used, or the method is not known. It may be quantum-safe or not, so it counts as unknown.',
    also: 'unreadable unknown',
  },
  {
    word: 'Exception',
    text: 'A decision to accept a finding until a set date. One person asks and another approves, and the finding stays visible.',
  },
  {
    word: 'Exclusion',
    text: 'A decision to leave a system out of the coverage figures until a set date, for example a training machine. One person asks and another approves.',
    also: 'scope',
  },
  {
    word: 'Finding',
    text: 'Something that does not meet one of your organization’s active rules. Without active rules, there are no findings.',
  },
  {
    word: 'Goal',
    text: 'What you want to reach by a date, such as every server address quantum-safe. Progress comes from checks, and what is not known yet counts as not done.',
    also: 'target progress',
  },
  {
    word: 'Harvest now, decrypt later',
    text: 'Someone records encrypted traffic today and keeps it until a quantum computer can open it. So data that must stay secret for many years needs quantum-safe key exchange before such a computer exists.',
    also: 'HNDL recorded',
  },
  {
    word: 'Hybrid',
    text: 'A classical and a post-quantum method used together in one key exchange or one signature. It stays safe as long as one of the two holds, so it counts as quantum-safe.',
    also: 'X25519MLKEM768 sntrup761',
  },
  {
    word: 'Key exchange',
    text: 'The first step of an encrypted connection, where both sides agree on a secret key. It decides whether a quantum computer could later open recorded traffic.',
    also: 'key establishment how it sets up encryption',
  },
  {
    word: 'Local time and UTC',
    text: 'UTC is one clock for the whole world, so records from different places agree. You can switch to your own time under your name, at the top right; exports, reports and times you type in stay in UTC.',
    also: 'time zone clock',
  },
  {
    word: 'Machine',
    text: 'A computer known from an inventory or from traffic.',
    also: 'asset device host computer',
  },
  {
    word: 'Matching question',
    text: 'An uncertain suggestion of which system something belongs to. Someone who knows the systems confirms or rejects it on the Unplaced traffic page.',
    also: 'match candidate review',
  },
  {
    word: 'ML-DSA',
    text: 'The post-quantum signature method that NIST made a standard in 2024 (FIPS 204). It proves who a server is, or who signed a certificate.',
    also: 'Dilithium',
  },
  {
    word: 'ML-KEM',
    text: 'The post-quantum key exchange method that NIST made a standard in 2024 (FIPS 203). It appears in names such as X25519MLKEM768.',
    also: 'Kyber',
  },
  {
    word: 'NIST standard',
    text: 'A method that NIST, the standards institute of the United States, has checked in public and published. Some methods that resist quantum computers are not NIST standards, such as sntrup761, which many SSH servers use.',
  },
  {
    word: 'Not matched to a system',
    text: 'Traffic whose system is not known. It counts apart from the main figure, and the Unplaced traffic page lists it when a person can answer it.',
    also: 'unresolved unplaced',
  },
  {
    word: 'Not quantum-safe',
    text: 'Only classical methods were found. No known quantum computer can break them today, but recorded traffic can be opened later, so plan the change.',
    also: 'orange amber emergency today',
  },
  {
    word: 'Nothing accepted',
    text: 'A connection sent information, but every record in it was refused, for example because the file had the wrong layout. The people who look after the connection have to correct it.',
    also: 'rejecting rejected',
  },
  {
    word: 'Path step',
    text: 'One hop of a connection, such as from the clients to the gateway.',
    also: 'segment',
  },
  {
    word: 'Post-quantum',
    text: 'A method made to resist quantum computers. It runs on the ordinary computers you have now.',
    also: 'PQC',
  },
  {
    word: 'Quantum-safe',
    text: 'A hybrid or post-quantum method that a future quantum computer is not expected to break. For connections and server addresses this is about the key exchange. A certificate needs it for its own key and for its issuer’s signature.',
    also: 'teal green',
  },
  {
    word: 'Rule',
    text: 'What your connections or certificates must meet, and by when, such as quantum-safe key exchange for payroll clients by March 31, 2027. A policy holds the rules, and checks nothing until a second person has approved it and it is active.',
    also: 'policy deadline',
  },
  {
    word: 'Server address',
    text: 'A name or number and a port, such as payroll.example.test:443. One server can have several, each checked by itself.',
    also: 'endpoint host',
  },
  {
    word: 'Service',
    text: 'What a system does for its users, with the path a connection takes to reach it and the people responsible.',
  },
  {
    word: 'Site',
    text: 'One part of your organization with its own records and roles, such as a region. You see only the sites you have a role in.',
  },
  {
    word: 'SLH-DSA',
    text: 'A second post-quantum signature method from NIST (FIPS 205), built only on hashes. Its signatures are large, so it suits uses such as signing firmware.',
    also: 'SPHINCS',
  },
  {
    word: 'Snapshot',
    text: 'The figures of one time window, frozen so that later deliveries do not change them.',
  },
  {
    word: 'SSH',
    text: 'The usual way for administrators and programs to sign in to a server from afar. It has its own key exchange and uses keys where a website uses certificates.',
  },
  {
    word: 'Synthetic layout, synthetic data',
    text: 'Made up for a demo or a test. “Synthetic layout” means the file format follows documents and has not been compared with a file from the real product.',
    also: 'sample fictional',
  },
  {
    word: 'System',
    text: 'Something your organization runs, such as Payroll. It can have several server addresses and machines. The Systems page lists the systems with a server that people and programs connect to; Inventory lists all of them.',
    also: 'application',
  },
  {
    word: 'Threat date',
    text: 'The day from which your site assumes that a quantum computer can read traffic recorded today; only a person at your site sets it. Data that must still be secret after that day is called exposed.',
    also: 'harvest now decrypt later Mosca exposed exposure quantum computer',
  },
  {
    word: 'TLS',
    text: 'The encryption behind https addresses and many other services. A test of a web server tests its TLS.',
    also: 'SSL https',
  },
  {
    word: 'Weak today',
    text: 'Broken, no longer allowed or out of date now, without any quantum computer, such as MD5, 3DES and TLS 1.0. Drafts that a finished standard replaced, such as Kyber, are weak today too.',
    also: 'deprecated SHA-1 RC4',
  },
];

/** Where a link opens the glossary: `/about#glossary`. */
export const GLOSSARY = 'glossary';

/**
 * What the words on the pages mean: reference detail, so it is closed until someone wants it. It opens by itself when
 * the address asks for it, which is how the old "Words used here" address arrives.
 */
export function Glossary() {
  const { hash } = useLocation();
  const [text, setText] = useState('');
  const wanted = text.trim().toLowerCase();
  const found = WORDS.filter((entry) =>
    [entry.word, entry.text, entry.also ?? ''].some((part) => part.toLowerCase().includes(wanted)),
  );
  return (
    <details id={GLOSSARY} open={hash === `#${GLOSSARY}` || undefined}>
      <summary>
        Glossary <span className="font-normal text-muted">· {WORDS.length} words used on these pages</span>
      </summary>
      <label className="mt-3 mb-4 block">
        <span className="mb-1 block font-medium">Find a word</span>
        <input
          className="field w-72 max-w-full"
          type="search"
          value={text}
          maxLength={100}
          onChange={(event) => setText(event.target.value)}
        />
      </label>
      {wanted && (
        <p role="status" className="mb-2 text-sm text-muted">
          {found.length} of {WORDS.length} words
        </p>
      )}
      {found.length === 0 ? (
        <Notice title="No word matches">Try a shorter part of the word, or ask a platform administrator.</Notice>
      ) : (
        <dl className="max-w-[60rem] border-t border-line">
          {found.map((entry) => (
            <div
              key={entry.word}
              className="grid grid-cols-[minmax(0,1fr)] gap-x-8 gap-y-1 border-b border-line py-3 [overflow-wrap:anywhere] last:border-b-0 @2xl:grid-cols-[16rem_minmax(0,1fr)]"
            >
              <dt className="font-semibold">{entry.word}</dt>
              <dd className="m-0 max-w-[var(--cove-measure)] min-w-0">{entry.text}</dd>
            </div>
          ))}
        </dl>
      )}
    </details>
  );
}
