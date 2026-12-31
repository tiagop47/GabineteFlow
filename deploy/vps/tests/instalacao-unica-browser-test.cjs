const assert = require("node:assert/strict");
const { randomBytes } = require("node:crypto");
const fs = require("node:fs");
const { chromium } = require("../../../frontend/node_modules/playwright");

const panel = "https://localhost:7241";

// Through fetch in the page: the browser's cookies, HTTPS and name resolution, as Angular uses them.
async function api(page, method, url, body, establishment) {
  return page.evaluate(
    async ({ method, url, body, establishment }) => {
      const headers = { "Content-Type": "application/json" };
      if (establishment) headers["X-Establishment-Id"] = establishment;
      if (method !== "GET") {
        const csrf = await fetch("/api/auth/csrf").then((r) => r.json());
        headers["X-CSRF-TOKEN"] = csrf.token;
      }
      const response = await fetch(url, {
        method,
        headers,
        body: body === undefined ? undefined : JSON.stringify(body),
      });
      const text = await response.text();
      let json = null;
      try {
        json = JSON.parse(text);
      } catch {
        // Empty and non-JSON bodies are only checked by status.
      }
      return { status: response.status, json, text };
    },
    { method, url, body, establishment },
  );
}

function expectStatus(response, status, label) {
  assert.equal(
    response.status,
    status,
    `${label}: ${response.status} ${response.text.slice(0, 500)}`,
  );
  console.log(`OK    ${label}`);
  return response;
}

function disposablePassword(label) {
  return `${label}${randomBytes(12).toString("hex")}A9`;
}

async function login(page, username, password) {
  return api(page, "POST", "/api/auth/login", { username, password });
}

(async () => {
  const [phase, domain, panelUser, panelPassword, statePath] =
    process.argv.slice(2);
  const browser = await chromium.launch({
    headless: true,
    channel: process.env.GF_BROWSER_CHANNEL,
    args: [`--host-resolver-rules=MAP ${domain} 127.0.0.1`],
  });
  const app = `https://${domain}`;
  try {
    const session = async () => {
      const context = await browser.newContext({ ignoreHTTPSErrors: true });
      const page = await context.newPage();
      const loaded = await page.goto(app);
      assert.equal(loaded.status(), 200);
      return { context, page };
    };

    const panelContext = await browser.newContext({ ignoreHTTPSErrors: true });
    const panelPage = await panelContext.newPage();
    await panelPage.goto(`${panel}/admin/login`);
    await panelPage.locator("#Username").fill(panelUser);
    await panelPage.locator("#Password").fill(panelPassword);
    await Promise.all([
      panelPage.waitForURL("**/admin/metrics"),
      panelPage
        .getByRole("button", { name: "Entrar no Painel Central" })
        .click(),
    ]);
    console.log("OK    login no painel com a conta do instalador");

    if (phase === "first") {
      const { page } = await session();
      const publicPanel = await api(page, "GET", "/admin/login");
      assert.ok(
        !publicPanel.text.includes("Painel Central"),
        "O painel nao pode responder pelo dominio publico",
      );
      console.log("OK    painel nao responde pelo dominio publico");
      expectStatus(
        await login(page, "admin", disposablePassword("Inexistente")),
        401,
        "nao existe conta admin de gabinete unico",
      );

      await panelPage.goto(`${panel}/admin/organizations/new`);
      await panelPage.locator("#LegalName").fill("Clinica de Ensaio Lda");
      await panelPage.locator("#LeaderUserName").fill("lider.ensaio");
      await panelPage
        .getByRole("button", { name: "Criar Cliente & Ativar Subscrição" })
        .click();
      const credentials = panelPage.locator("dl dd");
      await credentials.nth(1).waitFor();
      const temporary = (await credentials.nth(1).innerText()).trim();
      console.log("OK    empresa, Sede e lider criados no painel");

      expectStatus(
        await login(page, "lider.ensaio", temporary),
        204,
        "lider entra com a password temporaria",
      );
      const blocked = await api(page, "GET", "/api/team/members");
      assert.equal(blocked.json?.code, "password_change_required");
      console.log("OK    lider obrigado a mudar a password");

      const leaderPassword = disposablePassword("Lider");
      expectStatus(
        await api(page, "POST", "/api/auth/change-password", {
          currentPassword: temporary,
          newPassword: leaderPassword,
        }),
        204,
        "lider muda a password",
      );
      await api(page, "POST", "/api/auth/logout");
      expectStatus(
        await login(page, "lider.ensaio", leaderPassword),
        204,
        "lider entra com a nova password",
      );

      const discovered = expectStatus(
        await api(page, "GET", "/api/auth/establishments"),
        200,
        "lista de gabinetes pela ligacao de entitlements",
      ).json;
      assert.deepEqual(
        discovered.map((item) => item.name),
        ["Sede"],
      );
      const sede = discovered[0].id;
      const me = expectStatus(
        await api(page, "GET", "/api/auth/me", undefined, sede),
        200,
        "sessao do lider na Sede",
      ).json;
      assert.equal(me.clinicId, sede);

      const memberPassword = disposablePassword("Funcionario");
      const member = expectStatus(
        await api(
          page,
          "POST",
          "/api/team/members",
          {
            name: "Funcionaria Ensaio",
            username: "funcionaria.ensaio",
            password: memberPassword,
            establishmentId: sede,
            transferBufferMinutes: 0,
          },
          sede,
        ),
        201,
        "lider cria um funcionario",
      ).json;

      const second = expectStatus(
        await api(
          page,
          "POST",
          "/api/organization/establishments",
          { name: "Filial" },
          sede,
        ),
        201,
        "lider acrescenta um segundo gabinete",
      ).json;
      const both = (await api(page, "GET", "/api/auth/establishments")).json;
      assert.deepEqual(both.map((item) => item.name).sort(), [
        "Filial",
        "Sede",
      ]);
      expectStatus(
        await api(page, "GET", "/api/auth/me", undefined, second.id),
        200,
        "lider trabalha no segundo gabinete",
      );
      expectStatus(
        await api(
          page,
          "PUT",
          `/api/team/members/${member.id}/assignments/${second.id}`,
          { role: "Reception", version: 0 },
          second.id,
        ),
        200,
        "lider atribui o funcionario ao segundo gabinete",
      );
      const patient = expectStatus(
        await api(
          page,
          "POST",
          "/api/patients",
          { name: "Paciente Ensaio" },
          sede,
        ),
        201,
        "dados operacionais sob row-level security",
      ).json;
      expectStatus(
        await api(
          page,
          "GET",
          `/api/patients/${patient.id}`,
          undefined,
          second.id,
        ),
        200,
        "paciente partilhado entre gabinetes da empresa",
      );

      const staff = await session();
      expectStatus(
        await login(staff.page, "funcionaria.ensaio", memberPassword),
        204,
        "funcionario entra",
      );
      const memberNewPassword = disposablePassword("FuncionarioAlterada");
      const changed = await api(
        staff.page,
        "POST",
        "/api/auth/change-password",
        {
          currentPassword: memberPassword,
          newPassword: memberNewPassword,
        },
      );
      expectStatus(changed, 204, "funcionario muda a password");
      await api(staff.page, "POST", "/api/auth/logout");
      expectStatus(
        await login(staff.page, "funcionaria.ensaio", memberNewPassword),
        204,
        "funcionario entra com a nova password",
      );
      const staffEstablishments = (
        await api(staff.page, "GET", "/api/auth/establishments")
      ).json;
      assert.equal(staffEstablishments.length, 2);
      expectStatus(
        await api(staff.page, "GET", "/api/team/members", undefined, sede),
        403,
        "funcionario nao gere a equipa",
      );

      fs.writeFileSync(
        statePath,
        JSON.stringify({ leaderPassword, sede, patient: patient.id }),
      );
    } else {
      const state = JSON.parse(fs.readFileSync(statePath, "utf8"));
      const { page } = await session();
      expectStatus(
        await login(page, "lider.ensaio", state.leaderPassword),
        204,
        "lider conserva a conta",
      );
      expectStatus(
        await api(
          page,
          "GET",
          `/api/patients/${state.patient}`,
          undefined,
          state.sede,
        ),
        200,
        "dados conservados",
      );
      const members = expectStatus(
        await api(page, "GET", "/api/team/members", undefined, state.sede),
        200,
        "equipa conservada",
      ).json;
      assert.ok(JSON.stringify(members).includes("funcionaria.ensaio"));
    }
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
