import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import { afterEach, beforeEach, vi } from 'vitest';
import { NOW } from '../../mock/data.ts';
import { MOCK_CSRF } from '../../mock/handler.ts';

// A test waits up to three seconds for the page to follow, not the library's one: on a busy machine one second is
// sometimes too short, and a test that fails by chance teaches nobody anything.
configure({ asyncUtilTimeout: 3000 });

beforeEach(() => {
  // The day of the sample. A date on a page leaves its year out only in that year, so the words must not turn with the calendar.
  vi.useFakeTimers({ toFake: ['Date'], now: Date.parse(NOW) });
  document.cookie = `cove.csrf=${MOCK_CSRF}`;
  vi.stubGlobal('scrollTo', () => undefined);
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});
