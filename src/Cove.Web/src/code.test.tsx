import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { CODE_SCAN_ID, EARLIER_SCAN_ID, FIRST_SCAN_ID, GITHUB_HOST_ID, leftUnread, NOTHING_READ_ID } from '../mock/code.ts';
import { systemId } from '../mock/g2.ts';
import { createMock } from '../mock/handler.ts';
import type { Schemas } from './api/client';
import { nameFromFile } from './pages/code/Upload';
import { answer, nextStep } from './pages/code/words';
import { PAYROLL_PATH, problemResponse, renderApp } from './test/render';

const SCANS = '/api/v1/code-scans';
const REVIEW = `/code/${CODE_SCAN_ID}`;
const zip = () => new File(['x'], 'example-payroll.zip', { type: 'application/zip' });
const toFix = () => screen.getByRole('region', { name: 'What to fix' });
/** The section, once its rows are there. */
const table = async () => {
  await waitFor(() => expect(within(toFix()).getAllByRole('listitem').length).toBeGreaterThan(0));
  return toFix();
};
const places = () => within(toFix()).getAllByRole('listitem');
/** The finding at a file and line. */
const place = (text: string) => places().find((row) => row.textContent.includes(text));
const picture = () => screen.findByRole('list', { name: 'Where it is' });
const FINDINGS = `${SCANS}/${CODE_SCAN_ID}/findings`;
const EXTERNAL = 'https://github.com/example/payroll';

/** The sample review with parts of it changed. */
const changed = (change: (detail: Schemas['CodeScanDetail']) => void) => ({
  override: (request: Request, url: URL) =>
    url.pathname === `${SCANS}/${CODE_SCAN_ID}`
      ? createMock({ user: 'analyst.west' })
          .handle(request)
          .then(async (answer) => {
            const detail = (await answer.json()) as Schemas['CodeScanDetail'];
            change(detail);
            return Response.json(detail);
          })
      : undefined,
});
/** Only hashes and symmetric encryption in the code itself. */
const nothingToFix = (detail: Schemas['CodeScanDetail']) => {
  Object.assign(detail.summary.counts, { classical: 0, hybrid: 0, postQuantum: 0, unknown: 0, keys: 0, total: 8 });
  detail.groups = { attention: 0, quantumSafe: 0, notAtRisk: 8 };
  detail.summary.counts.weak = 0;
};
/** One of these hashes is MD5. */
const onlyWeak = (detail: Schemas['CodeScanDetail']) => {
  nothingToFix(detail);
  detail.groups = { attention: 1, quantumSafe: 0, notAtRisk: 7 };
  detail.summary.counts.weak = 1;
};

/** The sample review as one that COVE fetched itself. */
const fetched = (url = EXTERNAL) =>
  changed((detail) => {
    detail.summary.source = 'repository';
    detail.summary.repository = { url, kind: 'github', ref: '0123456789abcdef0123456789abcdef01234567' };
  });

describe('the list of code reviews', () => {
  it('says what it is for, and lists each review with its counts', async () => {
    renderApp('/code', { user: 'auditor.west' });
    const rows = within(await screen.findByRole('region', { name: 'Code reviews table' })).getAllByRole('row');
    // The newest of each project: the earlier review of the first is counted there, and has no row.
    expect(rows).toHaveLength(3);
    expect(rows[1]).toHaveTextContent(
      /PayrollSystem: Payroll · 3 earlier reviews.*Dana Whitfield13 of 201 weak today2 keys3 need a look$/,
    );
    expect(screen.getAllByRole('columnheader').map(({ textContent }) => textContent)).toEqual([
      'Project',
      'Reviewed (UTC)',
      'Not quantum-safe',
      'Keys in the code',
      'Libraries',
    ]);
    expect(
      screen.getByText('See where source code uses cryptography, and which uses are not quantum-safe.'),
    ).toBeVisible();
    // An auditor reads and does not upload.
    expect(screen.queryByRole('button', { name: 'Upload source code' })).not.toBeInTheDocument();
  });

  it('says what to upload when there is none, with the one bright button', async () => {
    renderApp('/code', { user: 'analyst.east' });
    expect(await screen.findByText('No code reviews yet')).toBeVisible();
    expect(
      screen.getByText('Upload a zip of the source code, or review a repository from GitHub or GitLab.'),
    ).toBeVisible();
    expect(screen.getByRole('button', { name: 'Upload source code' })).toHaveClass('btn-primary');
  });

  it('keeps the button quiet once there are reviews', async () => {
    renderApp('/code', { user: 'analyst.west' });
    await screen.findByRole('region', { name: 'Code reviews table' });
    expect(screen.getByRole('button', { name: 'Upload source code' })).not.toHaveClass('btn-primary');
  });

  it('says who can upload to a reader who may not', async () => {
    renderApp('/code', {
      user: 'auditor.west',
      override: (_, url) => (url.pathname === SCANS ? Response.json({ items: [], total: 0, cut: false }) : undefined),
    });
    expect(await screen.findByText('No code reviews yet')).toBeVisible();
    expect(screen.getByText(/An analyst, service owner or integration operator can upload/)).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Upload source code' })).not.toBeInTheDocument();
  });

  it.each(['/code', REVIEW])(
    'is closed at %s for a role that reads no code reviews, and asks nothing',
    async (path) => {
      const { requests } = renderApp(path, { user: 'viewer.west' });
      expect(await screen.findByText('Not included in your role')).toBeVisible();
      expect(screen.getByText(/cannot open the code reviews/)).toBeVisible();
      expect(requests.filter(({ url }) => url.includes(SCANS))).toHaveLength(0);
    },
  );
});

describe('a platform administrator', () => {
  it('finds Code in the menu, and a list without an upload', async () => {
    const { requests } = renderApp('/code', { user: 'admin.both' });
    expect(await screen.findByRole('link', { name: 'Payroll' })).toBeVisible();
    expect(screen.getAllByRole('link', { name: 'Code' }).length).toBeGreaterThan(0);
    expect(screen.queryByRole('button', { name: 'Upload source code' })).not.toBeInTheDocument();
    expect(requests.map(({ url }) => url).filter((url) => url.includes('/applications'))).toEqual([]);
  });

  it('reads the findings, follows no link that would be refused, and can delete', async () => {
    const refusals: string[] = [];
    const mock = createMock({ user: 'admin.both' });
    const { user, url } = renderApp(REVIEW, {
      user: 'admin.both',
      override: (request) =>
        mock.handle(request).then((answer) => {
          if (answer.status >= 400) refusals.push(`${answer.status} ${request.method} ${request.url}`);
          return answer;
        }),
    });
    expect(await table()).toHaveTextContent('Signature.getInstance("SHA256withECDSA")');
    await screen.findByRole('list', { name: 'Quantum-safe' });
    const links = within(screen.getByRole('main'))
      .getAllByRole('link')
      .map((link) => [link.getAttribute('href') ?? '', link.getAttribute('target'), link.getAttribute('rel')] as const);
    // Inside the console nothing but Code and the review as a CBOM. What leaves it goes to the repository, in a new tab that learns nothing.
    for (const [href] of links.filter(([href]) => href.startsWith('/'))) expect(href).toMatch(/^\/(code|cboms\/code\/[^/?]+)(\?|$)/);
    const outside = links.filter(([href]) => !href.startsWith('/'));
    // The repository, 20 places to fix and 3 that are quantum-safe.
    expect(outside).toHaveLength(24);
    for (const [href, target, rel] of outside) {
      expect(href === EXTERNAL || href.startsWith(`${EXTERNAL}/blob/`)).toBe(true);
      expect([target, rel]).toEqual(['_blank', 'noopener noreferrer']);
    }
    await user.click(screen.getByRole('button', { name: 'Delete this review' }));
    await user.click(
      within(screen.getByRole('group', { name: /Delete this review/ })).getByRole('button', {
        name: 'Delete this review',
      }),
    );
    await waitFor(() => expect(url().path).toBe('/code'));
    await screen.findByRole('region', { name: 'Code reviews table' });
    expect(refusals).toEqual([]);
  });
});

describe('uploading', () => {
  // Vitest cannot send a jsdom file, so its place in the form is taken by text. A browser sends the file itself.
  beforeEach(() => {
    const append = FormData.prototype.append;
    vi.spyOn(FormData.prototype, 'append').mockImplementation(function (
      this: FormData,
      name: string,
      value: string | Blob,
    ) {
      append.call(this, name, (typeof value === 'string' ? value : 'zip') as unknown as Blob);
    });
  });
  afterEach(() => vi.restoreAllMocks());

  it('takes a zip, a name and a system, and leads to the result', async () => {
    const { user, calls, url } = renderApp('/code', { user: 'analyst.west' });
    await user.click(await screen.findByRole('button', { name: 'Upload source code' }));
    const panel = within(await screen.findByRole('dialog', { name: 'Upload source code' }));
    await user.click(panel.getByRole('button', { name: 'Upload and review' }));
    expect(panel.getByRole('alert')).toBeVisible();
    await user.upload(panel.getByLabelText('Zip file'), zip());
    await user.clear(panel.getByLabelText('Project'));
    await user.type(panel.getByLabelText('Project'), 'Timekeeping');
    await user.click(panel.getByRole('button', { name: 'Upload and review' }));
    await user.click(await panel.findByRole('link', { name: 'Open the review' }));
    expect(url().path).toMatch(/^\/code\/.+/);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(await screen.findByRole('heading', { level: 1, name: 'Timekeeping' })).toBeVisible();
    expect(calls(SCANS).filter(({ request }) => request.method === 'POST')).toHaveLength(1);
  });

  it('says what is kept, how large a zip can be and how long it takes', async () => {
    const { user } = renderApp('/code', { user: 'analyst.west' });
    await user.click(await screen.findByRole('button', { name: 'Upload source code' }));
    expect(
      screen.getByText(
        'The code itself is not kept. Only the lines where something is found are kept, without quoted text other than algorithm names. Up to 50 MB. This can take a minute.',
      ),
    ).toBeVisible();
    expect(screen.getByLabelText('Project')).toHaveAccessibleDescription('Reviews of the same project are compared.');
    // The languages are only news when COVE could read nothing.
    expect(screen.queryByText(/A review reads Java/)).not.toBeInTheDocument();
  });

  it('gives the server’s reason when it refuses, and keeps the form', async () => {
    const { user } = renderApp('/code', {
      user: 'analyst.west',
      override: (request) => (request.method === 'POST' ? problemResponse(422, 'not_a_zip') : undefined),
    });
    await user.click(await screen.findByRole('button', { name: 'Upload source code' }));
    const panel = within(await screen.findByRole('dialog'));
    await user.upload(panel.getByLabelText('Zip file'), zip());
    await user.clear(panel.getByLabelText('Project'));
    await user.type(panel.getByLabelText('Project'), 'x');
    await user.click(panel.getByRole('button', { name: 'Upload and review' }));
    expect(await panel.findByRole('alert')).toHaveTextContent('This file was not accepted');
    expect(panel.getByLabelText('Project')).toHaveValue('x');
  });

  it('takes a dropped zip, fills in the name, and keeps a name that a person gave', async () => {
    const { user } = renderApp('/code', { user: 'analyst.west' });
    await user.click(await screen.findByRole('button', { name: 'Upload source code' }));
    const area = screen.getByRole('group', { name: 'Drop a zip here' });
    const drop = (...names: string[]) =>
      fireEvent.drop(area, { dataTransfer: { files: names.map((name) => new File(['x'], name)) } });
    const name = screen.getByLabelText('Project');
    drop('notes.txt');
    expect(within(area).getByRole('alert')).toHaveTextContent('notes.txt is not a zip file.');
    drop('a.zip', 'b.zip');
    expect(within(area).getByRole('alert')).toHaveTextContent('Drop one zip file.');
    drop('payroll-main.zip');
    expect(within(area).queryByRole('alert')).not.toBeInTheDocument();
    expect(within(area).getByRole('status')).toHaveTextContent('payroll-main.zip');
    expect(name).toHaveValue('payroll');
    drop('clock-master.zip');
    expect(name).toHaveValue('clock');
    await user.type(name, ' 2');
    drop('payroll-main.zip');
    expect(name).toHaveValue('clock 2');
  });

  it.each([
    ['payroll.zip', 'payroll'],
    ['payroll-main (1).zip', 'payroll'],
    ['example-payroll-0a1b2c3.ZIP', 'example-payroll'],
    [`payroll-${'0123456789'.repeat(4)}.zip`, 'payroll'],
    ['payroll-20261226.zip', 'payroll-20261226'],
    ['release-7.zip', 'release-7'],
  ])('names the review of %s %s', (file, name) => expect(nameFromFile(file)).toBe(name));

  it('sends the repository, and shows what is wrong with it on its field', async () => {
    const { user, calls } = renderApp('/code', { user: 'analyst.west' });
    await user.click(await screen.findByRole('button', { name: 'Upload source code' }));
    const panel = within(await screen.findByRole('dialog'));
    const send = () => user.click(panel.getByRole('button', { name: 'Upload and review' }));
    const [address, ref] = [panel.getByLabelText(/^Address/), panel.getByLabelText(/^Branch, tag or commit/)];
    expect(address).not.toBeVisible();
    await user.upload(panel.getByLabelText('Zip file'), zip());
    await user.click(panel.getByText('Link findings to a repository'));
    await user.type(ref, 'main');
    await send();
    expect(address).toHaveAccessibleDescription('Give the address too.');
    await user.type(address, 'payroll');
    await send();
    await waitFor(() => expect(address).toHaveAccessibleDescription(/This repository address cannot be used/));
    expect(panel.queryByText('This file was not accepted')).not.toBeInTheDocument();
    await user.clear(address);
    await user.type(address, EXTERNAL);
    await user.clear(ref);
    await user.type(ref, 'a..b');
    await send();
    expect(ref).toHaveAccessibleDescription(/^Use letters, digits/);
    await user.clear(ref);
    await user.type(ref, 'release/7');
    await send();
    await panel.findByRole('link', { name: 'Open the review' });
    const form = await calls(SCANS)
      .filter(({ request }) => request.method === 'POST')
      .at(-1)
      ?.request.formData();
    expect([form?.get('repository'), form?.get('ref')]).toEqual([EXTERNAL, 'release/7']);
  });

  it('gives an operator the upload and its counts, not the list or the findings', async () => {
    const { user, calls } = renderApp('/code', { user: 'operator.both' });
    await user.upload(await screen.findByLabelText('Zip file'), zip());
    await user.clear(screen.getByLabelText('Project'));
    await user.type(screen.getByLabelText('Project'), 'Clock');
    await screen.findByRole('option', { name: 'HR Portal' });
    await user.selectOptions(screen.getByLabelText(/^System/), 'HR Portal');
    await user.click(screen.getByRole('button', { name: 'Upload and review' }));
    expect(await screen.findByText(/uses of cryptography are not quantum-safe/)).toBeVisible();
    expect(screen.queryByRole('link', { name: 'Open the review' })).not.toBeInTheDocument();
    expect(calls(SCANS).every(({ request }) => request.method === 'POST')).toBe(true);
    await user.click(screen.getByRole('button', { name: 'Delete this review' }));
    await user.click(
      within(screen.getByRole('group', { name: /Delete this review and its findings/ })).getByRole('button', {
        name: 'Delete this review',
      }),
    );
    expect(await screen.findByText('Review deleted')).toBeVisible();
  });
});

describe('one review', () => {
  it('starts with the answer and what to do next, and the picture adds up to both', async () => {
    renderApp(REVIEW);
    const result = within(await screen.findByRole('region', { name: 'Result' }));
    expect(result.getByRole('heading', { level: 2 })).toHaveTextContent(
      /^13 of 20 uses of cryptography are not quantum-safe$/,
    );
    expect(
      result.getByText('Replace the 2 keys first. Then fix 14 places (13 not quantum-safe, 1 weak today) and check 4 that could not be judged.'),
    ).toBeVisible();
    // The words beside the bars are what a screen reader has of the picture.
    expect(within(await picture()).getAllByRole('button').map((row) => row.textContent)).toEqual([
      'Signatures: 4 not quantum-safe, 1 not known',
      'Encryption: 1 not quantum-safe, 3 not at risk',
      'Key exchange: 3 not quantum-safe, 1 quantum-safe',
      'TLS settings: 3 not quantum-safe, 3 not known, 2 quantum-safe',
      'Keys made: 2 not quantum-safe',
      // The one with its name in a variable is a hash all the same, and no open question.
      'Hashes: 1 weak today, 4 not at risk',
      'Keys in the code: 2 to replace',
    ]);
    expect(screen.getByText('2 keys written in the code')).toBeVisible();
  });

  it('says the problem, then the fix, then the place, and has no line where a key stands', async () => {
    renderApp(REVIEW);
    await table();
    expect(places()).toHaveLength(20);
    expect(place('ApiSecurity.java:31')?.textContent).toBe(
      'This uses RSA encryption. A quantum computer can break it. Not quantum-safe' +
        'Fix: Agree on a key with ML-KEM, then encrypt with AES-256. FIPS 203' +
        'ApiSecurity.java:31 (opens in a new tab)' +
        'Cipher wrap = Cipher.getInstance("RSA/ECB/OAEPWithSHA-256AndMGF1Padding");',
    );
    // No standard stands behind looking something up.
    expect(place('ApiSecurity.java:78')).toHaveTextContent(
      /it is set in a variable\. Not knownFix: Look up the value\. .* replacement\.ApiSecurity\.java:78/,
    );
    expect(screen.getByRole('combobox', { name: 'Verdict' })).toHaveTextContent(
      'AnyNot quantum-safeNot knownWeak todayQuantum-safeNot at risk',
    );
    const key = place('server.pem:1');
    expect(key?.textContent).toBe(
      'A private key is written in the code. Anyone who can read the code can use it. Act now' +
        'Fix: Make a new key, keep it outside the code, and stop using this one.' +
        'api/src/main/resources/server.pem:1 (opens in a new tab)This line was not kept.',
    );
    expect(key?.querySelector('code')).toBeNull();
  });

  it('is short where nothing is wrong: what it is, and where', async () => {
    renderApp(REVIEW);
    const safe = await screen.findByRole('list', { name: 'Quantum-safe' });
    expect(within(safe).getAllByRole('listitem')[0]?.textContent).toBe(
      'Key exchange · ML-KEM-768 New' +
        'api/src/main/java/example/KeyExchange.java:19 (opens in a new tab)KEM kem = KEM.getInstance("ML-KEM-768");',
    );
    expect(safe).not.toHaveTextContent('Fix:');
  });

  it('names the whole algorithm where the line that shows it was not kept', async () => {
    renderApp(REVIEW, {
      override: (request, url) =>
        url.pathname === FINDINGS
          ? createMock({ user: 'analyst.west' })
              .handle(request)
              .then(async (answered) => {
                const page = (await answered.json()) as { items: Schemas['CodeFinding'][] };
                for (const row of page.items) row.text = null;
                return Response.json(page);
              })
          : undefined,
    });
    await table();
    expect(place('ApiSecurity.java:31')).toHaveTextContent(/It names RSA\/ECB\/OAEPWithSHA-256AndMGF1Padding\.$/);
    expect(place('server.pem:1')).toHaveTextContent(/This line was not kept\.$/);
  });

  it('limits the list to the row that is chosen in the picture, and shows all of it again', async () => {
    const shown = vi.fn();
    Element.prototype.scrollIntoView = shown;
    try {
      const { user, url } = renderApp(`${REVIEW}?verdict=weak&path=nginx`);
      const row = within(await picture()).getByRole('button', { name: /^Key exchange/ });
      expect(row).toHaveAttribute('aria-pressed', 'false');
      row.focus();
      await user.keyboard('{Enter}');
      expect(row).toHaveAttribute('aria-pressed', 'true');
      expect(screen.getByRole('combobox', { name: 'What it is' })).toHaveDisplayValue('Key exchange');
      // The other filters would leave fewer places than the row says.
      expect([url().params.get('function'), url().params.get('verdict'), url().params.get('path')]).toEqual([
        'keyExchange',
        null,
        null,
      ]);
      expect(await screen.findByText(/^3 places\./)).toBeVisible();
      expect(shown).toHaveBeenCalledTimes(1);
      expect((shown.mock.contexts[0] as Element).contains(toFix())).toBe(true);
      await user.keyboard('{Enter}');
      expect(row).toHaveAttribute('aria-pressed', 'false');
      expect(url().params.get('function')).toBeNull();
      expect(await screen.findByText(/^20 places\./)).toBeVisible();
      expect(shown).toHaveBeenCalledTimes(1);
    } finally {
      Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
    }
  });

  it('shows how the reviews of the project went, and which one was not finished', async () => {
    renderApp(REVIEW);
    const list = await screen.findByRole('list', { name: 'Reviews of this project, oldest to newest' });
    const texts = [
      'Oct 6: at least 12 not quantum-safe, 1 key in the code',
      'Oct 28: 17 not quantum-safe, 3 keys in the code',
      'Nov 18: 14 not quantum-safe, 2 keys in the code',
      'Dec 2: 13 not quantum-safe, 2 keys in the code',
    ];
    expect(within(list).getAllByRole('listitem').map((row) => row.textContent)).toEqual([
      ...texts.slice(0, 3),
      `${texts[3]} (this review)`,
    ]);
    const chart = list.closest('figure') as HTMLElement;
    expect(chart.querySelectorAll('[data-point="lower bound"]')).toHaveLength(1);
    expect(chart.querySelectorAll('[data-line]')).toHaveLength(2);
    expect(chart).toHaveTextContent('Open dot: not everything was read or kept in that review, so there can be more.');
    expect(chart).not.toHaveTextContent(/rules for reading code changed/);
    const reader = within(chart).getByRole('slider', { name: 'Reviews, oldest to newest' });
    expect(reader).toHaveAttribute('aria-valuetext', texts[3]);
    fireEvent.change(reader, { target: { value: '1' } });
    expect(reader).toHaveAttribute('aria-valuetext', texts[1]);
  });

  it('says when the rules changed between the reviews, because the numbers then step for that reason too', async () => {
    renderApp(
      REVIEW,
      changed((detail) => {
        Object.assign(detail.history[0] ?? {}, { ruleSetVersion: '2026.12-5' });
      }),
    );
    const list = await screen.findByRole('list', { name: 'Reviews of this project, oldest to newest' });
    expect(list.closest('figure')).toHaveTextContent(
      'The rules for reading code changed between these reviews, so a step in the numbers can come from the rules and not from the code.',
    );
  });

  it('draws no line for keys where there never was one, and no note where all were finished', async () => {
    renderApp(
      REVIEW,
      changed((detail) => {
        for (const point of detail.history) Object.assign(point, { keys: 0, complete: true });
      }),
    );
    const list = await screen.findByRole('list', { name: 'Reviews of this project, oldest to newest' });
    const chart = list.closest('figure') as HTMLElement;
    expect(chart.querySelectorAll('[data-line]')).toHaveLength(1);
    expect(chart).not.toHaveTextContent(/key|Open dot/);
  });

  it('tells reviews of one day apart by their time', async () => {
    renderApp(
      REVIEW,
      changed((detail) => {
        detail.history = detail.history.slice(-2);
        detail.history.forEach((point, index) => (point.uploadedAt = `2026-12-02T0${index + 8}:15:00Z`));
      }),
    );
    const list = await screen.findByRole('list', { name: 'Reviews of this project, oldest to newest' });
    expect(list).toHaveTextContent(/^Dec 2 08:15: 14 .*Dec 2 09:15: 13 /);
  });

  it('has no chart over time, and no empty frame, for the only review of a project', async () => {
    renderApp(`/code/${FIRST_SCAN_ID}`);
    await picture();
    expect(screen.queryByRole('heading', { name: 'Over time' })).not.toBeInTheDocument();
    expect(screen.queryByRole('slider')).not.toBeInTheDocument();
    expect(screen.getByText('This review is not complete')).toBeVisible();
  });

  it('has no picture where nothing was found', async () => {
    renderApp(
      REVIEW,
      changed((detail) => {
        nothingToFix(detail);
        detail.byFunction = [];
      }),
    );
    await screen.findByRole('region', { name: 'Result' });
    expect(screen.queryByRole('heading', { name: 'Where it is' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Over time' })).not.toBeInTheDocument();
  });

  it('puts the keys first, and leads to them from the notice, also through a filter', async () => {
    const { user, url } = renderApp(`${REVIEW}?function=hash`);
    await table();
    expect(within(toFix()).queryByText('Keys in the code', { selector: 'span' })).not.toBeInTheDocument();
    // Not who can use them: the only key can be an encrypted one.
    expect(screen.getByText('Replace them, and keep the new ones out of the code.')).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Show them' }));
    const heading = await within(toFix()).findByText('Keys in the code', { selector: 'span' });
    await waitFor(() => expect(heading).toHaveFocus());
    expect(url().params.get('function')).toBeNull();
    const headings = within(await table()).getAllByRole('heading', { level: 3 });
    expect(headings.map(({ textContent }) => textContent)).toEqual([
      'Keys in the code · 2',
      'api/src/main/java/example/ · 5',
      'deploy/nginx/ · 3',
      'deploy/ssh/ · 1',
      'jobs/export/ · 4',
      'portal/src/ · 2',
      'services/clock/ · 3',
    ]);
    // The same place again, now that no filter is in the way.
    screen.getByRole('button', { name: 'Show them' }).focus();
    await user.click(screen.getByRole('button', { name: 'Show them' }));
    await waitFor(() => expect(heading).toHaveFocus());
  });

  it('says who brought the code, when, and that a branch moves on', async () => {
    renderApp(REVIEW);
    expect(await screen.findByText(/^System: Payroll\. Uploaded by/)).toHaveTextContent(
      /^System: Payroll\. Uploaded by Dana Whitfield on Dec 2, 2026\. Repository: github\.com\/example\/payroll.* at 0123456\.$/,
    );
    cleanup();
    renderApp(`/code/${EARLIER_SCAN_ID}`);
    expect(await screen.findByText(/^System: Payroll\. Sent by/)).toHaveTextContent(
      /Sent by a pipeline on Nov 18, 2026\. .* at release-6\. The code there may have changed since\.$/,
    );
    cleanup();
    renderApp(REVIEW, fetched());
    expect(await screen.findByText(/Fetched by Dana Whitfield on Dec 2, 2026\./)).toBeVisible();
    cleanup();
    // GitHub names the commit of a fetched archive by seven characters. It is a commit all the same.
    renderApp(
      REVIEW,
      changed((detail) => {
        detail.summary.source = 'repository';
        detail.summary.repository = { url: EXTERNAL, kind: 'github', ref: '1234567' };
      }),
    );
    expect(await screen.findByText(/Fetched by Dana Whitfield/)).toHaveTextContent(/ at 1234567\.$/);
  });

  it('does not sound like an all-clear when nothing could be read', async () => {
    renderApp(`/code/${NOTHING_READ_ID}`);
    const result = within(await screen.findByRole('region', { name: 'Result' }));
    expect(result.getByRole('heading', { level: 2 })).toHaveTextContent('None of these files could be read');
    expect(result.getByText(/^Upload code in one of these: Java, Kotlin, /)).toBeVisible();
    // Why nothing was read is the first question, so this stands open.
    expect(result.getByText('Skipped:').parentElement).toHaveTextContent(
      'Skipped: tests (12), file types a review does not read (62).',
    );
    expect(result.getByText('Skipped:')).toBeVisible();
    expect(result.queryByRole('list')).not.toBeInTheDocument();
  });

  it('says so in the list too, and not with zeros', async () => {
    renderApp('/code');
    const row = (await screen.findByRole('link', { name: 'Shift planner, Ruby' })).closest('tr');
    expect(row?.textContent.match(/Not checked/g)).toHaveLength(2);
    expect(row).not.toHaveTextContent('0None');
    // From before COVE read libraries.
    expect(row).toHaveTextContent(/Not read$/);
  });

  it('filters by verdict, kind and path in the address', async () => {
    const { user, url, calls } = renderApp(REVIEW);
    await table();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Verdict' }), 'Quantum-safe');
    expect(await screen.findByText('3 places')).toBeVisible();
    expect(within(toFix()).queryAllByRole('listitem')).toHaveLength(0);
    // The filters stand here, so the section stays, and so does the keyboard.
    expect(within(screen.getByRole('region', { name: 'What to fix' })).getByRole('combobox', { name: 'Verdict' })).toHaveFocus();
    expect(screen.getByText('Nothing to fix with these filters.')).toBeVisible();
    expect(calls(FINDINGS).at(-1)?.url.searchParams.getAll('classification')).toEqual([
      'hybrid',
      'postQuantum',
    ]);
    await user.type(screen.getByRole('searchbox', { name: 'File or folder' }), 'nginx');
    await user.click(screen.getByRole('button', { name: 'Search' }));
    expect(await screen.findByText('1 place')).toBeVisible();
    expect(url().params.get('path')).toBe('nginx');
    await user.selectOptions(screen.getByRole('combobox', { name: 'What it is' }), 'Signature');
    expect(await screen.findByText('Nothing matches these filters')).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Clear filters' }));
    expect(await screen.findByText(/^20 places\. /)).toBeVisible();
    expect(screen.getByText('· 7 places')).toBeVisible();
  });

  it('loads the next page, and says which folder is not counted to its end', async () => {
    const { user } = renderApp(REVIEW, { pageSize: 10 });
    // The two keys, and eight of the first ten rows: the others are those keys again.
    expect(await screen.findByText(/^20 places\. Showing the first \d+\./)).toBeVisible();
    const folder = (name: string) => screen.getByRole('heading', { level: 3, name: new RegExp(`^${name}`) });
    expect(folder('deploy/nginx/')).toHaveTextContent('deploy/nginx/ · 3');
    expect(folder('deploy/ssh/')).toHaveTextContent('deploy/ssh/ · 1 so far');
    await user.click(screen.getByRole('button', { name: 'Load more' }));
    await waitFor(() => expect(screen.queryByText(/Showing the first/)).not.toBeInTheDocument());
    expect(folder('deploy/ssh/')).toHaveTextContent(/· 1$/);
    expect(folder('jobs/export/')).toHaveTextContent('· 4');
  });

  it('puts what to fix first, then what is quantum-safe, then one line that loads its rows when it opens', async () => {
    const { user, calls } = renderApp(REVIEW);
    await table();
    await screen.findByRole('list', { name: 'Quantum-safe' });
    const main = screen.getByRole('main').textContent;
    const order = ['What to fix', 'Quantum-safe3 places', 'Not at risk from a quantum computer ·', 'Libraries that do cryptography'];
    const places = order.map((text) => main.indexOf(text));
    expect(places.every((place, index) => place > (places[index - 1] ?? -1))).toBe(true);
    const groups = () => calls(FINDINGS).map(({ url }) => url.searchParams.get('group'));
    expect(groups().sort()).toEqual(['attention', 'attention', 'quantumSafe']);
    await user.click(screen.getByText('Not at risk from a quantum computer', { selector: 'summary' }));
    const rest = within(await screen.findByRole('list', { name: 'Not at risk' }));
    expect(groups()).toContain('notAtRisk');
    const row = (text: string) => rest.getAllByRole('listitem').find((candidate) => candidate.textContent.includes(text));
    // Whatever the variable holds, it is a hash: no open question.
    expect(row('session.ts:35')).toHaveTextContent(/^Hash · Not named ?The algorithm is in a variable/);
    expect(row('checksum.py:6')).toBeUndefined();
  });

  it('opens the rows that are not at risk when a filter asks for them', async () => {
    renderApp(`${REVIEW}?function=hash`);
    const rest = await screen.findByRole('list', { name: 'Not at risk' });
    expect(within(rest).getAllByRole('listitem')).toHaveLength(4);
    expect(await table()).toHaveTextContent('checksum.py:6');
    expect(screen.queryByText('Nothing matches these filters')).not.toBeInTheDocument();
  });

  it('puts a weak hash under what to fix, and never calls it safe', async () => {
    const { user, url } = renderApp(REVIEW);
    await table();
    expect(place('checksum.py:6')).toHaveTextContent(
      /^MD5 is broken today: two different files can get the same MD5 value\. Weak todayFix: Use SHA-256 or SHA-3\.checksum/,
    );
    // The filters and the CSV cover a list by algorithm.
    expect(screen.queryByText('By algorithm')).not.toBeInTheDocument();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Verdict' }), 'Weak today');
    expect(await screen.findByText(/^1 place\./)).toBeVisible();
    expect(url().params.get('verdict')).toBe('weak');
    expect(screen.queryByRole('heading', { name: 'Quantum-safe' })).not.toBeInTheDocument();
    expect(screen.queryByText('Nothing matches these filters')).not.toBeInTheDocument();
  });

  it('gives no all-clear when all there is to fix is a weak hash', async () => {
    renderApp(REVIEW, changed(onlyWeak));
    const result = within(await screen.findByRole('region', { name: 'Result' }));
    expect(result.getByRole('heading', { level: 2 })).toHaveTextContent('1 use of cryptography is weak today');
    expect(result.getByText('Fix the one place below.')).toBeVisible();
    expect(screen.getByText(/^3 libraries need a look\. A review does not look inside/)).toBeVisible();
  });

  it('says what to use instead, and that it is no advice for this system', async () => {
    renderApp(REVIEW);
    await table();
    expect(place('sign.ts:10')).toHaveTextContent('Fix: Sign with ML-DSA. SLH-DSA also works. FIPS 204, FIPS 205');
    expect(screen.getByText(/The fixes are general, not advice for this system\.$/)).toBeVisible();
  });

  it('marks what is new since the review before, and links each place to its line', async () => {
    renderApp(REVIEW);
    await table();
    expect(places().filter((row) => within(row).queryByText('New')).map((row) => row.textContent)).toEqual([
      expect.stringContaining('sign.go:21'),
    ]);
    const link = screen.getByRole('link', { name: /^sign\.go:21/ });
    expect(link).toHaveAttribute(
      'href',
      `${EXTERNAL}/blob/0123456789abcdef0123456789abcdef01234567/services/clock/sign.go#L21`,
    );
    expect(link).toHaveAttribute('target', '_blank');
    expect(link).toHaveAttribute('rel', 'noopener noreferrer');
  });

  it('folds what was read under one line with its counts', async () => {
    const { user } = renderApp(REVIEW);
    const result = await screen.findByRole('region', { name: 'Result' });
    const line = within(result).getByText('What was read');
    expect(line).toHaveTextContent('What was read · 214 files, 1,386 skipped');
    expect(result).not.toHaveTextContent('so it can miss uses');
    await user.click(line);
    expect(result).toHaveTextContent('Read: Java (121), JavaScript and TypeScript (48)');
    expect(result).toHaveTextContent('Skipped: libraries, build output and generated code (1,240), tests (87)');
    expect(result).toHaveTextContent('A review reads calls and named algorithms only, so it can miss uses.');
  });

  it('shows the change since the review before, and what is gone when asked', async () => {
    const { user, calls } = renderApp(REVIEW);
    expect(
      await screen.findByText('Since the review on Nov 18: 1 new to fix, 3 new quantum-safe, 3 gone.'),
    ).toBeVisible();
    const gone = `${SCANS}/${CODE_SCAN_ID}/gone`;
    expect(calls(gone)).toHaveLength(0);
    await user.click(screen.getByText('Gone since the review before'));
    const rows = within(await screen.findByRole('region', { name: 'Gone table' })).getAllByRole('row');
    expect(rows).toHaveLength(4);
    expect(rows[1]).toHaveTextContent('jobs/export/legacy_sign.pyKey generationdsaNot quantum-safe');
  });

  it('says that a change is not exact when the two were not read the same way', async () => {
    const words = /The two reviews did not read the code the same way, so the comparison is not exact\.$/;
    renderApp(
      REVIEW,
      changed((detail) => detail.change && (detail.change.inexact = true)),
    );
    expect(await screen.findByText(/^Since the review on Nov 18/)).toHaveTextContent(words);
    cleanup();
    // The server decides: findings that were not kept are its business.
    renderApp(
      REVIEW,
      changed((detail) => (detail.summary.counts.total = 6000)),
    );
    expect(await screen.findByText(/^Since the review on Nov 18/)).not.toHaveTextContent(words);
  });

  it('leads to the earlier review, which says that there is a newer one', async () => {
    const { user, url } = renderApp(REVIEW);
    await user.click(await screen.findByText('Earlier reviews'));
    const rows = within(await screen.findByRole('region', { name: 'Earlier reviews table' })).getAllByRole('row');
    expect(rows).toHaveLength(4);
    expect(rows[1]).toHaveTextContent(/A pipeline29142$/);
    await user.click(within(rows[1] as HTMLElement).getByRole('link'));
    expect(await screen.findByText('A newer review exists')).toBeVisible();
    expect(url().path).toBe(`/code/${EARLIER_SCAN_ID}`);
    await user.click(screen.getByRole('link', { name: 'Open the one from Dec 2' }));
    await waitFor(() => expect(url().path).toBe(REVIEW));
    cleanup();
    // The first of its project compares with nothing.
    renderApp(`/code/${FIRST_SCAN_ID}`);
    expect(await screen.findByText('A newer review exists')).toBeVisible();
    expect(screen.queryByText(/^Since the review/)).not.toBeInTheDocument();
    expect(screen.queryByText('Earlier reviews')).not.toBeInTheDocument();
    expect(screen.queryByText('New')).not.toBeInTheDocument();
  });

  it('lists the libraries, those to look at first', async () => {
    renderApp(REVIEW);
    const rows = within(await screen.findByRole('region', { name: 'Libraries table' })).getAllByRole('row');
    expect(rows).toHaveLength(6);
    expect(rows[1]).toHaveTextContent(
      'com.nimbusds:nimbus-jose-jwt10.0.1Signs and checks tokens (JWT)api/pom.xmlNeeds a look',
    );
    expect(rows[2]).toHaveTextContent('paramikoNo version given');
    expect(rows[4]).toHaveTextContent('Offers quantum-safe');
    // What the project does with it is not known, so this is no verdict.
    expect(within(rows[4] as HTMLElement).getByText('Offers quantum-safe')).toHaveClass('badge-neutral');
    expect(rows[5]).toHaveTextContent('Not at risk');
    expect(screen.getByText(/A review does not look inside a library/)).toBeVisible();
  });

  it('gives no all-clear when libraries do the cryptography', async () => {
    renderApp(REVIEW, changed(nothingToFix));
    const result = within(await screen.findByRole('region', { name: 'Result' }));
    expect(result.getByRole('heading', { level: 2 })).toHaveTextContent(/^No quantum risk found in this code$/);
    expect(
      result.getByText('Nothing needs fixing in the files that were read, but 3 libraries need a look.'),
    ).toBeVisible();
    // Said once.
    expect(screen.queryByText(/^3 libraries need a look/)).not.toBeInTheDocument();
    // They are what to look at, so they come before the folds.
    const main = screen.getByRole('main').textContent;
    expect(main.indexOf('Libraries that do cryptography')).toBeLessThan(main.indexOf('Not at risk from a quantum'));
    expect(screen.queryByRole('heading', { name: 'What to fix' })).not.toBeInTheDocument();
  });

  it('says that nothing was found in the libraries, or that they were not read', async () => {
    const none = (version: string | null) =>
      changed((detail) => {
        nothingToFix(detail);
        Object.assign(detail, { libraries: [], libraryListVersion: version });
        detail.summary.libraries = { publicKey: 0, postQuantum: 0, notAtRisk: 0 };
      });
    renderApp(REVIEW, none('2026.12-1'));
    expect(
      await screen.findByRole('heading', { name: 'No use of cryptography that a quantum computer could break' }),
    ).toBeVisible();
    expect(screen.getByText('No known cryptography library in files such as package.json or pom.xml.')).toBeVisible();
    cleanup();
    renderApp(REVIEW, none(null));
    expect(await screen.findByText(/This review did not check libraries/)).toBeVisible();
  });

  it('is reviewed again with its name, system and repository filled in', async () => {
    const { user } = renderApp(REVIEW, { user: 'analyst.west' });
    await user.click(await screen.findByRole('button', { name: 'Review again' }));
    const panel = within(await screen.findByRole('dialog', { name: 'Review again' }));
    expect(panel.getByLabelText('Project')).toHaveValue('Payroll');
    expect(panel.getByLabelText(/^System/)).toHaveDisplayValue('Payroll');
    expect(panel.getByLabelText(/^Address/)).toHaveValue(EXTERNAL);
    // The commit of the last zip is not the commit of the next one.
    expect(panel.getByLabelText(/^Branch, tag or commit/)).toHaveValue('');
    await user.upload(panel.getByLabelText('Zip file'), zip());
    expect(panel.getByLabelText('Project')).toHaveValue('Payroll');
  });

  it('does not fill in a system that was retired since, so the next review is not refused for it', async () => {
    const { user } = renderApp(REVIEW, {
      user: 'analyst.west',
      override: (_, url) => (url.pathname.endsWith('/code-scans/systems') ? Response.json({ items: [] }) : undefined),
    });
    await user.click(await screen.findByRole('button', { name: 'Review again' }));
    const panel = within(await screen.findByRole('dialog', { name: 'Review again' }));
    await waitFor(() => expect(panel.getByLabelText(/^System/)).toHaveDisplayValue('None'));
    expect(within(panel.getByLabelText(/^System/)).queryByRole('option', { name: 'Payroll' })).not.toBeInTheDocument();
  });

  it('is fetched again where it was fetched, with the host, repository, name and system filled in', async () => {
    const { user, calls } = renderApp(REVIEW, { user: 'analyst.west', ...fetched() });
    await user.click(await screen.findByRole('button', { name: 'Review again' }));
    const panel = within(await screen.findByRole('dialog', { name: 'Review again' }));
    expect(await panel.findByRole('textbox', { name: 'Repository' })).toHaveValue('example/payroll');
    expect(panel.getByLabelText('From')).toHaveDisplayValue('GitHub');
    expect(panel.getByLabelText(/^Project/)).toHaveValue('Payroll');
    expect(panel.getByLabelText(/^System/)).toHaveDisplayValue('Payroll');
    expect(panel.getByLabelText(/^Branch, tag or commit/)).toHaveValue('');
    expect(panel.queryByLabelText('Zip file')).not.toBeInTheDocument();
    await user.click(panel.getByRole('button', { name: 'Fetch and review' }));
    expect(await panel.findByRole('link', { name: 'Open the review' })).toBeVisible();
    const sent = calls(`${SCANS}/from-repository`).at(-1)?.request;
    expect(await sent?.json()).toEqual({
      codeHostId: GITHUB_HOST_ID,
      repository: 'example/payroll',
      name: 'Payroll',
      systemId: systemId('Payroll'),
    });
  });

  it('is uploaded again when its code host is gone', async () => {
    const { user } = renderApp(REVIEW, {
      user: 'analyst.west',
      ...fetched('https://github.com.example.test/example/payroll'),
    });
    await user.click(await screen.findByRole('button', { name: 'Review again' }));
    const panel = within(await screen.findByRole('dialog', { name: 'Review again' }));
    expect(await panel.findByLabelText('Zip file')).toBeInTheDocument();
    expect(panel.getByLabelText('Project')).toHaveValue('Payroll');
  });

  it('is not reviewed again by a reader who may not upload', async () => {
    renderApp(REVIEW, { user: 'auditor.west' });
    await table();
    expect(screen.queryByRole('button', { name: 'Review again' })).not.toBeInTheDocument();
  });

  it('is downloaded by who may take files out, and by nobody else', async () => {
    const { user, calls } = renderApp(REVIEW, { user: 'auditor.west' });
    const names: string[] = [];
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:x', revokeObjectURL: () => undefined }));
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      names.push(this.download);
    });
    await user.click(await screen.findByRole('button', { name: 'Download CSV' }));
    await waitFor(() => expect(names).toHaveLength(1));
    await user.click(screen.getByRole('button', { name: 'Download SARIF' }));
    await waitFor(() => expect(names).toHaveLength(2));
    await user.click(screen.getByRole('button', { name: 'Download CBOM' }));
    await waitFor(() =>
      expect(names).toEqual([
        'cove-code-payroll-2026-12-02.csv',
        'cove-code-payroll-2026-12-02.sarif',
        'cove-cbom-payroll-0123456-2026-12-02.cdx.json',
      ]),
    );
    expect(calls(`${SCANS}/${CODE_SCAN_ID}/export`).map(({ url }) => url.searchParams.get('format'))).toEqual([
      'csv',
      'sarif',
    ]);
    // The file of the CBOM page. The one of the review counts by algorithm only, so its numbers are others.
    expect(calls(`/api/v1/cboms/code/${CODE_SCAN_ID}/export`)).toHaveLength(1);
    click.mockRestore();
    cleanup();
    renderApp(REVIEW, { user: 'owner.west' });
    await table();
    expect(screen.queryByRole('button', { name: /^Download/ })).not.toBeInTheDocument();
  });

  it('opens as a CBOM, also for who may not take files out', async () => {
    renderApp(REVIEW, { user: 'owner.west' });
    const link = await screen.findByRole('link', { name: 'Open as cryptography list (CBOM)' });
    expect(link.getAttribute('href')).toMatch(new RegExp(`^/cboms/code/${CODE_SCAN_ID}(\\?|$)`));
    cleanup();
    // Nothing found is nothing to list.
    renderApp(`/code/${NOTHING_READ_ID}`);
    await screen.findByRole('region', { name: 'Result' });
    expect(screen.queryByRole('link', { name: 'Open as cryptography list (CBOM)' })).not.toBeInTheDocument();
  });

  it('can be deleted by who uploaded it, and by nobody else', async () => {
    const { user, url } = renderApp(REVIEW, { user: 'owner.west' });
    await user.click(await screen.findByRole('button', { name: 'Delete this review' }));
    await user.click(
      within(screen.getByRole('group', { name: /Delete this review/ })).getByRole('button', {
        name: 'Delete this review',
      }),
    );
    await waitFor(() => expect(url().path).toBe('/code'));
    await screen.findByRole('region', { name: 'Code reviews table' });
    // The project's earlier review takes its place in the list.
    const left = screen.getByRole('link', { name: 'Payroll' });
    expect(new URL((left as HTMLAnchorElement).href).pathname).toBe(`/code/${EARLIER_SCAN_ID}`);
  });

  it('offers no delete to another reader', async () => {
    renderApp(REVIEW, { user: 'analyst.west' });
    await table();
    expect(screen.queryByRole('button', { name: 'Delete this review' })).not.toBeInTheDocument();
  });

  it('says not found for a review that does not exist', async () => {
    renderApp('/code/00000000-0000-4000-8000-000000009999');
    expect(await screen.findByText('Not found')).toBeVisible();
    expect(screen.getByText(/this code review/)).toBeVisible();
  });
});

describe('the answer and what to do next', () => {
  const NONE = { classical: 0, hybrid: 0, postQuantum: 0, symmetric: 0, hash: 0, unknown: 0, keys: 0, weak: 0 };
  const scan = (counts: Partial<Schemas['CodeCounts']>, publicKey = 0, more: Partial<Schemas['CodeScan']> = {}) => {
    const all = { ...NONE, ...counts };
    return {
      filesRead: 12,
      libraryListVersion: '2026.12-2',
      libraries: { publicKey, postQuantum: 0, notAtRisk: 0 },
      ...more,
      // The weak ones are among the hashes and ciphers already.
      counts: { ...all, total: Object.values(all).reduce((sum, count) => sum + count, 0) - all.weak },
    } as Schemas['CodeScan'];
  };
  const CLEAN = 'Nothing needs fixing in the files that were read';
  it.each([
    [
      scan({ keys: 2, classical: 13, hash: 1, weak: 1, unknown: 4 }, 3),
      '13 of 17 uses of cryptography are not quantum-safe',
      'Replace the 2 keys first. Then fix 14 places (13 not quantum-safe, 1 weak today) and check 4 that could not be judged.',
    ],
    [
      scan({ keys: 1, classical: 1 }),
      '1 of 1 use of cryptography is not quantum-safe',
      'Replace the key first. Then fix 1 place.',
    ],
    [
      scan({ keys: 1, unknown: 1 }),
      '1 of 1 use of cryptography is not known',
      'Replace the key first. Then check 1 place that could not be judged.',
    ],
    [
      scan({ keys: 1, hybrid: 2 }, 3),
      'No quantum risk found in this code',
      'Replace the key first. Then check 3 libraries.',
    ],
    [
      scan({ keys: 2, hybrid: 2 }),
      'All 2 uses of cryptography are quantum-safe',
      'Replace the 2 keys. Nothing else needs fixing in the files that were read.',
    ],
    [
      scan({ classical: 4, unknown: 2 }),
      '4 of 6 uses of cryptography are not quantum-safe',
      'Fix 4 places, then check 2 that could not be judged.',
    ],
    [
      scan({ classical: 4 }, 3),
      '4 of 4 uses of cryptography are not quantum-safe',
      'Fix the 4 places below.',
    ],
    [
      scan({ hash: 1, weak: 1 }),
      '1 use of cryptography is weak today',
      'Fix the one place below.',
    ],
    [
      // The headline counts 2 and the list holds 4: the line says how they add up.
      scan({ classical: 2, hybrid: 1, hash: 1, symmetric: 1, weak: 2 }),
      '2 of 3 uses of cryptography are not quantum-safe',
      'Fix the 4 places below (2 not quantum-safe, 2 weak today).',
    ],
    [
      scan({ unknown: 3 }),
      '3 of 3 uses of cryptography are not known',
      'Check the 3 places below that could not be judged.',
    ],
    [
      scan({ unknown: 1, hybrid: 1 }),
      '1 of 2 uses of cryptography is not known',
      'Check the one place below that could not be judged.',
    ],
    [
      scan({ hybrid: 1 }, 1),
      'No quantum risk found in this code',
      `${CLEAN}, but 1 library needs a look.`,
    ],
    [
      scan({ hash: 2 }),
      'No use of cryptography that a quantum computer could break',
      `${CLEAN}.`,
    ],
    [
      scan({ postQuantum: 1 }),
      'The one use of cryptography is quantum-safe',
      `${CLEAN}.`,
    ],
    [
      scan({}),
      'No cryptography found in 12 files',
      `${CLEAN}.`,
    ],
    [
      scan({}, 0, { libraryListVersion: null }),
      'No cryptography found in 12 files',
      `${CLEAN}. Review the code again to check its libraries too.`,
    ],
    [
      scan({}, 0, { filesRead: 0 }),
      'None of these files could be read',
      'Upload code in one of these: Java, Kotlin, Python, C#, C, C++, Go, JavaScript, TypeScript and the configuration of common servers.',
    ],
  ])('case %#', (review, first, next) => {
    expect(answer(review)).toBe(first);
    expect(nextStep(review, review.counts.total)).toBe(next);
  });

  it.each([
    [scan({ classical: 6000 }), 'Fix the 6,000 places.', 'Fix the 6,000 places below.'],
    [scan({ unknown: 6000 }), 'Check the 6,000 places that could not be judged.', 'Check the 6,000 places below that could not be judged.'],
  ])('does not point at places COVE did not keep, case %#', (review, some, all) => {
    expect(nextStep(review, 5000)).toBe(some);
    expect(nextStep(review, 6000)).toBe(all);
  });

  it.each([
    [null, false],
    ['The scan stopped after 60 seconds, so some files were not read.', true],
    ['COVE could not read 1 dependency file, so libraries can be missing.', false],
    ['COVE keeps 5,000 findings of one scan. It counted 6,000. COVE could not read 1 dependency file, so libraries can be missing.', true],
  ])('has a sample that calls a review incomplete as the server does: %s', (reason, unread) => {
    expect(leftUnread(reason)).toBe(unread);
  });

  it('says how many findings the picture leaves out, and only then', async () => {
    renderApp(
      REVIEW,
      changed(({ summary }) => {
        summary.counts.total += 1000;
      }),
    );
    expect(await screen.findByText(/The picture and the list leave out 1,000 findings\.$/)).toBeVisible();
    cleanup();
    renderApp(REVIEW);
    await screen.findByRole('list', { name: 'Where it is' });
    expect(screen.queryByText(/leave out/)).not.toBeInTheDocument();
  });
});

describe('the page of a service', () => {
  it('has one line about the newest code review of its system', async () => {
    renderApp(PAYROLL_PATH);
    const link = await screen.findByRole('link', { name: 'Payroll' });
    expect(link.getAttribute('href')).toMatch(new RegExp(`^${REVIEW}`));
    expect(link.closest('p')).toHaveTextContent(
      'Code review Payroll, Dec 2: 13 of 20 uses of cryptography are not quantum-safe. 2 keys written in the code.',
    );
  });

  it('does not end a sentence twice when only libraries need a look', async () => {
    renderApp(PAYROLL_PATH, {
      override: (request, url) =>
        url.pathname === SCANS
          ? createMock({ user: 'analyst.west' })
              .handle(request)
              .then(async (answer) => {
                const page = (await answer.json()) as { items: Schemas['CodeScan'][] };
                for (const { counts } of page.items)
                  Object.assign(counts, { classical: 0, unknown: 0, weak: 0, keys: 1 });
                return Response.json(page);
              })
          : undefined,
    });
    expect((await screen.findByRole('link', { name: 'Payroll' })).closest('p')).toHaveTextContent(
      /Dec 2: No quantum risk found in this code\. 3 libraries need a look\. 1 key written in the code\.$/,
    );
  });

  it('asks for none where the role reads no code reviews', async () => {
    const { requests } = renderApp(PAYROLL_PATH, { user: 'viewer.west' });
    await screen.findByRole('heading', { level: 1, name: 'Payroll' });
    expect(requests.filter(({ url }) => url.includes(SCANS))).toHaveLength(0);
  });
});
