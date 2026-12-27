import { lazy, Suspense, useEffect, useRef, useState } from 'react';
import type { Schemas } from '../api/client';
import { useSecretRequest } from '../api/mutations';
import { save } from '../lib/save';
import { Form, TextField } from './forms';
import { CopyButton } from './howTo';

// The generator is only needed by the few who set this up.
const QrCode = lazy(() => import('./qr').then((part) => ({ default: part.QrCode })));

const APPS = 'Authy, Google Authenticator or Microsoft Authenticator';

/** The field for the six digits of an authenticator app. A phone offers a code it knows. */
export const CodeField = ({ text = 'Code from the app' }: { text?: string }) => (
  <TextField name="code" text={text} width="w-40" autoComplete="one-time-code" numeric maxLength={16} required />
);

/** Puts the keyboard and a screen reader on what has just taken the place of something else. */
export function useFocusOnArrival<T extends HTMLElement>() {
  const place = useRef<T>(null);
  useEffect(() => {
    (place.current?.querySelector<HTMLElement>('input:not(.hidden)') ?? place.current)?.focus();
  }, []);
  return place;
}

/**
 * Two-step sign-in, from the QR code to the recovery codes. `start` holds the secret, which is in that one answer of
 * the server only, so it lives in the state of whoever shows this and is gone with it.
 */
export function TwoStepSetup({
  start,
  confirm,
  account,
  onDone,
  doneText = 'Done',
}: {
  start: Schemas['TwoStepStart'];
  confirm: (code: string) => Promise<string[]>;
  /** The username, to name the file with the recovery codes. */
  account: string;
  onDone: () => void;
  doneText?: string;
}) {
  const [codes, setCodes] = useState<string[]>();
  const request = useSecretRequest(confirm, setCodes);
  const place = useFocusOnArrival<HTMLDivElement>();
  if (codes) return <RecoveryCodes codes={codes} account={account} onDone={onDone} doneText={doneText} />;
  return (
    <div ref={place} tabIndex={-1} className="space-y-4 outline-none">
      <p className="max-w-[var(--cove-measure)] text-muted">Scan this with an app such as {APPS}.</p>
      <Suspense fallback={<div className="size-48" />}>
        <QrCode text={start.uri} label="QR code for your authenticator app" />
      </Suspense>
      <div>
        <p className="text-muted">No camera? Type this key into the app instead:</p>
        <div className="mt-1 flex flex-wrap items-center gap-3">
          <code className="font-mono break-all">{start.secret.replaceAll(/(.{4})(?=.)/g, '$1 ')}</code>
          <CopyButton text={start.secret}>Copy the key</CopyButton>
        </div>
      </div>
      <Form
        label="Confirm the code"
        submit="Switch on"
        kind="primary"
        pending={request.pending}
        doing="Checking…"
        error={request.error}
        fields={{ code_wrong: 'code' }}
        onSubmit={(values) => {
          request.send(values('code') ?? '');
          return undefined;
        }}
      >
        <CodeField text="The code the app shows now" />
      </Form>
    </div>
  );
}

/** Ten codes for the day the phone is lost. They are shown once, here, and stay nowhere in the console. */
export function RecoveryCodes({
  codes,
  account,
  onDone,
  doneText = 'Done',
}: {
  codes: string[];
  account: string;
  onDone: () => void;
  doneText?: string;
}) {
  const place = useFocusOnArrival<HTMLElement>();
  const text = codes.join('\n');
  return (
    <section ref={place} aria-label="Recovery codes" tabIndex={-1} className="space-y-4 outline-none">
      <div className="max-w-[var(--cove-measure)]">
        <p className="font-semibold">Two-step sign-in is on. Keep these recovery codes safe.</p>
        <p className="text-muted">If you lose your phone, each one signs you in once. They are not shown again.</p>
      </div>
      <ul className="panel grid gap-x-8 gap-y-1 px-4 py-3 font-mono sm:grid-cols-2">
        {codes.map((code) => (
          <li key={code} className="break-all">
            {code}
          </li>
        ))}
      </ul>
      <div className="flex flex-wrap items-center gap-2">
        <CopyButton text={text}>Copy</CopyButton>
        <button
          type="button"
          className="btn"
          onClick={() =>
            save(
              new Blob([`COVE recovery codes for ${account}\nEach one works once.\n\n${text}\n`], {
                type: 'text/plain',
              }),
              'cove-recovery-codes.txt',
            )
          }
        >
          Download
        </button>
        <button type="button" className="btn btn-primary" onClick={onDone}>
          {doneText}
        </button>
      </div>
    </section>
  );
}
