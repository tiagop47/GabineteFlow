import { preparePublicPhoto } from './prepare-public-photo';

describe('Preparação de fotografias públicas', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('reduz novamente quando o PNG ultrapassa 160 KiB e liberta a imagem descodificada', async () => {
    const close = vi.fn();
    vi.stubGlobal(
      'createImageBitmap',
      vi.fn().mockResolvedValue({ width: 1600, height: 1200, close }),
    );
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
      drawImage: vi.fn(),
    } as unknown as CanvasRenderingContext2D);
    const encoded = vi
      .spyOn(HTMLCanvasElement.prototype, 'toDataURL')
      .mockReturnValueOnce('data:image/png;base64,' + btoa('a'.repeat(160 * 1024 + 1)))
      .mockReturnValueOnce('data:image/png;base64,AA==');
    expect(
      await preparePublicPhoto(new File(['synthetic'], 'photo.jpg', { type: 'image/jpeg' })),
    ).toEqual({ pngBase64: 'AA==', width: 1600, height: 1200 });
    expect(encoded).toHaveBeenCalledTimes(2);
    expect(close).toHaveBeenCalledOnce();
  });

  it('recusa SVG sem o descodificar e liberta o bitmap perante falha do canvas', async () => {
    const close = vi.fn();
    const decode = vi.fn().mockResolvedValue({ width: 1, height: 1, close });
    vi.stubGlobal('createImageBitmap', decode);
    await expect(
      preparePublicPhoto(new File(['<svg/>'], 'image.svg', { type: 'image/svg+xml' })),
    ).rejects.toThrow('JPEG, PNG ou WebP');
    expect(decode).not.toHaveBeenCalled();
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);
    await expect(
      preparePublicPhoto(new File(['synthetic'], 'photo.png', { type: 'image/png' })),
    ).rejects.toThrow('navegador');
    expect(close).toHaveBeenCalledOnce();
  });
});
