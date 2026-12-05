import { AbstractControl, FormBuilder, ValidationErrors, Validators } from '@angular/forms';
import {
  DEFAULT_COUNTRY_CODE,
  formatInternationalPhone,
  isValidNationalPhone,
  splitPhone,
} from '../../core/phone';
import { OnlineBookingReceipt, PublicSlot } from './online-booking-api';
import { BookingRequestBody, BookingSessionContact } from './public-booking-session';

const TIME_ZONE_LABELS = new Map([
  ['Europe/Lisbon', 'Hora de Lisboa'],
  ['Atlantic/Azores', 'Hora dos Açores'],
  ['Atlantic/Madeira', 'Hora da Madeira'],
]);

export function formatTimeZoneLabel(zone: string): string {
  return TIME_ZONE_LABELS.get(zone) ?? zone;
}

/**
 * National numbers are validated against the selected dial code (9 digits for +351,
 * 6–14 for the others); a pasted "+…" international number is checked on its own.
 */
function phoneNumberValidator(control: AbstractControl<string>): ValidationErrors | null {
  const value = (control.value ?? '').replace(/[\s().-]/g, '');
  if (!value) return null;
  if (value.startsWith('+')) {
    return /^\+\d{9,15}$/.test(value) ? null : { phone: true };
  }
  if (value.startsWith('00')) {
    return /^\+\d{9,15}$/.test(`+${value.slice(2)}`) ? null : { phone: true };
  }
  const code = control.parent?.get('countryCode')?.value;
  return isValidNationalPhone(typeof code === 'string' ? code : DEFAULT_COUNTRY_CODE, value)
    ? null
    : { phone: true };
}

export function createBookingContactForm(fb: FormBuilder) {
  return fb.nonNullable.group({
    name: ['', [Validators.required, Validators.minLength(3), Validators.maxLength(100)]],
    countryCode: [DEFAULT_COUNTRY_CODE],
    // Checked as the client types it ("912 789 456"): the same normalization review() applies before sending.
    phone: ['', [Validators.required, phoneNumberValidator]],
    email: ['', [Validators.email, Validators.maxLength(254)]],
    consent: [false, Validators.requiredTrue],
  });
}

export type BookingContactForm = ReturnType<typeof createBookingContactForm>;

export function prefillBookingContactForm(
  form: BookingContactForm,
  contact: BookingSessionContact | null,
): void {
  if (!contact) return;
  const { name, email, phone, countryCode } = form.controls;
  if (!name.value.trim() && contact.name?.trim()) name.setValue(contact.name.trim());
  if (!email.value.trim() && contact.email?.trim()) email.setValue(contact.email.trim());
  if (!phone.value.trim() && contact.phone?.trim()) {
    const { code, number } = splitPhone(contact.phone.trim());
    countryCode.setValue(code);
    phone.setValue(number);
  }
}

export function normalizeBookingContactForm(form: BookingContactForm): void {
  const raw = form.controls.phone.value.replace(/[\s().-]/g, '');
  if (raw.startsWith('+') || raw.startsWith('00')) {
    const { code, number } = splitPhone(raw);
    form.controls.countryCode.setValue(code);
    form.controls.phone.setValue(number);
  } else {
    form.controls.phone.setValue(raw);
  }
  form.controls.name.setValue(form.controls.name.value.trim());
  form.controls.email.setValue(form.controls.email.value.trim());
}

export function isBookingContactComplete(form: BookingContactForm): boolean {
  const { name, phone, email } = form.controls;
  return (
    name.valid &&
    !!name.value.trim() &&
    phone.valid &&
    !!phone.value.replace(/[\s().-]/g, '') &&
    email.valid
  );
}

export function buildBookingRequestBody(
  form: BookingContactForm,
  serviceId: string,
  slot: PublicSlot,
): BookingRequestBody {
  const value = form.getRawValue();
  const rawNumber = value.phone.replace(/[\s().-]/g, '');
  const normalizedPhone = formatInternationalPhone(value.countryCode, rawNumber) || rawNumber;
  return {
    serviceId,
    practitionerId: slot.practitionerId,
    startsAt: slot.startsAt,
    name: value.name.trim(),
    phone: normalizedPhone,
    email: value.email.trim() || null,
    consent: value.consent,
    website: '',
  };
}

export function downloadBookingReceiptFile(
  clinicName: string,
  receipt: OnlineBookingReceipt,
  formattedDateTime: string,
  timeZoneLabel: string,
): void {
  const text = [
    clinicName,
    'Pedido de marcação — aguarda confirmação',
    `Referência: ${receipt.reference}`,
    receipt.serviceName,
    `Profissional: ${receipt.practitionerName}`,
    formattedDateTime,
    timeZoneLabel,
    'Receberá um contacto por telefone para confirmar o pedido.',
    'Este comprovativo regista o pedido e não serve como recibo de pagamento.',
  ].join('\n');
  const url = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = `pedido-${receipt.reference}.txt`;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
