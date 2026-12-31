import AxeBuilder from '@axe-core/playwright';
import { expect, type Page } from '@playwright/test';

export const VISUAL_VIEWPORTS = [
  { width: 390, height: 844 },
  { width: 1024, height: 768 },
  { width: 1440, height: 900 },
] as const;

export const EDGE_VIEWPORTS = [
  { width: 390, height: 844 },
  { width: 1440, height: 900 },
] as const;

const MIN_TARGET_PX = 44;

export interface ResponsiveFinding {
  kind: 'page-overflow' | 'clipped' | 'small-target' | 'zooming-field';
  element: string;
  size?: string;
}

/**
 * Copied from e2e/responsive.spec.ts (as required by V1 brief: do not edit the original file).
 * Checks horizontal page overflow, clipped elements, interactive touch targets <44px, and input font-size <16px.
 */
export async function auditResponsiveLayout(page: Page): Promise<ResponsiveFinding[]> {
  return page.evaluate((minimum) => {
    const findings: ResponsiveFinding[] = [];
    const viewport = document.documentElement.clientWidth;
    const describe = (element: Element) => {
      const text = (element.getAttribute('aria-label') || element.textContent || '')
        .trim()
        .replace(/\s+/g, ' ')
        .slice(0, 30);
      const classes = String(element.getAttribute('class') ?? '')
        .split(/\s+/)
        .filter((name) => name && !name.startsWith('ng-'))
        .slice(0, 2)
        .join('.');
      return `${element.tagName.toLowerCase()}${classes ? '.' + classes : ''} "${text}"`;
    };
    const visible = (element: Element) => {
      const style = getComputedStyle(element);
      const box = element.getBoundingClientRect();
      return (
        style.visibility !== 'hidden' && style.display !== 'none' && box.width > 1 && box.height > 1
      );
    };
    const insideScroller = (element: Element) => {
      for (let parent = element.parentElement; parent; parent = parent.parentElement) {
        if (['auto', 'scroll'].includes(getComputedStyle(parent).overflowX)) return true;
      }
      return false;
    };

    const insideVisuallyHidden = (element: Element) => {
      for (let parent = element.parentElement; parent; parent = parent.parentElement) {
        const style = getComputedStyle(parent);
        if (style.clipPath === 'inset(50%)') return true;
        if (style.overflow === 'hidden') {
          const box = parent.getBoundingClientRect();
          if (box.width <= 1 && box.height <= 1) return true;
        }
      }
      return false;
    };

    if (document.documentElement.scrollWidth > window.innerWidth) {
      findings.push({
        kind: 'page-overflow',
        element: `${document.documentElement.scrollWidth}px em ${window.innerWidth}px`,
      });
    }
    for (const element of Array.from(document.querySelectorAll('body *'))) {
      if (
        !visible(element) ||
        element.closest('.sidebar, svg, [aria-hidden="true"]') ||
        insideVisuallyHidden(element)
      )
        continue;
      if (element.getBoundingClientRect().right > viewport + 1 && !insideScroller(element)) {
        findings.push({ kind: 'clipped', element: describe(element) });
      }
    }
    const targets = document.querySelectorAll(
      'button, select, textarea, input:not([type="hidden"]), [role="button"], [role="tab"], a[gfButton]',
    );
    for (const element of Array.from(targets)) {
      if (!visible(element) || element.closest('.sidebar')) continue;
      // A checkbox's real target is its label.
      const target = element.closest('label') ?? element;
      const box = target.getBoundingClientRect();
      if (box.height < minimum - 0.5 || box.width < minimum - 0.5) {
        findings.push({
          kind: 'small-target',
          element: describe(element),
          size: `${Math.round(box.width)}x${Math.round(box.height)}`,
        });
      }
    }
    // Below 16px iOS zooms the page when the field gets focus.
    const fields = document.querySelectorAll(
      'select, textarea, input:not([type="hidden"]):not([type="checkbox"]):not([type="radio"])',
    );
    for (const element of Array.from(fields)) {
      if (!visible(element) || element.closest('.sidebar')) continue;
      const size = Number.parseFloat(getComputedStyle(element).fontSize);
      if (size < 16) {
        findings.push({ kind: 'zooming-field', element: describe(element), size: `${size}px` });
      }
    }
    return findings;
  }, MIN_TARGET_PX);
}

export async function expectNoHorizontalOverflow(page: Page, label: string): Promise<void> {
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - window.innerWidth,
  );
  expect.soft(overflow, `Scroll horizontal detetado em ${label}`).toBeLessThanOrEqual(0);
}

export async function runAxeAudit(page: Page) {
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21aa'])
    .analyze();
  return results.violations.map((v) => ({
    id: v.id,
    impact: v.impact,
    help: v.help,
    nodes: v.nodes.map((n) => ({
      target: n.target,
      failureSummary: n.failureSummary,
    })),
  }));
}

export async function stabilizePage(page: Page): Promise<void> {
  await page.evaluate(async () => {
    await document.fonts.ready;
    await Promise.all(
      document
        .getAnimations()
        .filter((animation) => animation.effect?.getTiming().iterations !== Infinity)
        .map((animation) => animation.finished.catch(() => undefined)),
    );
    await new Promise<void>((resolve) => setTimeout(resolve, 30));
    window.scrollTo(0, 0);
  });
}
