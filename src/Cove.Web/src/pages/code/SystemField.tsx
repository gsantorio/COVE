import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import type { Schemas } from '../../api/client';
import { codeSystemsQuery } from '../../api/codeSources';
import { SelectField } from '../../components/forms';
import { useScope } from '../../lib/scope';

/** The system a review belongs to. `was` is the one of the review before; a retired one cannot be chosen again. */
export function SystemField({ was }: { was?: Schemas['CodeScan']['system'] }) {
  const { site } = useScope();
  const loaded = useQuery(codeSystemsQuery(site)).data?.items;
  const systems = loaded ?? (was ? [was] : []);
  const [chosen, setChosen] = useState(was?.id ?? '');
  // Until the list is there, the one of the review before stands in for it.
  const value = systems.some(({ id }) => id === chosen) ? chosen : '';
  return (
    <SelectField
      name="system"
      text="System"
      empty="None"
      options={systems.map(({ id, name }) => ({ value: id, text: name }))}
      value={value}
      onChange={setChosen}
    />
  );
}
