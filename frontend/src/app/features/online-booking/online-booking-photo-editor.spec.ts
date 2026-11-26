import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { OnlineBookingApi, OnlineBookingPhoto } from './online-booking-api';
import { OnlineBookingPhotoEditor } from './online-booking-photo-editor';

describe('Fotografia pública do profissional', () => {
  let fixture: ComponentFixture<OnlineBookingPhotoEditor>;
  const api = { photo: vi.fn(), savePhoto: vi.fn() };
  const original: OnlineBookingPhoto = {
    practitionerId: 'ana',
    pngBase64: 'original',
    published: false,
    version: 2,
  };
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
  };
  const click = (label: string) => {
    const button = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((button) => button.textContent?.includes(label))!;
    expect(button, label).toBeDefined();
    button.click();
    fixture.detectChanges();
  };
  beforeEach(async () => {
    vi.resetAllMocks();
    HTMLDialogElement.prototype.showModal = vi.fn();
    HTMLDialogElement.prototype.close = vi.fn();
    api.photo.mockReturnValue(of(original));
    api.savePhoto.mockReturnValue(of({ ...original, published: true, version: 3 }));
    TestBed.configureTestingModule({
      imports: [OnlineBookingPhotoEditor],
      providers: [{ provide: OnlineBookingApi, useValue: api }],
    });
    fixture = TestBed.createComponent(OnlineBookingPhotoEditor);
    fixture.componentRef.setInput('person', { id: 'ana', name: 'Ana' });
    fixture.detectChanges();
    await settle();
  });
  afterEach(() => {
    fixture.destroy();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('publica apenas após confirmação, mantendo a imagem quando não foi substituída', async () => {
    expect(api.savePhoto).not.toHaveBeenCalled();
    fixture.nativeElement.querySelector('input[type="checkbox"]').click();
    fixture.detectChanges();
    click('Guardar fotografia');
    await settle();
    expect(api.savePhoto).toHaveBeenCalledExactlyOnceWith('ana', {
      pngBase64: null,
      published: true,
      remove: false,
      version: 2,
    });
  });
  it('remover é uma alteração local e pode ser descartada antes de gravar', async () => {
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);
    click('Remover fotografia');
    expect(api.savePhoto).not.toHaveBeenCalled();
    click('Cancelar');
    expect(fixture.nativeElement.textContent).toContain('Descartar as alterações');
    click('Continuar a editar');
    click('Guardar fotografia');
    await settle();
    expect(api.savePhoto).toHaveBeenCalledExactlyOnceWith('ana', {
      pngBase64: null,
      published: false,
      remove: true,
      version: 2,
    });
    expect(closed).toHaveBeenCalledOnce();
  });
  it('conserva a pré-visualização em 412 e impede regravar uma versão obsoleta', async () => {
    api.savePhoto.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 412 })));
    fixture.nativeElement.querySelector('input[type="checkbox"]').click();
    fixture.detectChanges();
    click('Guardar fotografia');
    await settle();
    expect(fixture.nativeElement.textContent).toContain('A sua pré-visualização foi conservada');
    expect(fixture.nativeElement.querySelector('img').src).toContain('original');
    click('Guardar fotografia');
    expect(api.savePhoto).toHaveBeenCalledTimes(1);
  });
  it('impede submissão e fecho repetidos enquanto grava', async () => {
    const pending = new Subject<OnlineBookingPhoto>();
    api.savePhoto.mockReturnValue(pending);
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);
    fixture.nativeElement.querySelector('input[type="checkbox"]').click();
    fixture.detectChanges();
    click('Guardar fotografia');
    click('A guardar');
    click('Cancelar');
    expect(api.savePhoto).toHaveBeenCalledOnce();
    expect(closed).not.toHaveBeenCalled();
    pending.next({ ...original, published: true, version: 3 });
    await settle();
    expect(closed).toHaveBeenCalledOnce();
  });
  it('prepara imagem localmente sem publicar ou gravar automaticamente', async () => {
    const decode = vi.fn().mockResolvedValue({ width: 1, height: 1, close: vi.fn() });
    vi.stubGlobal('createImageBitmap', decode);
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
      drawImage: vi.fn(),
    } as unknown as CanvasRenderingContext2D);
    vi.spyOn(HTMLCanvasElement.prototype, 'toDataURL').mockReturnValue(
      'data:image/png;base64,prepared',
    );
    const field = fixture.nativeElement.querySelector('input[type="file"]') as HTMLInputElement;
    const file = new File(['synthetic'], 'photo.png', { type: 'image/png' });
    Object.defineProperty(field, 'files', { value: [file] });
    field.dispatchEvent(new Event('change'));
    await settle();
    expect(decode).toHaveBeenCalledWith(file);
    expect(fixture.nativeElement.querySelector('img').src).toContain('prepared');
    expect(fixture.nativeElement.querySelector('input[type="checkbox"]').checked).toBe(false);
    expect(api.savePhoto).not.toHaveBeenCalled();
    click('Guardar fotografia');
    await settle();
    expect(api.savePhoto).toHaveBeenCalledExactlyOnceWith('ana', {
      pngBase64: 'prepared',
      published: false,
      remove: false,
      version: 2,
    });
  });
});

describe('Fotografia pública de equipamento', () => {
  const api = { equipmentPhoto: vi.fn(), saveEquipmentPhoto: vi.fn() };
  let fixture: ComponentFixture<OnlineBookingPhotoEditor>;
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
  };
  const chooseImage = async (width: number, height: number) => {
    vi.stubGlobal(
      'createImageBitmap',
      vi.fn().mockResolvedValue({ width, height, close: vi.fn() }),
    );
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
      drawImage: vi.fn(),
    } as unknown as CanvasRenderingContext2D);
    vi.spyOn(HTMLCanvasElement.prototype, 'toDataURL').mockReturnValue(
      'data:image/png;base64,prepared',
    );
    const field = fixture.nativeElement.querySelector('input[type="file"]') as HTMLInputElement;
    Object.defineProperty(field, 'files', {
      value: [new File(['synthetic'], 'machine.png', { type: 'image/png' })],
    });
    field.dispatchEvent(new Event('change'));
    await settle();
  };
  beforeEach(async () => {
    vi.resetAllMocks();
    HTMLDialogElement.prototype.showModal = vi.fn();
    HTMLDialogElement.prototype.close = vi.fn();
    api.equipmentPhoto.mockReturnValue(
      of({ equipmentId: 'eq-1', pngBase64: 'original', published: true, version: 1 }),
    );
    api.saveEquipmentPhoto.mockReturnValue(
      of({ equipmentId: 'eq-1', pngBase64: 'prepared', published: true, version: 2 }),
    );
    TestBed.configureTestingModule({
      imports: [OnlineBookingPhotoEditor],
      providers: [{ provide: OnlineBookingApi, useValue: api }],
    });
    fixture = TestBed.createComponent(OnlineBookingPhotoEditor);
    fixture.componentRef.setInput('kind', 'equipment');
    fixture.componentRef.setInput('person', { id: 'eq-1', name: 'Laser' });
    fixture.detectChanges();
    await settle();
  });
  afterEach(() => {
    fixture.destroy();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('mostra as dicas de conteúdo para fotografias de equipamentos', () => {
    expect(fixture.nativeElement.textContent).toContain('4:3 ou 16:9');
    expect(fixture.nativeElement.textContent).toContain('1200 px de largura');
    expect(fixture.nativeElement.textContent).toContain('sem pessoas');
  });

  it('avisa quando a imagem tem menos de 1200 px de largura', async () => {
    await chooseImage(800, 600);
    expect(fixture.nativeElement.textContent).toContain(
      'recomenda-se 4:3 ou 16:9 com pelo menos 1200 px de largura',
    );
  });

  it('avisa quando a imagem não tem formato 4:3 nem 16:9', async () => {
    await chooseImage(1600, 1000);
    expect(fixture.nativeElement.textContent).toContain(
      'recomenda-se 4:3 ou 16:9 com pelo menos 1200 px de largura',
    );
  });

  it('não avisa com uma imagem 1600×900', async () => {
    await chooseImage(1600, 900);
    expect(fixture.nativeElement.textContent).not.toContain('recomenda-se 4:3 ou 16:9');
  });

  it('valida tipo e tamanho antes de descodificar o ficheiro', async () => {
    const decode = vi.fn();
    vi.stubGlobal('createImageBitmap', decode);
    const field = fixture.nativeElement.querySelector('input[type="file"]') as HTMLInputElement;
    Object.defineProperty(field, 'files', {
      value: [new File(['<svg/>'], 'machine.svg', { type: 'image/svg+xml' })],
      configurable: true,
    });
    field.dispatchEvent(new Event('change'));
    await settle();
    expect(decode).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('JPEG, PNG ou WebP até 10 MiB');

    const oversized = new File(['x'], 'huge.png', { type: 'image/png' });
    Object.defineProperty(oversized, 'size', { value: 10 * 1024 * 1024 + 1 });
    Object.defineProperty(field, 'files', { value: [oversized], configurable: true });
    field.dispatchEvent(new Event('change'));
    await settle();
    expect(decode).not.toHaveBeenCalled();
  });
});
