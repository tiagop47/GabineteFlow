import { HttpErrorResponse } from '@angular/common/http';

const subscriptionReasons = new Map([
  ['SubscriptionSuspended', 'A subscrição da organização foi suspensa.'],
  ['SubscriptionCancelled', 'A subscrição da organização foi cancelada.'],
  ['SubscriptionExpired', 'O prazo da subscrição da organização terminou.'],
  ['SubscriptionNotStarted', 'A subscrição da organização ainda não começou.'],
  ['SubscriptionMissing', 'A organização não tem uma subscrição configurada.'],
]);

const messagesByCode = new Map([
  ['password_change_required', 'Defina uma nova palavra-passe para continuar.'],
  [
    'InvalidPasswordChange',
    'A palavra-passe atual está errada ou a nova não cumpre os requisitos.',
  ],
  ['InvalidPhone', 'Número de telefone inválido.'],
  ['BookingSlotTaken', 'Esse horário acabou de ser ocupado. Escolha outro.'],
  [
    'ModuleNotLicensed',
    'Este módulo não está ativo neste estabelecimento. Contacte o administrador da organização.',
  ],
  [
    'EstablishmentAccessDenied',
    'Já não tem acesso a este estabelecimento. Escolha outro ou contacte o administrador.',
  ],
  [
    'TenantAuthorizationUnavailable',
    'Não foi possível verificar o acesso. Tente novamente dentro de momentos.',
  ],
  [
    'WorkspaceAccessChanged',
    'Já não é possível retomar este ecrã com o acesso atual. Contacte o responsável do gabinete.',
  ],
  ['XdUnavailable', 'O XD está temporariamente indisponível. Tente novamente dentro de momentos.'],
  [
    'XdNotConfigured',
    'A ligação XD ainda não está configurada. Contacte a administração da plataforma.',
  ],
  [
    'PersistenceUnavailable',
    'O sistema está momentaneamente ocupado. Tente novamente dentro de instantes.',
  ],
]);

const messagesByStatus = new Map([
  [0, 'Não foi possível contactar o gabinete. Verifique a ligação e tente novamente.'],
  [400, 'Verifique os dados do pedido e tente novamente.'],
  [401, 'A sessão terminou ou os dados de acesso não estão corretos.'],
  [403, 'Não tem permissão para esta ação.'],
  [404, 'O registo pedido não está disponível.'],
  [409, 'A operação entrou em conflito com os dados atuais. Reveja os dados e tente novamente.'],
  [412, 'Este registo foi alterado por outra pessoa. Atualize os dados antes de continuar.'],
  [413, 'O pedido excede o tamanho máximo permitido.'],
  [429, 'Demasiadas tentativas. Aguarde um minuto e tente novamente.'],
]);

const fallback = 'Não foi possível concluir a ação. Tente novamente.';
const unavailable = 'O serviço está temporariamente indisponível. Tente novamente.';
const legacyCodes = new Map([
  ['400:A palavra-passe atual está errada.', 'InvalidPasswordChange'],
  [
    '400:A palavra-passe atual está errada ou a nova não cumpre os requisitos (mínimo 15 caracteres, com uma maiúscula e 3 números).',
    'InvalidPasswordChange',
  ],
  ['400:Número de telefone inválido.', 'InvalidPhone'],
  ['400:Indique um telemóvel válido (9 dígitos, ou com indicativo +351).', 'InvalidPhone'],
  ['409:Esse horário acabou de ser ocupado.', 'BookingSlotTaken'],
  ['409:Esse horário acabou de ser ocupado. Escolha outro.', 'BookingSlotTaken'],
]);
const tracePattern =
  /^(?:[0-9A-Z]{13}:[0-9A-F]{8}|[0-9a-f]{32}|[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}|00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2})$/i;

export function errorMessage(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    const { code, reason, title, traceId } = error.error ?? {};
    const legacyCode =
      typeof title === 'string' ? legacyCodes.get(`${error.status}:${title}`) : undefined;
    const message =
      code === 'SubscriptionRestricted'
        ? (subscriptionReasons.get(reason) ??
            'A subscrição da organização não permite o acesso neste momento.') +
          ' Contacte a administração da plataforma.'
        : (messagesByCode.get(code ?? legacyCode) ??
          messagesByStatus.get(error.status) ??
          (error.status >= 500 ? unavailable : fallback));
    const reference = [error.headers.get('X-Correlation-Id'), traceId].find(
      (value) => typeof value === 'string' && tracePattern.test(value),
    );
    return reference ? message + ' Referência ' + reference + '.' : message;
  }

  return error instanceof RangeError
    ? 'Este horário não existe ou é ambíguo devido à mudança da hora. Escolha outro horário.'
    : fallback;
}
