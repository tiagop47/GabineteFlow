import { afterEach, vi } from 'vitest';

// Spec files share one browser environment per worker (the Angular runner does not isolate them). What a
// test leaves in storage, spies or global stubs would change later files, depending on their order.
afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  localStorage.clear();
  sessionStorage.clear();
});
