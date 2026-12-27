import { useId, useState, type DragEvent } from 'react';
import { Link } from 'react-router';
import { api, ApiProblem, unwrap, type Schemas } from '../../api/client';
import { useSiteMutation } from '../../api/mutations';
import { siteHeader } from '../../api/queries';
import { KEPT } from '../../components/codeHosts';
import { FieldRow, Form, TextField, useFieldProblem } from '../../components/forms';
import { FormPanel } from '../../components/openForm';
import { Notice } from '../../components/ui';
import { FileRefused } from '../../components/upload';
import { can } from '../../lib/access';
import { formatCount, plural } from '../../lib/format';
import { useScope, useScopedLink } from '../../lib/scope';
import { SystemField } from './SystemField';
import { besideText, headline, keysText, librariesDecide, librariesText, READS, SAME_PROJECT } from './words';

type S = Schemas;
type Sent = { name: string; systemId?: string; repository?: string; ref?: string; file: File };

export function useUpload() {
  return useSiteMutation(({ file, ...fields }: Sent, site) =>
    unwrap(
      api.POST('/code-scans', {
        params: { header: siteHeader(site) },
        body: { ...fields, file: '' },
        // The default serializer cannot send a file.
        bodySerializer: () => {
          const form = new FormData();
          for (const [name, value] of Object.entries(fields)) if (value) form.append(name, value);
          form.append('file', file);
          return form;
        },
      }),
    ),
  );
}
export type Upload = ReturnType<typeof useUpload>;

const NAME_LENGTH = 200;
/** What GitHub and GitLab put after the name: the main branch, or the commit. */
const BRANCH = /-(main|master)$/i;
const COMMIT = /-([0-9a-f]{40}|(?=[0-9a-f]*\d)(?=[0-9a-f]*[a-f])[0-9a-f]{7,39})$/;

/** The name of a review from its file: "payroll-main (1).zip" is "payroll". */
export function nameFromFile(fileName: string): string {
  const base = fileName
    .replace(/\.zip$/i, '')
    // What a browser adds to the second download of a file.
    .replace(/ ?\(\d+\)$/, '')
    .trim();
  return (base.replace(COMMIT, '').replace(BRANCH, '') || base).slice(0, NAME_LENGTH);
}

/** Room for a zip: dropped anywhere on it, or chosen. */
function ZipField({ file, onFile }: { file: File | undefined; onFile: (file: File) => void }) {
  const { attributes, message, clear } = useFieldProblem('file');
  const [over, setOver] = useState(false);
  const [refused, setRefused] = useState<string>();
  const id = useId();
  const take = (files: FileList | null) => {
    const [first, second] = files ?? [];
    if (!first) return;
    const wrong = second
      ? 'Drop one zip file.'
      : /\.zip$/i.test(first.name)
        ? undefined
        : `${first.name} is not a zip file.`;
    setRefused(wrong);
    if (wrong) return;
    clear();
    onFile(first);
  };
  const dragged = (event: DragEvent, now: boolean) => {
    event.preventDefault();
    setOver(now);
  };
  const edge = over ? 'border-navy bg-selected' : message || refused ? 'border-bad' : 'border-line-strong';
  return (
    <div
      role="group"
      aria-label="Drop a zip here"
      className={`w-full rounded-panel border border-dashed px-4 py-3 ${edge}`}
      onDragOver={(event) => dragged(event, true)}
      onDragLeave={(event) =>
        !event.currentTarget.contains(event.relatedTarget as Node | null) && dragged(event, false)
      }
      onDrop={(event) => {
        dragged(event, false);
        take(event.dataTransfer.files);
      }}
    >
      <span id={id} className="field-label">
        Zip file
      </span>
      <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
        <label className="btn relative cursor-pointer has-[:focus-visible]:[outline:var(--cove-focus-width)_solid_var(--cove-focus)]">
          <input
            className="sr-only"
            type="file"
            name="file"
            accept=".zip"
            aria-labelledby={id}
            onChange={(event) => {
              take(event.target.files);
              // So that the same file can be chosen again after another one was dropped.
              event.target.value = '';
            }}
            {...attributes}
          />
          {file ? 'Choose another' : 'Choose a zip'}
        </label>
        <span role="status" className="min-w-0 [overflow-wrap:anywhere]">
          {file ? file.name : <span className="text-muted pointer-coarse:hidden">or drop it here</span>}
        </span>
      </div>
      {refused ? (
        <p role="alert" className="field-problem">
          {refused}
        </p>
      ) : (
        message
      )}
    </div>
  );
}

/** As the server checks it. It has one answer for the address and the ref, so the ref is checked here first. */
const REF = /^(?!.*\.\.)[\w.][\w./-]*$/;

const REPOSITORY_FIELDS = { invalid_repository: 'repository' };

/** `again` is the review this one follows: its name, system and repository are filled in. */
export function UploadForm({ upload, again }: { upload: Upload; again?: S['CodeScan'] }) {
  const [file, setFile] = useState<File>();
  const [name, setName] = useState(again?.name ?? '');
  /** A name that a person gave stays when they choose another file. */
  const [filled, setFilled] = useState('');
  const ofRepository = upload.error instanceof ApiProblem && upload.error.code in REPOSITORY_FIELDS;
  return (
    <>
      <p className="text-muted">{KEPT} Up to 50 MB. This can take a minute.</p>
      <Form
        label="Upload source code"
        submit="Upload and review"
        kind="primary"
        pending={upload.isPending}
        doing="Reading the code…"
        error={ofRepository ? upload.error : undefined}
        fields={REPOSITORY_FIELDS}
        onSubmit={(values) => {
          const [repository, ref] = [values('repository'), values('ref')];
          if (!file) return { field: 'file', message: 'Choose a zip file.' };
          if (!name.trim()) return { field: 'name', message: 'Fill this in.' };
          if (ref && !repository) return { field: 'repository', message: 'Give the address too.' };
          if (ref && !REF.test(ref))
            return { field: 'ref', message: 'Use letters, digits, dots, dashes, underscores and slashes.' };
          upload.mutate({ name: name.trim(), systemId: values('system'), repository, ref, file });
          return undefined;
        }}
      >
        <ZipField
          file={file}
          onFile={(chosen) => {
            setFile(chosen);
            if (name.trim() && name !== filled) return;
            setFilled(nameFromFile(chosen.name));
            setName(nameFromFile(chosen.name));
          }}
        />
        <FieldRow>
          <TextField
            name="name"
            text="Project"
            width="w-72"
            required
            maxLength={NAME_LENGTH}
            note={SAME_PROJECT}
            value={name}
            onValue={setName}
          />
          <SystemField was={again?.system} />
        </FieldRow>
        <details className="basis-full" open={!!again?.repository}>
          <summary>Link findings to a repository</summary>
          <FieldRow className="mt-1">
            <TextField
              name="repository"
              text="Address"
              width="w-80"
              plain
              defaultValue={again?.repository?.url}
              hint="https://github.com/example/payroll"
              note="Each finding then links to its line at GitHub or GitLab. Nothing is fetched from this address."
            />
            <TextField
              name="ref"
              text="Branch, tag or commit"
              plain
              maxLength={200}
              note="If empty: the commit in the name of the zip’s folder, or else the default branch."
            />
          </FieldRow>
        </details>
      </Form>
      {!ofRepository && <FileRefused error={upload.error} />}
    </>
  );
}

/** What an upload brought, in counts: also for the operator, who may not open the findings. */
export function Uploaded({ scan, onOpen }: { scan: S['CodeScan']; onOpen?: () => void }) {
  const { me } = useScope();
  const scoped = useScopedLink();
  const { keys } = scan.counts;
  return (
    <Notice
      title={headline(scan)}
      action={
        can(me, 'code.read') && (
          <Link className="btn btn-primary" to={scoped(`/code/${scan.id}`)} onClick={onOpen}>
            Open the review
          </Link>
        )
      }
    >
      <p>
        {plural(scan.filesRead, 'file')} read, {formatCount(scan.filesSkipped)} skipped.
      </p>
      {scan.filesRead === 0 && <p>{READS}</p>}
      {besideText(scan.counts) && <p>{besideText(scan.counts)}</p>}
      {scan.libraries.publicKey > 0 && !librariesDecide(scan) && <p>{librariesText(scan.libraries)}</p>}
      {keys > 0 && (
        <p className="font-medium text-bad">
          {keysText(keys)}. Replace {keys === 1 ? 'it' : 'them'}.
        </p>
      )}
      {scan.cutReason && <p>{scan.cutReason}</p>}
    </Notice>
  );
}

/** The upload behind a button. */
export function UploadPanel({ next }: { next: boolean }) {
  const upload = useUpload();
  return (
    <FormPanel title="Upload source code" next={next} onOpen={upload.reset}>
      {(close) =>
        upload.data ? (
          <Uploaded scan={upload.data} onOpen={close} />
        ) : (
          <UploadForm upload={upload} />
        )
      }
    </FormPanel>
  );
}
