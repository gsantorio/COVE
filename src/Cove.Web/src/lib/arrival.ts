/* eslint-disable no-restricted-globals -- One mark that Home has been seen in this browser session, so that its parts
   arrive in turn once and not at every visit. It says nothing about the person, the site or any evidence. */
import { useEffect, useState } from 'react';

const KEY = 'cove.home-seen';

function seen(): boolean {
  try {
    return sessionStorage.getItem(KEY) !== null;
  } catch {
    // Storage is switched off: better no motion than motion every time.
    return true;
  }
}

/** True on the first view of Home in this browser session, and for as long as that view stays open. */
export function useFirstView(): boolean {
  const [first] = useState(() => !seen());
  useEffect(() => {
    try {
      sessionStorage.setItem(KEY, '1');
    } catch {
      // Nothing to remember it in.
    }
  }, []);
  return first;
}
