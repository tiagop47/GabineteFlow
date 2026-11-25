/**
 * Reference-counted body scroll lock shared by modal overlays (native dialogs and the mobile
 * navigation drawer) so nested or overlapping overlays never unlock scrolling prematurely or leak
 * `overflow-hidden`.
 */
let activeLocks = 0;
let hadLockBeforeFirst = false;

export function acquireBodyScrollLock(doc: Document = document): () => void {
  let released = false;
  if (activeLocks === 0) {
    hadLockBeforeFirst = doc.body.classList.contains('overflow-hidden');
    if (!hadLockBeforeFirst) doc.body.classList.add('overflow-hidden');
  }
  activeLocks++;

  return () => {
    if (released) return;
    released = true;
    activeLocks = Math.max(0, activeLocks - 1);
    if (activeLocks === 0 && !hadLockBeforeFirst) {
      doc.body.classList.remove('overflow-hidden');
    }
  };
}
