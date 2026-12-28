import type { Schemas } from '../api/client';
import { SelectField, TextField, UTC_HINT, UTC_PROBLEM, utcValue } from './forms';

/** The Configuration Manager classes COVE reads. A class not collected must be said, or its absence would look like a finding. */
const CLASSES = [
  { id: 'v_GS_OPERATING_SYSTEM', text: 'Operating system' },
  { id: 'v_GS_INSTALLED_SOFTWARE', text: 'Installed software' },
  { id: 'v_GS_COVE_CRYPTO_PROVIDER', text: 'Cryptographic providers' },
];

const TIME: Record<string, string> = {
  'cove.facts': 'Template written at (UTC)',
  'adcs.export': 'Exported at (UTC)',
  'sccm.inventory-export': 'Exported at (UTC)',
  'defender.vulnerability-export': 'Exported at (UTC)',
};

/** Defender's JSON does not say when it was made either. */
const isCsv = (fileName: string) => /\.csv$/i.test(fileName);
export const asksAbout = (adapterKind: string, fileName?: string) =>
  fileName !== undefined && adapterKind in TIME && (isCsv(fileName) || adapterKind === 'defender.vulnerability-export');

/** A CSV file cannot say when it was written or what it covers, so the person uploading it does. A JSON file says so itself. */
export function CsvFields({ adapterKind }: { adapterKind: string }) {
  return (
    <fieldset className="space-y-2 border-t border-line pt-3">
      <legend className="sr-only">About this file</legend>
      <p className="text-muted">This file does not hold these details, so state them here.</p>
      <div className="flex flex-wrap items-end gap-4">
        <TextField name="writtenAt" text={TIME[adapterKind] ?? ''} hint={UTC_HINT} required />
        {adapterKind === 'adcs.export' && (
          <SelectField
            name="table"
            text="Table"
            required
            empty="Choose"
            options={[
              { value: 'certificates', text: 'Certificates' },
              { value: 'bindings', text: 'Bindings' },
            ]}
          />
        )}
      </div>
      {adapterKind === 'sccm.inventory-export' && (
        <fieldset>
          <legend className="field-label">Collected by the inventory. A class you leave clear is recorded as unavailable</legend>
          <div className="flex flex-wrap gap-4">
            {CLASSES.map(({ id, text }) => (
              <label key={id} className="flex items-center gap-1.5">
                <input type="checkbox" name="collected" value={id} />
                {text}
              </label>
            ))}
          </div>
        </fieldset>
      )}
    </fieldset>
  );
}

/** The manifest additions for a CSV file, or the problem with what was entered. */
export function csvManifest(adapterKind: string, fileName: string, data: FormData): Partial<Schemas['FileManifest']> | string {
  const text = data.get('writtenAt');
  const writtenAt = utcValue(typeof text === 'string' ? text.trim() : undefined);
  if (!writtenAt) return writtenAt === null ? UTC_PROBLEM : 'State when the file was written';
  if (adapterKind === 'cove.facts') return { format: 'csv', options: { generatedAt: writtenAt } };
  if (adapterKind === 'defender.vulnerability-export')
    return { format: isCsv(fileName) ? 'csv' : 'json', options: { exportedAt: writtenAt } };
  if (adapterKind === 'adcs.export') {
    const table = data.get('table');
    if (!table) return 'Choose which table the file holds';
    return { format: 'csv', options: { schema: 'cove.adcs-export/1', exportedAt: writtenAt, table } };
  }
  const collected = data.getAll('collected');
  if (collected.length === 0) return 'Choose at least one class that was collected';
  return {
    format: 'csv',
    options: {
      schema: 'cove.sccm-inventory/1',
      exportedAt: writtenAt,
      collectedClasses: collected,
      unavailableClasses: CLASSES.map(({ id }) => id).filter((id) => !collected.includes(id)),
    },
  };
}
