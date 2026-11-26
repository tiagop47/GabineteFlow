import { preparePublicCoverPhoto } from './prepare-public-cover-photo';

describe('Preparação da imagem de capa', () => {
  const file = new File(['synthetic'], 'cover.webp', { type: 'image/webp' });
  const prefix = 'data:image/png;base64,';
  const oversized = prefix + btoa('a'.repeat(160 * 1024 + 1));
  const drawImage = vi.fn();
  const close = vi.fn();

  beforeEach(() => {
    vi.clearAllMocks();
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
      drawImage,
    } as unknown as CanvasRenderingContext2D);
  });

  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it.each([
    { width: 2000, height: 900, crop: [200, 0, 1600, 900] },
    { width: 1600, height: 1200, crop: [0, 150, 1600, 900] },
  ])('recorta ao centro uma imagem de $width × $height', async ({ width, height, crop }) => {
    const image = { width, height, close };
    vi.stubGlobal('createImageBitmap', vi.fn().mockResolvedValue(image));
    vi.spyOn(HTMLCanvasElement.prototype, 'toDataURL').mockReturnValue(prefix + 'AA==');
    expect(await preparePublicCoverPhoto(file)).toEqual({ pngBase64: 'AA==', width, height });
    expect(drawImage).toHaveBeenCalledExactlyOnceWith(image, ...crop, 0, 0, 1200, 675);
    expect(close).toHaveBeenCalledOnce();
  });

  it('reduz em passos de 16:9 até aceitar exatamente 160 KiB', async () => {
    const image = { width: 1600, height: 900, close };
    vi.stubGlobal('createImageBitmap', vi.fn().mockResolvedValue(image));
    const limit = btoa('a'.repeat(160 * 1024));
    vi.spyOn(HTMLCanvasElement.prototype, 'toDataURL')
      .mockReturnValueOnce(oversized)
      .mockReturnValueOnce(oversized)
      .mockReturnValueOnce(prefix + limit);
    expect(await preparePublicCoverPhoto(file)).toEqual({
      pngBase64: limit,
      width: 1600,
      height: 900,
    });
    expect(drawImage.mock.calls.map((args) => args.slice(-2))).toEqual([
      [1200, 675],
      [1024, 576],
      [960, 540],
    ]);
  });

  it('recusa um PNG acima de 160 KiB mesmo a 512 × 288', async () => {
    vi.stubGlobal(
      'createImageBitmap',
      vi.fn().mockResolvedValue({ width: 1600, height: 900, close }),
    );
    vi.spyOn(HTMLCanvasElement.prototype, 'toDataURL').mockReturnValue(oversized);
    await expect(preparePublicCoverPhoto(file)).rejects.toThrow('160 KiB');
    expect(drawImage.mock.calls.map((args) => args.slice(-2))).toEqual([
      [1200, 675],
      [1024, 576],
      [960, 540],
      [832, 468],
      [704, 396],
      [640, 360],
      [512, 288],
    ]);
    expect(close).toHaveBeenCalledOnce();
  });

  it('explica em português quando o ficheiro não pode ser descodificado', async () => {
    vi.stubGlobal('createImageBitmap', vi.fn().mockRejectedValue(new Error('Decode failed')));
    await expect(preparePublicCoverPhoto(file)).rejects.toThrow('Não foi possível abrir a imagem');
  });
});
