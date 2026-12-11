import { HttpErrorResponse } from '@angular/common/http';
import { isTechnicalId } from './technical-ids';

const subscriptionReasons = new Map([
  ['SubscriptionSuspended', 'A subscrição da organização foi suspensa.'],
  ['SubscriptionCancelled', 'A subscrição da organização foi cancelada.'],
  ['SubscriptionExpired', 'O prazo da subscrição da organização terminou.'],
  ['SubscriptionNotStarted', 'A subscrição da organização ainda não começou.'],
  ['SubscriptionMissing', 'A organização não tem uma subscrição configurada.'],
]);

const messagesByCode = new Map([
  [
    'SessionIdentityChanged',
    'A sessão foi alterada noutro separador. Inicie sessão novamente antes de continuar.',
  ],
  ['password_change_required', 'Defina uma nova palavra-passe para continuar.'],
  [
    'InvalidPasswordChange',
    'A palavra-passe atual está errada ou a nova não cumpre os requisitos (mínimo 15 caracteres, com uma maiúscula e 3 números).',
  ],
  ['InvalidPhone', 'Número de telefone inválido.'],
  ['BookingSlotTaken', 'Esse horário acabou de ser ocupado. Escolha outro.'],
  ['StaffProfileRequired', 'A conta não está associada a um profissional ativo neste gabinete.'],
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
    'SalesCashDayClosed',
    'O fecho de caixa de hoje já foi feito. Peça a um administrador para o reabrir antes de continuar.',
  ],
  [
    'XdNotConfigured',
    'A ligação XD ainda não está configurada. Contacte a administração da plataforma.',
  ],
  [
    'PersistenceUnavailable',
    'O sistema está momentaneamente ocupado. Tente novamente dentro de instantes.',
  ],
  [
    'RequestTimeout',
    'O pedido demorou demasiado tempo a responder. Verifique a ligação e tente novamente.',
  ],
  ['SigningModeActive', 'O dispositivo está em modo assinatura. Saia com o PIN de um colaborador.'],
]);

const messagesByStatus = new Map([
  [0, 'Não foi possível contactar o gabinete. Verifique a ligação e tente novamente.'],
  [400, 'Verifique os dados do pedido e tente novamente.'],
  [401, 'A sessão terminou ou os dados de acesso não estão corretos.'],
  [403, 'Não tem permissão para esta ação.'],
  [404, 'O registo pedido não está disponível.'],
  [408, 'O pedido demorou demasiado tempo a responder. Verifique a ligação e tente novamente.'],
  [409, 'A operação entrou em conflito com os dados atuais. Reveja os dados e tente novamente.'],
  [412, 'Este registo foi alterado por outra pessoa. Atualize os dados antes de continuar.'],
  [413, 'O pedido excede o tamanho máximo permitido.'],
  [423, 'O dispositivo está em modo assinatura. Saia com o PIN de um colaborador.'],
  [428, 'Atualize os dados antes de confirmar esta operação.'],
  [429, 'Demasiadas tentativas. Aguarde um minuto e tente novamente.'],
]);

const fallback = 'Não foi possível concluir a ação. Tente novamente.';
const unavailable = 'O serviço está temporariamente indisponível. Tente novamente.';

export interface ErrorMessageOptions {
  reference?: boolean;
}

export interface ErrorDetails {
  message: string;
  reference: string | null;
}

export function errorReference(error: unknown): string | null {
  if (!(error instanceof HttpErrorResponse)) return null;
  const traceId = (error.error as { traceId?: unknown } | null | undefined)?.traceId;
  return [error.headers.get('X-Correlation-Id'), traceId].find(isTechnicalId) ?? null;
}

function domainRuleMessage(error: HttpErrorResponse): string | undefined {
  const { code, title } = error.error ?? {};
  if (code !== 'DomainRule' || error.status < 400 || error.status >= 500) return undefined;
  return typeof title === 'string' && title.trim().length > 0 ? title.trim() : undefined;
}

function httpErrorMessage(error: HttpErrorResponse): string {
  const { code, reason } = error.error ?? {};
  if (code === 'SubscriptionRestricted') {
    const detail =
      subscriptionReasons.get(reason) ??
      'A subscrição da organização não permite o acesso neste momento.';
    return `${detail} Contacte a administração da plataforma.`;
  }
  return (
    domainRuleMessage(error) ??
    messagesByCode.get(code) ??
    messagesByStatus.get(error.status) ??
    (error.status >= 500 ? unavailable : fallback)
  );
}

export function errorMessage(error: unknown, options?: ErrorMessageOptions): string {
  const includeReference = options?.reference ?? true;
  if (error instanceof HttpErrorResponse) {
    const message = httpErrorMessage(error);
    if (!includeReference) return message;
    // Keep the inline reference by default for screens without <gf-error-reference>.
    const reference = errorReference(error);
    return reference ? message + ' Referência ' + reference + '.' : message;
  }

  return error instanceof RangeError
    ? 'Este horário não existe ou é ambíguo devido à mudança da hora. Escolha outro horário.'
    : fallback;
}

export function errorDetails(error: unknown): ErrorDetails {
  return {
    message: errorMessage(error, { reference: false }),
    reference: errorReference(error),
  };
}
