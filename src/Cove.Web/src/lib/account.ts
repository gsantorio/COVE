import { createContext, use } from 'react';
import type { Schemas } from '../api/client';

/**
 * The account that has signed in, for the pages that belong to no site. Null for a sample account. The console uses it
 * only to leave out what the server would refuse.
 */
export const AccountContext = createContext<Schemas['AccountIdentity'] | null>(null);

export const useAccount = () => use(AccountContext);

/** The one wording of who may give roles, make accounts and set up sign-in. */
export const INSTANCE_ADMINISTRATORS = 'the root administrator and instance administrators';
