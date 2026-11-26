const maxBytes = 160 * 1024;

export interface PreparedPublicPhoto {
  pngBase64: string;
  width: number;
  height: number;
}

/** Decode locally and export pixels only; the server independently validates and strips metadata. */
export async function preparePublicPhoto(file: File): Promise<PreparedPublicPhoto> {
  if (
    !['image/jpeg', 'image/png', 'image/webp'].includes(file.type) ||
    file.size > 10 * 1024 * 1024
  )
    throw new Error('Escolha uma fotografia JPEG, PNG ou WebP até 10 MiB.');
  const image = await createImageBitmap(file);
  try {
    if (!image.width || !image.height || image.width * image.height > 40_000_000)
      throw new Error('A fotografia é demasiado grande. Escolha uma imagem até 40 megapíxeis.');
    for (const limit of [640, 480, 360, 270, 200, 150]) {
      const scale = Math.min(1, limit / Math.max(image.width, image.height));
      const canvas = document.createElement('canvas');
      canvas.width = Math.max(1, Math.round(image.width * scale));
      canvas.height = Math.max(1, Math.round(image.height * scale));
      const context = canvas.getContext('2d');
      if (!context) throw new Error('Não foi possível preparar a fotografia neste navegador.');
      context.drawImage(image, 0, 0, canvas.width, canvas.height);
      const data = canvas.toDataURL('image/png');
      if (!data.startsWith('data:image/png;base64,'))
        throw new Error('Não foi possível preparar a fotografia neste navegador.');
      const base64 = data.slice(data.indexOf(',') + 1);
      const padding = base64.endsWith('==') ? 2 : base64.endsWith('=') ? 1 : 0;
      if ((base64.length / 4) * 3 - padding <= maxBytes)
        return { pngBase64: base64, width: image.width, height: image.height };
    }
    throw new Error('Não foi possível reduzir a fotografia. Escolha outra imagem.');
  } finally {
    image.close();
  }
}
