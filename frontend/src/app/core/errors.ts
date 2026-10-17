import { HttpErrorResponse } from '@angular/common/http';
export function errorMessage(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    const code = error.error?.code;
    if (code === 'SubscriptionRestricted')
      return 'O acesso está suspenso ou a subscrição terminou. Contacte o administrador da organização.';
    if (code === 'ModuleNotLicensed')
      return 'Este módulo não está ativo neste estabelecimento. Contacte o administrador da organização.';
    if (code === 'EstablishmentAccessDenied')
      return 'Já não tem acesso a este estabelecimento. Escolha outro ou contacte o administrador.';
    if (code === 'TenantAuthorizationUnavailable')
      return 'Não foi possível verificar o acesso. Tente novamente dentro de momentos.';
    if (error.status === 0)
      return 'Não foi possível contactar o gabinete. Verifique a ligação e tente novamente.';
    if (error.status === 401) return 'A sessão terminou ou os dados de acesso não estão corretos.';
    if (error.status === 403) return 'Não tem permissão para esta ação.';
    if (error.status === 412)
      return 'Esta marcação foi alterada por outra pessoa. Atualize os dados antes de continuar.';
    if (error.status === 429) return 'Demasiadas tentativas. Aguarde um minuto e tente novamente.';
    if (error.status >= 500) return 'O serviço está temporariamente indisponível. Tente novamente.';
    const problem = error.error as { title?: unknown } | null;
    if (typeof problem?.title === 'string') return problem.title;
  }
  return error instanceof RangeError
    ? 'Este horário não existe ou é ambíguo devido à mudança da hora. Escolha outro horário.'
    : 'Não foi possível concluir a ação. Tente novamente.';
}
