import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { test } from 'node:test';
import { JSDOM } from 'jsdom';

const source = await readFile(
  new URL('../../backend/src/Hosts/GabineteFlow.Admin.Api/wwwroot/js/admin.js', import.meta.url),
  'utf8',
);

const render = (html) => {
  const dom = new JSDOM(html, { url: 'https://localhost/', runScripts: 'outside-only' });
  dom.window.eval(source);
  return dom;
};

const clipboard = (dom) => {
  const copied = [];
  Object.defineProperty(dom.window.navigator, 'clipboard', {
    configurable: true,
    value: { writeText: async (value) => copied.push(value) },
  });
  return copied;
};

const settle = (dom) =>
  new Promise((resolve) => {
    dom.window.setTimeout(resolve, 0);
  });

test('copy buttons write the visible value and announce the result', async () => {
  const dom = render(
    '<button type="button" data-copy="docker compose ps">Copiar</button><div id="copy-status" role="status"></div>',
  );
  const copied = clipboard(dom);
  const button = dom.window.document.querySelector('[data-copy]');
  const status = dom.window.document.getElementById('copy-status');

  button.click();
  await settle(dom);

  assert.deepEqual(copied, ['docker compose ps']);
  assert.equal(button.textContent, 'Copiado');
  assert.match(status.textContent, /Copiado/);
  dom.window.close();
});

test('a submitted form disables its submit buttons and pageshow restores them', () => {
  const dom = render(
    '<form><button type="submit">Guardar</button><button type="submit">Testar</button></form>',
  );
  const form = dom.window.document.querySelector('form');
  const buttons = [...form.querySelectorAll('button')];

  form.dispatchEvent(new dom.window.Event('submit', { bubbles: true, cancelable: true }));

  assert.equal(form.getAttribute('aria-busy'), 'true');
  assert.ok(buttons.every((button) => button.disabled));

  dom.window.dispatchEvent(new dom.window.Event('pageshow'));

  assert.equal(form.hasAttribute('aria-busy'), false);
  assert.ok(buttons.every((button) => !button.disabled));
  dom.window.close();
});

test('a second submit while the form is busy is cancelled, including typeless buttons', () => {
  const dom = render('<form><button>Testar</button></form>');
  const form = dom.window.document.querySelector('form');
  const submit = () => {
    const event = new dom.window.Event('submit', { bubbles: true, cancelable: true });
    form.dispatchEvent(event);
    return event;
  };

  assert.equal(submit().defaultPrevented, false);
  assert.equal(form.querySelector('button').disabled, true);
  assert.equal(submit().defaultPrevented, true);
  dom.window.close();
});

test('a busy form does not ask for confirmation a second time', () => {
  const dom = render(
    '<form data-confirm="Eliminar o registo?"><button type="submit">Eliminar</button></form>',
  );
  const form = dom.window.document.querySelector('form');
  const prompts = [];
  dom.window.confirm = (message) => {
    prompts.push(message);
    return true;
  };
  const submit = () => {
    const event = new dom.window.Event('submit', { bubbles: true, cancelable: true });
    form.dispatchEvent(event);
    return event;
  };

  assert.equal(submit().defaultPrevented, false);
  assert.equal(submit().defaultPrevented, true);

  assert.deepEqual(prompts, ['Eliminar o registo?']);
  dom.window.close();
});

test('submit controls are found by their normalised type', () => {
  const dom = render(
    '<form>' +
      '<button type="">Guardar</button>' +
      '<button type="SUBMIT">Testar</button>' +
      '<button type="button">Cancelar</button>' +
      '<input type="submit" value="Enviar" />' +
      '</form>',
  );
  const form = dom.window.document.querySelector('form');
  const [typeless, uppercase, plainButton, input] = form.querySelectorAll('button, input');

  form.dispatchEvent(new dom.window.Event('submit', { bubbles: true, cancelable: true }));

  assert.ok(typeless.disabled);
  assert.ok(uppercase.disabled);
  assert.ok(input.disabled);
  assert.equal(plainButton.disabled, false);
  dom.window.close();
});

test('pageshow restores submit inputs disabled by a submit', () => {
  const dom = render('<form><input type="submit" value="Enviar" /></form>');
  const form = dom.window.document.querySelector('form');
  const input = form.querySelector('input');

  form.dispatchEvent(new dom.window.Event('submit', { bubbles: true, cancelable: true }));
  assert.equal(input.disabled, true);

  dom.window.dispatchEvent(new dom.window.Event('pageshow'));

  assert.equal(input.disabled, false);
  assert.equal(input.hasAttribute('data-disabled-by-submit'), false);
  dom.window.close();
});

test('arrow keys move focus and activate the next tab', () => {
  const dom = render(
    '<div role="tablist">' +
      '<button role="tab" data-tab="xd" id="tab-btn-xd" aria-selected="true">XD</button>' +
      '<button role="tab" data-tab="resend" id="tab-btn-resend" aria-selected="false" tabindex="-1">Resend</button>' +
      '</div>',
  );
  const activated = [];
  dom.window.switchTab = (tab) => activated.push(tab);
  const first = dom.window.document.getElementById('tab-btn-xd');
  const second = dom.window.document.getElementById('tab-btn-resend');

  first.focus();
  first.dispatchEvent(
    new dom.window.KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true, cancelable: true }),
  );

  assert.equal(dom.window.document.activeElement, second);
  assert.deepEqual(activated, ['resend']);
  dom.window.close();
});
