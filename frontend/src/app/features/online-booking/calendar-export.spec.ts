import { describe, expect, it, vi } from 'vitest';
import {
  buildAppointmentIcs,
  buildGoogleCalendarUrl,
  calendarEventFilename,
  downloadIcsFile,
  isValidTimeZone,
  type CalendarAppointmentInput,
} from './calendar-export';

const base: CalendarAppointmentInput = {
  id: 'pedido-123',
  clinicName: 'Gabinete de Teste',
  practitionerName: 'Ana Silva',
  startsAt: '2099-05-10T10:00:00Z',
  endsAt: '2099-05-10T10:45:00Z',
  timeZone: 'Europe/Lisbon',
  portalUrl: 'https://app.example/marcar/gabinete/conta',
};

function unfoldIcs(ics: string): string {
  return ics.replace(/\r\n /g, '');
}

describe('buildAppointmentIcs', () => {
  it('devolve null com startsAt inválido sem lançar exceção', () => {
    expect(buildAppointmentIcs({ ...base, startsAt: 'não é data' })).toBeNull();
    expect(buildAppointmentIcs({ ...base, startsAt: '' })).toBeNull();
  });

  it('gera um VCALENDAR válido com linhas CRLF e UTC', () => {
    const ics = buildAppointmentIcs(base)!;
    expect(ics).toContain('BEGIN:VCALENDAR\r\n');
    expect(ics).toContain('VERSION:2.0\r\n');
    expect(ics).toContain('PRODID:-//GabineteFlow//Portal Cliente//PT\r\n');
    expect(ics).toContain('CALSCALE:GREGORIAN\r\n');
    expect(ics).toContain('METHOD:PUBLISH\r\n');
    expect(ics).toContain('BEGIN:VEVENT\r\n');
    expect(ics).toContain('UID:pedido-123@gabineteflow\r\n');
    expect(ics).toContain('DTSTART:20990510T100000Z\r\n');
    expect(ics).toContain('DTEND:20990510T104500Z\r\n');
    expect(ics).toMatch(/DTSTAMP:\d{8}T\d{6}Z\r\n/);
    expect(ics).toContain('END:VEVENT\r\n');
    expect(ics.trimEnd().endsWith('END:VCALENDAR')).toBe(true);
    expect(ics).not.toMatch(/[^\r]\n/);
  });

  it('usa título neutro e descrição só com dados operacionais', () => {
    const ics = unfoldIcs(buildAppointmentIcs(base)!);
    const properties = ics.split('\r\n').filter((line) => /^(SUMMARY|DESCRIPTION):/.test(line));
    expect(properties).toHaveLength(2);
    expect(properties[0]).toBe('SUMMARY:Marcação — Gabinete de Teste');
    expect(properties[1]).toContain('Gabinete: Gabinete de Teste');
    expect(properties[1]).toContain('Profissional: Ana Silva');
    expect(properties[1]).toContain('Área de cliente: https://app.example/marcar/gabinete/conta');
    expect(properties.join('\n')).not.toContain('pedido-123');
    expect(properties.join('\n')).not.toContain('serviceName');
    expect(properties.join('\n')).not.toContain('@');
  });

  it('omite campos opcionais vazios e usa "Marcação" sem nome de gabinete', () => {
    const ics = unfoldIcs(
      buildAppointmentIcs({
        id: 'x',
        clinicName: '   ',
        practitionerName: null,
        startsAt: '2099-05-10T10:00:00Z',
        portalUrl: null,
      })!,
    );
    expect(ics).toContain('SUMMARY:Marcação\r\n');
    expect(ics).not.toContain('DESCRIPTION:');
  });

  it('assume 30 minutos quando endsAt é inválido ou não posterior', () => {
    for (const endsAt of [
      null,
      undefined,
      'lixo',
      '2099-05-10T09:00:00Z',
      '2099-05-10T10:00:00Z',
    ]) {
      const ics = buildAppointmentIcs({ ...base, endsAt })!;
      expect(ics).toContain('DTEND:20990510T103000Z');
    }
  });

  it('escapa caracteres RFC 5545 e remove quebras de linha injetadas', () => {
    const ics = unfoldIcs(
      buildAppointmentIcs({
        ...base,
        clinicName: 'Gabinete;A,B\\C\r\nINJECT:yes',
        practitionerName: 'Ana\nSilva',
      })!,
    );
    expect(ics).toContain('SUMMARY:Marcação — Gabinete\\;A\\,B\\\\C\\nINJECT:yes');
    expect(ics).toContain('Profissional: Ana\\nSilva');
    expect(ics).not.toMatch(/\rINJECT/);
    // Nenhuma linha física contém a injeção como nova linha ICS.
    expect(ics.split('\r\n').some((line) => line === 'INJECT:yes')).toBe(false);
  });

  it('remove caracteres de controlo que poderiam injetar linhas', () => {
    const ics = buildAppointmentIcs({ ...base, clinicName: 'Gab\u0007inete' })!;
    expect(ics).toContain('SUMMARY:Marcação — Gabinete');
    expect(ics).not.toContain('\u0007');
  });

  it('dobra linhas longas em segmentos de 75 octetos', () => {
    const longClinic = `Gabinete ${'x'.repeat(120)}`;
    const ics = buildAppointmentIcs({ ...base, clinicName: longClinic })!;
    const physicalLines = ics.split('\r\n');
    for (const line of physicalLines) {
      if (line === '') continue;
      const bytes = new TextEncoder().encode(line).length;
      expect(bytes).toBeLessThanOrEqual(75);
    }
    // A linha SUMMARY está repartida e reconstitui o valor original após unfolding.
    const summaryStart = physicalLines.findIndex((line) => line.startsWith('SUMMARY:'));
    expect(summaryStart).toBeGreaterThanOrEqual(0);
    let unfolded = physicalLines[summaryStart];
    let i = summaryStart + 1;
    while (i < physicalLines.length && physicalLines[i].startsWith(' ')) {
      unfolded += physicalLines[i].slice(1);
      i++;
    }
    expect(unfolded).toBe(`SUMMARY:Marcação — ${escapeExpected(longClinic)}`);
    expect(i).toBeGreaterThan(summaryStart + 1);
  });

  it('dobra UTF-8 multibyte PT-PT na fronteira de 75 octetos sem partir caracteres', () => {
    // "SUMMARY:Consulta — " = 21 bytes UTF-8; preencher até 74 bytes e colocar "ç" (2 bytes)
    // na fronteira exata dos 75 octetos da primeira linha física.
    const prefix = 'A'.repeat(53); // 21 + 53 = 74 bytes
    const suffix = 'ção á é õ fim';
    const longClinic = `${prefix}ç${suffix}${'x'.repeat(80)}`;
    const ics = buildAppointmentIcs({ ...base, clinicName: longClinic })!;
    const physicalLines = ics.split('\r\n');
    const encoder = new TextEncoder();
    for (const line of physicalLines) {
      if (line === '') continue;
      expect(encoder.encode(line).length).toBeLessThanOrEqual(75);
    }
    const unfolded = unfoldIcs(ics);
    const summary = unfolded.split('\r\n').find((line) => line.startsWith('SUMMARY:'));
    expect(summary).toBe(`SUMMARY:Marcação — ${escapeExpected(longClinic)}`);
  });

  it('não rebenta com identificadores com caracteres especiais', () => {
    const ics = buildAppointmentIcs({ ...base, id: 'id com espaços/çã::' })!;
    expect(ics).toContain('UID:id-com-espa-os@gabineteflow');
  });

  it('remove \\r\\n e \\r isolado em id e portalUrl', () => {
    const ics = unfoldIcs(
      buildAppointmentIcs({
        ...base,
        id: 'pedido\r\n123\r456',
        portalUrl: 'https://app.example/\r\nconta\rpath',
      })!,
    );
    expect(ics).toContain('UID:pedido-123-456@gabineteflow');
    expect(ics).toContain('Área de cliente: https://app.example/\\nconta\\npath');
    expect(ics.split('\r\n').some((line) => line.startsWith('123'))).toBe(false);
    expect(ics.split('\r\n').some((line) => line.startsWith('456'))).toBe(false);
  });
});

function escapeExpected(value: string): string {
  return value.replace(/\\/g, '\\\\').replace(/;/g, '\\;').replace(/,/g, '\\,');
}

describe('buildGoogleCalendarUrl', () => {
  it('devolve null com startsAt inválido', () => {
    expect(buildGoogleCalendarUrl({ ...base, startsAt: 'x' })).toBeNull();
  });

  it('monta URL TEMPLATE com datas UTC e texto neutro sem ctz', () => {
    const url = new URL(buildGoogleCalendarUrl(base)!);
    expect(url.origin + url.pathname).toBe('https://calendar.google.com/calendar/render');
    expect(url.searchParams.get('action')).toBe('TEMPLATE');
    expect(url.searchParams.get('text')).toBe('Marcação — Gabinete de Teste');
    expect(url.searchParams.get('dates')).toBe('20990510T100000Z/20990510T104500Z');
    expect(url.searchParams.get('details')).toContain('Profissional: Ana Silva');
    expect(url.searchParams.get('details')).toContain('Área de cliente:');
    expect(url.searchParams.get('ctz')).toBeNull();
  });

  it('nunca inclui ctz e omite details vazio sem dados', () => {
    const url = new URL(
      buildGoogleCalendarUrl({ ...base, timeZone: 'Marte/Olympus', portalUrl: null })!,
    );
    expect(url.searchParams.get('ctz')).toBeNull();
    const bare = new URL(
      buildGoogleCalendarUrl({
        id: 'x',
        clinicName: null,
        practitionerName: null,
        startsAt: '2099-05-10T10:00:00Z',
      })!,
    );
    expect(bare.searchParams.get('text')).toBe('Marcação');
    expect(bare.searchParams.get('details')).toBeNull();
    expect(bare.searchParams.get('ctz')).toBeNull();
  });

  it('usa duração por omissão de 30 minutos', () => {
    const url = new URL(buildGoogleCalendarUrl({ ...base, endsAt: null })!);
    expect(url.searchParams.get('dates')).toBe('20990510T100000Z/20990510T103000Z');
  });
});

describe('calendarEventFilename', () => {
  it('sanitiza o id e termina em .ics', () => {
    expect(calendarEventFilename('pedido 123/ç')).toBe('marcação-pedido-123.ics');
    expect(calendarEventFilename('')).toBe('marcação-marcação.ics');
  });
});

describe('isValidTimeZone', () => {
  it('aceita espaços envolventes', () => {
    expect(isValidTimeZone(' Europe/Lisbon ')).toBe(true);
  });
});

describe('downloadIcsFile', () => {
  it('descarrega e difere a revogação do object URL por 1000 ms', () => {
    vi.useFakeTimers();
    const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:fake');
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', { ...URL, createObjectURL, revokeObjectURL });
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    try {
      downloadIcsFile('marcação-x.ics', 'BEGIN:VCALENDAR\r\n');
      expect(createObjectURL).toHaveBeenCalledOnce();
      const blob = createObjectURL.mock.calls[0][0];
      expect(blob.type).toBe('text/calendar;charset=utf-8');
      expect(click).toHaveBeenCalledOnce();
      expect(revokeObjectURL).not.toHaveBeenCalled();

      vi.advanceTimersByTime(999);
      expect(revokeObjectURL).not.toHaveBeenCalled();

      vi.advanceTimersByTime(1);
      expect(revokeObjectURL).toHaveBeenCalledWith('blob:fake');
      expect(revokeObjectURL).toHaveBeenCalledOnce();
    } finally {
      click.mockRestore();
      vi.unstubAllGlobals();
      vi.useRealTimers();
    }
  });

  it('cria blob sem BOM', async () => {
    const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:fake');
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', { ...URL, createObjectURL, revokeObjectURL });
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    vi.useFakeTimers();
    try {
      downloadIcsFile('marcação-x.ics', 'BEGIN:VCALENDAR\r\n');
      const blob = createObjectURL.mock.calls[0][0];
      const bytes = new Uint8Array(await blob.arrayBuffer());
      expect(bytes[0]).not.toBe(0xef);
      expect(Array.from(bytes.slice(0, 3))).not.toEqual([0xef, 0xbb, 0xbf]);
      const text = new TextDecoder().decode(bytes);
      expect(text.startsWith('\uFEFF')).toBe(false);
      expect(text).toBe('BEGIN:VCALENDAR\r\n');
    } finally {
      click.mockRestore();
      vi.unstubAllGlobals();
      vi.useRealTimers();
    }
  });
});
