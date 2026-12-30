/**
 * Roving-tabindex arrow/Home/End navigation for tab bars (ARIA tabs pattern).
 * Returns the index of the tab to select, or null when the key is not handled.
 * Wrap-around is preserved; the caller selects the tab and moves focus to its button.
 */
export function nextRovingTabIndex(
  event: KeyboardEvent,
  itemCount: number,
  currentIndex: number,
): number | null {
  if (itemCount <= 0) return null;
  let nextIndex: number;
  switch (event.key) {
    case 'ArrowRight':
      nextIndex = (currentIndex + 1) % itemCount;
      break;
    case 'ArrowLeft':
      nextIndex = (currentIndex - 1 + itemCount) % itemCount;
      break;
    case 'Home':
      nextIndex = 0;
      break;
    case 'End':
      nextIndex = itemCount - 1;
      break;
    default:
      return null;
  }
  event.preventDefault();
  return nextIndex;
}
