import { CoveLogo, FULL_NAME } from '../components/Brand';
import { Glossary } from '../components/glossary';
import { Definition, PageTitle } from '../components/ui';
import { LATER_AREAS } from '../lib/areas';
import { useScope } from '../lib/scope';

export function About() {
  const { me } = useScope();
  return (
    <>
      <PageTitle title="About" />
      {/* One column on a narrow screen; on a wide one the facts sit beside the list, so the page is not half empty. */}
      <div className="grid max-w-[84rem] gap-x-12 gap-y-6 @4xl:grid-cols-[minmax(0,2fr)_minmax(0,3fr)] @4xl:items-start">
        <div className="space-y-6">
          <div>
            <CoveLogo className="w-36" />
            <p className="mt-2">{FULL_NAME}</p>
          </div>
          <dl className="grid grid-cols-2 gap-x-8 gap-y-2 @4xl:grid-cols-1 @6xl:grid-cols-2">
            <Definition term="Version">{__APP_VERSION__}</Definition>
            <Definition term="API">v1</Definition>
            <Definition term="Environment">{me.environment}</Definition>
          </dl>
        </div>
        <section aria-labelledby="later" className="section">
          <h2 id="later">Not available yet</h2>
          <ul className="panel divide-y divide-line">
            {LATER_AREAS.map((area) => (
              <li key={area.path} className="px-3 py-1.5">
                <span className="font-medium">{area.name}</span>
                <span className="block text-muted">No page shows these yet:</span>
                <ul className="list-disc pl-5 text-muted">
                  {area.missing.map((item) => (
                    <li key={item}>{item}</li>
                  ))}
                </ul>
              </li>
            ))}
          </ul>
        </section>
      </div>
      <div className="folds mt-10 max-w-[84rem]">
        <Glossary />
      </div>
    </>
  );
}
