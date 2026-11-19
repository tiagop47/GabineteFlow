const assert = require("node:assert/strict");
const path = require("node:path");
const { request } = require(
  path.join(__dirname, "../../frontend/node_modules/playwright"),
);

(async () => {
  const adminUrl = process.env.GF_E2E_ADMIN_URL;
  const adminUser = process.env.GF_E2E_ADMIN_USER;
  const adminPassword = process.env.GF_E2E_ADMIN_PASSWORD;
  const apiUrl = process.env.GF_E2E_URL;
  const leaderUser = process.env.GF_E2E_USER;
  const leaderPassword = process.env.GF_E2E_PASSWORD;

  assert.ok(
    adminUrl && adminUser && adminPassword,
    "Credenciais efémeras do Admin em falta.",
  );
  assert.ok(
    apiUrl && leaderUser && leaderPassword,
    "Credenciais efémeras do líder E2E em falta.",
  );

  const admin = await request.newContext({
    baseURL: adminUrl,
    ignoreHTTPSErrors: true,
  });

  let temporaryPassword = "";
  try {
    const csrfLogin = await (await admin.get("/admin/api/auth/csrf")).json();
    const loginRes = await admin.post("/admin/api/auth/login", {
      headers: { "X-CSRF-TOKEN": csrfLogin.token },
      data: { username: adminUser, password: adminPassword },
    });
    assert.equal(
      loginRes.status(),
      204,
      `Falhou login no Admin: ${loginRes.status()}`,
    );

    const newOrgPage = await admin.get("/admin/organizations/new");
    assert.equal(
      newOrgPage.status(),
      200,
      "Não foi possível abrir /admin/organizations/new",
    );
    const newOrgHtml = await newOrgPage.text();
    const tokenMatch =
      newOrgHtml.match(
        /name="__RequestVerificationToken"[^>]*value="([^"]+)"/,
      ) ??
      newOrgHtml.match(/value="([^"]+)"[^>]*name="__RequestVerificationToken"/);
    assert.ok(
      tokenMatch,
      "Token CSRF do formulário /admin/organizations/new não encontrado.",
    );

    const createRes = await admin.post("/admin/organizations/new", {
      form: {
        LegalName: "Clínica E2E Sintética Lda",
        TradeName: "Gabinete E2E",
        VatNumber: "509999990",
        LeaderUserName: leaderUser,
        MaxActiveUsers: "25",
        EnableCommunicationsModule: "true",
        __RequestVerificationToken: tokenMatch[1],
      },
    });
    assert.equal(
      createRes.status(),
      200,
      `Falhou criação da organização no Admin: ${createRes.status()}`,
    );
    const createdHtml = await createRes.text();
    const pwMatch = createdHtml.match(
      /Password tempor[^<]*<\/dt>\s*<dd[^>]*>([^<]+)<\/dd>/i,
    );
    assert.ok(
      pwMatch && pwMatch[1].trim().length >= 15,
      "Não foi possível obter a password temporária do líder na resposta do Admin.",
    );
    temporaryPassword = pwMatch[1].trim();

    const orgsRes = await admin.get("/admin/api/organizations");
    assert.equal(orgsRes.status(), 200);
    const orgs = await orgsRes.json();
    assert.equal(
      orgs.length,
      1,
      "Esperava-se exatamente uma organização instalada.",
    );
    const orgId = orgs[0].id;

    const csrfAdmin = await (await admin.get("/admin/api/auth/csrf")).json();
    for (const moduleCode of ["Reports", "OnlineBooking", "SmartScheduling"]) {
      const modRes = await admin.post(
        `/admin/api/organizations/${orgId}/subscription/modules`,
        {
          headers: { "X-CSRF-TOKEN": csrfAdmin.token },
          data: { moduleCode },
        },
      );
      assert.equal(
        modRes.status(),
        200,
        `Falhou ativação do módulo ${moduleCode}: ${modRes.status()} ${await modRes.text()}`,
      );
    }

    const logoutAdmin = await admin.post("/admin/api/auth/logout", {
      headers: { "X-CSRF-TOKEN": csrfAdmin.token },
    });
    assert.equal(logoutAdmin.status(), 204);
  } finally {
    await admin.dispose();
  }

  const clinic = await request.newContext({
    baseURL: apiUrl,
    ignoreHTTPSErrors: true,
  });

  try {
    const csrf1 = await (await clinic.get("/api/auth/csrf")).json();
    const loginRes = await clinic.post("/api/auth/login", {
      headers: { "X-CSRF-TOKEN": csrf1.token },
      data: { username: leaderUser, password: temporaryPassword },
    });
    assert.equal(
      loginRes.status(),
      204,
      `Falhou primeiro login do líder com password temporária: ${loginRes.status()}`,
    );

    const csrf2 = await (await clinic.get("/api/auth/csrf")).json();
    const changeRes = await clinic.post("/api/auth/change-password", {
      headers: { "X-CSRF-TOKEN": csrf2.token },
      data: { currentPassword: temporaryPassword, newPassword: leaderPassword },
    });
    assert.equal(
      changeRes.status(),
      204,
      `Falhou alteração da password temporária do líder: ${changeRes.status()} ${await changeRes.text()}`,
    );

    const meRes = await clinic.get("/api/auth/me");
    assert.equal(
      meRes.status(),
      200,
      `Falhou leitura da sessão do líder: ${meRes.status()}`,
    );
    const me = await meRes.json();
    assert.equal(
      me.mustChangePassword,
      false,
      "O líder ainda tem mustChangePassword ativo.",
    );
    assert.equal(
      me.organizationRole,
      "Leader",
      "A conta provisionada não tem papel Leader.",
    );
    for (const expectedModule of [
      "Core",
      "Communications",
      "Reports",
      "OnlineBooking",
    ]) {
      assert.ok(
        Array.isArray(me.activeModules) &&
          me.activeModules.includes(expectedModule),
        `Módulo esperado ausente na sessão do líder: ${expectedModule}`,
      );
    }

    const csrf3 = await (await clinic.get("/api/auth/csrf")).json();
    const selfMember = await clinic.post("/api/team/members/self", {
      headers: { "X-CSRF-TOKEN": csrf3.token },
    });
    assert.ok(
      selfMember.ok(),
      `Falhou registo do membro de equipa do líder: ${selfMember.status()} ${await selfMember.text()}`,
    );

    const logoutRes = await clinic.post("/api/auth/logout", {
      headers: { "X-CSRF-TOKEN": csrf3.token },
    });
    assert.equal(logoutRes.status(), 204);
  } finally {
    await clinic.dispose();
  }

  console.log(
    "OK    Provisionamento Admin e ativação da conta do líder concluídos.",
  );
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
