import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Session } from '../../core/auth';

@Component({
  selector: 'gf-personal',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (communications) {
      <div class="page-header"><div><span class="eyebrow">ÁREA PESSOAL</span><h1>Os meus avisos</h1>
        <p class="subtle">Comunicações internas dirigidas a si no gabinete selecionado.</p></div></div>
      <section class="panel" role="status">
        <h2>Avisos internos ainda indisponíveis</h2>
        <p>Os avisos internos ainda não estão disponíveis neste gabinete.</p>
        <p>Os envios de SMS e email permanecem bloqueados por segurança.</p>
      </section>
    } @else {
      <div class="page-header"><div><span class="eyebrow">O SEU ESPAÇO DE TRABALHO</span><h1>O meu gabinete</h1>
        <p class="subtle">A sua associação ao gabinete atualmente selecionado.</p></div></div>
      <section class="panel">
        <h2>{{ session.user()?.clinicName }}</h2>
        <dl class="details-grid">
          <div><dt>Utilizador</dt><dd>{{ session.user()?.name }}</dd></div>
          <div><dt>Fuso horário</dt><dd>{{ session.timeZone() }}</dd></div>
          <div><dt>Acesso</dt><dd>{{ session.ownAgendaOnly() ? 'Consulta da agenda pessoal' : 'Conforme as permissões atribuídas' }}</dd></div>
        </dl>
        @if (session.user()?.staffProfileRequired) {
          <p class="alert" role="status">Peça ao líder da empresa para associar a sua conta a um profissional ativo neste gabinete.</p>
        }
        <a routerLink="/estabelecimentos">Consultar os meus gabinetes autorizados</a>
      </section>
    }
  `,
})
export class Personal {
  protected readonly session = inject(Session);
  protected readonly communications = inject(ActivatedRoute).snapshot.data['communications'] === true;
}
