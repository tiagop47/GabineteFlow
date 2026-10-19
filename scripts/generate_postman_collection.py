import json
import os
import uuid

# Helper to build headers
def default_headers(csrf=False, if_match=None, idempotency=None, establishment=False, extra_headers=None):
    headers = [
        {"key": "Content-Type", "value": "application/json", "type": "text"},
        {"key": "Accept", "value": "application/json", "type": "text"}
    ]
    if csrf:
        headers.append({"key": "X-CSRF-TOKEN", "value": "{{csrfToken}}", "type": "text"})
    if establishment:
        headers.append({"key": "X-Establishment-Id", "value": "{{establishmentId}}", "type": "text"})
    if if_match:
        headers.append({"key": "If-Match", "value": if_match, "type": "text"})
    if idempotency:
        headers.append({"key": "Idempotency-Key", "value": idempotency, "type": "text"})
    if extra_headers:
        headers.extend(extra_headers)
    return headers

def create_request(name, method, url_path, query_params=None, body=None, csrf=False, establishment=None, if_match=None, idempotency=None, pre_script=None, test_script=None, extra_headers=None):
    if establishment is None:
        is_anon_or_discovery = (
            url_path.startswith("/api/public/") or
            url_path in ["/health/live", "/api/auth/csrf", "/api/auth/login", "/api/auth/establishments", "/api/auth/forgot-password", "/api/auth/reset-password"]
        )
        establishment = not is_anon_or_discovery
    raw_url = "{{baseUrl}}" + url_path
    query_list = []
    if query_params:
        q_parts = []
        for k, v in query_params.items():
            query_list.append({"key": k, "value": str(v)})
            q_parts.append(f"{k}={v}")
        if q_parts:
            raw_url += "?" + "&".join(q_parts)

    path_segments = [p for p in url_path.split("/") if p]
    
    url_obj = {
        "raw": raw_url,
        "host": ["{{baseUrl}}"],
        "path": path_segments
    }
    if query_list:
        url_obj["query"] = query_list

    req = {
        "name": name,
        "request": {
            "method": method,
            "header": default_headers(csrf=csrf, if_match=if_match, idempotency=idempotency, establishment=establishment, extra_headers=extra_headers),
            "url": url_obj
        }
    }

    if body is not None:
        req["request"]["body"] = {
            "mode": "raw",
            "raw": json.dumps(body, indent=2) if isinstance(body, (dict, list)) else str(body),
            "options": {
                "raw": {
                    "language": "json"
                }
            }
        }

    events = []
    if pre_script:
        events.append({
            "listen": "prerequest",
            "script": {
                "type": "text/javascript",
                "exec": pre_script if isinstance(pre_script, list) else pre_script.strip().split("\n")
            }
        })
    if test_script:
        events.append({
            "listen": "test",
            "script": {
                "type": "text/javascript",
                "exec": test_script if isinstance(test_script, list) else test_script.strip().split("\n")
            }
        })
    if events:
        req["event"] = events

    return req

def std_test(expected_status, schema_check=None, extra_code=""):
    if isinstance(expected_status, (list, tuple)):
        status_line = f'    pm.expect({list(expected_status)}).to.include(pm.response.code);'
        title = f"Status code é um de {list(expected_status)}"
    else:
        status_line = f'    pm.response.to.have.status({expected_status});'
        title = f"Status code é {expected_status}"
    code = [
        f'pm.test("{title}", function () {{',
        status_line,
        '});',
        '',
        'pm.test("Tempo de resposta aceitável (< 4000ms)", function () {',
        '    pm.expect(pm.response.responseTime).to.be.below(4000);',
        '});'
    ]
    if schema_check:
        code.extend([
            '',
            'pm.test("Contrato e tipo de dados válidos", function () {',
            '    const data = pm.response.json();',
            f'    {schema_check}',
            '});'
        ])
    if extra_code:
        code.append('')
        code.append(extra_code)
    return "\n".join(code)

def generate():
    collection_id = str(uuid.uuid4())
    
    folders = []

    # ----------------------------------------------------
    # 00. Health & Infraestrutura
    # ----------------------------------------------------
    health_items = [
        create_request(
            name="Health Live",
            method="GET",
            url_path="/health/live",
            test_script=std_test(200, 'pm.expect(data.status).to.eql("alive");')
        )
    ]
    folders.append({"name": "00. Health & Infraestrutura", "item": health_items})

    # ----------------------------------------------------
    # 01. Autenticação & Sessão
    # ----------------------------------------------------
    auth_items = [
        create_request(
            name="1. Obter CSRF Token",
            method="GET",
            url_path="/api/auth/csrf",
            test_script=std_test(200, 'pm.expect(data.token).to.be.a("string").and.not.empty;',
                'const res = pm.response.json();\n'
                'pm.environment.set("csrfToken", res.token); pm.collectionVariables.set("csrfToken", res.token);\n'
                'console.log("CSRF Token obtido com sucesso:", res.token);'
            )
        ),
        create_request(
            name="2. Login com Credenciais Inválidas (Negativo)",
            method="POST",
            url_path="/api/auth/login",
            body={"username": "utilizador_inexistente", "password": "PasswordInvalida123!"},
            csrf=True,
            test_script=std_test(401, extra_code='pm.test("Login falhou como esperado", function () { pm.expect(pm.response.code).to.eql(401); });')
        ),
        create_request(
            name="3. Login Administrador (Sucesso)",
            method="POST",
            url_path="/api/auth/login",
            body={"username": "{{username}}", "password": "{{password}}"},
            csrf=True,
            test_script=std_test(204, extra_code=
                'pm.test("Sessão autenticada via Cookie", function () {\n'
                '    pm.expect(pm.response.code).to.eql(204);\n'
                '});'
            )
        ),
        create_request(
            name="4. Obter CSRF Token Autenticado",
            method="GET",
            url_path="/api/auth/csrf",
            test_script=std_test(200, 'pm.expect(data.token).to.be.a("string").and.not.empty;',
                'const res = pm.response.json();\n'
                'pm.environment.set("csrfToken", res.token); pm.collectionVariables.set("csrfToken", res.token);\n'
                'console.log("CSRF Token autenticado obtido com sucesso:", res.token);'
            )
        ),
        create_request(
            name="5. Listar Gabinetes Autorizados",
            method="GET",
            url_path="/api/auth/establishments",
            test_script=std_test(200, 'pm.expect(data).to.be.an("array");',
                'const res = pm.response.json();\n'
                'if (Array.isArray(res) && res.length > 0) {\n'
                '    const estId = res[0].id || res[0].establishmentId;\n'
                '    pm.environment.set("establishmentId", estId);\n'
                '    pm.collectionVariables.set("establishmentId", estId);\n'
                '    console.log("Gabinete ativo selecionado:", estId);\n'
                '}'
            )
        ),
        create_request(
            name="6. Obter Sessão Atual (/api/auth/me)",
            method="GET",
            url_path="/api/auth/me",
            test_script=std_test(200, 
                'pm.expect(data.name).to.be.a("string");\n'
                'pm.expect(data.clinicId).to.be.a("string");',
                'const res = pm.response.json();\n'
                'pm.environment.set("clinicId", res.clinicId); pm.collectionVariables.set("clinicId", res.clinicId);\n'
                'if (res.organizationId) { pm.environment.set("organizationId", res.organizationId); pm.collectionVariables.set("organizationId", res.organizationId); }\n'
                'console.log("Sessão ativa para clínica:", res.clinicName, "ID:", res.clinicId);'
            )
        ),
        create_request(
            name="7. Health Ready (Admin Autenticado)",
            method="GET",
            url_path="/health/ready",
            test_script=std_test(200, 'pm.expect(data.status).to.eql("ready");')
        ),
        create_request(
            name="8. Pedido de Recuperação de Senha",
            method="POST",
            url_path="/api/auth/forgot-password",
            body={"email": "admin@clinica.pt"},
            csrf=True,
            test_script='pm.test("Status code aceitável (200, 400 ou 503)", function () { pm.expect([200, 400, 503]).to.include(pm.response.code); });'
        )
    ]
    folders.append({"name": "01. Autenticação & Sessão", "item": auth_items})

    # ----------------------------------------------------
    # 02. Workspace & Estabelecimentos
    # ----------------------------------------------------
    ws_items = [
        create_request(
            name="1. Obter Dados do Workspace Atual",
            method="GET",
            url_path="/api/workspace",
            test_script=std_test(200, 'pm.expect(data.name).to.be.a("string");',
                'const res = pm.response.json();\n'
                'pm.environment.set("wsName", res.name); pm.collectionVariables.set("wsName", res.name);\n'
                'pm.environment.set("wsTimeZone", res.timeZone); pm.collectionVariables.set("wsTimeZone", res.timeZone);'
            )
        ),
        create_request(
            name="2. Atualizar Nome do Workspace",
            method="PUT",
            url_path="/api/workspace",
            body={
                "name": "{{wsName}}",
                "timeZone": "{{wsTimeZone}}",
                "originalName": "{{wsName}}",
                "originalTimeZone": "{{wsTimeZone}}"
            },
            csrf=True,
            test_script=std_test(200)
        ),
        create_request(
            name="3. Listar Gabinetes da Organização",
            method="GET",
            url_path="/api/organization/establishments",
            test_script=std_test(200, 'pm.expect(data).to.be.an("array");')
        ),
        create_request(
            name="4. Criar Novo Gabinete Secundário",
            method="POST",
            url_path="/api/organization/establishments",
            body={"name": "{{nomeGabineteSecundario}}", "timeZone": "Europe/Lisbon"},
            pre_script=(
                'const rand = Math.floor(100 + Math.random() * 900);\n'
                'const nome = "Gabinete Secundário " + rand;\n'
                'pm.environment.set("nomeGabineteSecundario", nome); pm.collectionVariables.set("nomeGabineteSecundario", nome);\n'
            ),
            csrf=True,
            test_script=std_test([200, 201], 
                'pm.expect(data.id).to.be.a("string");',
                'const res = pm.response.json();\n'
                'if (res && res.id) {\n'
                '    pm.environment.set("secondaryEstablishmentId", res.id); pm.collectionVariables.set("secondaryEstablishmentId", res.id);\n'
                '    console.log("Gabinete secundário criado:", res.id);\n'
                '}'
            )
        )
    ]
    folders.append({"name": "02. Workspace & Gabinetes", "item": ws_items})

    # ----------------------------------------------------
    # 03. Equipa & Membros
    # ----------------------------------------------------
    team_items = [
        create_request(
            name="1. Garantir Líder / Auto-Provisionamento",
            method="POST",
            url_path="/api/team/members/self",
            csrf=True,
            test_script=std_test(200,
                'pm.expect(data.id).to.be.a("string");',
                'const res = pm.response.json();\n'
                'if (res && res.id) {\n'
                '    pm.environment.set("leaderMemberId", res.id); pm.collectionVariables.set("leaderMemberId", res.id);\n'
                '    pm.environment.set("leaderUserId", res.userId); pm.collectionVariables.set("leaderUserId", res.userId);\n'
                '    console.log("Líder ID:", res.id, "User ID:", res.userId);\n'
                '}'
            )
        ),
        create_request(
            name="2. Listar Membros da Equipa",
            method="GET",
            url_path="/api/team/members",
            test_script=std_test(200, 'pm.expect(data.items).to.be.an("array");')
        ),
        create_request(
            name="3. Criar Novo Colaborador (Dinâmico)",
            method="POST",
            url_path="/api/team/members",
            body={
                "name": "Colaborador Teste {{colabUsername}}",
                "username": "{{colabUsername}}",
                "password": "PasswordForte123!",
                "email": "{{colabEmail}}",
                "transferBufferMinutes": 5,
                "establishmentId": "{{establishmentId}}"
            },
            pre_script=(
                'const rand = Math.floor(1000 + Math.random() * 9000);\n'
                'const u = "colab_" + rand;\n'
                'const e = "colab_" + rand + "@teste.pt";\n'
                'pm.environment.set("colabUsername", u); pm.collectionVariables.set("colabUsername", u);\n'
                'pm.environment.set("colabEmail", e); pm.collectionVariables.set("colabEmail", e);\n'
            ),
            csrf=True,
            test_script=std_test([201, 409],
                'if (pm.response.code === 201) {\n'
                '    const res = pm.response.json();\n'
                '    pm.expect(res.id).to.be.a("string");\n'
                '    pm.environment.set("membroEquipaId", res.id); pm.collectionVariables.set("membroEquipaId", res.id);\n'
                '    pm.environment.set("membroEquipaVersion", res.version || 1); pm.collectionVariables.set("membroEquipaVersion", res.version || 1);\n'
                '    console.log("Colaborador criado ID:", res.id);\n'
                '}'
            )
        ),
        create_request(
            name="4. Atualizar Dados do Colaborador",
            method="PUT",
            url_path="/api/team/members/{{membroEquipaId}}",
            body={
                "name": "Colaborador Teste Atualizado",
                "active": True,
                "transferBufferMinutes": 10,
                "version": 1
            },
            csrf=True,
            test_script=std_test([200, 404, 409],
                'if (pm.response.code === 200) {\n'
                '    const res = pm.response.json();\n'
                '    pm.environment.set("membroEquipaVersion", res.version || 2); pm.collectionVariables.set("membroEquipaVersion", res.version || 2);\n'
                '}'
            )
        ),
        create_request(
            name="5. Atribuir Colaborador ao Gabinete Secundário",
            method="PUT",
            url_path="/api/team/members/{{membroEquipaId}}/assignments/{{secondaryEstablishmentId}}",
            body={
                "role": "Practitioner",
                "version": 0
            },
            csrf=True,
            test_script=std_test([200, 404, 409])
        ),
        create_request(
            name="6. Revogar Acesso ao Gabinete Secundário",
            method="DELETE",
            url_path="/api/team/members/{{membroEquipaId}}/assignments/{{secondaryEstablishmentId}}",
            query_params={"version": 1},
            csrf=True,
            test_script=std_test([204, 404, 409, 412])
        ),
        create_request(
            name="7. Tentativa de Apagar o Líder da Organização (Negativo -> 409)",
            method="DELETE",
            url_path="/api/team/members/{{leaderMemberId}}",
            csrf=True,
            test_script=(
                'pm.test("Status code é 409 Conflict (Proteção do Líder)", function () {\n'
                '    pm.expect(pm.response.code).to.eql(409);\n'
                '});\n'
                'pm.test("Líder não pode ser removido", function () {\n'
                '    pm.expect(pm.response.code).to.eql(409);\n'
                '});'
            )
        ),
        create_request(
            name="8. Apagar Colaborador sem Consultas Futuras (Sucesso -> 204)",
            method="DELETE",
            url_path="/api/team/members/{{membroEquipaId}}",
            csrf=True,
            test_script=std_test([204, 404])
        ),
        create_request(
            name="9. Confirmar Colaborador Removido na Listagem",
            method="GET",
            url_path="/api/team/members",
            query_params={"query": "{{colabUsername}}"},
            test_script=(
                'pm.test("Status code é 200 OK", function () {\n'
                '    pm.response.to.have.status(200);\n'
                '});\n'
                'pm.test("Colaborador removido está inativo", function () {\n'
                '    const data = pm.response.json();\n'
                '    if (data.items && data.items.length > 0) {\n'
                '        pm.expect(data.items[0].active).to.be.false;\n'
                '    }\n'
                '});'
            )
        )
    ]
    folders.append({"name": "03. Equipa & Membros", "item": team_items})

    # ----------------------------------------------------
    # 04. Profissionais & Horários
    # ----------------------------------------------------
    practitioners_items = [
        create_request(
            name="1. Listar Profissionais Clínicos",
            method="GET",
            url_path="/api/practitioners",
            test_script=std_test(200, 'pm.expect(data).to.be.an("array");')
        ),
        create_request(
            name="2. Listar Profissionais Paginados",
            method="GET",
            url_path="/api/practitioners/page",
            query_params={"page": 1, "pageSize": 10},
            test_script=std_test(200, 'pm.expect(data.items).to.be.an("array");')
        ),
        create_request(
            name="3. Criar Profissional A (Dra. Ana)",
            method="POST",
            url_path="/api/practitioners",
            body={"name": "Dra. Ana Silva (Profissional A)"},
            csrf=True,
            test_script=std_test([200, 201],
                'pm.expect(data.id).to.be.a("string");',
                'const res = pm.response.json();\n'
                'if (res && res.id) {\n'
                '    pm.environment.set("funcionarioA_Id", res.id); pm.collectionVariables.set("funcionarioA_Id", res.id);\n'
                '    console.log("Profissional A definido:", res.id);\n'
                '}'
            )
        ),
        create_request(
            name="4. Criar Profissional B (Dr. Bernardo)",
            method="POST",
            url_path="/api/practitioners",
            body={"name": "Dr. Bernardo Costa (Profissional B)"},
            csrf=True,
            test_script=std_test([200, 201],
                'pm.expect(data.id).to.be.a("string");',
                'const res = pm.response.json();\n'
                'if (res && res.id) {\n'
                '    pm.environment.set("funcionarioB_Id", res.id); pm.collectionVariables.set("funcionarioB_Id", res.id);\n'
                '    console.log("Profissional B definido:", res.id);\n'
                '}'
            )
        ),
        create_request(
            name="5. Obter Disponibilidade Profissional A",
            method="GET",
            url_path="/api/practitioners/{{funcionarioA_Id}}/availability",
            test_script=std_test(200,
                'pm.expect(data.practitionerId).to.eql(pm.collectionVariables.get("funcionarioA_Id"));\n'
                'pm.environment.set("availabilityVersionA", data.version || 0); pm.collectionVariables.set("availabilityVersionA", data.version || 0);'
            )
        ),
        create_request(
            name="6. Configurar Horário Semanal do Profissional A (Seg-Sex, 09h-19h)",
            method="PUT",
            url_path="/api/practitioners/{{funcionarioA_Id}}/availability",
            body={
                "enforced": True,
                "windows": [
                    {"dayOfWeek": 1, "startMinute": 540, "endMinute": 1140},
                    {"dayOfWeek": 2, "startMinute": 540, "endMinute": 1140},
                    {"dayOfWeek": 3, "startMinute": 540, "endMinute": 1140},
                    {"dayOfWeek": 4, "startMinute": 540, "endMinute": 1140},
                    {"dayOfWeek": 5, "startMinute": 540, "endMinute": 1140}
                ],
                "closedDates": [],
                "version": "{{availabilityVersionA}}"
            },
            csrf=True,
            test_script=std_test(200)
        ),
        create_request(
            name="7. Obter Disponibilidade Profissional B",
            method="GET",
            url_path="/api/practitioners/{{funcionarioB_Id}}/availability",
            test_script=std_test(200,
                'pm.environment.set("availabilityVersionB", data.version || 0); pm.collectionVariables.set("availabilityVersionB", data.version || 0);'
            )
        ),
        create_request(
            name="8. Configurar Horário Semanal do Profissional B (Seg-Sex, 09h-19h)",
            method="PUT",
            url_path="/api/practitioners/{{funcionarioB_Id}}/availability",
            body={
                "enforced": True,
                "windows": [
                    {"dayOfWeek": 1, "startMinute": 540, "endMinute": 1140},
                    {"dayOfWeek": 2, "startMinute": 540, "endMinute": 1140},
                    {"dayOfWeek": 3, "startMinute": 540, "endMinute": 1140},
                    {"dayOfWeek": 4, "startMinute": 540, "endMinute": 1140},
                    {"dayOfWeek": 5, "startMinute": 540, "endMinute": 1140}
                ],
                "closedDates": [],
                "version": "{{availabilityVersionB}}"
            },
            csrf=True,
            test_script=std_test(200)
        )
    ]
    folders.append({"name": "04. Profissionais & Horários", "item": practitioners_items})

    # ----------------------------------------------------
    # 05. Serviços & Preçário
    # ----------------------------------------------------
    services_items = [
        create_request(
            name="1. Listar Serviços",
            method="GET",
            url_path="/api/services",
            test_script=std_test(200, 'pm.expect(data).to.be.an("array");')
        ),
        create_request(
            name="2. Criar Serviço de Consulta Geral (60 min / 50€)",
            method="POST",
            url_path="/api/services",
            body={
                "name": "Consulta de Medicina Geral Teste",
                "durationMinutes": 60,
                "price": 50.00
            },
            csrf=True,
            test_script=std_test([200, 201],
                'pm.expect(data.id).to.be.a("string");',
                'const res = pm.response.json();\n'
                'if (res && res.id) {\n'
                '    pm.environment.set("servicoId", res.id); pm.collectionVariables.set("servicoId", res.id);\n'
                '    console.log("Serviço criado:", res.id);\n'
                '}'
            )
        ),
        create_request(
            name="3. Atualizar Duração/Preço do Serviço",
            method="PUT",
            url_path="/api/services/{{servicoId}}",
            body={
                "name": "Consulta Especializada Teste",
                "durationMinutes": 60,
                "price": 60.00,
                "active": True,
                "version": 1
            },
            csrf=True,
            test_script=std_test([200, 409])
        )
    ]
    folders.append({"name": "05. Serviços & Preçário", "item": services_items})

    # ----------------------------------------------------
    # 06. Pacientes & Ficha Clínica
    # ----------------------------------------------------
    patients_items = [
        create_request(
            name="1. Listar Pacientes Paginados",
            method="GET",
            url_path="/api/patients/page",
            query_params={"page": 1, "pageSize": 10},
            test_script=std_test(200, 'pm.expect(data.items).to.be.an("array");')
        ),
        create_request(
            name="2. Criar Paciente Completo",
            method="POST",
            url_path="/api/patients",
            body={
                "name": "Manuel António Ferreira",
                "email": "manuel.ferreira.teste@email.pt",
                "phone": "912345678",
                "taxNumber": "{{pacienteNif}}"
            },
            pre_script=(
                'const randomNif = "2" + Math.floor(10000000 + Math.random() * 90000000);\n'
                'pm.environment.set("pacienteNif", randomNif); pm.collectionVariables.set("pacienteNif", randomNif);\n'
            ),
            csrf=True,
            test_script=std_test([200, 201],
                'pm.expect(data.id).to.be.a("string");',
                'const res = pm.response.json();\n'
                'if (res && res.id) {\n'
                '    pm.environment.set("pacienteId", res.id); pm.collectionVariables.set("pacienteId", res.id);\n'
                '    console.log("Paciente criado ID:", res.id);\n'
                '}'
            )
        ),
        create_request(
            name="2.1 Criar Segundo Paciente (Para Concorrência)",
            method="POST",
            url_path="/api/patients",
            body={
                "name": "Maria Helena Silva",
                "email": "maria.helena.teste@email.pt",
                "phone": "923456789",
                "taxNumber": "{{pacienteNif2}}"
            },
            pre_script=(
                'const randomNif = "2" + Math.floor(10000000 + Math.random() * 90000000);\n'
                'pm.environment.set("pacienteNif2", randomNif); pm.collectionVariables.set("pacienteNif2", randomNif);\n'
            ),
            csrf=True,
            test_script=std_test([200, 201],
                'pm.expect(data.id).to.be.a("string");',
                'const res = pm.response.json();\n'
                'if (res && res.id) {\n'
                '    pm.environment.set("paciente2_Id", res.id); pm.collectionVariables.set("paciente2_Id", res.id);\n'
                '    console.log("Segundo Paciente criado ID:", res.id);\n'
                '}'
            )
        ),
        create_request(
            name="3. Obter Ficha do Paciente",
            method="GET",
            url_path="/api/patients/{{pacienteId}}",
            test_script=std_test(200, 'pm.expect(data.name).to.eql("Manuel António Ferreira");')
        ),
        create_request(
            name="4. Atualizar Dados do Paciente",
            method="PUT",
            url_path="/api/patients/{{pacienteId}}",
            body={
                "name": "Manuel António Ferreira Atualizado",
                "email": "manuel.atualizado@email.pt",
                "phone": "919999888",
                "taxNumber": "{{pacienteNif}}",
                "notes": "Paciente com histórico de hipertensão."
            },
            csrf=True,
            test_script=std_test([200, 409])
        ),
        create_request(
            name="5. Adicionar Registo Clínico",
            method="POST",
            url_path="/api/patients/{{pacienteId}}/clinical-records",
            body={
                "practitionerId": "{{funcionarioA_Id}}",
                "type": "Consultation",
                "title": "Primeira Consulta de Avaliação",
                "notes": "Primeira consulta de avaliação física. Tensão arterial controlada 120/80.",
                "diagnosis": "Sem patologias ativas detetadas"
            },
            csrf=True,
            test_script=std_test(201, 'pm.expect(data.id).to.be.a("string");')
        ),
        create_request(
            name="6. Consultar Histórico Clínico do Paciente",
            method="GET",
            url_path="/api/patients/{{pacienteId}}/clinical-records",
            test_script=std_test(200, 'pm.expect(data).to.be.an("array");')
        ),
        create_request(
            name="7. Consultar Consultas Anteriores do Paciente",
            method="GET",
            url_path="/api/patients/{{pacienteId}}/appointments",
            test_script=std_test(200)
        ),
        create_request(
            name="8. Exportar Dados do Paciente (RGPD)",
            method="GET",
            url_path="/api/patients/{{pacienteId}}/export",
            test_script=std_test([200, 404])
        )
    ]
    folders.append({"name": "06. Pacientes & Ficha Clínica", "item": patients_items})

    # ----------------------------------------------------
    # 07. Agenda & Ciclo de Vida da Marcação
    # ----------------------------------------------------
    agenda_items = [
        create_request(
            name="1. Opções Rápidas de Pacientes",
            method="GET",
            url_path="/api/appointments/patient-options",
            query_params={"query": "Manuel"},
            test_script=std_test(200, 'pm.expect(data).to.be.an("array");')
        ),
        create_request(
            name="2. Pesquisar Slots Livres",
            method="GET",
            url_path="/api/availability/slots",
            query_params={"practitionerId": "{{funcionarioA_Id}}", "serviceId": "{{servicoId}}", "from": "{{dataAmanhaData}}T08:00:00Z", "to": "{{dataAmanhaData}}T20:00:00Z"},
            pre_script=(
                'const d = new Date();\n'
                'd.setDate(d.getDate() + 1);\n'
                'const isoDate = d.toISOString().split("T")[0];\n'
                'pm.environment.set("dataAmanhaData", isoDate); pm.collectionVariables.set("dataAmanhaData", isoDate);\n'
            ),
            test_script=std_test(200, 'pm.expect(data.items).to.be.an("array");')
        ),
        create_request(
            name="3. Criar Marcação Principal (Ciclo Completo)",
            method="POST",
            url_path="/api/appointments",
            body={
                "patientId": "{{pacienteId}}",
                "practitionerId": "{{funcionarioA_Id}}",
                "serviceId": "{{servicoId}}",
                "startsAt": "{{horaMarcacaoCiclo}}",
                "durationMinutes": 60,
                "expectedPrice": 50.00,
                "administrativeNotes": "Marcação criada via Suite de Testes Automatizada Postman."
            },
            pre_script=(
                'const d = new Date();\n'
                'd.setDate(d.getDate() + 2 + Math.floor(Math.random() * 20));\n'
                'while (d.getDay() === 0 || d.getDay() === 6) d.setDate(d.getDate() + 1);\n'
                'd.setHours(9 + Math.floor(Math.random() * 8), (Math.floor(Math.random() * 4)) * 15, 0, 0);\n'
                'const cleanIso = d.toISOString().replace(/\\.\\d{3}Z$/, "Z");\n'
                'pm.environment.set("horaMarcacaoCiclo", cleanIso); pm.collectionVariables.set("horaMarcacaoCiclo", cleanIso);\n'
                'pm.environment.set("chaveMarcacaoCiclo", "MARC-CICLO-" + Date.now()); pm.collectionVariables.set("chaveMarcacaoCiclo", "MARC-CICLO-" + Date.now());\n'
            ),
            idempotency="{{chaveMarcacaoCiclo}}",
            csrf=True,
            test_script=std_test([200, 201],
                'pm.expect(data.id).to.be.a("string");',
                'const res = pm.response.json();\n'
                'if (res && res.id) {\n'
                '    pm.environment.set("marcacaoId", res.id); pm.collectionVariables.set("marcacaoId", res.id);\n'
                '    pm.environment.set("marcacaoVersion", res.version || 1); pm.collectionVariables.set("marcacaoVersion", res.version || 1);\n'
                '    console.log("Marcação criada ID:", res.id, "Versão:", res.version);\n'
                '}'
            )
        ),
        create_request(
            name="4. Obter Detalhe da Marcação Criada",
            method="GET",
            url_path="/api/appointments/{{marcacaoId}}",
            test_script=std_test(200, 'pm.expect(data.appointment.id).to.eql(pm.collectionVariables.get("marcacaoId"));')
        ),
        create_request(
            name="5. Confirmar Marcação (Transição)",
            method="POST",
            url_path="/api/appointments/{{marcacaoId}}/confirm",
            csrf=True,
            if_match='"{{marcacaoVersion}}"',
            test_script=std_test(200,
                'pm.expect(data.status).to.eql("Confirmed");',
                'const res = pm.response.json();\n'
                'if (res && res.version) {\n'
                '    pm.environment.set("marcacaoVersion", res.version); pm.collectionVariables.set("marcacaoVersion", res.version);\n'
                '    console.log("Marcação confirmada. Nova versão:", res.version);\n'
                '}'
            )
        ),
        create_request(
            name="6. Receber cliente (também permitido a colega do gabinete)",
            method="POST",
            url_path="/api/appointments/{{marcacaoId}}/arrival",
            csrf=True,
            if_match='"{{marcacaoVersion}}"',
            test_script=std_test(200,
                'pm.expect(data.attendance).to.eql("Arrived");',
                'const res = pm.response.json();\n'
                'if (res && res.version) {\n'
                '    pm.environment.set("marcacaoVersion", res.version); pm.collectionVariables.set("marcacaoVersion", res.version);\n'
                '    console.log("Presença registada. Nova versão:", res.version);\n'
                '}'
            )
        ),
        create_request(
            name="7. Reagendar Marcação para +1 hora",
            method="POST",
            url_path="/api/appointments/{{marcacaoId}}/reschedule",
            body={
                "startsAt": "{{horaReagendada}}",
                "durationMinutes": 60
            },
            pre_script=(
                'const d = new Date();\n'
                'd.setDate(d.getDate() + 3);\n'
                'while (d.getDay() === 0 || d.getDay() === 6) d.setDate(d.getDate() + 1);\n'
                'd.setHours(11, 0, 0, 0);\n'
                'const cleanIso = d.toISOString().replace(/\\.\\d{3}Z$/, "Z");\n'
                'pm.environment.set("horaReagendada", cleanIso); pm.collectionVariables.set("horaReagendada", cleanIso);\n'
            ),
            csrf=True,
            if_match='"{{marcacaoVersion}}"',
            test_script=std_test(200,
                'const d1 = new Date(data.startsAt);\n'
                'const d2 = new Date(pm.collectionVariables.get("horaReagendada"));\n'
                'pm.expect(d1.getTime()).to.eql(d2.getTime());',
                'const res = pm.response.json();\n'
                'if (res && res.version) {\n'
                '    pm.environment.set("marcacaoVersion", res.version); pm.collectionVariables.set("marcacaoVersion", res.version);\n'
                '    console.log("Marcação reagendada. Nova versão:", res.version);\n'
                '}'
            )
        ),
        create_request(
            name="8. Cancelar Marcação (Transição para Cancelled)",
            method="POST",
            url_path="/api/appointments/{{marcacaoId}}/cancel",
            csrf=True,
            if_match='"{{marcacaoVersion}}"',
            test_script=std_test(200, 'pm.expect(data.status).to.eql("Cancelled");')
        ),
        create_request(
            name="9. Consultar Intervalo de Agenda",
            method="GET",
            url_path="/api/appointments",
            query_params={"from": "{{intervaloInicio}}", "to": "{{intervaloFim}}"},
            pre_script=(
                'const now = new Date();\n'
                'const start = new Date(now.getTime() - 86400000);\n'
                'const end = new Date(now.getTime() + 86400000 * 30);\n'
                'pm.environment.set("intervaloInicio", start.toISOString()); pm.collectionVariables.set("intervaloInicio", start.toISOString());\n'
                'pm.environment.set("intervaloFim", end.toISOString()); pm.collectionVariables.set("intervaloFim", end.toISOString());\n'
            ),
            test_script=std_test(200, 'pm.expect(data).to.be.an("array");')
        ),
        create_request(
            name="10. Vista da Agenda da Equipa (/api/agenda/team)",
            method="GET",
            url_path="/api/agenda/team",
            query_params={"from": "{{agendaTeamFrom}}", "to": "{{agendaTeamTo}}"},
            pre_script=(
                'const now = new Date();\n'
                'const start = new Date(now.getTime() - 86400000);\n'
                'const end = new Date(now.getTime() + 86400000 * 5);\n'
                'pm.environment.set("agendaTeamFrom", start.toISOString()); pm.collectionVariables.set("agendaTeamFrom", start.toISOString());\n'
                'pm.environment.set("agendaTeamTo", end.toISOString()); pm.collectionVariables.set("agendaTeamTo", end.toISOString());\n'
            ),
            test_script=std_test(200,
                'pm.expect(data.resources).to.be.an("array");\n'
                'pm.expect(data.appointments).to.be.an("array");'
            )
        )
    ]
    folders.append({"name": "07. Agenda & Ciclo de Vida da Marcação", "item": agenda_items})

    # ----------------------------------------------------
    # 08. Marcação Online & Portal Público (QR Code)
    # ----------------------------------------------------
    online_items = [
        create_request(
            name="1. Ler Configurações de Marcação Online (Admin)",
            method="GET",
            url_path="/api/online-booking/settings",
            test_script=std_test([200, 204], extra_code=(
                'let v = 0;\n'
                'try {\n'
                '    const data = pm.response.json();\n'
                '    if (data && data.version !== undefined) v = data.version;\n'
                '} catch(e) {}\n'
                'pm.environment.set("onlineBookingVersion", v); pm.collectionVariables.set("onlineBookingVersion", v);\n'
                'console.log("Versão atual das configurações de marcação online:", v);\n'
            ))
        ),
        create_request(
            name="2. Configurar e Ativar Página Pública (/marcar/{{publicSlug}})",
            method="PUT",
            url_path="/api/online-booking/settings",
            pre_script=(
                'const rand = Math.floor(1000 + Math.random() * 9000);\n'
                'const s = "clinica-demo-" + rand;\n'
                'pm.environment.set("publicSlug", s); pm.collectionVariables.set("publicSlug", s);\n'
                'console.log("Slug dinâmico gerado:", s);\n'
            ),
            body=(
                '{\n'
                '  "enabled": true,\n'
                '  "slug": "{{publicSlug}}",\n'
                '  "minNoticeHours": 2,\n'
                '  "maxDaysAhead": 60,\n'
                '  "serviceIds": ["{{servicoId}}"],\n'
                '  "intro": "Bem-vindo ao agendamento online da Clínica Demo.",\n'
                '  "version": {{onlineBookingVersion}}\n'
                '}'
            ),
            csrf=True,
            test_script=std_test(200,
                'pm.expect(data.slug).to.eql(pm.collectionVariables.get("publicSlug"));\n'
                'pm.expect(data.enabled).to.eql(true);'
            )
        ),
        create_request(
            name="3. Portal Público: Carregar Página Anónima (/api/public/booking/{{publicSlug}})",
            method="GET",
            url_path="/api/public/booking/{{publicSlug}}",
            test_script=std_test(200,
                'pm.expect(data.services).to.be.an("array");\n'
                'pm.expect(data.clinicName).to.be.a("string");'
            )
        ),
        create_request(
            name="4. Portal Público: Consultar Slots Anónimos",
            method="GET",
            url_path="/api/public/booking/{{publicSlug}}/slots",
            query_params={"serviceId": "{{servicoId}}", "date": "{{dataPublica}}"},
            pre_script=(
                'const d = new Date();\n'
                'd.setDate(d.getDate() + 3);\n'
                'while (d.getDay() === 0 || d.getDay() === 6) d.setDate(d.getDate() + 1);\n'
                'pm.environment.set("dataPublica", d.toISOString().split("T")[0]); pm.collectionVariables.set("dataPublica", d.toISOString().split("T")[0]);\n'
            ),
            test_script=std_test(200,
                'pm.expect(data).to.be.an("array");\n'
                'if (Array.isArray(data) && data.length > 0) {\n'
                '    pm.environment.set("horaPublica", data[0].startsAt); pm.collectionVariables.set("horaPublica", data[0].startsAt);\n'
                '    const idemp = data.length > 1 ? data[data.length - 1].startsAt : data[0].startsAt;\n'
                '    pm.environment.set("horaIdempotente", idemp); pm.collectionVariables.set("horaIdempotente", idemp);\n'
                '    console.log("Slot público selecionado:", data[0].startsAt, "Slot idempotente:", idemp);\n'
                '}'
            )
        ),
        create_request(
            name="5. Portal Público: Submeter Pedido de Marcação Online",
            method="POST",
            url_path="/api/public/booking/{{publicSlug}}/requests",
            body={
                "serviceId": "{{servicoId}}",
                "startsAt": "{{horaPublica}}",
                "name": "Catarina Santos (Paciente Online)",
                "phone": "{{onlinePhone}}",
                "email": "{{onlineEmail}}",
                "consent": True
            },
            pre_script=(
                'const rand = Math.floor(1000000 + Math.random() * 9000000);\n'
                'const phone = "96" + rand.toString().substring(0, 7);\n'
                'pm.environment.set("onlinePhone", phone); pm.collectionVariables.set("onlinePhone", phone);\n'
                'const email = "catarina." + rand + "@teste.pt";\n'
                'pm.environment.set("onlineEmail", email); pm.collectionVariables.set("onlineEmail", email);\n'
                'pm.environment.set("idempotencyKeyOnline", "ONLINE-" + Date.now()); pm.collectionVariables.set("idempotencyKeyOnline", "ONLINE-" + Date.now());\n'
            ),
            idempotency="{{idempotencyKeyOnline}}",
            csrf=True,
            test_script=std_test([201, 429],
                extra_code=(
                    'if (pm.response.code === 201) {\n'
                    '    const res = pm.response.json();\n'
                    '    pm.expect(res.reference).to.be.a("string");\n'
                    '    console.log("Pedido online submetido com referência:", res.reference);\n'
                    '}'
                )
            )
        ),
        create_request(
            name="6. Receção: Listar Pedidos de Marcação Pendentes",
            method="GET",
            url_path="/api/online-booking/requests",
            test_script=std_test(200,
                'pm.expect(data).to.be.an("array");',
                extra_code=(
                    'const res = pm.response.json();\n'
                    'if (Array.isArray(res) && res.length > 0) {\n'
                    '    const item = res[0];\n'
                    '    pm.environment.set("publicRequestId", item.id); pm.collectionVariables.set("publicRequestId", item.id);\n'
                    '    pm.environment.set("publicRequestVersion", item.version); pm.collectionVariables.set("publicRequestVersion", item.version);\n'
                    '    console.log("Pedido pendente selecionado ID:", item.id, "Versão:", item.version);\n'
                    '}'
                )
            )
        ),
        create_request(
            name="7. Receção: Aprovar Pedido de Marcação Online",
            method="POST",
            url_path="/api/online-booking/requests/{{publicRequestId}}/approve",
            csrf=True,
            if_match='"{{publicRequestVersion}}"',
            test_script=std_test([200, 404],
                extra_code=(
                    'if (pm.response.code === 200) {\n'
                    '    const data = pm.response.json();\n'
                    '    pm.expect(data.pendingApproval).to.eql(false);\n'
                    '}'
                )
            )
        )
    ]
    folders.append({"name": "08. Marcação Online & Portal Público", "item": online_items})

    # ----------------------------------------------------
    # 09. Caixa & Reconciliação
    # ----------------------------------------------------
    cash_items = [
        create_request(
            name="1. Resumo do Caixa do Dia",
            method="GET",
            url_path="/api/cash-register/summary",
            test_script=std_test(200, 'pm.expect(data.movements).to.be.an("array");')
        ),
        create_request(
            name="2. Reconciliação com Faturação XD",
            method="GET",
            url_path="/api/cash-register/reconciliation",
            test_script=std_test(200)
        ),
        create_request(
            name="3. Registar Entrada de Caixa (Income)",
            method="POST",
            url_path="/api/cash-register/movements",
            body={
                "type": "Income",
                "method": "Cash",
                "amount": 50.00,
                "description": "Recebimento de Consulta Teste",
                "patientId": "{{pacienteId}}"
            },
            csrf=True,
            test_script=std_test(201, 'pm.expect(data.amount).to.eql(50.00);')
        ),
        create_request(
            name="4. Registar Saída de Caixa (Expense)",
            method="POST",
            url_path="/api/cash-register/movements",
            body={
                "type": "Expense",
                "method": "Cash",
                "amount": 15.00,
                "description": "Compra de Material de Higiene"
            },
            csrf=True,
            test_script=std_test(201, 'pm.expect(data.amount).to.eql(15.00);')
        )
    ]
    folders.append({"name": "09. Caixa & Reconciliação", "item": cash_items})

    # ----------------------------------------------------
    # 10. Relatórios
    # ----------------------------------------------------
    reports_items = [
        create_request(
            name="1. Relatório de Atividade e Faturação",
            method="GET",
            url_path="/api/reports/activity",
            query_params={"from": "{{reportFrom}}", "to": "{{reportTo}}"},
            pre_script=(
                'const now = new Date();\n'
                'const from = new Date(now.getTime() - 24 * 3600 * 1000).toISOString();\n'
                'const to = new Date(now.getTime() + 24 * 3600 * 1000).toISOString();\n'
                'pm.environment.set("reportFrom", from); pm.collectionVariables.set("reportFrom", from);\n'
                'pm.environment.set("reportTo", to); pm.collectionVariables.set("reportTo", to);\n'
                'pm.environment.set("dataHoje", now.toISOString().split("T")[0]); pm.collectionVariables.set("dataHoje", now.toISOString().split("T")[0]);'
            ),
            test_script=std_test(200)
        ),
        create_request(
            name="2. Executar Fecho Cego de Caixa",
            method="POST",
            url_path="/api/reports/blind-close",
            body={
                "date": "{{dataHoje}}",
                "countedCash": 50.00,
                "countedCard": 0.00,
                "countedMbWay": 0.00,
                "notes": "Fecho de caixa realizado por teste automatizado."
            },
            csrf=True,
            test_script=std_test(200)
        )
    ]
    folders.append({"name": "10. Relatórios", "item": reports_items})

    # ----------------------------------------------------
    # 11. Comunicações & Mensagens
    # ----------------------------------------------------
    comms_items = [
        create_request(
            name="1. Resumo e KPIs de Comunicações",
            method="GET",
            url_path="/api/communications/summary",
            test_script=std_test(200, 'pm.expect(data.totalPatients).to.be.a("number");')
        ),
        create_request(
            name="2. Listar Modelos de Mensagem",
            method="GET",
            url_path="/api/communications/templates",
            test_script=std_test(200, 'pm.expect(data).to.be.an("array");')
        ),
        create_request(
            name="3. Criar Modelo de Notificação SMS",
            method="POST",
            url_path="/api/communications/templates",
            body={
                "name": "Lembrete 24h SMS Teste",
                "channel": "sms",
                "subject": None,
                "body": "Olá {{nome_paciente}}, lembramos a sua consulta amanhã às {{hora_consulta}} no {{nome_gabinete}}.",
                "active": True
            },
            csrf=True,
            test_script=std_test([200, 201],
                'pm.expect(data.id).to.be.a("string");',
                'const res = pm.response.json();\n'
                'if (res && res.id) {\n'
                '    pm.environment.set("templateId", res.id); pm.collectionVariables.set("templateId", res.id);\n'
                '    const v = res.version !== undefined ? res.version : 1;\n'
                '    pm.environment.set("templateVersion", v); pm.collectionVariables.set("templateVersion", v);\n'
                '}'
            )
        ),
        create_request(
            name="4. Atualizar Modelo de Notificação",
            method="PUT",
            url_path="/api/communications/templates/{{templateId}}",
            pre_script=(
                'if (pm.collectionVariables.get("templateVersion") === undefined && pm.environment.get("templateVersion") === undefined) {\n'
                '    pm.environment.set("templateVersion", 1); pm.collectionVariables.set("templateVersion", 1);\n'
                '}\n'
            ),
            body=(
                '{\n'
                '  "name": "Lembrete 24h SMS Teste Atualizado",\n'
                '  "channel": "sms",\n'
                '  "subject": null,\n'
                '  "body": "Estimado(a) {{nome_paciente}}, confirme a sua consulta amanhã às {{hora_consulta}}.",\n'
                '  "active": true,\n'
                '  "version": {{templateVersion}}\n'
                '}'
            ),
            csrf=True,
            test_script=std_test(200)
        ),
        create_request(
            name="5. Histórico de Logs de Envio",
            method="GET",
            url_path="/api/communications/logs",
            test_script=std_test(200, 'pm.expect(data).to.be.an("array");')
        ),
        create_request(
            name="6. Ler Definições de Notificações Automáticas",
            method="GET",
            url_path="/api/communications/settings",
            test_script=std_test(200, extra_code=(
                'const res = pm.response.json();\n'
                'if (res && res.version !== undefined) {\n'
                '    pm.environment.set("commSettingsVersion", res.version); pm.collectionVariables.set("commSettingsVersion", res.version);\n'
                '    console.log("Definições de comunicação versão capturada:", res.version);\n'
                '}'
            ))
        ),
        create_request(
            name="7. Configurar Definições de Notificações Automáticas",
            method="PUT",
            url_path="/api/communications/settings",
            pre_script=(
                'if (pm.collectionVariables.get("commSettingsVersion") === undefined && pm.environment.get("commSettingsVersion") === undefined) {\n'
                '    pm.environment.set("commSettingsVersion", 0); pm.collectionVariables.set("commSettingsVersion", 0);\n'
                '}\n'
            ),
            body=(
                '{\n'
                '  "smsEnabled": false,\n'
                '  "emailEnabled": false,\n'
                '  "smsSender": "CLINICA",\n'
                '  "reminderHoursBefore": 24,\n'
                '  "confirmationTemplateId": null,\n'
                '  "reminderTemplateId": null,\n'
                '  "rescheduleTemplateId": null,\n'
                '  "cancellationTemplateId": null,\n'
                '  "quietHoursStart": null,\n'
                '  "quietHoursEnd": null,\n'
                '  "version": {{commSettingsVersion}}\n'
                '}'
            ),
            csrf=True,
            test_script=std_test(200, extra_code=(
                'const res = pm.response.json();\n'
                'if (res && res.version !== undefined) {\n'
                '    pm.environment.set("commSettingsVersion", res.version); pm.collectionVariables.set("commSettingsVersion", res.version);\n'
                '}'
            ))
        )
    ]
    folders.append({"name": "11. Comunicações & Mensagens", "item": comms_items})

    # ----------------------------------------------------
    # 12. Tipos de Catálogo
    # ----------------------------------------------------
    catalog_items = [
        create_request(
            name="1. Listar Tipos de Catálogo",
            method="GET",
            url_path="/api/catalog-types",
            test_script=std_test(200, 'pm.expect(data).to.be.an("array");')
        ),
        create_request(
            name="2. Criar Novo Tipo de Especialidade",
            method="POST",
            url_path="/api/catalog-types",
            pre_script=(
                'const rand = Date.now();\n'
                'const name = "Especialidade " + rand;\n'
                'pm.environment.set("catalogTypeName", name); pm.collectionVariables.set("catalogTypeName", name);\n'
            ),
            body={"kind": "Practitioner", "name": "{{catalogTypeName}}"},
            csrf=True,
            test_script=std_test([200, 201],
                'pm.expect(data.id).to.be.a("string");',
                'const res = pm.response.json();\n'
                'if (res && res.id) {\n'
                '    pm.environment.set("catalogTypeId", res.id); pm.collectionVariables.set("catalogTypeId", res.id);\n'
                '    const ver = res.version !== undefined ? res.version : 1;\n'
                '    pm.environment.set("catalogTypeVersion", ver); pm.collectionVariables.set("catalogTypeVersion", ver);\n'
                '}'
            )
        ),
        create_request(
            name="3. Atualizar Tipo de Catálogo",
            method="PUT",
            url_path="/api/catalog-types/{{catalogTypeId}}",
            pre_script=(
                'const base = pm.collectionVariables.get("catalogTypeName") || pm.environment.get("catalogTypeName") || ("Especialidade " + Date.now());\n'
                'const updated = base + " Renovada";\n'
                'pm.environment.set("catalogTypeUpdatedName", updated); pm.collectionVariables.set("catalogTypeUpdatedName", updated);\n'
                'if (pm.collectionVariables.get("catalogTypeVersion") === undefined && pm.environment.get("catalogTypeVersion") === undefined) {\n'
                '    pm.environment.set("catalogTypeVersion", 1); pm.collectionVariables.set("catalogTypeVersion", 1);\n'
                '}\n'
            ),
            body=(
                '{\n'
                '  "name": "{{catalogTypeUpdatedName}}",\n'
                '  "version": {{catalogTypeVersion}}\n'
                '}'
            ),
            csrf=True,
            test_script=std_test(200)
        )
    ]
    folders.append({"name": "12. Tipos de Catálogo", "item": catalog_items})

    # ----------------------------------------------------
    # 13. Integração XD Software
    # ----------------------------------------------------
    xd_items = [
        create_request(
            name="1. Verificar Capacidades da Integração XD",
            method="GET",
            url_path="/api/integrations/xd/capabilities",
            test_script=std_test(200, 'pm.expect(data).to.have.property("configured");')
        ),
        create_request(
            name="2. Pesquisar Clientes no XD",
            method="GET",
            url_path="/api/integrations/xd/customers",
            query_params={"query": "Manuel"},
            test_script=std_test([200, 503])
        ),
        create_request(
            name="3. Pesquisar Funcionários no XD",
            method="GET",
            url_path="/api/integrations/xd/employees",
            test_script=std_test([200, 503])
        )
    ]
    folders.append({"name": "13. Integração XD Software", "item": xd_items})

    # ----------------------------------------------------
    # 14. BATERIA CRÍTICA: Stress Lógico & Regras de Negócio
    # ----------------------------------------------------
    stress_items = [
        # Cenário 1: Concorrência de Agenda por Profissional
        create_request(
            name="1.1 [Concorrência] Criar Marcação para Funcionário A (15:00)",
            method="POST",
            url_path="/api/appointments",
            body={
                "patientId": "{{pacienteId}}",
                "practitionerId": "{{funcionarioA_Id}}",
                "serviceId": "{{servicoId}}",
                "startsAt": "{{horaConcorrencia}}",
                "durationMinutes": 60
            },
            pre_script=(
                'const d = new Date();\n'
                'd.setDate(d.getDate() + 5);\n'
                'while (d.getDay() === 0 || d.getDay() === 6) d.setDate(d.getDate() + 1);\n'
                'd.setHours(15, 0, 0, 0);\n'
                'const cleanIso = d.toISOString().replace(/\\.\\d{3}Z$/, "Z");\n'
                'pm.environment.set("horaConcorrencia", cleanIso); pm.collectionVariables.set("horaConcorrencia", cleanIso);\n'
                'pm.environment.set("idempConcA", "CONC-A-" + Date.now()); pm.collectionVariables.set("idempConcA", "CONC-A-" + Date.now());\n'
            ),
            idempotency="{{idempConcA}}",
            csrf=True,
            test_script=std_test(201, 
                'pm.expect(data.id).to.be.a("string");\n'
                'pm.test("Funcionário A agendado com sucesso no slot das 15:00", function () {\n'
                '    pm.expect(pm.response.code).to.eql(201);\n'
                '});'
            )
        ),
        create_request(
            name="1.2 [Concorrência] Criar Marcação para Funcionário B no MESMO INSTANTE (15:00) -> 201 Created",
            method="POST",
            url_path="/api/appointments",
            body={
                "patientId": "{{paciente2_Id}}",
                "practitionerId": "{{funcionarioB_Id}}",
                "serviceId": "{{servicoId}}",
                "startsAt": "{{horaConcorrencia}}",
                "durationMinutes": 60
            },
            pre_script=(
                'pm.environment.set("idempConcB", "CONC-B-" + Date.now()); pm.collectionVariables.set("idempConcB", "CONC-B-" + Date.now());\n'
            ),
            idempotency="{{idempConcB}}",
            csrf=True,
            test_script=std_test(201,
                'pm.expect(data.id).to.be.a("string");\n'
                'pm.test("SEM BLOQUEIO GLOBAL: Funcionário B atende em simultâneo com Funcionário A", function () {\n'
                '    pm.expect(pm.response.code).to.eql(201);\n'
                '});'
            )
        ),
        create_request(
            name="1.3 [Concorrência] Tentar Double Booking no Funcionário A (15:00) -> 409 Conflict",
            method="POST",
            url_path="/api/appointments",
            body={
                "patientId": "{{pacienteId}}",
                "practitionerId": "{{funcionarioA_Id}}",
                "serviceId": "{{servicoId}}",
                "startsAt": "{{horaConcorrencia}}",
                "durationMinutes": 60
            },
            pre_script=(
                'pm.environment.set("idempConcADup", "CONC-DUP-" + Date.now()); pm.collectionVariables.set("idempConcADup", "CONC-DUP-" + Date.now());\n'
            ),
            idempotency="{{idempConcADup}}",
            csrf=True,
            test_script=(
                'pm.test("Status code é 409 Conflict ou 400 Bad Request (Prevenção de Colisão)", function () {\n'
                '    pm.expect([400, 409]).to.include(pm.response.code);\n'
                '});\n'
                'pm.test("Bloqueou marcação sobreposta no mesmo profissional", function () {\n'
                '    pm.expect(pm.response.code).to.be.oneOf([400, 409]);\n'
                '});'
            )
        ),

        # Cenário 2: Horizonte de Marcações (+7, +14, +21 dias)
        create_request(
            name="2.1 [Horizonte] Criar Marcação a +7 Dias (Próxima Semana)",
            method="POST",
            url_path="/api/appointments",
            body={
                "patientId": "{{pacienteId}}",
                "practitionerId": "{{funcionarioA_Id}}",
                "serviceId": "{{servicoId}}",
                "startsAt": "{{hora7Dias}}",
                "durationMinutes": 60
            },
            pre_script=(
                'const d = new Date();\n'
                'd.setDate(d.getDate() + 7);\n'
                'while (d.getDay() === 0 || d.getDay() === 6) d.setDate(d.getDate() + 1);\n'
                'd.setHours(10, 0, 0, 0);\n'
                'const cleanIso = d.toISOString().replace(/\\.\\d{3}Z$/, "Z");\n'
                'pm.environment.set("hora7Dias", cleanIso); pm.collectionVariables.set("hora7Dias", cleanIso);\n'
                'pm.environment.set("idemp7Dias", "HORIZ-7-" + Date.now()); pm.collectionVariables.set("idemp7Dias", "HORIZ-7-" + Date.now());\n'
            ),
            idempotency="{{idemp7Dias}}",
            csrf=True,
            test_script=std_test(201, 'pm.test("Agendamento a +7 dias aceite sem restrições", function () { pm.expect(pm.response.code).to.eql(201); });')
        ),
        create_request(
            name="2.2 [Horizonte] Criar Marcação a +14 Dias (Daqui a 2 Semanas)",
            method="POST",
            url_path="/api/appointments",
            body={
                "patientId": "{{pacienteId}}",
                "practitionerId": "{{funcionarioA_Id}}",
                "serviceId": "{{servicoId}}",
                "startsAt": "{{hora14Dias}}",
                "durationMinutes": 60
            },
            pre_script=(
                'const d = new Date();\n'
                'd.setDate(d.getDate() + 14);\n'
                'while (d.getDay() === 0 || d.getDay() === 6) d.setDate(d.getDate() + 1);\n'
                'd.setHours(10, 0, 0, 0);\n'
                'const cleanIso = d.toISOString().replace(/\\.\\d{3}Z$/, "Z");\n'
                'pm.environment.set("hora14Dias", cleanIso); pm.collectionVariables.set("hora14Dias", cleanIso);\n'
                'pm.environment.set("idemp14Dias", "HORIZ-14-" + Date.now()); pm.collectionVariables.set("idemp14Dias", "HORIZ-14-" + Date.now());\n'
            ),
            idempotency="{{idemp14Dias}}",
            csrf=True,
            test_script=std_test(201, 'pm.test("Agendamento a +14 dias aceite sem restrições", function () { pm.expect(pm.response.code).to.eql(201); });')
        ),
        create_request(
            name="2.3 [Horizonte] Criar Marcação a +21 Dias (Daqui a 3 Semanas)",
            method="POST",
            url_path="/api/appointments",
            body={
                "patientId": "{{pacienteId}}",
                "practitionerId": "{{funcionarioA_Id}}",
                "serviceId": "{{servicoId}}",
                "startsAt": "{{hora21Dias}}",
                "durationMinutes": 60
            },
            pre_script=(
                'const d = new Date();\n'
                'd.setDate(d.getDate() + 21);\n'
                'while (d.getDay() === 0 || d.getDay() === 6) d.setDate(d.getDate() + 1);\n'
                'd.setHours(10, 0, 0, 0);\n'
                'const cleanIso = d.toISOString().replace(/\\.\\d{3}Z$/, "Z");\n'
                'pm.environment.set("hora21Dias", cleanIso); pm.collectionVariables.set("hora21Dias", cleanIso);\n'
                'pm.environment.set("idemp21Dias", "HORIZ-21-" + Date.now()); pm.collectionVariables.set("idemp21Dias", "HORIZ-21-" + Date.now());\n'
            ),
            idempotency="{{idemp21Dias}}",
            csrf=True,
            test_script=std_test(201, 'pm.test("Agendamento a +21 dias aceite sem restrições", function () { pm.expect(pm.response.code).to.eql(201); });')
        ),

        # Cenário 3: Fluxo Público / Idempotência
        create_request(
            name="3.1 [Público] Submissão Online com Idempotência (1ª Execução)",
            method="POST",
            url_path="/api/public/booking/{{publicSlug}}/requests",
            body={
                "serviceId": "{{servicoId}}",
                "startsAt": "{{horaIdempotente}}",
                "name": "Tiago Idempotente",
                "phone": "{{idempPhone}}",
                "email": "{{idempEmail}}",
                "consent": True
            },
            pre_script=(
                'const rand = Math.floor(1000000 + Math.random() * 9000000);\n'
                'const phone = "92" + rand.toString().substring(0, 7);\n'
                'pm.environment.set("idempPhone", phone); pm.collectionVariables.set("idempPhone", phone);\n'
                'const email = "idemp." + rand + "@teste.pt";\n'
                'pm.environment.set("idempEmail", email); pm.collectionVariables.set("idempEmail", email);\n'
                'pm.environment.set("chaveIdempotente", "IDEMP-STRESS-" + Date.now()); pm.collectionVariables.set("chaveIdempotente", "IDEMP-STRESS-" + Date.now());\n'
                'if (!pm.collectionVariables.get("horaIdempotente") && !pm.environment.get("horaIdempotente")) {\n'
                '    const d = new Date();\n'
                '    d.setDate(d.getDate() + 5);\n'
                '    while (d.getDay() === 0 || d.getDay() === 6) d.setDate(d.getDate() + 1);\n'
                '    d.setHours(15, 0, 0, 0);\n'
                '    const cleanIso = d.toISOString().replace(/\\.\\d{3}Z$/, "Z");\n'
                '    pm.environment.set("horaIdempotente", cleanIso); pm.collectionVariables.set("horaIdempotente", cleanIso);\n'
                '}\n'
            ),
            idempotency="{{chaveIdempotente}}",
            csrf=True,
            test_script=(
                'pm.test("Status code é 201 Created ou 429 Too Many Requests", function () {\n'
                '    pm.expect([201, 429]).to.include(pm.response.code);\n'
                '});\n'
                'if (pm.response.code === 201) {\n'
                '    const data = pm.response.json();\n'
                '    pm.expect(data.reference).to.be.a("string");\n'
                '    pm.environment.set("refCriadaIdempotente", data.reference); pm.collectionVariables.set("refCriadaIdempotente", data.reference);\n'
                '}'
            )
        ),
        create_request(
            name="3.2 [Público] Replay Exato com MESMA Chave Idempotente -> 201 Created (Mesma Referência)",
            method="POST",
            url_path="/api/public/booking/{{publicSlug}}/requests",
            body={
                "serviceId": "{{servicoId}}",
                "startsAt": "{{horaIdempotente}}",
                "name": "Tiago Idempotente",
                "phone": "{{idempPhone}}",
                "email": "{{idempEmail}}",
                "consent": True
            },
            idempotency="{{chaveIdempotente}}",
            csrf=True,
            test_script=(
                'pm.test("Status code é 201 Created ou 429 Too Many Requests (Resposta Replayed)", function () {\n'
                '    pm.expect([201, 429]).to.include(pm.response.code);\n'
                '});\n'
                'if (pm.response.code === 201 && pm.collectionVariables.get("refCriadaIdempotente")) {\n'
                '    pm.test("Devolve exatamente a mesma referência sem criar duplicação", function () {\n'
                '        const data = pm.response.json();\n'
                '        pm.expect(data.reference).to.eql(pm.collectionVariables.get("refCriadaIdempotente"));\n'
                '    });\n'
                '}'
            )
        ),

        # Cenário 4: Segurança e Validações Negativas
        create_request(
            name="4.1 [Segurança] Falha de Antiforgery (Sem X-CSRF-TOKEN) -> 400 Bad Request",
            method="POST",
            url_path="/api/appointments",
            body={
                "patientId": "{{pacienteId}}",
                "practitionerId": "{{funcionarioA_Id}}",
                "serviceId": "{{servicoId}}",
                "startsAt": "2030-01-01T10:00:00Z"
            },
            idempotency="CSRF-FAIL-TEST",
            csrf=False,
            test_script=(
                'pm.test("Status code é 400 Bad Request por falha de token CSRF", function () {\n'
                '    pm.expect(pm.response.code).to.eql(400);\n'
                '});'
            )
        ),
        create_request(
            name="4.2 [Validação] Dados Inválidos de Agendamento -> 400 Bad Request",
            method="POST",
            url_path="/api/appointments",
            body={
                "patientId": "{{pacienteId}}",
                "practitionerId": "{{funcionarioA_Id}}",
                "serviceId": "{{servicoId}}",
                "startsAt": "data-invalida-nao-iso",
                "durationMinutes": -10
            },
            idempotency="INVALID-DATA-TEST",
            csrf=True,
            test_script=(
                'pm.test("Status code é 400 Bad Request para dados inválidos", function () {\n'
                '    pm.expect([400, 422]).to.include(pm.response.code);\n'
                '});'
            )
        ),
        create_request(
            name="4.3 [Validação] Consultar Slug Inexistente no Portal Público -> 404 Not Found",
            method="GET",
            url_path="/api/public/booking/slug-que-nunca-existira-99999",
            test_script=(
                'pm.test("Status code é 404 Not Found", function () {\n'
                '    pm.response.to.have.status(404);\n'
                '});'
            )
        ),
        create_request(
            name="4.4 [Negativo] Apagar Colaborador Inexistente -> 404 Not Found",
            method="DELETE",
            url_path="/api/team/members/00000000-0000-0000-0000-000000000000",
            csrf=True,
            test_script=(
                'pm.test("Status code é 404 Not Found", function () {\n'
                '    pm.response.to.have.status(404);\n'
                '});'
            )
        ),
        create_request(
            name="4.5 [Segurança] Acesso Sem Autenticação a Rota Protegida -> 401 Unauthorized",
            method="GET",
            url_path="/api/workspace",
            establishment=True,
            pre_script=(
                'try {\n'
                '    const jar = pm.cookies.jar();\n'
                '    jar.clear(pm.environment.get("baseUrl"), function (err) {});\n'
                '} catch (e) {}\n'
            ),
            test_script=(
                'pm.test("Status code é 401 Unauthorized", function () {\n'
                '    pm.response.to.have.status(401);\n'
                '});'
            )
        )
    ]
    folders.append({"name": "14. Testes de Stress Lógico & Regras de Negócio", "item": stress_items})

    # Assemble collection
    collection = {
        "info": {
            "_postman_id": collection_id,
            "name": "GabineteFlow API Tests",
            "description": "TESTES COM ESCRITA: cria e altera registos. Configure explicitamente URL e credenciais de uma base descartável; não usar na BD de utilização.\n"
                           "Suite profissional e intensiva de testes para todos os endpoints da API GabineteFlow.\n"
                           "Inclui validação de autenticação, agenda concorrente por profissional, horizonte futuro (+7/+14/+21 dias), "
                           "portal público com idempotência, caixa, relatórios e tratamento de falhas de segurança.",
            "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json"
        },
        "variable": [
            {"key": "baseUrl", "value": "", "type": "string"},
            {"key": "username", "value": "", "type": "string"},
            {"key": "password", "value": "", "type": "string"},
            {"key": "csrfToken", "value": "", "type": "string"},
            {"key": "clinicId", "value": "", "type": "string"},
            {"key": "organizationId", "value": "", "type": "string"},
            {"key": "funcionarioA_Id", "value": "", "type": "string"},
            {"key": "funcionarioB_Id", "value": "", "type": "string"},
            {"key": "servicoId", "value": "", "type": "string"},
            {"key": "pacienteId", "value": "", "type": "string"},
            {"key": "paciente2_Id", "value": "", "type": "string"},
            {"key": "marcacaoId", "value": "", "type": "string"},
            {"key": "marcacaoVersion", "value": "1", "type": "string"},
            {"key": "publicSlug", "value": "clinica-demo", "type": "string"},
            {"key": "publicRequestId", "value": "", "type": "string"},
            {"key": "publicRequestVersion", "value": "1", "type": "string"},
            {"key": "onlineBookingVersion", "value": "0", "type": "string"},
            {"key": "refCriadaIdempotente", "value": "", "type": "string"},
            {"key": "agendaTeamFrom", "value": "", "type": "string"},
            {"key": "agendaTeamTo", "value": "", "type": "string"},
            {"key": "templateId", "value": "", "type": "string"},
            {"key": "templateVersion", "value": "0", "type": "string"},
            {"key": "catalogTypeId", "value": "", "type": "string"},
            {"key": "catalogTypeVersion", "value": "1", "type": "string"},
            {"key": "establishmentId", "value": "", "type": "string"},
            {"key": "secondaryEstablishmentId", "value": "", "type": "string"},
            {"key": "leaderMemberId", "value": "", "type": "string"},
            {"key": "leaderUserId", "value": "", "type": "string"},
            {"key": "membroEquipaId", "value": "", "type": "string"},
            {"key": "membroEquipaVersion", "value": "1", "type": "string"},
            {"key": "colabUsername", "value": "", "type": "string"},
            {"key": "colabEmail", "value": "", "type": "string"},
            {"key": "availabilityVersionA", "value": "0", "type": "string"}
        ],
        "item": folders
    }

    # Environment
    environment = {
        "id": str(uuid.uuid4()),
        "name": "GabineteFlow Local",
        "values": [
            {"key": "baseUrl", "value": "", "enabled": True},
            {"key": "username", "value": "", "enabled": True},
            {"key": "password", "value": "", "enabled": True},
            {"key": "publicSlug", "value": "clinica-demo", "enabled": True}
        ],
        "_postman_variable_scope": "environment"
    }

    os.makedirs("postman", exist_ok=True)

    collection_file = "postman/GabineteFlow_API_Tests.postman_collection.json"
    with open(collection_file, "w", encoding="utf-8") as f:
        json.dump(collection, f, indent=2, ensure_ascii=False)
    print(f"Coleção Postman gerada com sucesso: {collection_file}")

    env_file = "postman/local.postman_environment.json"
    with open(env_file, "w", encoding="utf-8") as f:
        json.dump(environment, f, indent=2, ensure_ascii=False)
    print(f"Ambiente Postman gerado com sucesso: {env_file}")

if __name__ == "__main__":
    generate()
