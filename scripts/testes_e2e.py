"""Run the existing browser tests against a disposable local database and API."""
import os
from pathlib import Path
import secrets
import shutil
import socket
import ssl
import subprocess
import time
import urllib.request
import uuid

ROOT = Path(__file__).resolve().parents[1]
RUN = ROOT / ".local" / ("e2e-" + uuid.uuid4().hex)
DATABASE = "gabineteflow_e2e_" + uuid.uuid4().hex


def run(command, env=None, cwd=ROOT):
    result = subprocess.run(command, env=env, cwd=cwd)
    result.check_returncode()


def sql(statement):
    subprocess.run(
        ["docker", "compose", "exec", "-T", "gabinete-flow-postgres", "psql", "-X", "-v", "ON_ERROR_STOP=1", "-U", "gabineteflow", "-d", "postgres"],
        cwd=ROOT, input=statement.encode(), check=True,
    )


def main():
    RUN.mkdir(parents=True)
    entry = next(line for line in (ROOT / ".env").read_text(encoding="utf-8-sig").splitlines() if line.startswith("POSTGRES_PASSWORD="))
    password = entry.split("=", 1)[1].strip()
    if len(password) >= 2 and password[0] == password[-1] and password[0] in "\"'":
        password = password[1:-1]
    if not password:
        raise RuntimeError("Configure POSTGRES_PASSWORD for local disposable tests.")
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    base = f"https://localhost:{port}"
    env = os.environ.copy()
    env.pop("FORCE_COLOR", None)
    env.pop("NO_COLOR", None)
    env.update({
        "DOTNET_PROCESSOR_COUNT": "2", "MSBUILDDISABLENODEREUSE": "1",
        "ASPNETCORE_ENVIRONMENT": "Development", "Tenancy__Enabled": "false",
        "Setup__InitializeOnStart": "false", "Communications__Mode": "Disabled",
        "Xd__Host": "", "Xd__User": "", "Xd__ConnectionString": "",
        "Clinic__Id": str(uuid.uuid4()), "Clinic__Name": "Gabinete E2E",
        "Clinic__TimeZone": "Europe/Lisbon", "Setup__Username": "e2e-admin",
        "Setup__Password": "Gf!" + secrets.token_hex(18) + "a9", "Setup__Role": "Admin",
        "ASPNETCORE_URLS": base, "Kestrel__Endpoints__Https__Url": base,
        "DataProtection__Path": str(RUN / "keys"),
    })
    connection = 'Host=127.0.0.1;Port=55432;Database=' + DATABASE + ';Username=gabineteflow;Password="' + password.replace('"', '""') + '";Timeout=5'
    for name in ("Clinic", "Admin", "Entitlements"):
        env["ConnectionStrings__" + name] = connection
    # Build and stage only inside this disposable run; never replace the live API's wwwroot.
    run(["npm.cmd" if os.name == "nt" else "npm", "run", "build"], env, ROOT / "frontend")
    app = RUN / "app"
    run(["dotnet", "publish", str(ROOT / "backend/src/GabineteFlow.Api"), "--artifacts-path", str(RUN / "build"), "--disable-build-servers", "-m:1", "-o", str(app)], env)
    shutil.copytree(ROOT / "frontend/dist/web/browser", app / "wwwroot", dirs_exist_ok=True)
    env["ASPNETCORE_CONTENTROOT"] = str(app)
    command = ["dotnet", str(app / "GabineteFlow.Api.dll")]
    created = False
    process = None
    try:
        sql(f'CREATE DATABASE "{DATABASE}";')
        created = True
        run(command + ["--migrate"], env, app)
        run(command + ["--bootstrap"], env, app)
        with (RUN / "api.log").open("w", encoding="utf-8") as log:
            process = subprocess.Popen(command, env=env, cwd=app, stdout=log, stderr=subprocess.STDOUT,
                                       creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
            context = ssl._create_unverified_context()  # local development certificate only
            for _ in range(60):
                if process.poll() is not None:
                    raise RuntimeError("Disposable API exited; see " + str(RUN / "api.log"))
                try:
                    with urllib.request.urlopen(base + "/health/live", context=context, timeout=1) as response:
                        if response.status == 200:
                            break
                except Exception:
                    time.sleep(0.5)
            else:
                raise RuntimeError("Disposable API did not become ready.")
            env.update({"GF_E2E_URL": base, "GF_E2E_USER": env["Setup__Username"], "GF_E2E_PASSWORD": env["Setup__Password"]})
            run(["node", "node_modules/@playwright/test/cli.js", "test"], env, ROOT / "frontend")
    finally:
        if process is not None and process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=15)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
        if created:
            if not DATABASE.startswith("gabineteflow_e2e_") or len(DATABASE) != len("gabineteflow_e2e_") + 32:
                raise RuntimeError("Refusing to drop an unexpected database.")
            sql(f'DROP DATABASE "{DATABASE}" WITH (FORCE);')
        print("E2E artifacts:", RUN, flush=True)


if __name__ == "__main__":
    main()
