import { useState } from 'react';
import { guideText, type Guide, type Step } from './applications';

/** Puts text on the clipboard and says so. A browser refuses that on a page without https, and then says that instead. */
export function CopyButton({
  text,
  children,
  className = 'btn',
}: {
  text: string;
  children: string;
  className?: string;
}) {
  const [state, setState] = useState<'copied' | 'refused'>();
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
      setState('copied');
    } catch {
      setState('refused');
    }
  };
  return (
    <span className="inline-flex flex-wrap items-center gap-2">
      <button type="button" className={className} onClick={() => void copy()}>
        {children}
      </button>
      {state && (
        <span role="status" className="text-xs text-muted">
          {state === 'copied' ? 'Copied' : 'This browser blocked copying. Select the text and copy it.'}
        </span>
      )}
    </span>
  );
}

function StepText({ step }: { step: Step }) {
  if (typeof step === 'string') return step;
  const commands = [
    { system: 'Linux or macOS', command: step.linux },
    { system: 'Windows PowerShell', command: step.windows },
  ];
  return (
    <>
      {step.text}
      {commands.map(
        ({ system, command }) =>
          command && (
            <div key={system} className="mt-1.5">
              <p className="text-xs text-muted">{system}</p>
              <pre className="rounded-panel border border-line p-2 font-mono break-words whitespace-pre-wrap">
                {command}
              </pre>
            </div>
          ),
      )}
    </>
  );
}

const stepKey = (step: Step) => (typeof step === 'string' ? step : step.text);

function Downloads({ files }: { files: NonNullable<Guide['downloads']> }) {
  return (
    <div>
      <h4 className="text-sm font-semibold">Files to download</h4>
      <ul className="space-y-1">
        {files.map(({ file, as, text }) => (
          <li key={file}>
            <a className="link" href={`/files/${file}`} download={as}>
              {text}
            </a>{' '}
            <span className="text-xs text-muted">{as}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}

/** How to connect, folded under the form: who does it, what to have ready, the steps in order, and what COVE reads. */
export function HowTo({ title, guide, said }: {
  title: string;
  guide: Guide;
  /** The panel says at its top how far this was tried. */
  said: boolean;
}) {
  return (
    <section aria-label="How to connect" className="panel space-y-3 p-4">
      <div>
        <h4 className="text-sm font-semibold">Who does this</h4>
        <p className="text-muted">{guide.who}</p>
      </div>
      <div>
        <h4 className="text-sm font-semibold">Have ready</h4>
        <ul className="list-disc pl-5 text-muted">
          {guide.needs.map((need) => (
            <li key={need}>{need}</li>
          ))}
        </ul>
      </div>
      {guide.downloads && <Downloads files={guide.downloads} />}
      <div>
        <h4 className="text-sm font-semibold">Steps</h4>
        <ol className="list-decimal space-y-1.5 pl-5">
          {guide.steps.map((step) => (
            <li key={stepKey(step)} className="break-words">
              <StepText step={step} />
            </li>
          ))}
        </ol>
      </div>
      <div>
        <h4 className="text-sm font-semibold">What it reads</h4>
        <p className="text-muted">{guide.reads}</p>
      </div>
      {(!said || guide.provenNote) && (
        <p className="text-sm text-muted">
          {guide.provenNote ??
            (guide.proven === 'lab'
              ? 'Tried against real systems in a lab.'
              : 'Tested with sample files only, not against the real product yet.')}
        </p>
      )}
      <CopyButton text={guideText(title, guide)}>Copy these steps</CopyButton>
    </section>
  );
}
