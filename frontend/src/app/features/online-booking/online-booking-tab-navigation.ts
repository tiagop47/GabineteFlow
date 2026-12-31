import { ElementRef } from '@angular/core';
import { nextRovingTabIndex } from '../../shared/tab-keyboard';
import {
  DEFAULT_ONLINE_BOOKING_TAB,
  OnlineBookingTab,
  OnlineBookingTabMeta,
} from './online-booking-settings-types';

/**
 * Roving-tabindex navigation for the settings tab bar: arrow/Home/End key
 * handling, focus movement and horizontal scroll reveal of the active tab.
 * Pure DOM helper owned by the settings page; routing stays with the page.
 */
export class OnlineBookingTabNavigation {
  constructor(
    private readonly tabs: readonly OnlineBookingTabMeta[],
    private readonly activeTab: () => OnlineBookingTab,
    private readonly tabButtons: () => readonly ElementRef<HTMLButtonElement>[],
    private readonly tabScroller: () => ElementRef<HTMLDivElement> | undefined,
  ) {}

  /** Tab to select for a keydown on `currentIndex`, or null when the key is not handled. */
  nextTab(event: KeyboardEvent, currentIndex: number): OnlineBookingTab | null {
    const nextIndex = nextRovingTabIndex(event, this.tabs.length, currentIndex);
    if (nextIndex === null) return null;
    return this.tabs[nextIndex]?.id ?? DEFAULT_ONLINE_BOOKING_TAB;
  }

  focusButton(tab: OnlineBookingTab): void {
    const index = this.tabs.findIndex((item) => item.id === tab);
    if (index < 0) return;
    this.tabButtons()[index]?.nativeElement.focus();
  }

  /** Scrolls the active tab button into view inside the horizontal scroller. */
  revealActiveTab(): void {
    const scroller = this.tabScroller()?.nativeElement;
    const buttons = this.tabButtons();
    if (!scroller || !buttons.length) return;
    const index = this.tabs.findIndex((item) => item.id === this.activeTab());
    const button = buttons[index]?.nativeElement;
    if (!button) return;

    const scrollerRect = scroller.getBoundingClientRect();
    const buttonRect = button.getBoundingClientRect();
    if (buttonRect.width === 0 || scrollerRect.width === 0) return;

    if (buttonRect.left < scrollerRect.left) {
      scroller.scrollLeft += buttonRect.left - scrollerRect.left;
    } else if (buttonRect.right > scrollerRect.right) {
      scroller.scrollLeft += buttonRect.right - scrollerRect.right;
    }
  }
}
