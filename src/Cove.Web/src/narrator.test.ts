import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';

/* The reader is inside COVE, so its text does not name COVE as the one who acts: "No servers checked yet",
   not "COVE has not checked any servers yet". The name stays where it is the product itself. */
const VERBS =
  /\bCOVE (?:(?:also|only|then|never|still|already) )?(?:does|did|do|cannot|can|could|knows?|knew|has|had|have|reads?|saw|sees?|shows?|showed|keeps?|kept|holds?|found|finds?|reports?|counts?|counted|checks?|checked|collects?|adds?|added|makes?|made|takes?|took|sends?|sent|gives?|gave|asks?|looks?|records?|fetch(?:es)?|encrypts?|answers?|expects?|needs?|opens?|uses?|trusts?|tests?|tried|tries|warns?|will|is|was)\b[^'"`<{\n]*/g;

/** Where COVE is the thing itself: set against another system, or the product a person signs in to. */
const KEPT = [
  /^COVE cannot reach your organization’s sign-in service/,
  /^COVE does not trust the certificate of your organization’s sign-in service/,
  /^COVE has no root administrator yet/,
  /^COVE is set up/,
  /^COVE could not be reached/,
  /^COVE never signs in to that computer/,
  // In the steps a person copies into a ticket or a mail, read outside COVE.
  /^COVE reads: /,
];

function files(folder: string): string[] {
  return readdirSync(folder, { withFileTypes: true }).flatMap((entry) => {
    const path = join(folder, entry.name);
    if (entry.isDirectory()) return entry.name === 'test' || entry.name === 'api' ? [] : files(path);
    return /\.tsx?$/.test(entry.name) && !/\.test\.tsx?$/.test(entry.name) ? [path] : [];
  });
}

/** The text of a file without its comments, as far as a pattern can tell. */
function withoutComments(code: string) {
  return code
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .split('\n')
    .map((line) => line.replace(/(^|\s)\/\/.*$/, ''))
    .join('\n');
}

describe('the text of the console', () => {
  it('does not name COVE as the one who acts', () => {
    const found = files(join(process.cwd(), 'src')).flatMap((path) =>
      [...withoutComments(readFileSync(path, 'utf8')).matchAll(VERBS)]
        .map((match) => match[0].trim())
        .filter((text) => !KEPT.some((kept) => kept.test(text)))
        .map((text) => `${path.slice(process.cwd().length + 1)}: ${text}`),
    );
    expect(found).toEqual([]);
  });

  it('would notice such a sentence', () => {
    expect('COVE has not checked any servers yet'.match(VERBS)).not.toBeNull();
    expect('COVE only reports what it sees.'.match(VERBS)).not.toBeNull();
    expect('Ask COVE AI. Set up COVE. COVE’s own certificate'.match(VERBS)).toBeNull();
  });
});
