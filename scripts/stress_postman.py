"""Load and invariants with the stress collection, in parallel, with a latency summary per request.

Against a running API (writes real data into that database — it is the point):
    python scripts/stress_postman.py --base-url https://localhost:7240 --username admin --password ... \
        --iterations 200 --workers 4

Against a disposable API and database (nothing else is touched; dropped at the end, or kept with --keep):
    python scripts/stress_postman.py --disposable --iterations 100 --workers 4

Every worker logs in on its own and hits the same agenda at the same time, so slot conflicts, idempotency and
optimistic versions are exercised for real. Exit code 1 when any assertion failed.
"""
import argparse
import json
import os
import secrets
import socket
import ssl
import statistics
import subprocess
import sys
import time
import urllib.request
import uuid
from collections import Counter, defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
COLLECTION = ROOT / "postman" / "GabineteFlow_Stress.postman_collection.json"
NEWMAN = ROOT / "frontend" / "node_modules" / "newman" / "bin" / "newman.js"


def arguments():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--base-url", default=os.environ.get("GF_STRESS_URL"))
    parser.add_argument("--username", default=os.environ.get("GF_STRESS_USER"))
    parser.add_argument("--password", default=os.environ.get("GF_STRESS_PASSWORD"))
    parser.add_argument("--establishment", default="", help="Gabinete (organização): por omissão o primeiro autorizado.")
    parser.add_argument("--iterations", type=int, default=50, help="Iterações por worker (1 paciente + 1 marcação cada).")
    parser.add_argument("--workers", type=int, default=1, help="Execuções newman em paralelo (máx. 8: limite de login).")
    parser.add_argument("--days", type=int, default=45, help="Marcações futuras espalhadas por este número de dias.")
    parser.add_argument("--max-ms", type=int, default=2000, help="Tempo máximo aceite por resposta.")
    parser.add_argument("--disposable", action="store_true", help="API e base de dados próprias, apagadas no fim.")
    parser.add_argument("--keep", action="store_true", help="Com --disposable: não apagar a base de dados.")
    parser.add_argument("--ref", default="", help="Com --disposable: compilar a API deste commit (worktree temporária), "
                        "em vez da árvore de trabalho com alterações em curso.")
    args = parser.parse_args()
    if not 1 <= args.workers <= 8:
        parser.error("--workers entre 1 e 8 (o login permite 10 pedidos por minuto e por IP).")
    if not args.disposable and not (args.base_url and args.username and args.password):
        parser.error("Indique --base-url, --username e --password (ou GF_STRESS_*), ou use --disposable.")
    return args


def newman():
    """The project's newman when installed; otherwise npx with a pinned version (as npm run test:api uses)."""
    if NEWMAN.exists():
        return ["node", str(NEWMAN)]
    return ["npx.cmd" if os.name == "nt" else "npx", "--yes", "newman@6.2.3"]


def run_workers(args, run_dir):
    run_dir.mkdir(parents=True, exist_ok=True)
    started = time.time()
    processes = []
    for worker in range(args.workers):
        report = run_dir / f"worker-{worker + 1}.json"
        command = newman() + [
            "run", str(COLLECTION), "--insecure",
            "-n", str(args.iterations),
            "--env-var", f"baseUrl={args.base_url}",
            "--env-var", f"username={args.username}",
            "--env-var", f"password={args.password}",
            "--env-var", f"establishmentId={args.establishment}",
            "--env-var", f"stressDays={args.days}",
            "--env-var", f"maxMs={args.max_ms}",
            "--reporters", "json", "--reporter-json-export", str(report),
        ]
        log = (run_dir / f"worker-{worker + 1}.log").open("w", encoding="utf-8")
        processes.append((subprocess.Popen(command, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT), report, log))
    for process, _, log in processes:
        process.wait()
        log.close()
    return [report for _, report, _ in processes], time.time() - started


def summarize(reports, seconds):
    latencies = defaultdict(list)
    statuses = defaultdict(Counter)
    failures = Counter()
    total = 0
    for report in reports:
        if not report.exists():
            failures[(report.name, "sem relatório", "o newman não terminou; ver o .log ao lado")] += 1
            continue
        run = json.loads(report.read_text(encoding="utf-8"))["run"]
        for execution in run["executions"]:
            response = execution.get("response")
            name = execution["item"]["name"]
            if response is None:
                failures[(name, "sem resposta", (execution.get("requestError") or {}).get("message", "?"))] += 1
                continue
            total += 1
            latencies[name].append(response["responseTime"])
            statuses[name][response["code"]] += 1
            for assertion in execution.get("assertions") or []:
                if assertion.get("error"):
                    failures[(name, assertion["assertion"], assertion["error"].get("message", ""))] += 1

    print(f"\n{total} pedidos em {seconds:.1f} s · {total / max(seconds, 0.001):.1f} pedidos/s\n")
    width = max((len(n) for n in latencies), default=10)
    print(f"{'Pedido':<{width}}  {'n':>5}  {'p50':>6}  {'p95':>6}  {'máx':>6}  estados")
    for name, values in latencies.items():
        ordered = sorted(values)
        p95 = ordered[min(len(ordered) - 1, int(len(ordered) * 0.95))]
        codes = " ".join(f"{code}×{n}" for code, n in sorted(statuses[name].items()))
        print(f"{name:<{width}}  {len(values):>5}  {statistics.median(values):>6.0f}  {p95:>6.0f}  {max(values):>6.0f}  {codes}")
    if failures:
        print(f"\n{sum(failures.values())} asserção(ões) falhada(s):")
        for (name, assertion, message), n in failures.most_common(25):
            print(f"  {n:>4}× {name} · {assertion}: {message}")
    else:
        print("\nTodas as asserções passaram.")
    return not failures


def disposable(args, run_dir):
    """Same recipe as scripts/testes_e2e.py: own database, published API on a free port, bootstrap admin."""
    entry = next(line for line in (ROOT / ".env").read_text(encoding="utf-8-sig").splitlines()
                 if line.startswith("POSTGRES_PASSWORD="))
    password = entry.split("=", 1)[1].strip().strip("\"'")
    database = "gabineteflow_stress_" + uuid.uuid4().hex
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    base = f"https://localhost:{port}"
    admin_password = "Gf!" + secrets.token_hex(18) + "a9"
    env = os.environ.copy()
    env.update({
        "DOTNET_PROCESSOR_COUNT": "2", "MSBUILDDISABLENODEREUSE": "1",
        "ASPNETCORE_ENVIRONMENT": "Development", "Tenancy__Enabled": "false",
        "Setup__InitializeOnStart": "false", "Retention__Enabled": "false",
        "Xd__Host": "", "Xd__User": "", "Xd__ConnectionString": "",
        "Clinic__Id": str(uuid.uuid4()), "Clinic__Name": "Gabinete Stress", "Clinic__TimeZone": "Europe/Lisbon",
        "Setup__Username": "stress-admin", "Setup__Password": admin_password, "Setup__Role": "Admin",
        "ASPNETCORE_URLS": base, "Kestrel__Endpoints__Https__Url": base,
        "DataProtection__Path": str(run_dir / "keys"),
    })
    connection = ('Host=127.0.0.1;Port=55432;Database=' + database + ';Username=gabineteflow;Password="'
                  + password.replace('"', '""') + '";Timeout=5')
    for name in ("Clinic", "Admin", "Entitlements"):
        env["ConnectionStrings__" + name] = connection

    def sql(statement):
        subprocess.run(["docker", "compose", "exec", "-T", "gabinete-flow-postgres", "psql", "-X", "-v",
                        "ON_ERROR_STOP=1", "-U", "gabineteflow", "-d", "postgres"],
                       cwd=ROOT, input=statement.encode(), check=True)

    app = run_dir / "app"
    source = ROOT
    if args.ref:
        source = run_dir / "source"
        subprocess.run(["git", "worktree", "add", "--detach", str(source), args.ref], cwd=ROOT, check=True)
    try:
        subprocess.run(["dotnet", "publish", str(source / "backend/src/GabineteFlow.Api"), "--artifacts-path",
                        str(run_dir / "build"), "--disable-build-servers", "-m:1", "-o", str(app)], env=env, check=True)
    finally:
        if args.ref:
            subprocess.run(["git", "worktree", "remove", "--force", str(source)], cwd=ROOT, check=False)
    env["ASPNETCORE_CONTENTROOT"] = str(app)
    command = ["dotnet", str(app / "GabineteFlow.Api.dll")]
    created, process = False, None
    try:
        sql(f'CREATE DATABASE "{database}";')
        created = True
        subprocess.run(command + ["--migrate"], env=env, cwd=app, check=True)
        subprocess.run(command + ["--bootstrap"], env=env, cwd=app, check=True)
        with (run_dir / "api.log").open("w", encoding="utf-8") as log:
            process = subprocess.Popen(command, env=env, cwd=app, stdout=log, stderr=subprocess.STDOUT,
                                       creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
            context = ssl._create_unverified_context()  # local development certificate only
            for _ in range(60):
                if process.poll() is not None:
                    raise RuntimeError("A API descartável terminou; ver " + str(run_dir / "api.log"))
                try:
                    with urllib.request.urlopen(base + "/health/live", context=context, timeout=1) as response:
                        if response.status == 200:
                            break
                except Exception:
                    time.sleep(0.5)
            else:
                raise RuntimeError("A API descartável não ficou pronta.")
            args.base_url, args.username, args.password = base, "stress-admin", admin_password
            return run_workers(args, run_dir)
    finally:
        if process is not None and process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=15)
            except subprocess.TimeoutExpired:
                process.kill()
        if created and not args.keep:
            if not database.startswith("gabineteflow_stress_") or len(database) != len("gabineteflow_stress_") + 32:
                raise RuntimeError("Recusado apagar uma base de dados inesperada.")
            sql(f'DROP DATABASE "{database}" WITH (FORCE);')
        elif created:
            print("Base de dados mantida:", database)


def main():
    args = arguments()
    run_dir = ROOT / ".local" / ("stress-" + time.strftime("%Y%m%d-%H%M%S"))
    reports, seconds = disposable(args, run_dir) if args.disposable else run_workers(args, run_dir)
    ok = summarize(reports, seconds)
    print("\nRelatórios:", run_dir)
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
