(() => {
  const listen = (selector, event, callback) => {
    document.querySelectorAll(selector).forEach((element) => {
      element.addEventListener(event, (e) => callback(element, e));
    });
  };

  const copyText = async (text) => {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      await navigator.clipboard.writeText(text);
      return;
    }
    const area = document.createElement("textarea");
    area.value = text;
    area.setAttribute("readonly", "");
    area.style.position = "fixed";
    area.style.top = "-1000px";
    document.body.appendChild(area);
    area.select();
    const copied = document.execCommand("copy");
    area.remove();
    if (!copied) throw new Error("copy-unavailable");
  };

  // The value is announced to screen readers and shown on the button for sighted users.
  const announceCopy = (button, succeeded) => {
    const status = document.getElementById("copy-status");
    if (status) {
      status.textContent = succeeded
        ? "Copiado para a área de transferência."
        : "Não foi possível copiar. Selecione o texto e copie manualmente.";
    }
    if (!button.dataset.copyLabel)
      button.dataset.copyLabel = button.textContent;
    button.textContent = succeeded ? "Copiado" : "Falhou";
    window.setTimeout(() => {
      button.textContent = button.dataset.copyLabel;
    }, 2000);
  };

  listen("[data-copy]", "click", async (button) => {
    try {
      await copyText(button.dataset.copy);
      announceCopy(button, true);
    } catch {
      announceCopy(button, false);
    }
  });

  listen("[data-toggle-password]", "click", (button) => {
    const input = document.getElementById(button.dataset.togglePassword);
    if (!input) return;
    input.type = input.type === "password" ? "text" : "password";
    button.setAttribute("aria-pressed", String(input.type === "text"));
  });

  listen("[data-confirm]", "submit", (element, event) => {
    // A form already submitting is cancelled by the busy guard; asking again would mislead.
    if (element.getAttribute("aria-busy") === "true") return;
    if (!window.confirm(element.dataset.confirm)) event.preventDefault();
  });
  // Confirmation attached to a submit button must also work when clicked directly.
  listen("button[data-confirm]", "click", (element, event) => {
    if (!window.confirm(element.dataset.confirm)) event.preventDefault();
  });
  listen("[data-tab]", "click", (element) => {
    if (typeof window.switchTab === "function")
      window.switchTab(element.dataset.tab);
  });
  // Arrow keys move between tabs, as expected of an ARIA tablist.
  listen('[role="tab"]', "keydown", (element, event) => {
    if (!["ArrowRight", "ArrowLeft", "Home", "End"].includes(event.key)) return;
    const list = element.closest('[role="tablist"]');
    const tabs = list ? Array.from(list.querySelectorAll('[role="tab"]')) : [];
    if (tabs.length === 0) return;
    const current = tabs.indexOf(element);
    let next = current;
    if (event.key === "ArrowRight") next = (current + 1) % tabs.length;
    if (event.key === "ArrowLeft")
      next = (current - 1 + tabs.length) % tabs.length;
    if (event.key === "Home") next = 0;
    if (event.key === "End") next = tabs.length - 1;
    event.preventDefault();
    tabs[next].focus();
    tabs[next].click();
  });
  listen("[data-org-change]", "change", (element) =>
    window.onOrgChange(element.dataset.orgChange),
  );
  listen("[data-filter-establishments]", "input", (element) =>
    window.filterEstablishments(element.dataset.filterEstablishments),
  );
  listen("[data-filter-establishments]", "change", (element) =>
    window.filterEstablishments(element.dataset.filterEstablishments),
  );
  listen("[data-select-all]", "click", (element) =>
    window.toggleSelectAll(
      element.dataset.selectAll,
      element.dataset.selected === "true",
    ),
  );
  listen("[data-org-group]", "change", (element) =>
    window.toggleOrgGroup(
      element.dataset.orgGroup,
      element.dataset.orgId,
      element.checked,
    ),
  );
  listen("[data-est-count]", "change", (element) =>
    window.updateEstCount(element.dataset.estCount),
  );

  // A second submit while the first request is in flight is not accepted. Controls the server
  // rendered disabled stay disabled; only those disabled here are restored on return.
  listen("form", "submit", (form, event) => {
    if (event.defaultPrevented) return;
    if (form.getAttribute("aria-busy") === "true") {
      event.preventDefault();
      return;
    }
    form.setAttribute("aria-busy", "true");
    // The DOM normalises the type, so buttons without one or with another case still count.
    Array.from(form.elements)
      .filter((control) => control.type === "submit")
      .forEach((control) => {
        if (control.disabled) return;
        control.dataset.disabledBySubmit = "";
        control.disabled = true;
      });
  });

  // Returning from the back/forward cache restores the page exactly as it was left.
  window.addEventListener("pageshow", () => {
    document.querySelectorAll('form[aria-busy="true"]').forEach((form) => {
      form.removeAttribute("aria-busy");
      form.querySelectorAll("[data-disabled-by-submit]").forEach((control) => {
        delete control.dataset.disabledBySubmit;
        control.disabled = false;
      });
    });
  });
})();
