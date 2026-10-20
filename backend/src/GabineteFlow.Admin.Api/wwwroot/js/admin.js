(() => {
    const listen = (selector, event, callback) => {
        document.querySelectorAll(selector).forEach(element => {
            element.addEventListener(event, e => callback(element, e));
        });
    };
    listen('[data-confirm]', 'submit', (element, event) => {
        if (!window.confirm(element.dataset.confirm)) event.preventDefault();
    });
    // Confirmation attached to a submit button must also work when clicked directly.
    listen('button[data-confirm]', 'click', (element, event) => {
        if (!window.confirm(element.dataset.confirm)) event.preventDefault();
    });
    listen('[data-tab]', 'click', element => window.switchTab(element.dataset.tab));
    listen('[data-org-change]', 'change', element => window.onOrgChange(element.dataset.orgChange));
    listen('[data-filter-establishments]', 'input', element => window.filterEstablishments(element.dataset.filterEstablishments));
    listen('[data-select-all]', 'click', element => window.toggleSelectAll(element.dataset.selectAll, element.dataset.selected === 'true'));
    listen('[data-org-group]', 'change', element => window.toggleOrgGroup(element.dataset.orgGroup, element.dataset.orgId, element.checked));
    listen('[data-est-count]', 'change', element => window.updateEstCount(element.dataset.estCount));
})();
