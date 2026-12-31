import {
  ChangeDetectionStrategy,
  Component,
  computed,
  CSP_NONCE,
  DestroyRef,
  inject,
  input,
  signal,
} from '@angular/core';
import { downloadBlob } from '../../core/download';
import {
  encodeQrMatrix,
  qrSvgGeometry,
  renderQrSvg,
  type QrSvgGeometry,
} from '../../shared/qr/qr-svg';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

type QrKind = 'pagina' | 'marcar' | 'conta';

interface QrCard {
  readonly kind: QrKind;
  readonly title: string;
  readonly description: string;
  readonly url: string;
  readonly fileSlug: string;
  readonly svg: string;
  readonly geometry: QrSvgGeometry;
  readonly label: string;
}

interface QrFeedback {
  readonly kind: QrKind;
  readonly text: string;
  readonly tone: 'success' | 'danger';
}

const QR_PREVIEW_SIZE = 240;
const PNG_SIZE = 1024;
const QUIET_ZONE = 4;
const FEEDBACK_MS = 5000;

function escapeHtml(value: string): string {
  return value
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;');
}

function defaultOrigin(): string {
  return typeof window === 'undefined' ? '' : window.location.origin;
}

function safeHttpOrigin(raw: string): string {
  try {
    const url = new URL(raw);
    return url.protocol === 'https:' || url.protocol === 'http:' ? url.origin : '';
  } catch {
    return '';
  }
}

function configuredOrigin(input: string | null | undefined): string {
  const value = input?.trim();
  return safeHttpOrigin(value || defaultOrigin());
}

/** QR codes for the public clinic page, booking and client area (counter/waiting room). */
@Component({
  selector: 'gf-online-booking-qr-codes',
  imports: [...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './online-booking-qr-codes.html',
})
export class OnlineBookingQrCodes {
  private readonly destroyRef = inject(DestroyRef);
  private readonly styleNonce = inject(CSP_NONCE);

  readonly slug = input<string | null>(null);
  readonly clinicName = input<string>('');
  readonly origin = input<string | null>(null);

  protected readonly feedback = signal<QrFeedback | null>(null);
  private feedbackTimer: ReturnType<typeof setTimeout> | null = null;

  protected readonly hasSlug = computed(() => !!this.slug()?.trim());

  protected readonly cards = computed<QrCard[]>(() => {
    const slug = this.slug()?.trim();
    if (!slug) return [];
    const base = configuredOrigin(this.origin());
    if (!base) return [];
    const encoded = encodeURIComponent(slug);
    const clinic = this.clinicName().trim();
    const items: ReadonlyArray<{
      kind: QrKind;
      title: string;
      description: string;
      path: string;
    }> = [
      {
        kind: 'pagina',
        title: 'Página do gabinete',
        description: 'Para montra, cartão de visita e sala de espera.',
        path: `/g/${encoded}`,
      },
      {
        kind: 'marcar',
        title: 'Nova marcação',
        description: 'Para o balcão: o cliente agenda a próxima sessão em segundos.',
        path: `/marcar/${encoded}`,
      },
      {
        kind: 'conta',
        title: 'Área de cliente',
        description: 'Para criar conta com o email, preencher a pré-ficha e ver packs.',
        path: `/marcar/${encoded}/conta`,
      },
    ];
    return items.flatMap((item) => {
      const url = `${base}${item.path}`;
      const label = clinic ? `${item.title} — ${clinic}` : item.title;
      try {
        return [
          {
            ...item,
            url,
            fileSlug: slug,
            svg: renderQrSvg(url, { size: QR_PREVIEW_SIZE, label }),
            geometry: qrSvgGeometry(url),
            label,
          },
        ];
      } catch {
        return [];
      }
    });
  });

  constructor() {
    this.destroyRef.onDestroy(() => {
      if (this.feedbackTimer !== null) clearTimeout(this.feedbackTimer);
    });
  }

  private showFeedback(kind: QrKind, text: string, tone: QrFeedback['tone']): void {
    if (this.feedbackTimer !== null) {
      clearTimeout(this.feedbackTimer);
      this.feedbackTimer = null;
    }
    this.feedback.set({ kind, text, tone });
    if (tone === 'success') {
      this.feedbackTimer = setTimeout(() => this.feedback.set(null), FEEDBACK_MS);
    }
  }

  protected async copyLink(card: QrCard): Promise<void> {
    try {
      if (!navigator.clipboard?.writeText) throw new Error('clipboard unavailable');
      await navigator.clipboard.writeText(card.url);
      this.showFeedback(card.kind, 'Link copiado.', 'success');
    } catch {
      this.showFeedback(
        card.kind,
        'Não foi possível copiar o link. Selecione o endereço e copie manualmente.',
        'danger',
      );
    }
  }

  protected downloadSvg(card: QrCard): void {
    const blob = new Blob([card.svg], { type: 'image/svg+xml;charset=utf-8' });
    downloadBlob(blob, `qr-${card.fileSlug}-${card.kind}.svg`);
  }

  protected downloadPng(card: QrCard): void {
    const showError = () => {
      this.showFeedback(
        card.kind,
        'Não foi possível gerar o PNG. Tente descarregar o SVG.',
        'danger',
      );
    };
    try {
      const matrix = encodeQrMatrix(card.url);
      const canvas = document.createElement('canvas');
      canvas.width = PNG_SIZE;
      canvas.height = PNG_SIZE;
      const context = canvas.getContext('2d');
      if (!context) throw new Error('canvas unavailable');

      const moduleSize = Math.floor(PNG_SIZE / (matrix.length + 2 * QUIET_ZONE));
      const offset = Math.floor((PNG_SIZE - matrix.length * moduleSize) / 2);
      context.fillStyle = 'white';
      context.fillRect(0, 0, PNG_SIZE, PNG_SIZE);
      context.fillStyle = 'black';
      matrix.forEach((row, y) => {
        row.forEach((dark, x) => {
          if (dark) {
            context.fillRect(
              offset + x * moduleSize,
              offset + y * moduleSize,
              moduleSize,
              moduleSize,
            );
          }
        });
      });
      canvas.toBlob((blob) => {
        if (this.destroyRef.destroyed) return;
        if (blob) downloadBlob(blob, `qr-${card.fileSlug}-${card.kind}.png`);
        else showError();
      }, 'image/png');
    } catch {
      showError();
    }
  }

  protected printPoster(card: QrCard): void {
    const clinic = escapeHtml(this.clinicName().trim() || 'Gabinete');
    const title = escapeHtml(card.title);
    const description = escapeHtml(card.description);
    const url = escapeHtml(card.url);
    const nonceAttribute = this.styleNonce ? ` nonce="${escapeHtml(this.styleNonce)}"` : '';
    const html = `<!doctype html>
<html lang="pt">
<head>
<meta charset="utf-8">
<title>${title} — ${clinic}</title>
<style${nonceAttribute}>
  body { font-family: sans-serif; color: black; background: white; margin: 0; }
  .poster { max-width: 90mm; margin: 24px auto; border: 2px solid black; padding: 16px; text-align: center; page-break-inside: avoid; }
  .poster svg { width: 80mm; height: 80mm; display: block; margin: 0 auto 12px; }
  h1 { font-size: 20px; margin: 0 0 4px; }
  .clinic { font-size: 14px; font-weight: bold; margin: 0 0 8px; }
  .description { font-size: 13px; margin: 0 0 8px; }
  .url { font-size: 12px; word-break: break-all; margin: 0 0 12px; }
  .note { font-size: 12px; color: gray; margin: 0; }
</style>
</head>
<body>
<main class="poster">
  <h1>${title}</h1>
  <p class="clinic">${clinic}</p>
  <p class="description">${description}</p>
  ${card.svg}
  <p class="url">${url}</p>
  <p class="note">Imprima este cartaz, recorte e afixe no balcão ou na sala de espera.</p>
</main>
</body>
</html>`;
    const popup = window.open('', '_blank');
    if (!popup) {
      this.showFeedback(
        card.kind,
        'O navegador bloqueou a janela de impressão. Permita pop-ups para este site e tente novamente.',
        'danger',
      );
      return;
    }
    popup.opener = null;
    popup.document.write(html);
    popup.document.close();
    popup.focus();
    popup.print();
  }
}
