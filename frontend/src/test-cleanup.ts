import { afterEach, vi } from 'vitest';

// jsdom does not implement modal dialogs. Stub the element here, never Dialog's lifecycle hooks: Angular keeps
// the hook it saw when a template was first created, so a mock would outlive its restore.
if (!('showModal' in HTMLDialogElement.prototype)) {
  Object.defineProperties(HTMLDialogElement.prototype, {
    showModal: {
      configurable: true,
      writable: true,
      value(this: HTMLDialogElement) {
        this.setAttribute('open', '');
      },
    },
    close: {
      configurable: true,
      writable: true,
      value(this: HTMLDialogElement) {
        this.removeAttribute('open');
      },
    },
  });
}

// Spec files share one browser environment per worker (the Angular runner does not isolate them). What a
// test leaves in storage, spies or global stubs would change later files, depending on their order.
afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  localStorage.clear();
  sessionStorage.clear();
});
