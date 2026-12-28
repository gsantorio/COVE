import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type ReactNode } from 'react';
import { api, ApiProblem, unwrap, type Schemas } from '../api/client';
import { useInstanceMutation, useSecretRequest } from '../api/mutations';
import { serverCertificateQuery, trustedAuthoritiesQuery } from '../api/queries';
import { InstanceGate } from '../components/access';
import { AuthorityNeeds } from '../components/authorityNeeds';
import { QueryView } from '../components/data';
import {
  ConfirmButton,
  Form,
  Refusal,
  SecretField,
  SelectField,
  TextField,
  useFieldProblem,
} from '../components/forms';
import { CopyButton } from '../components/howTo';
import { FormPanel } from '../components/openForm';
import { daysLeft, lastDay, SOON_DAYS, verdict, type Facts } from '../components/ownCertificate';
import {
  base64,
  CertificateField,
  certificateText,
  FileField,
  fileProblem,
  MOST_KB,
  textProblem,
} from '../components/pem';
import { SidePanel } from '../components/SidePanel';
import { Badge, Definition, Notice, PageTitle } from '../components/ui';
import { formatDayOf } from '../lib/format';
import { save } from '../lib/save';
import { useUrlState } from '../lib/scope';

type S = Schemas;
type Overview = S['ServerCertificate'];
type Stored = S['StoredServerCertificate'];
type Request = S['ServerCertificateRequest'];
type Authority = S['TrustedAuthority'];

export const ServerCertificate = () => (
  <InstanceGate title="Server certificate">
    <PageTitle title="Server certificate">
      COVE’s own certificate, which browsers check, and the certificate authorities this server trusts.
    </PageTitle>
    <div className="max-w-4xl space-y-10">
      <Own />
      <Trusted />
    </div>
  </InstanceGate>
);

/** Two characters at a time, as other programs show it. */
const Fingerprint = ({ value }: { value: string }) => (
  <span className="font-mono text-xs">{value.toUpperCase().match(/../g)?.join(':')}</span>
);

const validity = ({ notBefore, notAfter }: { notBefore: string; notAfter: string }) =>
  `${formatDayOf(notBefore)} to ${formatDayOf(notAfter)}`;

const refresh = { queryKey: ['instance'] };

/* --- This server's certificate ------------------------------------------------------------------------------------ */

function Own() {
  const query = useQuery(serverCertificateQuery);
  const [params, patch] = useUrlState();
  const [notes, setNotes] = useState<{ id: string; notes: string[] }>();
  const open = params.get('item');
  const kept = ({ stored, notes: said }: S['StoredServerCertificateResult']) => {
    setNotes({ id: stored.id, notes: said });
    patch({ item: stored.id });
  };
  return (
    <section aria-labelledby="own" className="section">
      <h2 id="own">This server’s certificate</h2>
      <QueryView query={query} subject="this server’s certificate" showOrbit>
        {(data) => {
          const request = data.requests.find(({ id }) => id === open);
          const stored = data.stored.find(({ id }) => id === open);
          const close = () => patch({ item: undefined });
          const settled = !data.inUse || data.inUse.judgment === 'fine';
          const unusable = unusableIn(data);
          // The step after a certificate was put in: it is there, and COVE does not answer with it yet. Not one that was
          // just left. And while a key cannot be opened only a later one, because the older keys are most likely lost too.
          const ready = settled
            ? undefined
            : data.stored.find(
                ({ id, inUse, certificate, storedAt }) =>
                  !inUse &&
                  certificate.judgment === 'fine' &&
                  id !== data.wayBack?.certificateId &&
                  (!data.assignedUnusable || (unusable && storedAt > unusable.storedAt)),
              );
          const asked = data.requests.length > 0;
          return (
            <div className="space-y-6">
              <InUse data={data} />
              <Requests items={data.requests} onOpen={(id) => patch({ item: id })} />
              <StoredList items={data.stored} unusableId={data.unusableId} onOpen={(id) => patch({ item: id })} />
              <div className="flex flex-wrap items-start gap-2">
                {ready && (
                  <button
                    type="button"
                    className="btn btn-primary"
                    aria-haspopup="dialog"
                    onClick={() => patch({ item: ready.id })}
                  >
                    Use the new certificate
                  </button>
                )}
                <FormPanel title="Make a certificate request" next={!settled && !ready && !asked}>
                  {(shut) => (
                    <NewRequest
                      // In place of one that cannot be used: for its names as well.
                      suggested={[...new Set([...data.suggestedNames, ...(unusable?.certificate.names ?? [])])]}
                      onMade={(id) => {
                        shut();
                        patch({ item: id });
                      }}
                    />
                  )}
                </FormPanel>
                {/* It answers a request, or renews one that is kept. Without either there is no key it could fit. */}
                {(asked || data.stored.length > 0) && (
                  <FormPanel title="Put a signed certificate in" next={!settled && !ready && asked}>
                    {(shut) => (
                      <PutIn
                        onKept={(result) => {
                          shut();
                          kept(result);
                        }}
                      />
                    )}
                  </FormPanel>
                )}
                {data.answersOnHttps && (
                  <FormPanel title="Bring a certificate and key">
                    {(shut) => (
                      <Bring
                        onKept={(result) => {
                          shut();
                          kept(result);
                        }}
                      />
                    )}
                  </FormPanel>
                )}
                {/* A request that waits shows it itself, with its own names. */}
                {!asked && !ready && (
                  <FormPanel title="What your authority needs">
                    <p className="text-muted">For whoever runs your certificate authority.</p>
                    <AuthorityNeeds names={data.suggestedNames} />
                  </FormPanel>
                )}
              </div>
              {request && (
                <SidePanel
                  title="Certificate request"
                  returnFocusSelector={`#item-${CSS.escape(request.id)}`}
                  onClose={close}
                >
                  <RequestDetail key={request.id} request={request} onKept={kept} onDiscarded={close} />
                </SidePanel>
              )}
              {stored && (
                <SidePanel
                  title={stored.certificate.names[0] ?? stored.certificate.subject}
                  returnFocusSelector={`#item-${CSS.escape(stored.id)}`}
                  onClose={close}
                >
                  <StoredDetail
                    key={stored.id}
                    stored={stored}
                    data={data}
                    notes={notes?.id === stored.id ? notes.notes : []}
                    onRemoved={close}
                  />
                </SidePanel>
              )}
            </div>
          );
        }}
      </QueryView>
    </section>
  );
}

/** The certificate chosen here whose key this server cannot open. */
const unusableIn = ({ stored, unusableId }: Overview) => stored.find(({ id }) => id === unusableId);

const KEY_LOST =
  'This server’s key ring does not open the certificate’s key. That happens after a restore without the key ring.';

function CertificateFacts({ of, source }: { of: Facts; source?: string }) {
  return (
    <dl className="grid gap-x-8 gap-y-3 sm:grid-cols-2">
      <Definition term="For">{of.names.join(', ') || 'No names'}</Definition>
      <Definition term="Issued by">{of.selfSigned ? 'Itself (self-signed)' : of.issuer}</Definition>
      <Definition term="Valid">{validity(of)}</Definition>
      <Definition term="Time left">
        {daysLeft(of.daysLeft)}
        {of.endsFirst && `, by the end of ${of.endsFirst.subject}`}
      </Definition>
      <Definition term="Key">{of.keyType}</Definition>
      {source && <Definition term="Comes from">{source}</Definition>}
      {of.chain.length > 0 && (
        <Definition term="Sent with it">{of.chain.map(({ subject }) => subject).join(', ')}</Definition>
      )}
      <div className="sm:col-span-2">
        <Definition term="SHA-256 fingerprint">
          <Fingerprint value={of.fingerprint} />
        </Definition>
      </div>
    </dl>
  );
}

function InUse({ data }: { data: Overview }) {
  const assign = useAssign();
  const { inUse, wayBack, installer } = data;
  if (!inUse)
    return (
      <Notice title="This server uses no certificate of its own">
        Something in front of it, such as an ingress or a proxy, answers on HTTPS. Change the certificate there. The key
        of a request made here stays here, so its certificate works only where this server answers on HTTPS itself.
      </Notice>
    );
  const { title, text, tone } = verdict(inUse, data.address);
  const unusable = unusableIn(data)?.certificate;
  const back = wayBack?.certificate;
  const toBefore = back && !(wayBack.certificateId && refused(back));
  // The way back is one step. The installer's certificate stays in reach when it is further away than that.
  const toInstaller = installer && wayBack?.certificateId && data.source === 'console';
  return (
    <div className="space-y-4">
      {data.assignedUnusable && (
        <Notice title="The certificate chosen here cannot be used" tone="bad">
          {unusable &&
            `It is the one for ${unusable.names.join(', ')}, from ${unusable.issuer}, valid until ${lastDay(unusable)}. `}
          {KEY_LOST} The installer’s certificate is in use for now. Restore the key ring, or get a new certificate.
        </Notice>
      )}
      <Notice title={title} tone={tone}>
        {text}
      </Notice>
      <CertificateFacts of={inUse} source={data.source === 'console' ? 'Chosen here' : 'The installer’s files'} />
      {(toBefore || toInstaller) && (
        <div className="flex flex-wrap items-center gap-2">
          {toBefore && (
            <UseInstead
              text={
                wayBack.certificateId
                  ? 'Use the one from before'
                  : data.assignedUnusable
                    ? 'Stay with the installer’s certificate'
                    : 'Go back to the installer’s certificate'
              }
              id={wayBack.certificateId}
              of={back}
              address={data.address}
              assign={assign}
            />
          )}
          {toInstaller && (
            <UseInstead
              text="Use the installer’s certificate"
              id={null}
              of={installer}
              address={data.address}
              assign={assign}
            />
          )}
        </div>
      )}
      <Refusal error={assign.error} />
    </div>
  );
}

/** Whether every browser refuses it because of its dates. COVE does not switch to such a certificate either. */
const refused = ({ judgment }: Facts) => judgment === 'expired' || judgment === 'notYetValid';

/** Goes to another certificate that COVE has, and says first what browsers will think of it. */
function UseInstead({
  text,
  id,
  of,
  address,
  assign,
}: {
  text: string;
  id: string | null;
  of: Facts;
  address: string;
  assign: ReturnType<typeof useAssign>;
}) {
  const which = id ? `the certificate from ${of.issuer}, valid until ${lastDay(of)}` : 'the installer’s certificate';
  const then = refused(of)
    ? ` Browsers refuse it because of ${of.endsFirst ? `the end of ${of.endsFirst.subject}` : 'its dates'}.`
    : of.judgment === 'otherAddress'
      ? ` It is not for ${address}, so browsers warn.`
      : of.selfSigned
        ? ' Browsers warn about it.'
        : '';
  return (
    <ConfirmButton
      text={text}
      question={`This server then answers with ${which}.${then}`}
      pending={assign.isPending}
      doing="Changing…"
      onConfirm={() => assign.mutate({ certificateId: id, acceptOtherAddress: of.judgment === 'otherAddress' })}
    />
  );
}

const useAssign = () =>
  useInstanceMutation((body: S['ServerCertificateAssignment']) =>
    unwrap(api.PUT('/instance/server-certificate/assignment', { body })),
  );

/** One line of a list: what it is called, a line under it, and what to know about it on the right. */
function Item({
  id,
  name,
  under,
  onOpen,
  children,
}: {
  id: string;
  name: string;
  under: string;
  onOpen: () => void;
  children?: ReactNode;
}) {
  return (
    <li className="flex flex-wrap items-center justify-between gap-x-6 gap-y-1 px-4 py-3">
      <div className="min-w-0 flex-1 basis-60 [overflow-wrap:anywhere]">
        <button
          type="button"
          id={`item-${id}`}
          className="link text-left font-medium"
          aria-haspopup="dialog"
          // Two certificates often have the same names. The line under them tells which is which.
          aria-describedby={`under-${id}`}
          onClick={onOpen}
        >
          {name}
        </button>
        <p id={`under-${id}`} className="text-xs text-muted">
          {under}
        </p>
      </div>
      {children}
    </li>
  );
}

function Requests({ items, onOpen }: { items: Request[]; onOpen: (id: string) => void }) {
  if (items.length === 0) return null;
  return (
    <div className="space-y-2">
      <h3 id="requests">Waiting for your authority</h3>
      <ul className="panel divide-y divide-line" aria-labelledby="requests">
        {items.map((request) => (
          <Item
            key={request.id}
            id={request.id}
            name={request.names.join(', ')}
            under={`${request.keyType}, made on ${formatDayOf(request.createdAt)} by ${request.createdBy}`}
            onOpen={() => onOpen(request.id)}
          />
        ))}
      </ul>
    </div>
  );
}

function StoredList({
  items,
  unusableId,
  onOpen,
}: {
  items: Stored[];
  unusableId: string | null;
  onOpen: (id: string) => void;
}) {
  if (items.length === 0) return null;
  return (
    <div className="space-y-2">
      <h3 id="stored">Stored certificates</h3>
      <ul className="panel divide-y divide-line" aria-labelledby="stored">
        {items.map(({ id, certificate, inUse }) => (
          <Item
            key={id}
            id={id}
            name={certificate.names.join(', ')}
            under={`From ${certificate.issuer}, until ${lastDay(certificate)}`}
            onOpen={() => onOpen(id)}
          >
            {inUse ? (
              <Badge>In use</Badge>
            ) : id === unusableId ? (
              <Badge tone="bad">Cannot be used</Badge>
            ) : certificate.judgment === 'expired' ? (
              <Badge tone="warn">Ended</Badge>
            ) : (
              certificate.judgment === 'notYetValid' && <Badge>Not valid yet</Badge>
            )}
          </Item>
        ))}
      </ul>
    </div>
  );
}

function StoredDetail({
  stored: { id, certificate, brought, inUse, keyShared, storedAt, storedBy },
  data,
  notes,
  onRemoved,
}: {
  stored: Stored;
  data: Overview;
  notes: string[];
  onRemoved: () => void;
}) {
  const assign = useAssign();
  const remove = useInstanceMutation(() =>
    unwrap(api.DELETE('/instance/server-certificate/certificates/{id}', { params: { path: { id } } })).then(onRemoved),
  );
  const unusable = id === data.unusableId;
  const { title, text, tone } = unusable
    ? ({ title: 'This certificate cannot be used', text: KEY_LOST, tone: 'bad' } as const)
    : verdict(certificate, data.address);
  const other = certificate.judgment === 'otherAddress';
  const lost = (data.inUse?.names ?? []).filter((name) => !certificate.names.includes(name));
  const busy = assign.isPending || remove.isPending;
  return (
    <div className="space-y-5">
      {inUse && <Badge>In use</Badge>}
      <Notice title={title} tone={tone}>
        {text}
      </Notice>
      {notes.length > 0 && (
        <Notice title="Worth knowing" tone="warn">
          <ul className="space-y-1">
            {notes.map((note) => (
              <li key={note}>{note}</li>
            ))}
          </ul>
        </Notice>
      )}
      <CertificateFacts of={certificate} source={brought ? 'Brought with its key' : 'A request made here'} />
      <p className="text-xs text-muted">
        {storedBy} added it on {formatDayOf(storedAt)}.
      </p>
      {!inUse && !unusable && data.answersOnHttps && !refused(certificate) && (
        <div className="space-y-2">
          <p className="text-muted">
            It takes effect within seconds, without a restart.
            {lost.length > 0 && ` It is not for ${lost.join(', ')}, which the one in use now covers.`} A browser that
            does not trust {certificate.selfSigned ? 'it' : certificate.issuer} warns or refuses. If you can then no
            longer open COVE, run <code className="font-mono whitespace-nowrap">./cove tls-reset</code> on the server.
          </p>
          {other ? (
            <ConfirmButton
              text="Use it all the same"
              question={`This browser will warn at ${data.address}. Use it?`}
              pending={busy}
              doing="Changing…"
              onConfirm={() => assign.mutate({ certificateId: id, acceptOtherAddress: true })}
            />
          ) : (
            <Form
              label="Use this certificate"
              submit="Use this certificate"
              kind="primary"
              pending={busy}
              doing="Changing…"
              onSubmit={() => {
                assign.mutate({ certificateId: id });
                return undefined;
              }}
            />
          )}
        </div>
      )}
      <Refusal error={assign.error ?? remove.error} />
      {!inUse && !unusable && (
        <ConfirmButton
          text="Remove"
          question={
            keyShared ? 'Remove this certificate? Another one uses the same key.' : 'Remove it and destroy its key?'
          }
          pending={busy}
          doing="Removing…"
          removes
          onConfirm={() => remove.mutate(undefined)}
        />
      )}
    </div>
  );
}

/* --- Requests ----------------------------------------------------------------------------------------------------- */

/**
 * P-384 first, read on 2026-12-27. Chrome: "We strongly encourage website operators to migrate their own server's keys away from ECDSA P-256"
 * (https://blog.google/security/keeping-https-connections-safe-in-chrome/). Edge: "Move the key in your site's own certificate off ECDSA P-256."
 * (https://blogs.windows.com/msedgedev/2026/12/04/post-quantum-certificate-changes-coming-to-microsoft-edge/)
 */
const KEY_TYPES = [
  { value: 'ecdsa-p384', text: 'ECDSA P-384 (recommended)' },
  { value: 'ecdsa-p256', text: 'ECDSA P-256' },
  { value: 'rsa-3072', text: 'RSA 3072' },
] as const;

function NewRequest({ suggested, onMade }: { suggested: string[]; onMade: (id: string) => void }) {
  const make = useInstanceMutation((body: S['ServerCertificateRequestCreate']) =>
    unwrap(api.POST('/instance/server-certificate/requests', { body })),
  );
  return (
    <>
      <p className="text-muted">
        The request gets a new key, which stays here. Send the request to your certificate authority, then put in what
        comes back.
      </p>
      <Form
        label="Make a certificate request"
        submit="Make the request"
        kind="primary"
        pending={make.isPending}
        doing="Making it…"
        error={make.error}
        fields={{ invalid_names: 'names' }}
        onSubmit={(values) => {
          make.mutate(
            {
              names: (values('names') ?? '').split(/[\s,;]+/).filter(Boolean),
              keyType: KEY_TYPES.find(({ value }) => value === values('keyType'))?.value ?? 'ecdsa-p384',
              organization: values('organization') ?? null,
              unit: values('unit') ?? null,
              locality: values('locality') ?? null,
              state: values('state') ?? null,
              country: values('country') ?? null,
            },
            { onSuccess: ({ id }) => onMade(id) },
          );
          return undefined;
        }}
      >
        <Names suggested={suggested} />
        <SelectField name="keyType" text="Key type" required options={KEY_TYPES} />
        <p className="basis-full text-sm text-muted">Chrome and Edge advise against P-256 keys for servers.</p>
        <details className="basis-full">
          <summary>Your organization</summary>
          <p className="pt-1 text-muted">Only if your authority asks for it. Browsers do not show it.</p>
          <div className="flex flex-wrap gap-x-4 gap-y-2 pt-2">
            <TextField name="organization" text="Organization" maxLength={64} />
            <TextField name="unit" text="Department" maxLength={64} />
            <TextField name="locality" text="City" maxLength={128} />
            <TextField name="state" text="State or province" maxLength={128} />
            <TextField name="country" text="Country code" width="w-24" hint="US" maxLength={2} />
          </div>
        </details>
      </Form>
    </>
  );
}

function Names({ suggested }: { suggested: string[] }) {
  const { attributes, message } = useFieldProblem('names');
  const id = useId();
  return (
    <div className="field-box w-full">
      <label className="block">
        <span className="field-label">Names and IP addresses people use to open COVE</span>
        <textarea
          className="field block w-full max-w-md font-mono"
          name="names"
          rows={4}
          required
          spellCheck={false}
          autoCapitalize="none"
          defaultValue={suggested.join('\n')}
          aria-describedby={id}
          {...attributes}
        />
      </label>
      {message}
      <p id={id} className="mt-1 text-xs text-muted">
        One on each line, without https:// and without a port.
      </p>
    </div>
  );
}

function RequestDetail({
  request,
  onKept,
  onDiscarded,
}: {
  request: Request;
  onKept: (result: S['StoredServerCertificateResult']) => void;
  onDiscarded: () => void;
}) {
  const discard = useInstanceMutation(() =>
    unwrap(api.DELETE('/instance/server-certificate/requests/{id}', { params: { path: { id: request.id } } })).then(
      onDiscarded,
    ),
  );
  return (
    <div className="space-y-6">
      <dl className="grid gap-x-8 gap-y-3 sm:grid-cols-2">
        <Definition term="For">{request.names.join(', ')}</Definition>
        <Definition term="Key">{request.keyType}, kept here</Definition>
      </dl>
      <section aria-labelledby="send" className="space-y-2">
        <h3 id="send">1. Send this to your certificate authority</h3>
        <pre className="max-h-48 overflow-y-auto rounded-panel border border-line p-2 font-mono text-xs break-all whitespace-pre-wrap">
          {request.requestPem}
        </pre>
        <div className="flex flex-wrap gap-2">
          <CopyButton text={request.requestPem}>Copy the request</CopyButton>
          <button
            type="button"
            className="btn"
            onClick={() => save(new Blob([request.requestPem], { type: 'application/pkcs10' }), 'cove.csr')}
          >
            Download cove.csr
          </button>
        </div>
        <details open>
          <summary>What your authority needs</summary>
          <div className="pt-2">
            <AuthorityNeeds names={request.names} keyType={request.keyType} />
          </div>
        </details>
      </section>
      <section aria-labelledby="put" className="space-y-2">
        <h3 id="put">2. Put in what comes back</h3>
        <PutIn onKept={onKept} />
      </section>
      <div>
        <ConfirmButton
          text="Discard this request"
          question="This destroys its key. You can then no longer use a certificate made from it."
          pending={discard.isPending}
          doing="Discarding…"
          removes
          onConfirm={() => discard.mutate(undefined)}
        />
        <Refusal error={discard.error} />
      </div>
    </div>
  );
}

function PutIn({ onKept }: { onKept: (result: S['StoredServerCertificateResult']) => void }) {
  const client = useQueryClient();
  // What is pasted here should hold no secret. If it does all the same, it rests in no cache.
  const put = useSecretRequest(
    (certificatePem: string) =>
      unwrap(api.POST('/instance/server-certificate/certificates', { body: { certificatePem } })),
    async (result) => {
      await client.invalidateQueries(refresh);
      onKept(result);
    },
  );
  return (
    <Form
      label="Put a signed certificate in"
      submit="Check and keep it"
      kind="primary"
      pending={put.pending}
      doing="Checking…"
      error={put.error}
      onSubmit={(values) => {
        const text = values('certificate') ?? '';
        const message = textProblem(text, MOST_KB.chain);
        if (message) return { field: 'certificate', message };
        put.send(text);
        return undefined;
      }}
    >
      <CertificateField
        name="certificate"
        most={MOST_KB.chain}
        text="The certificate, and the authorities above it"
        note="The certificate in use stays in use until you choose this one."
      />
    </Form>
  );
}

const KINDS = [
  { value: 'pkcs12', text: 'One file with both (.pfx, .p12)' },
  { value: 'pem', text: 'Two files in PEM form' },
];

/** The field each refusal is about. Only one of the fields that are there: a reason must never fall out of sight. */
const BROUGHT_FIELDS: Record<string, Record<string, string>> = {
  pkcs12: { invalid_passphrase: 'passphrase' },
  pem: {
    no_key: 'key',
    key_has_passphrase: 'key',
    unreadable_key: 'key',
    no_certificate: 'first',
    private_key_here: 'first',
  },
};

function Bring({ onKept }: { onKept: (result: S['StoredServerCertificateResult']) => void }) {
  const client = useQueryClient();
  const [kind, setKind] = useState('pkcs12');
  const [first, setFirst] = useState<File>();
  const [key, setKey] = useState<File>();
  // What was sent last: its refusal says nothing about the other form.
  const [sent, setSent] = useState<string>();
  // A key goes out: nothing of it stays in the console.
  const bring = useSecretRequest(
    async ({ passphrase }: { passphrase?: string }) => {
      const read = (file?: File) => file?.arrayBuffer() ?? Promise.resolve(new ArrayBuffer(0));
      return unwrap(
        api.POST('/instance/server-certificate/certificates/brought', {
          body:
            kind === 'pkcs12'
              ? { pkcs12: base64(new Uint8Array(await read(first))), passphrase: passphrase ?? '' }
              : {
                  certificatePem: first ? await certificateText(first) : '',
                  keyPem: new TextDecoder().decode(await read(key)),
                },
        }),
      );
    },
    async (result) => {
      await client.invalidateQueries(refresh);
      onKept(result);
    },
  );
  return (
    <>
      <p className="text-muted">
        For a key made elsewhere. A request made here is safer, because its key never travels.
      </p>
      <Form
        label="Bring a certificate and key"
        submit="Check and keep it"
        kind="primary"
        pending={bring.pending}
        doing="Checking…"
        error={sent === kind ? bring.error : undefined}
        fields={BROUGHT_FIELDS[kind]}
        onSubmit={(values) => {
          const problem =
            kind === 'pkcs12'
              ? fileProblem('first', first, MOST_KB.pkcs12)
              : (fileProblem('first', first, MOST_KB.chain) ?? fileProblem('key', key, MOST_KB.key));
          if (problem) return problem;
          setSent(kind);
          bring.send({ passphrase: values('passphrase') });
          return undefined;
        }}
      >
        <SelectField
          name="kind"
          text="What you have"
          required
          options={KINDS}
          value={kind}
          onChange={(next) => {
            setKind(next);
            setFirst(undefined);
            setKey(undefined);
          }}
        />
        {kind === 'pkcs12' ? (
          <>
            <FileField key="pkcs12" name="first" text="The file" accept=".pfx,.p12" onFile={setFirst} />
            <SecretField name="passphrase" text="Its passphrase" hint="Empty if it has none" maxLength={256} exact />
          </>
        ) : (
          <>
            <FileField
              key="pem"
              name="first"
              text="Certificate, with the authorities above it"
              accept=".pem,.crt,.cer,.cert"
              onFile={setFirst}
            />
            <FileField name="key" text="Key, without a passphrase" accept=".pem,.key" onFile={setKey} />
          </>
        )}
      </Form>
      <p className="text-muted">The key is stored encrypted and never shown.</p>
    </>
  );
}

/* --- Certificate authorities this server trusts -------------------------------------------------------------------------- */

function Trusted() {
  const query = useQuery(trustedAuthoritiesQuery);
  const [params, patch] = useUrlState();
  const open = params.get('authority');
  return (
    <section aria-labelledby="trusted" className="section">
      <h2 id="trusted">Certificate authorities this server trusts</h2>
      <p className="mb-3 max-w-[var(--cove-measure)] text-muted">
        They vouch for the other systems this server calls: sign-in providers, connections, COVE AI, alerts and the
        evidence store. The usual public authorities, and those the installer was given, are already trusted. Add your
        organization’s own here.
      </p>
      <QueryView query={query} subject="the certificate authorities">
        {({ items }) => {
          const authority = items.find(({ id }) => id === open);
          const close = () => patch({ authority: undefined });
          return (
            <>
              {items.length > 0 && (
                <ul className="panel mb-4 divide-y divide-line" aria-labelledby="trusted">
                  {items.map((one) => (
                    <Item
                      key={one.id}
                      id={one.id}
                      name={one.subject}
                      under={`Until ${formatDayOf(one.notAfter)}. Added on ${formatDayOf(one.addedAt)} by ${one.addedBy}.`}
                      onOpen={() => patch({ authority: one.id })}
                    >
                      <AuthorityState of={one} />
                    </Item>
                  ))}
                </ul>
              )}
              <FormPanel title="Add an authority">{(shut) => <AddAuthority onAdded={shut} />}</FormPanel>
              {authority && (
                <SidePanel
                  title={authority.subject}
                  returnFocusSelector={`#item-${CSS.escape(authority.id)}`}
                  onClose={close}
                >
                  <AuthorityDetail key={authority.id} authority={authority} onRemoved={close} />
                </SidePanel>
              )}
            </>
          );
        }}
      </QueryView>
    </section>
  );
}

function AuthorityState({ of: { daysLeft: days, missingIssuer } }: { of: Authority }) {
  if (days < 0) return <Badge tone="warn">Ended</Badge>;
  if (missingIssuer) return <Badge tone="warn">Not complete</Badge>;
  if (days < SOON_DAYS) return <Badge tone="warn">Ends in {daysLeft(days).toLowerCase()}</Badge>;
  return null;
}

function AuthorityDetail({ authority, onRemoved }: { authority: Authority; onRemoved: () => void }) {
  const { id, subject, issuer, keyType, fingerprint, missingIssuer, addedAt, addedBy } = authority;
  const remove = useInstanceMutation(() =>
    unwrap(api.DELETE('/instance/trusted-authorities/{id}', { params: { path: { id } } })).then(onRemoved),
  );
  return (
    <div className="space-y-5">
      {missingIssuer && (
        <Notice title={`“${missingIssuer}” is missing`} tone="warn">
          It signed this authority, but is not trusted here. Until you add it too, this one has no effect.
        </Notice>
      )}
      <dl className="grid gap-x-8 gap-y-3 sm:grid-cols-2">
        <Definition term="Issued by">{issuer === subject ? 'Itself, as a root' : issuer}</Definition>
        <Definition term="Valid">{validity(authority)}</Definition>
        <Definition term="Time left">{daysLeft(authority.daysLeft)}</Definition>
        <Definition term="Key">{keyType}</Definition>
        <Definition term="Added">
          {formatDayOf(addedAt)} by {addedBy}
        </Definition>
        <div className="sm:col-span-2">
          <Definition term="SHA-256 fingerprint">
            <Fingerprint value={fingerprint} />
          </Definition>
        </div>
      </dl>
      <ConfirmButton
        text="Remove"
        question="This server then refuses systems whose certificate it signed. Remove it?"
        pending={remove.isPending}
        doing="Removing…"
        removes
        onConfirm={() => remove.mutate(undefined)}
      />
      <Refusal error={remove.error} />
    </div>
  );
}

function AddAuthority({ onAdded }: { onAdded: () => void }) {
  const client = useQueryClient();
  // What was sent. The second yes is for exactly this: another text in the field takes the question away.
  const [sent, setSent] = useState<string>();
  const add = useSecretRequest(
    (body: S['TrustedAuthoritiesAdd']) => unwrap(api.POST('/instance/trusted-authorities', { body })),
    async () => {
      await client.invalidateQueries(refresh);
      onAdded();
    },
  );
  const doubt = add.error instanceof ApiProblem && add.error.code === 'server_certificate' ? add.error : undefined;
  return (
    <div className="space-y-4" onChange={() => setSent(undefined)}>
      <p className="text-muted">
        This server then accepts every certificate the authority signs. Once it is in the list, open it and compare the
        fingerprint with whoever runs it.
      </p>
      <Form
        label="Add an authority"
        submit="Trust it"
        kind="primary"
        pending={add.pending}
        doing="Checking…"
        error={doubt ? undefined : add.error}
        onSubmit={(values) => {
          const text = values('certificate') ?? '';
          const message = textProblem(text, MOST_KB.authorities);
          if (message) return { field: 'certificate', message };
          setSent(text);
          add.send({ certificatePem: text });
          return undefined;
        }}
      >
        <CertificateField
          name="certificate"
          most={MOST_KB.authorities}
          text="Its certificate, or several"
          note="The root, and any authority between it and your servers. It takes effect from the next call on."
        />
      </Form>
      {doubt && sent !== undefined && (
        <Notice title="This is not an authority’s certificate" tone="warn">
          <p className="mb-3">{doubt.detail}</p>
          <ConfirmButton
            text="Trust it all the same"
            question="Trust a server’s own certificate as an authority?"
            pending={add.pending}
            onConfirm={() => add.send({ certificatePem: sent, confirmed: true })}
          />
        </Notice>
      )}
    </div>
  );
}
