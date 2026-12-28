import type { Schemas } from '../api/client';
import { TextField } from './forms';

const KIND = 'identity.public-files';

export const isIdentity = (adapterKind: string) => adapterKind === KIND;

/** What a sign-in or domain file does not say about itself. */
export function IdentityFields() {
  return (
    <fieldset className="space-y-2 border-t border-line pt-3">
      <legend className="sr-only">About this file</legend>
      <div className="flex flex-wrap items-end gap-4">
        <TextField name="system" text="System it is for (optional)" hint="Name as on Systems" />
        <TextField name="provider" text="Provider or domain, if the file does not name it" hint="https://login.example.test" />
      </div>
      <p className="text-xs text-muted">A key set never names its provider.</p>
    </fieldset>
  );
}

/** When a file was saved, from the file itself. A clock that runs ahead must not make it newer than now. */
export const savedAt = (file: File) => new Date(Math.min(file.lastModified, Date.now())).toISOString();

export function identityManifest(data: FormData, file: File): Partial<Schemas['FileManifest']> {
  const text = (name: string) => {
    const value = data.get(name);
    return typeof value === 'string' && value.trim() ? { [name]: value.trim() } : {};
  };
  return { options: { savedAt: savedAt(file), ...text('system'), ...text('provider') } };
}
