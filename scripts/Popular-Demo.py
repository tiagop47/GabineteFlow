"""Populate the running local application with fictional, repeatable demo data.

Run: python scripts/Popular-Demo.py
Uses the saved initial credentials, or prompts if that file is absent.
Only connects to localhost; accepts its self-signed development certificate.
"""

import collections
import datetime as dt
import getpass
import http.cookiejar
import json
from pathlib import Path
import ssl
import urllib.error
import urllib.parse
import urllib.request


ROOT = Path(__file__).resolve().parent.parent
BASE = "https://localhost:7240"
MARKER = "DEMO-GF-v1"


def main():
    session = urllib.request.build_opener(
        urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()),
        urllib.request.HTTPSHandler(context=ssl._create_unverified_context()),
    )

    def request(path, body=None, headers=None, method=None):
        data = json.dumps(body).encode("utf-8") if body is not None else None
        outgoing = {"Content-Type": "application/json"}
        outgoing.update(headers or {})
        req = urllib.request.Request(BASE + path, data, outgoing, method=method)
        try:
            with session.open(req, timeout=30) as response:
                raw = response.read()
                return json.loads(raw) if raw else None
        except urllib.error.HTTPError as error:
            raise RuntimeError(
                f"{req.method} {path}: HTTP {error.code}: "
                + error.read().decode("utf-8", errors="replace")
            ) from None

    def write(path, body=None, headers=None):
        csrf = request("/api/auth/csrf")
        outgoing = {"X-CSRF-TOKEN": csrf["token"]}
        outgoing.update(headers or {})
        return request(path, body, outgoing, "POST")

    credentials_file = ROOT / "backend/src/GabineteFlow.Api/.local/initial-admin.json"
    if credentials_file.exists():
        credentials = json.loads(credentials_file.read_text(encoding="utf-8-sig"))
    else:
        credentials = {
            "username": input("Utilizador [admin]: ").strip() or "admin",
            "password": getpass.getpass("Password: "),
        }
    write("/api/auth/login", credentials)
    credentials.clear()
    try:
        workspace = request("/api/workspace")
        try:
            from zoneinfo import ZoneInfo

            timezone = ZoneInfo(workspace["timeZone"])
        except (ImportError, KeyError):
            # Windows Python may have no IANA database; use the OS timezone.
            # Naive dates are converted independently to respect seasonal offsets.
            timezone = None

        now = dt.datetime.now(timezone).astimezone(timezone)
        today = now.date()
        created = collections.Counter()

        services = request("/api/services")
        service_specs = [
            ("Consulta de Psicologia (Demo)", 60, 60),
            ("Consulta de Nutrição (Demo)", 45, 45),
            ("Sessão de Fisioterapia (Demo)", 45, 40),
            ("Avaliação Inicial (Demo)", 60, 65),
            ("Consulta de Seguimento (Demo)", 30, 35),
            ("Massagem Terapêutica (Demo)", 30, 30),
        ]
        demo_services = []
        for name, duration, price in service_specs:
            service = next((s for s in services if s["name"] == name), None)
            if service is None:
                service = write("/api/services", {
                    "name": name, "durationMinutes": duration, "price": price,
                })
                created["servicos"] += 1
            demo_services.append(service)

        practitioners = request("/api/practitioners")
        demo_practitioners = []
        for name in ["Ana Martins", "Miguel Costa", "Sofia Almeida", "Pedro Ferreira"]:
            name += " (Demo)"
            practitioner = next((p for p in practitioners if p["name"] == name), None)
            if practitioner is None:
                practitioner = write("/api/practitioners", {"name": name})
                created["profissionais"] += 1
            demo_practitioners.append(practitioner)

        patients = request("/api/patients?query=" + urllib.parse.quote("(Demo)"))
        demo_patients = []
        names = [
            "Maria Silva", "João Santos", "Inês Rodrigues", "António Pereira",
            "Beatriz Lopes", "Francisco Almeida", "Carolina Sousa", "Diogo Martins",
            "Leonor Costa", "Rafael Ferreira", "Matilde Gomes", "Tiago Ribeiro",
            "Mariana Carvalho", "Duarte Fernandes", "Clara Oliveira", "Afonso Correia",
            "Madalena Nunes", "Gonçalo Teixeira",
        ]
        for index, name in enumerate(names):
            name += " (Demo)"
            patient = next((p for p in patients if p["name"] == name), None)
            if patient is None:
                patient = write("/api/patients", {
                    "name": name,
                    "email": f"demo.paciente{index + 1:02d}@example.invalid",
                })
                created["pacientes"] += 1
            demo_patients.append(patient)

        def instant(day, hour=0, minute=0):
            return dt.datetime.combine(day, dt.time(hour, minute), timezone).astimezone(timezone)

        first = today - dt.timedelta(days=2)
        last = today + dt.timedelta(days=5)
        query = urllib.parse.urlencode({"from": instant(first).isoformat(), "to": instant(last).isoformat()})
        existing = request("/api/appointments?" + query)
        notes = {a.get("administrativeNotes") for a in existing}
        slots = [(9, 0), (9, 30), (10, 0), (11, 0), (11, 30),
                 (14, 0), (14, 30), (15, 0), (16, 0), (17, 0)]
        for day_index in range(7):
            day = first + dt.timedelta(days=day_index)
            for index, (hour, minute) in enumerate(slots):
                marker = f"{MARKER} | {day.isoformat()} | {index + 1:02d} | Dados fictícios para demonstração."
                if marker in notes:
                    continue
                start = instant(day, hour, minute)
                service_index = (day_index + index) % len(demo_services)
                practitioner = demo_practitioners[index % len(demo_practitioners)]
                patient = demo_patients[(day_index * 5 + index) % len(demo_patients)]
                service = demo_services[service_index]
                body = {
                    "patientId": patient["id"], "serviceId": service["id"],
                    "practitionerId": practitioner["id"], "startsAt": start.isoformat(),
                    "administrativeNotes": marker,
                }
                # Avoid occupying any real appointment already added to the agenda.
                end = start + dt.timedelta(minutes=service_specs[service_index][1])
                conflict = any(
                    a["status"] not in ("Cancelled", 3)
                    and (a["patientId"] == patient["id"] or a["practitionerId"] == practitioner["id"])
                    and dt.datetime.fromisoformat(a["startsAt"].replace("Z", "+00:00")) < end
                    and dt.datetime.fromisoformat(a["endsAt"].replace("Z", "+00:00")) > start
                    for a in existing
                )
                if conflict:
                    created["horarios_ignorados_por_conflito"] += 1
                    continue
                key = f"{MARKER}-{workspace['id']}-{day.isoformat()}-{index:02d}"
                appointment = write("/api/appointments", body, {"Idempotency-Key": key})
                action = None
                if index == 8:
                    action = "cancel"
                elif start < now:
                    action = "no-show" if index == 9 else "complete"
                elif index % 2 == 0:
                    action = "confirm"
                if action:
                    appointment = write(
                        f"/api/appointments/{appointment['id']}/{action}",
                        headers={"If-Match": f'"{appointment["version"]}"'},
                    )
                existing.append(appointment)
                created["marcacoes"] += 1

        verified = request("/api/appointments?" + query)
        demo = [a for a in verified if (a.get("administrativeNotes") or "").startswith(MARKER)]
        summary = {
            "periodo": f"{first.isoformat()} a {(last - dt.timedelta(days=1)).isoformat()}",
            "criados_nesta_execucao": dict(created),
            "total_marcacoes_demo": len(demo),
            "marcacoes_hoje": sum(
                dt.datetime.fromisoformat(a["startsAt"].replace("Z", "+00:00")).astimezone(timezone).date() == today
                for a in demo
            ),
            "estados": dict(collections.Counter(str(a["status"]) for a in demo)),
        }
        report = ROOT / ".local/demo-resumo.json"
        report.parent.mkdir(parents=True, exist_ok=True)
        report.write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding="utf-8")
        print(json.dumps(summary, ensure_ascii=False, indent=2))
    finally:
        write("/api/auth/logout")


if __name__ == "__main__":
    main()
