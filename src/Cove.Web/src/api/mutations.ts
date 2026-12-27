import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useScope } from '../lib/scope';
import { ApiProblem } from './client';
import { endSession } from './queries';

/**
 * Runs a change in the selected site, then reads everything shown for that site again, so the next change is made
 * against current versions. Source evidence is left alone because each read of it is audited.
 */
export function useSiteMutation<Variables, Result>(run: (variables: Variables, site: string) => Promise<Result>) {
  const { site } = useScope();
  const refresh = useRefreshSite();
  return useMutation({ mutationFn: (variables: Variables) => run(variables, site), onSuccess: refresh });
}

export function useRefreshSite() {
  const { site } = useScope();
  const client = useQueryClient();
  return () =>
    client.invalidateQueries({
      predicate: ({ queryKey: [root, owner, kind] }) =>
        root === 'site' && owner === site && kind !== 'me' && kind !== 'evidence',
    });
}

/** Runs a change to the whole installation: accounts, providers, the sign-in policy. Then what is shown of it is read again. */
export function useInstanceMutation<Variables, Result>(run: (variables: Variables) => Promise<Result>) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: run,
    onSuccess: () => client.invalidateQueries({ queryKey: ['instance'] }),
  });
}

/**
 * Sends something that must not be kept: a password, a code or a key goes out, or a secret that is shown once comes
 * back. The query client remembers what a mutation sent and received for minutes. This remembers neither: the answer goes
 * to `onSuccess` and nowhere else.
 */
export function useSecretRequest<Variables, Result>(
  run: (variables: Variables) => Promise<Result>,
  onSuccess: (result: Result, variables: Variables) => void,
) {
  const client = useQueryClient();
  const [state, setState] = useState<{ pending: boolean; error: unknown }>({ pending: false, error: undefined });
  const send = async (variables: Variables) => {
    setState({ pending: true, error: undefined });
    let result: Result;
    try {
      result = await run(variables);
    } catch (error) {
      setState({ pending: false, error });
      if (error instanceof ApiProblem && error.status === 401) endSession(client);
      return;
    }
    setState({ pending: false, error: undefined });
    onSuccess(result, variables);
  };
  return { ...state, send: (variables: Variables) => void send(variables) };
}
