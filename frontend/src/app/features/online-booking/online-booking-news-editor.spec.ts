import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { OnlineBookingApi, OnlineBookingNewsItem } from './online-booking-api';
import { OnlineBookingNewsEditor } from './online-booking-news-editor';

describe('Editor de novidades da página pública', () => {
  const news = vi.fn();
  const createNews = vi.fn();
  const updateNews = vi.fn();
  const publishNews = vi.fn();
  const withdrawNews = vi.fn();

  const draftItem: OnlineBookingNewsItem = {
    id: 'news-1',
    title: 'Horário de verão',
    body: 'Aberto das 09:00 às 18:00.\n<script>alert(1)</script>',
    status: 'Draft',
    publishedAt: null,
    version: 1,
  };

  async function flush() {
    await new Promise((resolve) => setTimeout(resolve, 0));
  }

  beforeEach(() => {
    vi.resetAllMocks();
    news.mockReturnValue(of([]));
    TestBed.configureTestingModule({
      imports: [OnlineBookingNewsEditor],
      providers: [
        {
          provide: OnlineBookingApi,
          useValue: { news, createNews, updateNews, publishNews, withdrawNews },
        },
      ],
    });
  });

  it('cria rascunho, pré-visualiza em texto simples, edita, publica e retira', async () => {
    createNews.mockReturnValue(of(draftItem));
    updateNews.mockReturnValue(
      of({ ...draftItem, title: 'Horário atualizado', body: 'Linha 1\nLinha 2', version: 2 }),
    );
    publishNews.mockReturnValue(
      of({
        ...draftItem,
        title: 'Horário atualizado',
        body: 'Linha 1\nLinha 2',
        status: 'Published',
        publishedAt: '2026-11-20T15:00:00Z',
        version: 3,
      }),
    );
    withdrawNews.mockReturnValue(
      of({
        ...draftItem,
        title: 'Horário atualizado',
        body: 'Linha 1\nLinha 2',
        status: 'Withdrawn',
        publishedAt: '2026-11-20T15:00:00Z',
        version: 4,
      }),
    );

    const fixture = TestBed.createComponent(OnlineBookingNewsEditor);
    fixture.detectChanges();
    await flush();
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Ainda não há novidades');

    const findBtn = (label: string) =>
      Array.from(root.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;

    findBtn('Nova novidade').click();
    fixture.detectChanges();

    const titleInput = root.querySelector<HTMLInputElement>('input[formcontrolname="title"]')!;
    const bodyInput = root.querySelector<HTMLTextAreaElement>('textarea[formcontrolname="body"]')!;
    titleInput.value = '  Horário de verão  ';
    titleInput.dispatchEvent(new Event('input'));
    bodyInput.value = '  Aberto das 09:00 às 18:00.\n<script>alert(1)</script>  ';
    bodyInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Local plain-text preview
    findBtn('Pré-visualizar').click();
    fixture.detectChanges();
    const preview = root.querySelector('figure[aria-labelledby="news-draft-preview-title"]')!;
    expect(preview).not.toBeNull();
    expect(preview.textContent).toContain('Horário de verão');
    expect(preview.textContent).toContain('<script>alert(1)</script>');
    expect(preview.querySelector('script')).toBeNull();

    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();
    fixture.detectChanges();

    expect(createNews).toHaveBeenCalledWith({
      title: 'Horário de verão',
      body: 'Aberto das 09:00 às 18:00.\n<script>alert(1)</script>',
    });
    expect(root.textContent).toContain('Rascunho criado.');
    expect(root.textContent).toContain('Rascunho');

    // Edit draft
    findBtn('Editar').click();
    fixture.detectChanges();
    const editTitle = root.querySelector<HTMLInputElement>('input[formcontrolname="title"]')!;
    const editBody = root.querySelector<HTMLTextAreaElement>('textarea[formcontrolname="body"]')!;
    editTitle.value = 'Horário atualizado';
    editTitle.dispatchEvent(new Event('input'));
    editBody.value = 'Linha 1\nLinha 2';
    editBody.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();
    fixture.detectChanges();

    expect(updateNews).toHaveBeenCalledWith('news-1', {
      title: 'Horário atualizado',
      body: 'Linha 1\nLinha 2',
      version: 1,
    });
    expect(root.textContent).toContain('Novidade guardada.');

    // Publish (confirmation dialog first)
    findBtn('Publicar').click();
    fixture.detectChanges();
    const publishDialog = root.querySelector('gf-dialog')!;
    expect(publishDialog.textContent).toContain('Publicar «Horário atualizado»');
    Array.from(publishDialog.querySelectorAll('button'))
      .find((b) => b.textContent?.trim() === 'Publicar')!
      .click();
    await flush();
    fixture.detectChanges();
    expect(publishNews).toHaveBeenCalledWith('news-1', 2);
    expect(root.textContent).toContain('Novidade publicada.');
    expect(root.textContent).toContain('Publicada');
    expect(
      Array.from(root.querySelectorAll('button')).find((b) => b.textContent?.trim() === 'Editar'),
    ).toBeUndefined();

    // Withdraw (confirmation dialog first)
    findBtn('Retirar').click();
    fixture.detectChanges();
    const withdrawDialog = root.querySelector('gf-dialog')!;
    expect(withdrawDialog.textContent).toContain('Retirar «Horário atualizado»');
    Array.from(withdrawDialog.querySelectorAll('button'))
      .find((b) => b.textContent?.trim() === 'Retirar')!
      .click();
    await flush();
    fixture.detectChanges();
    expect(withdrawNews).toHaveBeenCalledWith('news-1', 3);
    expect(root.textContent).toContain('Publicação retirada.');
    expect(root.textContent).toContain('Retirada');
    expect(findBtn('Editar')).toBeDefined();

    fixture.destroy();
  });

  it('trata conflitos 412, 409 e 404 com recarga da lista e bloqueia campos vazios', async () => {
    news
      .mockReturnValueOnce(of([draftItem]))
      .mockReturnValueOnce(of([{ ...draftItem, version: 5 }]));
    publishNews
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 409 })))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 404 })));

    const fixture = TestBed.createComponent(OnlineBookingNewsEditor);
    fixture.detectChanges();
    await flush();
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const findBtn = (label: string) =>
      Array.from(root.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;

    // 412 stale version (each publish needs the confirmation dialog)
    const confirmPublish = async () => {
      findBtn('Publicar').click();
      fixture.detectChanges();
      Array.from(root.querySelector('gf-dialog')!.querySelectorAll('button'))
        .find((b) => b.textContent?.trim() === 'Publicar')!
        .click();
      await flush();
      fixture.detectChanges();
    };
    await confirmPublish();
    expect(root.textContent).toContain('Este registo foi alterado por outra pessoa');
    expect(findBtn('Atualizar novidades')).toBeDefined();

    // 409 invalid lifecycle transition
    await confirmPublish();
    expect(root.textContent).toContain('conflito');

    // 404 out of scope
    await confirmPublish();
    expect(root.textContent).toContain('não está disponível');

    // Reload refreshes list
    findBtn('Atualizar novidades').click();
    await flush();
    fixture.detectChanges();
    expect(news).toHaveBeenCalledTimes(2);

    // Whitespace-only input is invalid
    findBtn('Nova novidade').click();
    fixture.detectChanges();
    const titleInput = root.querySelector<HTMLInputElement>('input[formcontrolname="title"]')!;
    const bodyInput = root.querySelector<HTMLTextAreaElement>('textarea[formcontrolname="body"]')!;
    titleInput.value = '   ';
    titleInput.dispatchEvent(new Event('input'));
    bodyInput.value = '   ';
    bodyInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // The button stays enabled so the submit can reveal the validation errors.
    expect((findBtn('Guardar rascunho') as HTMLButtonElement).disabled).toBe(false);
    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();
    expect(createNews).not.toHaveBeenCalled();

    fixture.destroy();
  });
});
