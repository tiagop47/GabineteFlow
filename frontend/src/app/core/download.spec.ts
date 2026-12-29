import { downloadBlob } from './download';

describe('downloadBlob', () => {
  it('cria o object URL, descarrega com o nome pedido e revoga o URL com atraso', () => {
    vi.useFakeTimers();
    const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:test');
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', { ...URL, createObjectURL, revokeObjectURL });
    const downloads: { href: string; download: string; connected: boolean }[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      downloads.push({
        href: this.href,
        download: this.download,
        connected: this.isConnected,
      });
    });
    try {
      const blob = new Blob(['conteúdo'], { type: 'text/plain;charset=utf-8' });
      downloadBlob(blob, 'ficheiro.txt');

      expect(createObjectURL).toHaveBeenCalledExactlyOnceWith(blob);
      expect(downloads).toEqual([{ href: 'blob:test', download: 'ficheiro.txt', connected: true }]);
      expect(document.querySelector('a[download]')).toBeNull();
      expect(revokeObjectURL).not.toHaveBeenCalled();

      vi.advanceTimersByTime(999);
      expect(revokeObjectURL).not.toHaveBeenCalled();
      vi.advanceTimersByTime(1);
      expect(revokeObjectURL).toHaveBeenCalledExactlyOnceWith('blob:test');
    } finally {
      vi.restoreAllMocks();
      vi.unstubAllGlobals();
      vi.useRealTimers();
    }
  });

  it('remove a âncora e agenda a revogação mesmo quando o clique falha', () => {
    vi.useFakeTimers();
    const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:test');
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', { ...URL, createObjectURL, revokeObjectURL });
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {
      throw new Error('click falhou');
    });
    try {
      expect(() => downloadBlob(new Blob(['x']), 'ficheiro.txt')).toThrow('click falhou');
      expect(document.querySelector('a[download]')).toBeNull();
      vi.runOnlyPendingTimers();
      expect(revokeObjectURL).toHaveBeenCalledExactlyOnceWith('blob:test');
    } finally {
      vi.restoreAllMocks();
      vi.unstubAllGlobals();
      vi.useRealTimers();
    }
  });
});
