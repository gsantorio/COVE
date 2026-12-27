import { Fragment, type ReactNode } from 'react';
import type { Schemas } from '../../api/client';
import { Badge } from '../../components/ui';
import { formatCount, formatDate, plural } from '../../lib/format';

type S = Schemas;
type Counts = S['CodeCounts'];

export const LIMITS = 'A review reads calls and named algorithms only, so it can miss uses.';

/** Under each field that names a project. */
export const SAME_PROJECT = 'Reviews of the same project are compared.';

/** The kinds in code-rules.json, for people. */
const LANGUAGES =
  'Java, Kotlin, Python, C#, C, C++, Go, JavaScript, TypeScript and the configuration of common servers';
export const READS = `A review reads ${LANGUAGES}.`;

/** What a quantum computer matters for: symmetric encryption and hashes are counted beside these, never among them.
 * The server counts one whose name it cannot read there too. */
export const judged = ({ classical, hybrid, postQuantum, unknown }: Counts) =>
  classical + hybrid + postQuantum + unknown;
const uses = (count: number) => plural(count, 'use of cryptography', 'uses of cryptography');
/** What a quantum computer does not break and needs work all the same, such as MD5. */
export const weakText = (count: number) => `${formatCount(count)} weak today`;
export const keysText = (count: number) => `${plural(count, 'key')} written in the code`;

export const libraryTotal = ({ publicKey, postQuantum, notAtRisk }: S['CodeLibraryCounts']) =>
  publicKey + postQuantum + notAtRisk;
/** Only a library that signs, exchanges keys or does sign-in needs a look. */
export const librariesText = ({ publicKey }: S['CodeLibraryCounts']) =>
  `${plural(publicKey, 'library needs', 'libraries need')} a look.`;

/** "Dec 2, 2026". */
export const dayText = (instant: string) =>
  new Date(`${formatDate(instant)}T00:00:00Z`).toLocaleDateString('en-US', { dateStyle: 'medium', timeZone: 'UTC' });
/** A key of a pipeline has a name, and is nobody. */
export const broughtBy = ({ source, uploadedBy }: S['CodeScan']) => (source === 'pipeline' ? 'A pipeline' : uploadedBy);

/** A verdict of its own comes before what is weak today. */
const leads = ({ classical, unknown }: Counts) => classical > 0 || unknown > 0;

/** Nothing in the code itself needs work, and a library signs, exchanges keys or does sign-in: that is no all-clear. */
export const librariesDecide = ({ counts, filesRead, libraries }: S['CodeScan']) =>
  filesRead > 0 && !leads(counts) && counts.weak === 0 && libraries.publicKey > 0;

/** The answer in one line. The one with two sentences ends in a period. */
export const headline = (scan: S['CodeScan']) =>
  librariesDecide(scan) ? `${answer(scan)}. ${librariesText(scan.libraries)}` : answer(scan);

/** The answer of one review, with the number that needs work first. */
export function answer(scan: S['CodeScan']): string {
  const { counts, filesRead } = scan;
  // Nothing read is no answer, and must not sound like a clean one.
  if (filesRead === 0) return 'None of these files could be read';
  const total = judged(counts);
  const verb = (count: number) => (count === 1 ? 'is' : 'are');
  if (counts.classical > 0)
    return `${formatCount(counts.classical)} of ${uses(total)} ${verb(counts.classical)} not quantum-safe`;
  if (counts.unknown > 0) return `${formatCount(counts.unknown)} of ${uses(total)} ${verb(counts.unknown)} not known`;
  if (counts.weak > 0) return `${uses(counts.weak)} ${verb(counts.weak)} weak today`;
  if (librariesDecide(scan)) return 'No quantum risk found in this code';
  if (counts.total === 0) return `No cryptography found in ${plural(filesRead, 'file')}`;
  if (total === 0) return 'No use of cryptography that a quantum computer could break';
  return total === 1 ? 'The one use of cryptography is quantum-safe' : `All ${uses(total)} are quantum-safe`;
}

/**
 * What to do next, in one line: keys, then what to fix, then what COVE cannot judge, then the libraries.
 * The counts hold every finding and the list only those COVE kept, so with fewer kept the places are not all "below".
 */
export function nextStep({ counts, filesRead, libraries, libraryListVersion }: S['CodeScan'], kept: number): string {
  if (filesRead === 0) return `Upload code in one of these: ${LANGUAGES}.`;
  const { keys, unknown } = counts;
  const fix = counts.classical + counts.weak;
  // The headline counts only what is not quantum-safe. Where weak uses are fixed too, say how the places add up.
  const kinds =
    counts.classical > 0 && counts.weak > 0
      ? ` (${formatCount(counts.classical)} not quantum-safe, ${formatCount(counts.weak)} weak today)`
      : '';
  const theKeys = keys === 1 ? 'the key' : `the ${formatCount(keys)} keys`;
  if (keys > 0) {
    if (fix > 0) {
      const then = `Replace ${theKeys} first. Then fix ${plural(fix, 'place')}${kinds}`;
      return unknown > 0 ? `${then} and check ${formatCount(unknown)} that could not be judged.` : `${then}.`;
    }
    if (unknown > 0) return `Replace ${theKeys} first. Then check ${plural(unknown, 'place')} that could not be judged.`;
    if (libraries.publicKey > 0)
      return `Replace ${theKeys} first. Then check ${plural(libraries.publicKey, 'library', 'libraries')}.`;
    return `Replace ${theKeys}. Nothing else needs fixing in the files that were read.`;
  }
  if (fix > 0 && unknown > 0)
    return `Fix ${plural(fix, 'place')}${kinds}, then check ${formatCount(unknown)} that could not be judged.`;
  const below = kept < counts.total ? '' : ' below';
  if (fix > 0) return fix === 1 ? `Fix the one place${below}.` : `Fix the ${formatCount(fix)} places${below}${kinds}.`;
  if (unknown > 0)
    return unknown === 1
      ? `Check the one place${below} that could not be judged.`
      : `Check the ${formatCount(unknown)} places${below} that could not be judged.`;
  const nothing = 'Nothing needs fixing in the files that were read';
  if (libraries.publicKey > 0) return `${nothing}, but ${librariesText(libraries)}`;
  // From before COVE read libraries: that is no all-clear either.
  return libraryListVersion === null ? `${nothing}. Review the code again to check its libraries too.` : `${nothing}.`;
}

/** What the headline leaves out, so that its total can be checked against the list. */
export function besideText(counts: Counts): string | undefined {
  const count = counts.symmetric + counts.hash;
  if (count === 0) return undefined;
  // Where the weak ones are the headline already, they are not said twice, and these are not on top of it.
  const said = counts.weak > 0 && !leads(counts);
  const more = judged(counts) > 0 && !said ? 'more ' : '';
  const what = `${count === 1 ? 'use is a hash' : 'uses are hashes'} or symmetric encryption`;
  const text = `${formatCount(count)} ${more}${what}, which a quantum computer does not break.`;
  if (counts.weak === 0 || said) return text;
  return `${text} ${formatCount(counts.weak)} ${counts.weak === 1 ? 'is' : 'are'} weak today.`;
}

export const FUNCTIONS: Record<S['CodeFunction'], string> = {
  keyExchange: 'Key exchange',
  signature: 'Signature',
  encryption: 'Encryption',
  hash: 'Hash',
  tlsSetting: 'TLS setting',
  keyGeneration: 'Key generation',
  hardCodedKey: 'Key in the code',
};

/** The verdict in the words of the other pages. A key in the code has none: it is wrong whatever its algorithm.
 * What is not quantum-safe keeps that verdict when it is weak too. */
export function ClassWord({ value, weak }: { value: S['CryptoClass'] | null; weak: boolean }) {
  if (value === null) return <Badge tone="bad">Act now</Badge>;
  if (value === 'classical') return <Badge tone="warn">Not quantum-safe</Badge>;
  if (value === 'unknown') return <Badge tone="unknown">Not known</Badge>;
  if (weak) return <Badge tone="warn">Weak today</Badge>;
  if (value === 'hybrid' || value === 'postQuantum') return <Badge tone="good">Quantum-safe</Badge>;
  // Symmetric encryption and hashes. "What it is" already names which, so the verdict says what that means.
  return <Badge tone="neutral">Not at risk</Badge>;
}

/** A long path breaks after a folder, not inside a name. */
export const PathText = ({ children }: { children: string }) =>
  children.split(/(?<=\/)/).map((part, index) => (
    <Fragment key={index}>
      {part}
      <wbr />
    </Fragment>
  ));

/** A link to a code host. The console never opens it itself, and the host is not told where the reader came from. */
export const External = ({ href, alone, children }: { href: string; alone?: boolean; children: ReactNode }) => (
  // One that stands by itself is as tall as a thumb needs it on a phone.
  <a className={alone ? 'link inline-flex min-h-[24px] flex-wrap items-center' : 'link'} href={href} target="_blank" rel="noopener noreferrer">
    {children}
    <span className="sr-only"> (opens in a new tab)</span>
  </a>
);
