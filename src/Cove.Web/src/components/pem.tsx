import { useId, useRef, useState } from 'react';
import { ApiProblem } from '../api/client';
import { useFieldProblem } from './forms';

/** What the server takes, in KB. Anything larger is refused here, before it is sent or even read. */
export const MOST_KB = { chain: 64, key: 64, pkcs12: 128, authorities: 240 };

const tooLarge = (what: string, most: number) => `${what} is larger than ${most} KB, the most this field takes.`;

const hasKey = (text: string) => text.includes('PRIVATE KEY-----');

/** Why this text cannot be sent as certificates, if it cannot. The field has taken a key out before this. */
export const textProblem = (text: string, most: number) =>
  hasKey(text) ? KEY_IN_TEXT : text.length > most * 1024 ? tooLarge('This', most) : undefined;

const KEY_IN_TEXT = 'This text holds a private key, so it was not sent. Put in only certificates here.';

/** The bytes as text, for JSON. */
export function base64(bytes: Uint8Array): string {
  let text = '';
  for (const byte of bytes) text += String.fromCharCode(byte);
  return btoa(text);
}

/** The place of the first byte inside a DER value that starts at `at`, and of the first one after it. */
function der(bytes: Uint8Array, at: number) {
  const first = bytes[at + 1] ?? 0;
  const more = first > 0x7f ? first & 0x7f : 0;
  const start = at + 2 + more;
  const size = more ? bytes.slice(at + 2, start).reduce((sum, byte) => sum * 256 + byte, 0) : first;
  return { start, end: start + size };
}

/**
 * What a file of bytes is. A certificate is a sequence of two sequences and its signature. A key starts with its version
 * number instead, as a PKCS #12 file does, and a key with a passphrase goes on with its encrypted bytes.
 */
function kindOf(bytes: Uint8Array): 'certificate' | 'key' | 'other' {
  const { start } = der(bytes, 0);
  if (bytes[start] === 0x02) return 'key';
  if (bytes[start] !== 0x30) return 'other';
  const next = bytes[der(bytes, start).end];
  return next === 0x30 ? 'certificate' : next === 0x04 ? 'key' : 'other';
}

/** The refusal the server would give, for a file that is not sent to it. */
const refuse = (code: string, detail: string) => new ApiProblem(422, { code, title: 'Not a certificate', detail });

/**
 * A certificate file as text. Windows saves many as bytes (.cer, DER), which start with 0x30: those get their BEGIN and
 * END lines here, because COVE reads text. A file with a private key is refused, in text or in bytes, and so its key is
 * neither shown nor sent.
 */
export async function certificateText(file: File): Promise<string> {
  const bytes = new Uint8Array(await file.arrayBuffer());
  const text = new TextDecoder().decode(bytes).trim();
  const kind = bytes[0] === 0x30 ? kindOf(bytes) : hasKey(text) ? 'key' : 'text';
  if (kind === 'key')
    throw refuse(
      'private_key_here',
      `“${file.name}” holds a private key, so it was not added. Choose only certificates.`,
    );
  if (kind === 'other')
    throw refuse('no_certificate', `“${file.name}” is not a certificate. Choose a .pem, .crt or .cer file.`);
  if (kind === 'text') return text;
  const lines = base64(bytes).match(/.{1,64}/g) ?? [];
  return ['-----BEGIN CERTIFICATE-----', ...lines, '-----END CERTIFICATE-----'].join('\n');
}

/** Certificates as text: pasted, or read from the files a person chooses, one after the other. */
export function CertificateField({
  name,
  text,
  most,
  note,
}: {
  name: string;
  text: string;
  /** In KB. */
  most: number;
  note?: string;
}) {
  const { attributes, message, clear } = useFieldProblem(name);
  const area = useRef<HTMLTextAreaElement>(null);
  const [failed, setFailed] = useState<string>();
  const id = useId();
  async function add(files: File[]) {
    setFailed(undefined);
    const large = files.find(({ size }) => size > most * 1024);
    if (large) return setFailed(tooLarge(`“${large.name}”`, most));
    let texts: string[];
    try {
      texts = await Promise.all(files.map(certificateText));
    } catch (error) {
      const why = error instanceof ApiProblem ? error.detail : undefined;
      return setFailed(why ?? 'This browser could not read the file. Choose it again.');
    }
    if (area.current) area.current.value = [area.current.value.trim(), ...texts].filter(Boolean).join('\n');
    clear();
  }
  return (
    <div className="field-box w-full max-w-2xl space-y-2">
      <label className="block">
        <span className="field-label">{text}</span>
        <textarea
          ref={area}
          className="field block w-full font-mono text-xs"
          rows={8}
          name={name}
          required
          spellCheck={false}
          autoComplete="off"
          placeholder="-----BEGIN CERTIFICATE-----"
          onChange={(event) => {
            // A key that was pasted does not stay on the screen either.
            const key = hasKey(event.target.value);
            if (key) event.target.value = '';
            setFailed(key ? KEY_IN_TEXT : undefined);
          }}
          {...(note && { 'aria-describedby': id })}
          {...attributes}
        />
      </label>
      {message}
      {note && (
        <p id={id} className="text-xs text-muted">
          {note}
        </p>
      )}
      <label className="block">
        <span className="field-label">Or choose files</span>
        <input
          type="file"
          multiple
          accept=".pem,.crt,.cer,.cert,.txt"
          className="field max-w-full"
          onChange={(event) => {
            const input = event.target;
            void add([...(input.files ?? [])]).finally(() => {
              // Empty again, so that the same file can be chosen once more.
              input.value = '';
            });
          }}
        />
      </label>
      {failed && (
        <p role="alert" className="field-problem">
          {failed}
        </p>
      )}
    </div>
  );
}

/** One file that is sent and never shown, such as a key. The caller holds it only while the form is open. */
export function FileField({
  name,
  text,
  accept,
  onFile,
}: {
  name: string;
  text: string;
  accept: string;
  onFile: (file: File | undefined) => void;
}) {
  const { attributes, message } = useFieldProblem(name);
  return (
    <div className="field-box w-full">
      <label className="block">
        <span className="field-label">{text}</span>
        <input
          type="file"
          name={name}
          accept={accept}
          className="field max-w-full"
          onChange={(event) => onFile(event.target.files?.[0])}
          {...attributes}
        />
      </label>
      {message}
    </div>
  );
}

/** Why this file cannot be sent, if it cannot. */
export const fileProblem = (name: string, file: File | undefined, most: number) =>
  !file
    ? { field: name, message: 'Choose the file.' }
    : file.size > most * 1024
      ? { field: name, message: tooLarge(`“${file.name}”`, most) }
      : undefined;
