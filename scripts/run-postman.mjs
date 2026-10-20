import { spawn } from "node:child_process";
import { once } from "node:events";
import { mkdir, readFile, unlink, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const output = path.join(root, ".local", `postman-${Date.now()}`);
const artifacts = path.join(root, ".local", "postman-build");
await mkdir(output, { recursive: true });
const env = {
  ...process.env,
  DOTNET_PROCESSOR_COUNT: "2",
  MSBUILDDISABLENODEREUSE: "1",
  HTTP_PROXY: "",
  HTTPS_PROXY: "",
  ALL_PROXY: "",
  http_proxy: "",
  https_proxy: "",
  all_proxy: "",
  NO_PROXY: "127.0.0.1,localhost",
  no_proxy: "127.0.0.1,localhost",
};

function start(args, stdio = "inherit") {
  return spawn("dotnet", args, { cwd: root, env, stdio, windowsHide: true });
}

const build = start([
  "build",
  "backend/Tests/Postman.Host/Postman.Host.csproj",
  "--artifacts-path",
  artifacts,
  "--disable-build-servers",
  "-m:1",
  "--verbosity",
  "quiet",
]);
const [buildCode] = await once(build, "exit");
if (buildCode !== 0) process.exit(buildCode ?? 1);
const host = start(
  [
    path.join(artifacts, "bin", "Postman.Host", "debug", "Postman.Host.dll"),
    output,
  ],
  ["pipe", "pipe", "pipe"],
);
const exited = once(host, "exit");
host.stdin.on("error", () => {});
process.once("SIGINT", () => host.stdin.end("\n"));
process.once("SIGTERM", () => host.stdin.end("\n"));
let log = "";
let failed = false;
try {
  await new Promise((resolve, reject) => {
    const timer = setTimeout(
      () =>
        reject(new Error("Disposable API did not become ready in 60 seconds.")),
      60000,
    );
    host.stdout.on("data", (chunk) => {
      log += chunk.toString();
      if (log.includes("POSTMAN_SANDBOX_READY")) {
        clearTimeout(timer);
        resolve();
      }
    });
    host.stderr.on("data", (chunk) => {
      log += chunk.toString();
    });
    host.once("exit", (code) => {
      clearTimeout(timer);
      reject(
        new Error(`Disposable API exited with ${code}. ${log.slice(-6000)}`),
      );
    });
    host.once("error", reject);
  });
  const secrets = JSON.parse(
    await readFile(path.join(output, "environment.json"), "utf8"),
  )
    .values.filter((v) => /password/i.test(v.key))
    .map((v) => v.value);
  const collections = process.argv.includes("--stress")
    ? ["GabineteFlow_Stress.postman_collection.json"]
    : ["GabineteFlow_API_Tests.postman_collection.json"];
  if (process.argv.includes("--manual")) {
    console.log(
      `API de testes pronta. Importa e seleciona no Postman: ${path.join(output, "environment.json")}`,
    );
    console.log(
      "Executa a coleção completa pela ordem original. Desativa a verificação SSL apenas para esta API local.",
    );
    console.log(
      "Mantém este terminal aberto; Enter ou Ctrl+C termina a API e remove a base e o ambiente temporários.",
    );
    await new Promise((resolve) => {
      const done = () => {
        process.stdin.pause();
        resolve();
      };
      process.stdin.once("data", done);
      process.stdin.once("end", done);
      process.once("SIGINT", done);
      process.once("SIGTERM", done);
      process.stdin.resume();
    });
  }
  for (const file of process.argv.includes("--manual") ? [] : collections) {
    const cli = spawn(
      process.env.POSTMAN_BIN || "postman",
      [
        "collection",
        "run",
        path.join(root, "postman", file),
        "--environment",
        path.join(output, "environment.json"),
        "--insecure",
        "--no-report-events",
        "--delay-request",
        "100",
        "--timeout-request",
        "15000",
        ...(process.env.POSTMAN_BAIL ? ["--bail"] : []),
      ],
      { cwd: root, env, stdio: ["ignore", "pipe", "pipe"], windowsHide: true },
    );
    let report = "";
    const record = (chunk) => {
      let text = chunk.toString();
      for (const secret of secrets)
        if (secret) text = text.replaceAll(secret, "[REDACTED]");
      report += text;
      process.stdout.write(text);
    };
    cli.stdout.on("data", record);
    cli.stderr.on("data", record);
    const [code] = await once(cli, "exit");
    await writeFile(path.join(output, file + ".log"), report);
    failed ||= code !== 0;
  }
  console.log(`Postman results: ${output}`);
} finally {
  // Graceful shutdown disposes Kestrel and drops only the randomly named test database.
  host.stdin.end("\n");
  await exited;
  await writeFile(path.join(output, "sandbox-host.log"), log);
  await unlink(path.join(output, "environment.json")).catch((error) => {
    if (error.code !== "ENOENT") throw error;
  });
}
if (failed) process.exitCode = 1;
