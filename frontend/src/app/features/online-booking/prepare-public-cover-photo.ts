const maxBytes = 160 * 1024;
const widths = [1200, 1024, 960, 832, 704, 640, 512];
const pngPrefix = 'data:image/png;base64,';

export interface PreparedPublicCoverPhoto {
  pngBase64: string;
  width: number;
  height: number;
}

/** Crop from the original pixels at each size and export without metadata. */
export async function preparePublicCoverPhoto(file: File): Promise<PreparedPublicCoverPhoto> {
  if (
    !['image/jpeg', 'image/png', 'image/webp'].includes(file.type) ||
    file.size > 10 * 1024 * 1024
  )
    throw new Error('Escolha uma imagem JPEG, PNG ou WebP até 10 MiB.');

  const image = await createImageBitmap(file).catch(() => {
    throw new Error('Não foi possível abrir a imagem. Escolha outro ficheiro JPEG, PNG ou WebP.');
  });
  try {
    if (!image.width || !image.height || image.width * image.height > 40_000_000)
      throw new Error('Escolha uma imagem até 40 megapíxeis.');

    const cropWidth = Math.min(image.width, (image.height * 16) / 9);
    const cropHeight = Math.min(image.height, (image.width * 9) / 16);
    const left = (image.width - cropWidth) / 2;
    const top = (image.height - cropHeight) / 2;
    const canvas = document.createElement('canvas');
    const context = canvas.getContext('2d');
    if (!context) throw new Error('Não foi possível preparar a imagem neste navegador.');
    for (const width of widths) {
      const height = (width / 16) * 9;
      canvas.width = width;
      canvas.height = height;
      context.drawImage(image, left, top, cropWidth, cropHeight, 0, 0, width, height);
      const data = canvas.toDataURL('image/png');
      if (!data.startsWith(pngPrefix))
        throw new Error('Não foi possível preparar a imagem neste navegador.');
      const base64 = data.slice(pngPrefix.length);
      const padding = base64.endsWith('==') ? 2 : base64.endsWith('=') ? 1 : 0;
      if ((base64.length / 4) * 3 - padding <= maxBytes)
        return { pngBase64: base64, width: image.width, height: image.height };
    }
    throw new Error(
      'A imagem excede o limite de 160 KiB em PNG. Escolha uma imagem menos detalhada.',
    );
  } finally {
    image.close();
  }
}
