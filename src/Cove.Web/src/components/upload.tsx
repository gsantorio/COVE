import { useRef, useState, type ReactNode } from 'react';
import { api, ApiProblem, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { siteHeader } from '../api/queries';
import { applicationOf } from './applications';
import { CsvFields, csvManifest, takesCsv } from './csvOptions';
import { Refusal } from './forms';
import { IdentityFields, identityManifest, isIdentity, savedAt } from './identityOptions';
import { ImportProgress } from './ImportProgress';
import { ActionButton, Notice } from './ui';

type S = Schemas;

/** A file COVE would not take: what is wrong with it in a sentence, and the way on. The code is for whoever supports COVE. */
export function FileRefused({ error, action }: { error: unknown; action?: ReactNode }) {
  if (!error) return null;
  const problem = error instanceof ApiProblem && error.status >= 400 && error.status < 500 ? error : undefined;
  return (
    <Notice
      alert
      tone={problem ? 'warn' : 'bad'}
      title={problem ? 'This file was not accepted' : 'The file could not be checked'}
      action={action}
    >
      {problem ? (problem.detail ?? problem.message) : 'The server did not answer. Nothing was saved. Try again.'}
      {problem && <p className="mt-1 text-xs">Code: {problem.code}</p>}
    </Notice>
  );
}

/**
 * Sends one file to a connection: COVE checks it and shows what it would add, and a second click saves it.
 * With one connection given, the choice of connection is not shown.
 */
export function UploadFile({ sources }: { sources: S['Connector'][] }) {
  const [code, setCode] = useState(sources[0]?.code ?? '');
  const [file, setFile] = useState<File>();
  const [problem, setProblem] = useState<string>();
  const picker = useRef<HTMLInputElement>(null);
  const source = sources.find((candidate) => candidate.code === code) ?? sources[0];

  const preview = useSiteMutation(({ chosen, more }: { chosen: File; more?: Partial<S['FileManifest']> }, site) => {
    const manifest: S['FileManifest'] = { sourceCode: source?.code ?? '', fileName: chosen.name, ...more };
    return unwrap(
      api.POST('/imports/preview', {
        params: { header: siteHeader(site) },
        body: { manifest, file: '' },
        // The manifest is one JSON part and the file goes as it is, which the default serializer cannot do.
        bodySerializer: () => {
          const form = new FormData();
          form.append('manifest', JSON.stringify(manifest));
          form.append('file', chosen);
          return form;
        },
      }),
    );
  });
  const commit = useSiteMutation((id: string, site) =>
    unwrap(api.POST('/imports/{id}/commit', { params: { path: { id }, header: siteHeader(site) } })),
  );
  const csvFile = source !== undefined && takesCsv(source.adapterKind) && /\.csv$/i.test(file?.name ?? '');
  const reset = () => {
    preview.reset();
    commit.reset();
  };

  const again = (
    <button
      type="button"
      className="btn"
      onClick={() => {
        if (picker.current) picker.current.value = '';
        setFile(undefined);
        reset();
        picker.current?.click();
      }}
    >
      Choose another file
    </button>
  );

  return (
    <div className="space-y-5">
      <form
        aria-label="Upload a file"
        className="panel space-y-3 px-4 py-3"
        onSubmit={(event) => {
          event.preventDefault();
          commit.reset();
          if (!file || !source) {
            setProblem('Choose a file first');
            return;
          }
          const entered = new FormData(event.currentTarget);
          const more = csvFile
            ? csvManifest(source.adapterKind, entered)
            : isIdentity(source.adapterKind)
              ? identityManifest(entered, file)
              : source.adapterKind === 'tls.test-tools'
                ? { options: { testedAt: savedAt(file) } }
                : undefined;
          if (typeof more === 'string') {
            setProblem(more);
            return;
          }
          setProblem(undefined);
          preview.mutate({ chosen: file, more });
        }}
      >
        <p className="text-muted">
          Check the file first. Nothing is saved until you see the result and agree.
        </p>
        <div className="flex flex-wrap items-end gap-4">
          <label hidden={sources.length === 1}>
            <span className="field-label">Connection</span>
            <select
              className="field"
              value={source?.code}
              onChange={(event) => {
                setCode(event.target.value);
                reset();
              }}
            >
              {sources.map((option) => (
                <option key={option.code} value={option.code}>
                  {option.name} ({applicationOf(option.adapterKind, option.code).name}: {option.adapterKind})
                </option>
              ))}
            </select>
          </label>
          <label>
            <span className="field-label">File</span>
            <input
              ref={picker}
              className="field max-w-full"
              type="file"
              onChange={(event) => {
                setFile(event.target.files?.[0]);
                setProblem(undefined);
                reset();
              }}
            />
          </label>
          {/* Once a file was checked, saving it is the next step, and checking another is not. */}
          <ActionButton
            type="submit"
            className={preview.data ? 'btn' : 'btn btn-primary'}
            pending={preview.isPending}
            doing="Uploading…"
          >
            Check this file
          </ActionButton>
        </div>
        {csvFile && source && <CsvFields key={source.adapterKind} adapterKind={source.adapterKind} />}
        {source && isIdentity(source.adapterKind) && <IdentityFields />}
        {problem && (
          <p role="alert" className="text-bad">
            {problem}
          </p>
        )}
        {source && (
          <p className="text-xs text-muted">
            Accepts {source.adapter.acceptedContentTypes.join(', ')}; schema{' '}
            {source.adapter.supportedSchemaVersions.join(', ')}.
          </p>
        )}
      </form>
      <FileRefused error={preview.error} action={again} />
      {preview.data && !commit.data && (
        <ImportProgress
          key={preview.data.id}
          id={preview.data.id}
          action={(run) =>
            // Saving a check that accepted nothing would record a delivery that brought nothing.
            run.status !== 'previewed' || run.counts.accepted === 0 ? (
              again
            ) : (
              <ActionButton
                className="btn btn-primary"
                pending={commit.isPending}
                doing="Saving…"
                onClick={() => commit.mutate(preview.data.id)}
              >
                Save what was checked
              </ActionButton>
            )
          }
        />
      )}
      <Refusal error={commit.error} />
      {commit.data && <ImportProgress key={`commit ${commit.data.id}`} id={commit.data.id} />}
    </div>
  );
}
