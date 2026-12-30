import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, Subject, throwError } from 'rxjs';
import { OnlineBookingApi, PublicProfile } from './online-booking-api';
import {
  OnlineBookingProfileEditor,
  OnlineBookingProfileEditorHooks,
} from './online-booking-profile-editor';

const defaultProfile: PublicProfile = {
  tagline: null,
  about: null,
  addressLine: null,
  postalCode: null,
  city: null,
  phone: null,
  email: null,
  openingHours: null,
  highlights: [],
  showServices: true,
  showTeam: true,
  showEquipment: false,
  showContacts: true,
  version: 0,
};

describe('Editor do perfil público', () => {
  const profile = vi.fn();
  const saveProfile = vi.fn();

  function createEditor(needsPublishConfirm = false) {
    const hooks: OnlineBookingProfileEditorHooks = {
      needsPublishConfirm: vi.fn(() => needsPublishConfirm),
      requestPublishConfirm: vi.fn(),
      resetCopyFeedback: vi.fn(),
    };
    const editor = TestBed.runInInjectionContext(() => new OnlineBookingProfileEditor(hooks));
    return { editor, hooks };
  }

  beforeEach(() => {
    vi.resetAllMocks();
    profile.mockReturnValue(of(defaultProfile));
    TestBed.configureTestingModule({
      providers: [{ provide: OnlineBookingApi, useValue: { profile, saveProfile } }],
    });
  });

  it('carrega o perfil para o rascunho e fica limpo', async () => {
    profile.mockReturnValue(
      of({
        ...defaultProfile,
        tagline: 'Fisioterapia',
        highlights: ['Estacionamento'],
        version: 3,
      }),
    );
    const { editor, hooks } = createEditor();

    await editor.load();

    expect(editor.form.controls.tagline.value).toBe('Fisioterapia');
    expect(editor.highlights()).toEqual(['Estacionamento']);
    expect(editor.profileVersion).toBe(3);
    expect(editor.profileLoaded()).toBe(true);
    expect(editor.profileLoading()).toBe(false);
    expect(editor.dirty()).toBe(false);
    expect(hooks.resetCopyFeedback).toHaveBeenCalled();
  });

  it('guarda o rascunho aparado, sem pagePublished em modo automático', async () => {
    saveProfile.mockReturnValue(of({ ...defaultProfile, version: 1 }));
    const { editor } = createEditor();
    await editor.load();

    editor.form.controls.tagline.setValue('  Fisioterapia  ');
    editor.form.controls.phone.setValue('+351 210 000 000');
    await editor.performSave();

    expect(saveProfile).toHaveBeenCalledWith(
      expect.objectContaining({
        tagline: 'Fisioterapia',
        phone: '+351 210 000 000',
        version: 0,
      }),
    );
    const payload = saveProfile.mock.calls[0][0] as Record<string, unknown>;
    expect('pagePublished' in payload).toBe(false);
    expect(editor.profileNotice()).toBe('Página pública guardada.');
    expect(editor.profileVersion).toBe(1);
    expect(editor.dirty()).toBe(false);
  });

  it('pede confirmação de publicação em vez de gravar quando o hospedeiro exige', () => {
    const { editor, hooks } = createEditor(true);

    editor.save();

    expect(hooks.requestPublishConfirm).toHaveBeenCalledOnce();
    expect(saveProfile).not.toHaveBeenCalled();
  });

  it('marca o estado stale num 412 e expõe o erro', async () => {
    saveProfile.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 412 })));
    const { editor } = createEditor();
    await editor.load();

    await editor.performSave();

    expect(editor.profileStale()).toBe(true);
    expect(editor.profileError()).not.toBeNull();
    expect(editor.profileSaving()).toBe(false);
  });

  it('absorve o destaque por adicionar e avisa quando há edições mais recentes', async () => {
    const pending = new Subject<PublicProfile>();
    saveProfile.mockReturnValue(pending.asObservable());
    const { editor } = createEditor();
    await editor.load();

    editor.onHighlightInput('Estacionamento');
    const saving = editor.performSave();
    editor.onHighlightInput('Elevador');
    pending.next({ ...defaultProfile, version: 1 });
    await saving;

    expect(saveProfile).toHaveBeenCalledWith(
      expect.objectContaining({ highlights: ['Estacionamento'] }),
    );
    expect(editor.newHighlight()).toBe('Elevador');
    expect(editor.profileNotice()).toContain('alterações mais recentes por guardar');
    expect(editor.dirty()).toBe(true);
  });

  it('respeita o limite de 6 destaques e 80 caracteres', () => {
    const { editor } = createEditor();
    editor.highlights.set(['D1', 'D2', 'D3', 'D4', 'D5', 'D6']);
    editor.onHighlightInput('Sétimo');
    editor.addHighlight();
    expect(editor.highlightError()).toContain('limite de 6');
    expect(editor.highlights()).toHaveLength(6);

    editor.highlights.set([]);
    editor.onHighlightInput('x'.repeat(81));
    editor.addHighlight();
    expect(editor.highlightError()).toContain('80 caracteres');
  });
});
