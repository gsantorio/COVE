import {
  createContext,
  use,
  useEffect,
  useId,
  useRef,
  useState,
  type ChangeEvent,
  type ReactNode,
  type SubmitEvent,
} from 'react';
import { ApiProblem } from '../api/client';
import { useRefreshSite } from '../api/mutations';
import { plural } from '../lib/format';
import { parseScopeText, useUrlState } from '../lib/scope';
import { ActionButton, ASK_FOR_ACCESS, Notice } from './ui';

/** The one-line meaning of a refusal. The server's own explanation is shown under it. */
const REFUSALS: Record<string, string> = {
  self_approval: 'A different person has to decide this',
  stale_evidence: 'Not verified: not enough fresh evidence after the change',
  verification_failed: 'Not verified: evidence after the change still fails the rule',
  not_authorized_to_verify: 'Your role cannot verify changes',
  forbidden: 'Not included in your role',
  stale_version: 'Someone else changed this record first',
  invalid_transition: 'This step is not possible from the current status',
  change_not_recorded: 'No change is recorded yet',
  already_decided: 'This is already decided',
  exception_exists: 'An exception is already requested or approved',
  exclusion_exists: 'An exclusion is already requested or approved',
  policy_not_active: 'This policy version is not active',
  snapshot_required: 'Choose a snapshot for a simulation',
  source_paused: 'The connection is paused',
  source_stopped: 'The source stopped and needs reconciliation',
  not_a_pull_source: 'This connection receives files',
  report_not_ready: 'The report is not ready yet',
  prerequisite_open: 'Not done: a prerequisite is still open',
  responsibility_unassigned: 'Not done: a path step has no customer or provider responsibility',
  dependency_cycle: 'These milestones would wait for each other',
  incomplete_obligation: 'The obligation is not complete enough to approve',
  obligation_not_approved: 'The obligation has no approved version',
  invalid_effective_date: 'The start date is too early',
  invalid_window: 'The maintenance window is not valid',
  shared_or_service: 'A line belongs to a shared upgrade or to one service',
  already_exists: 'This key is already in use',
  invalid_rules: 'The rule document was not accepted',
  merge_exists: 'One of these machines is already merged',
  already_reversed: 'This merge is already reversed',
  code_in_use: 'This connection code is already in use',
  invalid_configuration: 'The configuration was not accepted',
  secret_in_configuration: 'The configuration must not hold a credential',
  credential_not_stored: 'That credential is not stored yet. Nothing was saved',
  compressed_file: 'This file is compressed',
  sign_in_wait: 'Too many tries',
  rate_limited: 'Too many tries',
  sign_in_failed: 'You are not signed in',
  temporary_password_expired: 'This temporary password has expired',
  already_set_up: 'COVE is set up already',
  root_needed: 'Only the root administrator can do this',
  root_protected: 'The root administrator stays as it is',
  own_account: 'Not on your own account',
  provider_account: 'This account belongs to a sign-in provider',
  two_step_required: 'Two-step sign-in stays on',
  username_taken: 'This username is in use',
  code_taken: 'This short name is in use',
  issuer_in_use: 'People already sign in through this address',
  provider_from_settings: 'This provider is set on the server',
  mapping_exists: 'This group has that role already',
  other_key: 'Not accepted: the key is a different one',
  other_names: 'Not accepted: the names are different',
  no_names: 'Not accepted: it has no names',
  not_for_servers: 'Not accepted: it is not for a server',
  broken_chain: 'Not accepted: the chain is broken',
  is_authority: 'This is the certificate of an authority',
  not_an_authority: 'This is not the certificate of an authority',
  private_key_here: 'There is a private key in it',
  already_stored: 'This certificate is already stored',
  already_there: 'Already trusted',
  other_address: 'It is not for this address',
  account_changed: 'Not saved yet',
  value_required: 'Not saved: one setting did not arrive',
  disabled_provider_account: 'This account was not deleted',
  unknown_code_host: 'This connection is gone',
  code_scan_busy: 'Another code review is still running',
  payload_too_large: 'Too large to read',
  code_host_refused: 'This repository could not be read',
  code_host_unreachable: 'The server did not answer',
  code_host_redirect_refused: 'The server redirected to another address',
  network: 'COVE could not be reached',
};

/** What to say in place of the server's own explanation, where that speaks to a program and not to a person. */
const IN_PLAIN_WORDS: Record<string, string> = {
  value_required: 'Load this page again, then save once more.',
  disabled_provider_account: 'Keep this account switched off to keep this person out.',
};

/** A request whose refusals are explained in words that fit what was just tried, for the codes that `words` has. */
export async function explained<Result>(request: Promise<Result>, words: Readonly<Record<string, string>>) {
  try {
    return await request;
  } catch (error) {
    if (!(error instanceof ApiProblem) || !words[error.code]) throw error;
    const { status, message, code, traceId, retryAfterSeconds } = error;
    throw new ApiProblem(status, { title: message, code, detail: words[code], traceId, retryAfterSeconds });
  }
}

/** Why the server did not apply a change. Never silent, and never shown as a loading failure. */
export function Refusal({ error, action }: { error: unknown; action?: ReactNode }) {
  if (!error) return null;
  const problem = error instanceof ApiProblem ? error : undefined;
  // What another server refused is no fault of COVE either.
  const refused = problem && ((problem.status >= 400 && problem.status < 500) || problem.code.startsWith('code_host_'));
  if (problem?.retryAfterSeconds !== undefined)
    return (
      <Notice alert tone="warn" title="Too many tries">
        Wait {waitText(problem.retryAfterSeconds)}, then try again.
      </Notice>
    );
  return (
    <Notice
      alert
      tone={refused ? 'warn' : 'bad'}
      title={(problem && REFUSALS[problem.code]) ?? (refused ? 'The change was refused' : 'The change failed')}
      action={action}
    >
      {problem
        ? (IN_PLAIN_WORDS[problem.code] ?? problem.detail ?? problem.message)
        : 'No change was reported. Try again.'}
      {problem?.code === 'forbidden' && ` ${ASK_FOR_ACCESS}`}
      {problem && problem.code !== 'forbidden' && <span className="block text-xs">Code: {problem.code}</span>}
    </Notice>
  );
}

/** "10 minutes", rounded up, so that nobody is told to try too early. */
const waitText = (seconds: number) =>
  seconds < 60 ? plural(seconds, 'second') : plural(Math.ceil(seconds / 60), 'minute');

/** A refusal with the way out of a concurrent change: read the current version, then decide again. */
export function MutationRefusal({ mutation }: { mutation: { error: unknown; reset: () => void } }) {
  const refresh = useRefreshSite();
  const { error, reset } = mutation;
  const stale = error instanceof ApiProblem && error.code === 'stale_version';
  return <Refusal error={error} action={stale && <LoadCurrent load={() => refresh().then(reset)} />} />;
}

/** The way out of a concurrent change. */
export function LoadCurrent({ load }: { load: () => Promise<unknown> }) {
  const [pending, setPending] = useState(false);
  return (
    <ActionButton
      pending={pending}
      doing="Loading…"
      onClick={() => {
        setPending(true);
        void load().finally(() => setPending(false));
      }}
    >
      Load the current version
    </ActionButton>
  );
}

export type Values = (name: string) => string | undefined;

/** What is wrong with the input: a sentence, or the field it is about with the sentence to show under it. */
export type Problem = string | { field: string; message: string } | undefined;

const FieldProblem = createContext<{ field: string; message: string; id: string; clear: () => void } | undefined>(
  undefined,
);

/** For a field of a `Form`: the attributes that mark it as wrong, and the reason to show under it. */
export function useFieldProblem(name: string) {
  const problem = use(FieldProblem);
  const wrong = problem?.field === name;
  return {
    // `data-explains` tells the form that this field shows its own problem.
    attributes: { 'data-explains': true, ...(wrong && { 'aria-invalid': true, 'aria-describedby': problem.id }) },
    message: wrong && (
      <p id={problem.id} role="alert" className="field-problem">
        {problem.message}
      </p>
    ),
    /** For a field that is filled in by something other than typing, which tells the form nothing. */
    clear: () => wrong && problem.clear(),
  };
}

type Control = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;
const isControl = (element: unknown): element is Control =>
  element instanceof HTMLInputElement || element instanceof HTMLSelectElement || element instanceof HTMLTextAreaElement;

/**
 * The browser's own check of required fields and formats, in the console's words where there are any. Input that the
 * browser cannot read at all always stops here: the page would be given an empty field, and take it for one.
 */
function firstInvalid(form: HTMLFormElement, wholeNumbers: boolean): Problem {
  const control = [...form.elements]
    .filter(isControl)
    .find(({ validity }) => !validity.valid && !(wholeNumbers && validity.stepMismatch));
  if (!control) return undefined;
  const message = !control.validity.valueMissing
    ? control.validationMessage || 'This value cannot be used.'
    : control instanceof HTMLSelectElement
      ? 'Choose one.'
      : control.type === 'checkbox'
        ? 'Tick this box to go on.'
        : 'Fill this in.';
  return { field: control.name, message };
}

/**
 * Whether the open request was started by this control. Several controls of one record often share one request, and
 * only the one that was pressed may say that it is working. The others only wait.
 */
function useStartedHere(pending: boolean): [mine: boolean, start: () => void] {
  const [started, setStarted] = useState(false);
  const [before, setBefore] = useState(pending);
  if (before !== pending) {
    setBefore(pending);
    if (!pending) setStarted(false);
  }
  return [started && pending, () => setStarted(true)];
}

/** Shows the field that is wrong and puts the keyboard in it. A password that was not right does not stay in the page. */
function bringTo(control: HTMLElement) {
  const fold = control.closest('details');
  if (fold) fold.open = true;
  if (control instanceof HTMLInputElement && control.autocomplete === 'current-password') control.value = '';
  control.focus();
}

const NO_FIELDS: Readonly<Record<string, string>> = {};
const SUBMIT = { plain: 'btn', primary: 'btn btn-primary', danger: 'btn btn-danger' };

/**
 * A form that reads its fields on submit. What `onSubmit` returns is the problem with the input: with the name of a
 * field it is shown under that field, which gets the focus; a sentence alone is shown above the button.
 */
export function Form({
  onSubmit,
  submit,
  pending = false,
  doing,
  kind = 'plain',
  wholeNumbers = false,
  error,
  fields = NO_FIELDS,
  children,
  label,
}: {
  onSubmit: (values: Values) => Problem;
  submit: string;
  /** While a request of this form, or of one it shares its request with, is open. */
  pending?: boolean;
  /** What the button says while its own request is open. */
  doing?: string;
  /** `primary` only where this form is the one job of its page or panel; `danger` where it takes something away. */
  kind?: keyof typeof SUBMIT;
  /** `onSubmit` itself refuses a number that is not whole, so its sentence is shown and not the browser's. */
  wholeNumbers?: boolean;
  /** Why the server refused what was sent. Shown above the button, or under the field that `fields` names for its code. */
  error?: unknown;
  fields?: Readonly<Record<string, string>>;
  children?: ReactNode;
  label: string;
}) {
  const [problem, setProblem] = useState<Problem>();
  const [answered, setAnswered] = useState<unknown>();
  const at = error instanceof ApiProblem ? fields[error.code] : undefined;
  if (error !== answered) {
    setAnswered(error);
    if (error instanceof ApiProblem && at) setProblem({ field: at, message: error.detail ?? error.message });
  }
  const [mine, start] = useStartedHere(pending);
  const form = useRef<HTMLFormElement>(null);
  const id = useId();
  const inField = typeof problem === 'object' ? problem : undefined;

  function handle(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const found =
      firstInvalid(event.currentTarget, wholeNumbers) ??
      onSubmit((name) => {
        const value = data.get(name);
        if (typeof value !== 'string') return undefined;
        const field = event.currentTarget.elements.namedItem(name);
        // A password is taken as typed: a space at its end belongs to it.
        return (field instanceof HTMLElement && field.dataset.exact ? value : value.trim()) || undefined;
      });
    if (typeof found !== 'object') {
      setProblem(found);
      if (!found) start();
      return;
    }
    const control = event.currentTarget.elements.namedItem(found.field);
    setProblem(control instanceof HTMLElement && control.dataset.explains ? found : found.message);
  }

  useEffect(() => {
    const control = inField && form.current?.elements.namedItem(inField.field);
    if (!(control instanceof HTMLElement)) return;
    bringTo(control);
  }, [inField]);

  return (
    <form
      ref={form}
      aria-label={label}
      className="space-y-3"
      // The check runs here, so that a wrong field looks the same in every browser.
      noValidate
      onSubmit={handle}
      onChange={(event) => {
        if (inField && isControl(event.target) && event.target.name === inField.field) setProblem(undefined);
      }}
    >
      {children && (
        <FieldProblem value={inField && { ...inField, id, clear: () => setProblem(undefined) }}>
          <div
            className={`flex flex-wrap gap-x-4 gap-y-2 ${inField ? 'items-start [&>:not(:has(.field,textarea))]:self-center' : 'items-end'}`}
          >
            {children}
          </div>
        </FieldProblem>
      )}
      {typeof problem === 'string' && (
        <p role="alert" className="text-bad">
          {problem}
        </p>
      )}
      {!at && <Refusal error={error} />}
      <ActionButton type="submit" className={SUBMIT[kind]} pending={mine} doing={doing} disabled={pending}>
        {submit}
      </ActionButton>
    </form>
  );
}

type FieldProps = { name: string; text: string; hint?: string; required?: boolean; defaultValue?: string };

const Label = ({ text, required }: { text: string; required?: boolean }) => (
  <span className="field-label">
    {text}
    {!required && ' (optional)'}
  </span>
);

export function TextField({
  type = 'text',
  width = 'w-56',
  autoComplete = 'off',
  numeric = false,
  plain = false,
  note,
  maxLength = 400,
  value,
  onValue,
  ...field
}: FieldProps & {
  type?: 'text' | 'date' | 'number' | 'email';
  width?: string;
  autoComplete?: string;
  /** A code of digits: a phone shows its number keys. */
  numeric?: boolean;
  /** A username or a code: no capital letters or spelling help from the phone. */
  plain?: boolean;
  /** A line under the field, for what does not fit as an example inside it. */
  note?: ReactNode;
  maxLength?: number;
  /** For a field that another one fills in: what it holds, and what is typed into it. */
  value?: string;
  onValue?: (value: string) => void;
}) {
  const noteId = useId();
  const { attributes, message } = useFieldProblem(field.name);
  return (
    <div className="field-box">
      <label>
        <Label {...field} />
        <input
          className={`field max-w-full ${width}`}
          name={field.name}
          type={type}
          required={field.required}
          {...(value === undefined ? { defaultValue: field.defaultValue } : { value })}
          {...(onValue && { onChange: (event: ChangeEvent<HTMLInputElement>) => onValue(event.target.value) })}
          placeholder={field.hint}
          maxLength={maxLength}
          autoComplete={autoComplete}
          {...(numeric && { inputMode: 'numeric' })}
          {...((plain || numeric) && { autoCapitalize: 'none', spellCheck: false })}
          {...(note && { 'aria-describedby': noteId })}
          {...attributes}
        />
      </label>
      {note && <Note id={noteId}>{note}</Note>}
      {message}
    </div>
  );
}

const Note = ({ id, children }: { id: string; children: ReactNode }) => (
  <p id={id} className="mt-1 max-w-[22rem] text-xs text-muted">
    {children}
  </p>
);

/** The least a new password needs, as on the server. Length is what counts, so nothing else is asked for. */
const PASSWORD_LENGTH = 12;

/** A password for signing in: taken as typed, and known to password managers by its `autoComplete`. */
export function PasswordField({
  name,
  text,
  kind = 'present',
}: {
  name: string;
  text: string;
  /** `new` is chosen here: it says how long it should be, and when it is long enough. `repeat` is the same once more. */
  kind?: 'present' | 'new' | 'repeat';
}) {
  const { attributes, message } = useFieldProblem(name);
  const noteId = useId();
  const [length, setLength] = useState(0);
  return (
    <div className="field-box">
      <label>
        <span className="field-label">{text}</span>
        <input
          className="field w-80 max-w-full"
          name={name}
          type="password"
          required
          maxLength={256}
          autoComplete={kind === 'present' ? 'current-password' : 'new-password'}
          spellCheck={false}
          data-exact
          onChange={(event) => setLength(event.target.value.length)}
          {...(kind === 'new' && { 'aria-describedby': noteId })}
          {...attributes}
        />
      </label>
      {kind === 'new' && (
        <Note id={noteId}>
          {length < PASSWORD_LENGTH
            ? `At least ${PASSWORD_LENGTH} characters. A few words in a row work well.`
            : length < 16
              ? 'Long enough. Longer is stronger.'
              : 'Good length.'}
        </Note>
      )}
      {message}
    </div>
  );
}

/** A new password, typed twice. The username goes with it unseen, so that a password manager saves the pair. */
export function NewPasswordFields({ text = 'Password', username }: { text?: string; username?: string | null }) {
  return (
    <>
      {username && <input type="text" className="hidden" autoComplete="username" value={username} readOnly />}
      <PasswordField name="password" text={text} kind="new" />
      <PasswordField name="repeat" text="The same again" kind="repeat" />
    </>
  );
}

/** What is wrong with a new password before it is sent, if anything. The server has the last word. */
export function passwordProblem(values: Values): Problem {
  const password = values('password') ?? '';
  if (password.length < PASSWORD_LENGTH)
    return { field: 'password', message: `Use at least ${PASSWORD_LENGTH} characters.` };
  if (password !== values('repeat')) return { field: 'repeat', message: 'The two passwords are not the same.' };
  return undefined;
}

/**
 * For a key or a password: never shown as typed, never offered again by the browser, and empty whenever the form is
 * drawn. The label is shown as given, because whether it is needed can depend on another field.
 */
export function SecretField({
  width = 'w-80',
  maxLength = 512,
  exact = false,
  ...field
}: Omit<FieldProps, 'defaultValue'> & {
  width?: string;
  maxLength?: number;
  /** Taken as typed, for a passphrase: a space at its end belongs to it. A pasted key loses such a space. */
  exact?: boolean;
}) {
  const { attributes, message } = useFieldProblem(field.name);
  return (
    <div className="field-box">
      <label>
        <span className="field-label">{field.text}</span>
        <input
          className={`field max-w-full ${width}`}
          name={field.name}
          type="password"
          required={field.required}
          placeholder={field.hint}
          maxLength={maxLength}
          autoComplete="off"
          spellCheck={false}
          data-exact={exact || undefined}
          {...attributes}
        />
      </label>
      {message}
    </div>
  );
}

export function TextArea(field: FieldProps & { maxLength?: number; rows?: number; code?: boolean }) {
  const { attributes, message } = useFieldProblem(field.name);
  return (
    <div className="field-box w-full max-w-2xl">
      <label className="block">
        <Label {...field} />
        <textarea
          className={`field block w-full ${field.code ? 'font-mono' : ''}`}
          rows={field.rows ?? 2}
          spellCheck={!field.code}
          name={field.name}
          required={field.required}
          defaultValue={field.defaultValue}
          placeholder={field.hint}
          maxLength={field.maxLength ?? 1000}
          {...attributes}
        />
      </label>
      {message}
    </div>
  );
}

/** Fields side by side where some have a line under them: a form lines up the feet of its fields, this their heads. */
export const FieldRow = ({ className = '', children }: { className?: string; children: ReactNode }) => (
  <div className={`flex min-w-0 basis-full flex-wrap items-start gap-x-4 gap-y-2 ${className}`}>{children}</div>
);

/** A choice from a list. With `value` and `onChange` the caller holds the choice, because other fields depend on it. */
export function SelectField({
  options,
  empty,
  value,
  onChange,
  ...field
}: FieldProps & {
  options: readonly { value: string; text: string }[];
  empty?: string;
  value?: string;
  onChange?: (value: string) => void;
}) {
  const { attributes, message } = useFieldProblem(field.name);
  return (
    <div className="field-box">
      <label>
        <Label {...field} />
        <select
          className="field max-w-full"
          name={field.name}
          required={field.required}
          defaultValue={field.defaultValue}
          {...(onChange && { value, onChange: (event) => onChange(event.target.value) })}
          {...attributes}
        >
          {empty !== undefined && <option value="">{empty}</option>}
          {options.map((option) => (
            <option key={option.value} value={option.value}>
              {option.text}
            </option>
          ))}
        </select>
      </label>
      {message}
    </div>
  );
}

/** A box that has to be ticked, with the statement it stands for. */
export function TickField({ name, value, children }: { name: string; value: string; children: ReactNode }) {
  const { attributes, message } = useFieldProblem(name);
  return (
    <div className="basis-full">
      <label className="flex items-start gap-2">
        <input type="checkbox" name={name} value={value} className="mt-1" required {...attributes} />
        <span className="max-w-[var(--cove-measure)]">{children}</span>
      </label>
      {message}
    </div>
  );
}

/** A box that may be ticked or not. */
export const CheckField = ({
  name,
  value = 'yes',
  checked,
  children,
}: {
  name: string;
  value?: string;
  checked?: boolean;
  children: ReactNode;
}) => (
  <label className="flex min-h-[24px] items-start gap-2">
    <input type="checkbox" name={name} value={value} defaultChecked={checked} className="mt-1" />
    <span>{children}</span>
  </label>
);

export const UTC_HINT = '2026-12-02 08:00';
export const UTC_PROBLEM = `Write times in UTC as ${UTC_HINT}`;
/** Undefined for empty input, null for input that is not a real UTC time. */
export const utcValue = (text: string | undefined) => (text ? (parseScopeText(text) ?? null) : undefined);
/** An expiry given as a day takes effect when that day starts, in UTC. */
export const startOfDay = (date: string) => `${date}T00:00:00Z`;

/**
 * An action with consequences: the first press asks, the second one acts. With `removes` it takes something away, so
 * it is red, and filled red at the second press. It is never the bright button: that one is for the step forward.
 */
export function ConfirmButton({
  text,
  label,
  question,
  pending,
  doing,
  removes = false,
  onConfirm,
}: {
  text: string;
  /** The accessible name, where several of these stand on one page. It starts with `text`. */
  label?: string;
  question: string;
  pending: boolean;
  /** What the button says while its own request is open. */
  doing?: string;
  removes?: boolean;
  onConfirm: () => void;
}) {
  /** Undefined until asked. False after a no and once confirmed, when the keyboard goes back to the button. */
  const [asking, setAsking] = useState<boolean>();
  const [mine, start] = useStartedHere(pending);
  if (!asking) {
    return (
      <ActionButton
        // eslint-disable-next-line jsx-a11y/no-autofocus -- the button that had the focus is gone
        autoFocus={asking === false}
        className={removes ? 'btn btn-danger' : 'btn'}
        pending={mine}
        doing={doing}
        disabled={pending}
        aria-label={label}
        onClick={() => setAsking(true)}
      >
        {text}
      </ActionButton>
    );
  }
  return (
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- the step owns Escape
    <span
      role="group"
      aria-label={question}
      className="inline-flex flex-wrap items-center gap-2"
      onKeyDown={(event) => {
        if (event.key !== 'Escape') return;
        // Only this step closes, not the panel it is in.
        event.stopPropagation();
        setAsking(false);
      }}
    >
      <span className="font-medium">{question}</span>
      {/* eslint-disable-next-line jsx-a11y/no-autofocus -- keeps the keyboard where the replaced button was */}
      <button type="button" className="btn btn-quiet" autoFocus onClick={() => setAsking(false)}>
        Cancel
      </button>
      <button
        type="button"
        aria-label={label}
        className={removes ? 'btn btn-danger-fill' : 'btn'}
        onClick={() => {
          setAsking(false);
          start();
          onConfirm();
        }}
      >
        {text}
      </button>
    </span>
  );
}

/** Search text and choices that live in the URL. Selects apply at once, text on submit. */
export function UrlFilters({
  search,
  selects = [],
  dates = [],
}: {
  search?: { name: string; text: string; hint?: string };
  selects?: readonly {
    name: string;
    text: string;
    any?: string;
    options: readonly { value: string; text: string }[];
  }[];
  dates?: readonly { name: string; text: string }[];
}) {
  const [params, patch] = useUrlState();
  const names = [
    ...(search ? [search.name] : []),
    ...selects.map(({ name }) => name),
    ...dates.map(({ name }) => name),
  ];
  const active = names.some((name) => params.get(name));
  if (names.length === 0) return null;
  return (
    <div className="mb-3 flex flex-wrap items-end gap-3">
      {search && (
        <form
          key={params.get(search.name)}
          role="search"
          className="flex items-end gap-3"
          onSubmit={(event) => {
            event.preventDefault();
            patch({ [search.name]: String(new FormData(event.currentTarget).get(search.name)).trim() });
          }}
        >
          <label>
            <span className="field-label">{search.text}</span>
            <input
              className="field w-60 max-w-full"
              type="search"
              name={search.name}
              defaultValue={params.get(search.name) ?? ''}
              placeholder={search.hint}
              maxLength={200}
            />
          </label>
          <button type="submit" className="btn">
            Search
          </button>
        </form>
      )}
      {selects.map(({ name, text, any = 'Any', options }) => (
        <label key={name}>
          <span className="field-label">{text}</span>
          <select
            className="field"
            value={params.get(name) ?? ''}
            onChange={(event) => patch({ [name]: event.target.value })}
          >
            <option value="">{any}</option>
            {options.map((option) => (
              <option key={option.value} value={option.value}>
                {option.text}
              </option>
            ))}
          </select>
        </label>
      ))}
      {dates.map(({ name, text }) => {
        // Applied when the field is left or Enter is pressed: a date being typed passes through dates nobody meant.
        const apply = (value: string) => value !== (params.get(name) ?? '') && patch({ [name]: value });
        return (
          <label key={`${name} ${params.get(name)}`}>
            <span className="field-label">{text}</span>
            <input
              className="field"
              type="date"
              defaultValue={params.get(name) ?? ''}
              onBlur={(event) => apply(event.target.value)}
              onKeyDown={(event) => event.key === 'Enter' && apply(event.currentTarget.value)}
            />
          </label>
        );
      })}
      {active && (
        <button
          type="button"
          className="btn btn-quiet"
          onClick={() => patch(Object.fromEntries(names.map((name) => [name, undefined])))}
        >
          Clear filters
        </button>
      )}
    </div>
  );
}
