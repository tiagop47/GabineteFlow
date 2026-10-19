"""Generates postman/GabineteFlow_Stress.postman_collection.json: load and invariants under volume.

Each iteration creates a patient with plausible Portuguese data, books an appointment (past or future), runs one
lifecycle (confirm/arrival/complete+payment, cancel, no-show, reschedule, untouched) and reads the screens that the
clinic uses all day. Every response is checked for 5xx and for a response-time ceiling. The last iteration checks
the invariant that matters most under concurrency: no professional has two overlapping active appointments.

Run it with scripts/stress_postman.py (parallel workers, latency summary, optional disposable database).
Kept apart from generate_postman_collection.py, which is the functional collection.
"""
import json
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "postman" / "GabineteFlow_Stress.postman_collection.json"

# Shared helpers, wrapped per script so no declaration leaks between scripts.
HELPERS = """
const v = (k) => pm.collectionVariables.get(k);
const set = (k, x) => pm.collectionVariables.set(k, x);
const cfg = (k, d) => pm.environment.get(k) || pm.collectionVariables.get(k) || d;
const rnd = (n) => Math.floor(Math.random() * n);
const pick = (a) => a[rnd(a.length)];
const expectStatus = (codes) =>
  pm.test('Estado ' + codes.join(' ou '), () => pm.expect(codes).to.include(pm.response.code));
const keepEtag = () => { const e = pm.response.headers.get('ETag'); if (e) set('etag', e); };
const count = (k) => set(k, String(Number(v(k) || 0) + 1));
const iso = (d) => d.toISOString().replace(/\\.\\d{3}Z$/, 'Z');
const dayStart = (d) => { const x = new Date(d); x.setUTCHours(0, 0, 0, 0); return x; };
"""


def script(body):
    return ["(() => {"] + (HELPERS + body).strip("\n").split("\n") + ["})();"]


def request(name, method, path, body=None, pre=None, test=None, if_match=None, idempotency=None, query=None):
    raw = "{{baseUrl}}" + path + ("?" + "&".join(f"{k}={v}" for k, v in query.items()) if query else "")
    item = {
        "name": name,
        "request": {
            "method": method,
            "header": [{"key": "Accept", "value": "application/json"}]
            + ([{"key": "Content-Type", "value": "application/json"}] if body is not None else [])
            + ([{"key": "If-Match", "value": if_match}] if if_match else [])
            + ([{"key": "Idempotency-Key", "value": idempotency}] if idempotency else []),
            "url": {
                "raw": raw,
                "host": ["{{baseUrl}}"],
                "path": [p for p in path.split("/") if p],
                **({"query": [{"key": k, "value": v} for k, v in query.items()]} if query else {}),
            },
        },
        "event": [],
    }
    if body is not None:
        item["request"]["body"] = {
            "mode": "raw",
            "raw": body if isinstance(body, str) else json.dumps(body, ensure_ascii=False, indent=2),
            "options": {"raw": {"language": "json"}},
        }
    if pre:
        item["event"].append({"listen": "prerequest", "script": {"type": "text/javascript", "exec": script(pre)}})
    if test:
        item["event"].append({"listen": "test", "script": {"type": "text/javascript", "exec": script(test)}})
    return item


ONLY_FIRST_ITERATION = "if (pm.info.iteration > 0) { pm.execution.skipRequest(); return; }\n"
NEEDS_APPOINTMENT = "if (!v('apptId')) { pm.execution.skipRequest(); return; }\n"


def scenario(*codes):
    """Runs only for the lifecycle drawn for this iteration's appointment."""
    allowed = ", ".join(f"'{c}'" for c in codes)
    return NEEDS_APPOINTMENT + f"if (![{allowed}].includes(v('scenario'))) {{ pm.execution.skipRequest(); return; }}\n"


def prepare():
    items = [
        request("Sessão · CSRF", "GET", "/api/auth/csrf", pre=ONLY_FIRST_ITERATION,
                test="expectStatus([200]); set('csrfToken', pm.response.json().token);"),
        request("Sessão · Login", "POST", "/api/auth/login",
                body={"username": "{{username}}", "password": "{{password}}"}, pre=ONLY_FIRST_ITERATION,
                test="expectStatus([204]);"),
        request("Sessão · CSRF autenticado", "GET", "/api/auth/csrf", pre=ONLY_FIRST_ITERATION,
                test="expectStatus([200]); set('csrfToken', pm.response.json().token);"),
        request("Sessão · Gabinetes autorizados", "GET", "/api/auth/establishments", pre=ONLY_FIRST_ITERATION,
                test="""
expectStatus([200]);
const list = pm.response.json();
// Organization mode: work in the requested workspace, or the first authorized one.
if (!cfg('establishmentId', '') && Array.isArray(list) && list.length)
  set('establishmentId', list[0].id || list[0].establishmentId);
"""),
        request("Sessão · Quem sou", "GET", "/api/auth/me", pre=ONLY_FIRST_ITERATION,
                test="expectStatus([200]); const me = pm.response.json(); set('clinicName', me.clinicName || '');"),
        request("Catálogo · Profissionais", "GET", "/api/practitioners", pre=ONLY_FIRST_ITERATION,
                test="""
expectStatus([200]);
set('practitioners', JSON.stringify(pm.response.json().filter((p) => p.active).map((p) => p.id)));
"""),
    ]
    for n in (1, 2, 3):
        items.append(request(
            f"Catálogo · Garantir profissional {n}", "POST", "/api/practitioners",
            body={"name": f"Stress Profissional {n}"},
            pre=ONLY_FIRST_ITERATION + f"if (JSON.parse(v('practitioners') || '[]').length >= {n}) {{ pm.execution.skipRequest(); return; }}\n",
            test="""
// Organization mode refuses profiles without a team member (400), and only managers may create them (403):
// the load then uses the team's professionals.
expectStatus([201, 400, 403]);
if (pm.response.code === 201) {
  const list = JSON.parse(v('practitioners') || '[]');
  list.push(pm.response.json().id);
  set('practitioners', JSON.stringify(list));
}
"""))
    items.append(request("Catálogo · Serviços", "GET", "/api/services", pre=ONLY_FIRST_ITERATION, test="""
expectStatus([200]);
const all = pm.response.json().filter((s) => s.active !== false);
// Accounts that cannot create services (403) load with the workspace's own active services.
set('allServices', JSON.stringify(all.map((s) => s.id)));
const ours = all.filter((s) => s.name.startsWith('Stress · '));
set('services', JSON.stringify(ours.map((s) => s.id)));
set('serviceNames', JSON.stringify(ours.map((s) => s.name)));
"""))
    for name, minutes, price in (("Consulta", 30, 35), ("Tratamento", 45, 50), ("Avaliação", 60, 60), ("Revisão", 15, 20)):
        items.append(request(
            f"Catálogo · Garantir serviço {name}", "POST", "/api/services",
            body={"name": f"Stress · {name}", "durationMinutes": minutes, "price": price},
            pre=ONLY_FIRST_ITERATION + f"if (JSON.parse(v('serviceNames') || '[]').includes('Stress · {name}')) {{ pm.execution.skipRequest(); return; }}\n",
            test="""
// Without permission to manage the catalogue (403) the existing services are used instead.
expectStatus([201, 403]);
if (pm.response.code !== 201) return;
const list = JSON.parse(v('services') || '[]');
list.push(pm.response.json().id);
set('services', JSON.stringify(list));
"""))
    items.append(request("Catálogo · Pronto para carga", "GET", "/api/auth/me", pre=ONLY_FIRST_ITERATION, test="""
if (!JSON.parse(v('services') || '[]').length) set('services', v('allServices') || '[]');
pm.test('Há profissionais com agenda e serviços para marcar', () => {
  pm.expect(JSON.parse(v('practitioners') || '[]'), 'Atribua o papel Funcionário a alguém neste gabinete').to.not.be.empty;
  pm.expect(JSON.parse(v('services') || '[]')).to.not.be.empty;
});
"""))
    return items


PATIENT_PRE = """
const first = ['Ana', 'Beatriz', 'Carla', 'Diana', 'Inês', 'Joana', 'Mariana', 'Rita', 'Sofia', 'Teresa',
  'André', 'Bruno', 'Carlos', 'Diogo', 'Filipe', 'João', 'José', 'Miguel', 'Pedro', 'Tiago', 'Rui', 'Nuno'];
const last = ['Silva', 'Santos', 'Ferreira', 'Pereira', 'Oliveira', 'Costa', 'Rodrigues', 'Martins', 'Jesus',
  'Sousa', 'Fernandes', 'Gonçalves', 'Gomes', 'Lopes', 'Marques', 'Alves', 'Almeida', 'Ribeiro', 'Pinto', 'Carvalho'];
const surname = pick(last);
const name = pick(first) + ' ' + pick(last) + ' ' + surname;
// Valid Portuguese NIF (check digit) so the volume exercises the real normalization and uniqueness.
const base = pick(['1', '2', '3']) + String(rnd(1e7)).padStart(7, '0');
let sum = 0;
for (let i = 0; i < 8; i++) sum += Number(base[i]) * (9 - i);
const check = 11 - (sum % 11);
const nif = base + (check >= 10 ? 0 : check);
const mobile = '+351 9' + pick(['1', '2', '3', '6']) + String(rnd(1e7)).padStart(7, '0');
// One in ten patients arrives with the minimum (name only), as at a busy reception.
const minimal = pm.info.iteration % 10 === 9;
set('patientSurname', surname);
set('patientBody', JSON.stringify(minimal ? { name } : {
  name,
  phone: mobile,
  email: name.normalize('NFD').replace(/[\\u0300-\\u036f]/g, '').toLowerCase().replace(/ /g, '.') + '.' + rnd(1e6) + '@exemplo.pt',
  taxNumber: nif,
}));
set('apptId', '');
"""

BOOKING_PRE = """
if (!v('patientId')) { pm.execution.skipRequest(); return; }
const scenarios = ['complete', 'arrival', 'cancel', 'noshow', 'reschedule', 'scheduled'];
const drawn = pick(scenarios);
set('scenario', drawn);
// Completing or a no-show needs a consultation that already started: those are booked in the last 30 days.
const past = drawn === 'complete' || drawn === 'noshow';
const days = Number(cfg('stressDays', 45));
const day = dayStart(new Date());
day.setUTCDate(day.getUTCDate() + (past ? -(1 + rnd(30)) : 1 + rnd(days)));
day.setUTCHours(8 + rnd(11), pick([0, 15, 30, 45]));
const body = {
  patientId: v('patientId'),
  serviceId: pick(JSON.parse(v('services'))),
  practitionerId: pick(JSON.parse(v('practitioners'))),
  startsAt: iso(day),
};
set('bookingBody', JSON.stringify(body));
set('bookingKey', 'stress-' + Date.now() + '-' + rnd(1e9));
"""

BOOKING_TEST = """
// A taken slot (same professional or patient) is a correct outcome under load, not a failure.
expectStatus([201, 409]);
if (pm.response.code === 201) {
  const a = pm.response.json();
  set('apptId', a.id);
  set('apptStart', a.startsAt);
  set('apptEnd', a.endsAt);
  keepEtag();
  count('booked');
} else {
  set('apptId', '');
  count('slotTaken');
}
"""


def load():
    return [
        request("Carga · Criar paciente", "POST", "/api/patients", body="{{patientBody}}", pre=PATIENT_PRE, test="""
// A random NIF can collide with an earlier one: 409 is the uniqueness rule working.
expectStatus([201, 409]);
set('patientId', pm.response.code === 201 ? pm.response.json().id : '');
"""),
        request("Carga · Marcar consulta", "POST", "/api/appointments", body="{{bookingBody}}",
                idempotency="{{bookingKey}}", pre=BOOKING_PRE, test=BOOKING_TEST),
        request("Idempotência · Repetir o mesmo pedido", "POST", "/api/appointments", body="{{bookingBody}}",
                idempotency="{{bookingKey}}", pre=NEEDS_APPOINTMENT, test="""
expectStatus([200]);
pm.test('Devolve a mesma marcação, sem duplicar', () => {
  pm.expect(pm.response.json().id).to.eql(v('apptId'));
  pm.expect(pm.response.headers.get('Idempotency-Replayed')).to.eql('true');
});
"""),
        request("Concorrência · Outro paciente no mesmo horário e profissional", "POST", "/api/appointments",
                body="{{rivalBody}}", idempotency="{{rivalKey}}", pre=NEEDS_APPOINTMENT + """
const original = JSON.parse(v('bookingBody'));
// Needs a second patient: the previous iteration's one is enough (another person, same professional and time).
if (!v('previousPatientId') || v('previousPatientId') === original.patientId) { pm.execution.skipRequest(); return; }
set('rivalBody', JSON.stringify({ ...original, patientId: v('previousPatientId') }));
set('rivalKey', 'stress-rival-' + Date.now() + '-' + rnd(1e9));
""", test="""
expectStatus([409]);
"""),
        request("Leitura · Detalhe da marcação", "GET", "/api/appointments/{{apptId}}", pre=NEEDS_APPOINTMENT,
                test="expectStatus([200]); keepEtag();"),
        request("Ciclo · Confirmar", "POST", "/api/appointments/{{apptId}}/confirm", if_match="{{etag}}",
                pre=scenario("complete", "arrival"), test="expectStatus([200]); keepEtag();"),
        request("Concorrência · Versão antiga é recusada", "POST", "/api/appointments/{{apptId}}/cancel",
                if_match='"1"', pre=scenario("complete", "arrival"), test="""
// Someone else changed it (confirmed): acting on the old version must fail, never overwrite.
expectStatus([412]);
"""),
        request("Ciclo · Chegada na receção", "POST", "/api/appointments/{{apptId}}/attendance", if_match="{{etag}}",
                body={"state": "Arrived"}, pre=scenario("arrival"), test="expectStatus([200]); keepEtag();"),
        request("Ciclo · Concluir", "POST", "/api/appointments/{{apptId}}/complete", if_match="{{etag}}",
                pre=scenario("complete"), test="expectStatus([200]); keepEtag(); count('completed');"),
        request("Caixa · Receber pagamento", "POST", "/api/cash-register/movements", body="{{paymentBody}}",
                pre=scenario("complete") + """
set('paymentBody', JSON.stringify({
  appointmentId: v('apptId'),
  patientId: v('patientId'),
  type: 'Income',
  method: pick(['Cash', 'Card', 'MbWay', 'BankTransfer']),
  amount: 20 + rnd(61),
  description: 'Stress · pagamento da consulta',
}));
""", test="expectStatus([200, 201]);"),
        request("Ciclo · Cancelar", "POST", "/api/appointments/{{apptId}}/cancel", if_match="{{etag}}",
                pre=scenario("cancel"), test="expectStatus([200]); keepEtag(); count('cancelled');"),
        request("Ciclo · Falta", "POST", "/api/appointments/{{apptId}}/no-show", if_match="{{etag}}",
                pre=scenario("noshow"), test="expectStatus([200]); keepEtag(); count('noShow');"),
        request("Ciclo · Reagendar", "POST", "/api/appointments/{{apptId}}/reschedule", if_match="{{etag}}",
                body="{{rescheduleBody}}", pre=scenario("reschedule") + """
const start = new Date(v('apptStart'));
start.setUTCHours(start.getUTCHours() + 1 + rnd(4));
set('rescheduleBody', JSON.stringify({ startsAt: iso(start), durationMinutes: 30 }));
""", test="""
// The new time may already be taken under load.
expectStatus([200, 409]);
keepEtag();
"""),
        request("Leitura · Agenda do dia", "GET", "/api/agenda/team",
                query={"from": "{{dayFrom}}", "to": "{{dayTo}}"}, pre=NEEDS_APPOINTMENT + """
const d = dayStart(new Date(v('apptStart')));
set('dayFrom', iso(d));
d.setUTCDate(d.getUTCDate() + 1);
set('dayTo', iso(d));
""", test="""
expectStatus([200]);
pm.test('A marcação aparece na agenda do dia', () =>
  pm.expect(pm.response.json().appointments.map((a) => a.id)).to.include(v('apptId')));
"""),
        request("Leitura · Agenda da semana", "GET", "/api/agenda/team",
                query={"from": "{{weekFrom}}", "to": "{{weekTo}}"}, pre="""
const d = dayStart(new Date());
d.setUTCDate(d.getUTCDate() + rnd(Number(cfg('stressDays', 45))));
set('weekFrom', iso(d));
d.setUTCDate(d.getUTCDate() + 7);
set('weekTo', iso(d));
""", test="expectStatus([200]); pm.test('Recursos e marcações', () => pm.expect(pm.response.json().resources).to.be.an('array'));"),
        request("Leitura · Pesquisar pacientes", "GET", "/api/patients/page",
                query={"query": "{{patientSurname}}", "page": "1", "pageSize": "20"},
                test="expectStatus([200]); pm.test('Página de resultados', () => pm.expect(pm.response.json().items).to.be.an('array'));"),
        request("Leitura · Histórico do paciente", "GET", "/api/patients/{{patientId}}/appointments",
                pre="if (!v('patientId')) { pm.execution.skipRequest(); return; }", test="expectStatus([200]);"),
        request("Leitura · Horários livres", "GET", "/api/availability/slots",
                query={"practitionerId": "{{slotPractitioner}}", "serviceId": "{{slotService}}",
                       "from": "{{weekFrom}}", "to": "{{weekTo}}"}, pre="""
set('slotPractitioner', pick(JSON.parse(v('practitioners'))));
set('slotService', pick(JSON.parse(v('services'))));
""", test="expectStatus([200]);"),
        request("Leitura · Caixa do dia", "GET", "/api/cash-register/summary", test="expectStatus([200]);"),
        request("Leitura · Relatório do mês", "GET", "/api/reports/activity",
                query={"from": "{{monthFrom}}", "to": "{{monthTo}}"},
                pre="""
// Reports are heavy: one iteration in five asks for them, as a manager would.
if (pm.info.iteration % 5 !== 0) { pm.execution.skipRequest(); return; }
const d = dayStart(new Date());
d.setUTCDate(1);
set('monthFrom', iso(d));
d.setUTCMonth(d.getUTCMonth() + 1);
set('monthTo', iso(d));
""", test="expectStatus([200]);"),
        request("Carga · Fim da iteração", "GET", "/health/live", pre="set('previousPatientId', v('patientId') || v('previousPatientId') || '');",
                test="expectStatus([200]);"),
    ]


INVARIANT = "Invariante · Nenhum profissional com consultas sobrepostas"


def invariants():
    # The team agenda answers at most 8 days at a time: the whole loaded period is walked in 7-day windows.
    return [
        request(INVARIANT, "GET", "/api/agenda/team", query={"from": "{{checkFrom}}", "to": "{{checkTo}}"}, pre="""
if (pm.info.iteration !== pm.info.iterationCount - 1) { pm.execution.skipRequest(); return; }
if (!v('checkFrom')) {
  const d = dayStart(new Date());
  d.setUTCDate(d.getUTCDate() - 32);
  set('checkFrom', iso(d));
  const end = dayStart(new Date());
  end.setUTCDate(end.getUTCDate() + Number(cfg('stressDays', 45)) + 2);
  set('checkEnd', iso(end));
  set('checkedActive', '0');
  set('overlaps', '[]');
}
const to = new Date(v('checkFrom'));
to.setUTCDate(to.getUTCDate() + 7);
set('checkTo', iso(to));
""", test="""
expectStatus([200]);
const active = pm.response.json().appointments.filter((a) => ['Scheduled', 'Confirmed', 'Completed'].includes(a.status));
const byProfessional = {};
for (const a of active) (byProfessional[a.practitionerId] = byProfessional[a.practitionerId] || []).push(a);
const overlaps = JSON.parse(v('overlaps'));
for (const list of Object.values(byProfessional)) {
  list.sort((x, y) => Date.parse(x.startsAt) - Date.parse(y.startsAt));
  for (let i = 1; i < list.length; i++)
    if (Date.parse(list[i].startsAt) < Date.parse(list[i - 1].endsAt)) {
      const pair = list[i - 1].id + ' × ' + list[i].id;
      if (!overlaps.includes(pair)) overlaps.push(pair);
    }
}
set('overlaps', JSON.stringify(overlaps));
set('checkedActive', String(Number(v('checkedActive')) + active.length));
pm.test('Sem sobreposições na semana de ' + v('checkFrom').slice(0, 10), () => pm.expect(overlaps).to.eql([]));
if (Date.parse(v('checkTo')) < Date.parse(v('checkEnd'))) {
  set('checkFrom', v('checkTo'));
  postman.setNextRequest(pm.info.requestName);
} else {
  set('checkFrom', '');
  console.log(JSON.stringify({ resumo: { marcadas: v('booked'), horarioOcupado: v('slotTaken'), concluidas: v('completed'),
    canceladas: v('cancelled'), faltas: v('noShow'), ativasVerificadas: v('checkedActive') } }));
}
"""),
    ]


def generate():
    collection = {
        "info": {
            "_postman_id": str(uuid.uuid5(uuid.NAMESPACE_URL, "gabineteflow-stress")),
            "name": "GabineteFlow · Stress e volume",
            "description": (__doc__ or "").strip(),
            "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json",
        },
        "event": [
            {"listen": "prerequest", "script": {"type": "text/javascript", "exec": script("""
const csrf = v('csrfToken');
if (pm.request.method !== 'GET' && csrf) pm.request.headers.upsert({ key: 'X-CSRF-TOKEN', value: csrf });
const establishment = cfg('establishmentId', '');
if (establishment) pm.request.headers.upsert({ key: 'X-Establishment-Id', value: establishment });
""")}},
            {"listen": "test", "script": {"type": "text/javascript", "exec": script("""
// Password hashing is deliberately slow: login has its own ceiling.
const limit = pm.info.requestName.startsWith('Sessão · Login') ? Number(cfg('loginMaxMs', 5000)) : Number(cfg('maxMs', 2000));
pm.test('Sem erro do servidor (5xx)', () => pm.expect(pm.response.code).to.be.below(500));
pm.test('Responde em menos de ' + limit + ' ms', () => pm.expect(pm.response.responseTime).to.be.below(limit));
""")}},
        ],
        "variable": [
            {"key": "stressDays", "value": "45"},
            {"key": "maxMs", "value": "2000"},
        ],
        "item": [
            {"name": "1. Preparação (só na 1.ª iteração)", "item": prepare()},
            {"name": "2. Carga por iteração", "item": load()},
            {"name": "3. Invariantes (só na última iteração)", "item": invariants()},
        ],
    }
    OUTPUT.write_text(json.dumps(collection, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print("Coleção gerada:", OUTPUT.relative_to(ROOT))


if __name__ == "__main__":
    generate()
