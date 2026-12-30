import { send } from './api.js';
import { byId, h, showList, toast } from './dom.js';
import { KINDS, MANGLES, describeFault } from './words.js';

const METHODS = ['*', 'GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS'];
const NEW_RULE = {
  id: '', name: '', enabled: true, method: '*', path: '/**', chance: 100, maxHits: null,
  fault: { kind: 'delay', delayMs: 2000, jitterMs: 0, statusCode: 503, retryAfterSeconds: null, bytesPerSecond: 200, mangle: 'nulls' },
};

let state;

export function renderRules(newState) {
  state = newState;
  const on = byId('faults-on');
  on.checked = state.faultsOn;
  byId('faults-on-label').textContent = state.faultsOn ? 'On' : 'All off';

  byId('rules-empty').hidden = state.rules.length > 0;
  showList(byId('rules'), state.rules, {
    key: ({ rule }) => rule.id,
    signature: ({ rule }) => JSON.stringify(rule),
    create: ({ rule }) => ruleRow(rule),
  });
  state.rules.forEach((view, index) => showHits(byId('rules').children[index], view));

  showList(byId('scenes'), state.scenes, {
    key: (scene) => scene.id,
    signature: (scene) => scene.name,
    create: sceneRow,
  });
  byId('keep-scene').hidden = state.rules.length === 0;
  byId('save-rules').hidden = state.rules.length === 0;
}

function sceneRow(scene) {
  return h('li', {},
    h('button', { type: 'button', className: 'scene', onclick: () => playScene(scene) },
      h('strong', {}, scene.name), h('span', {}, scene.description)),
    scene.isOwn && h('button', {
      type: 'button', className: 'link', onclick: () => deleteScene(scene), 'aria-label': `Delete the scene "${scene.name}"`,
    }, 'Delete'));
}

/** Hits change with every request, so they are updated in place. */
function showHits(row, { rule, hits }) {
  const spent = rule.maxHits !== null && hits >= rule.maxHits;
  const count = rule.maxHits === null ? `${hits} ${hits === 1 ? 'hit' : 'hits'}` : `${hits} of ${rule.maxHits} hits`;
  row.classList.toggle('is-off', !rule.enabled || !state.faultsOn || spent);
  row.querySelector('.hits').textContent = spent ? `${count}, finished` : count;
  row.querySelector('.again').hidden = rule.maxHits === null || hits === 0;
}

function ruleRow(rule) {
  const often = rule.chance < 100 ? `${rule.chance}% of ` : '';

  return h('li', {},
    h('label', { className: 'switch' },
      h('input', {
        type: 'checkbox', role: 'switch', checked: rule.enabled, 'aria-label': `Use "${rule.name}"`,
        onchange: (event) => send('PUT', `/rules/${rule.id}`, { ...rule, enabled: event.target.checked }),
      }),
      h('span', { className: 'track', 'aria-hidden': 'true' })),
    h('div', { className: 'rule-text' },
      h('p', { className: 'rule-name' }, rule.name),
      h('p', { className: 'rule-what' }, describeFault(rule.fault)),
      h('p', { className: 'rule-where' }, `${often}${rule.method === '*' ? 'ANY' : rule.method} ${rule.path}`),
      h('div', { className: 'rule-foot' },
        h('span', { className: 'hits' }),
        h('button', { type: 'button', className: 'link again', onclick: () => send('POST', `/rules/${rule.id}/reset`), 'aria-label': `Start "${rule.name}" again` }, 'Again'),
        h('button', { type: 'button', className: 'link', onclick: () => editRule(rule), 'aria-label': `Edit "${rule.name}"` }, 'Edit'),
        h('button', { type: 'button', className: 'link', onclick: () => deleteRule(rule), 'aria-label': `Delete "${rule.name}"` }, 'Delete'))));
}

/** Remembers the rules as they are now, and returns a way back to them. */
function rememberRules() {
  const rules = state.rules.map(({ rule }) => rule);
  return () => send('PUT', '/rules', rules);
}

async function deleteRule(rule) {
  const undo = rememberRules();
  await send('DELETE', `/rules/${rule.id}`);
  toast(`Deleted "${rule.name}".`, undo);
}

async function playScene(scene) {
  const undo = state.rules.length ? rememberRules() : undefined;
  await send('POST', `/scenes/${scene.id}`);
  toast(`Scene set: ${scene.name}.`, undo);
}

async function deleteScene(scene) {
  await send('DELETE', `/scenes/${scene.id}`);
  toast(`Deleted the scene "${scene.name}".`);
}

/** Asks for a name, and keeps the current faults under it. */
export function keepScene() {
  const dialog = byId('rule-dialog');
  const problem = h('p', { className: 'error', role: 'alert' });
  const name = h('input', { type: 'text', id: 'scene-name', required: true, maxLength: 60, placeholder: 'Friday evening rush' });
  const form = h('form', { method: 'dialog' },
    h('h2', { id: 'rule-dialog-title' }, 'Keep these faults as a scene'),
    h('div', { className: 'field' }, h('label', { htmlFor: 'scene-name' }, 'Name'), name,
      h('span', { className: 'note' }, 'A scene of yours with the same name is replaced.')),
    problem,
    dialogFoot(dialog, 'Keep scene'));
  submitTo(form, dialog, problem, async () => {
    const scene = await send('POST', '/scenes', { name: name.value });
    toast(`Kept as "${scene.name}".`);
  });
  dialog.replaceChildren(form);
  dialog.showModal();
}

const dialogFoot = (dialog, action) => h('div', { className: 'dialog-foot' },
  h('button', { type: 'button', className: 'button quiet end', onclick: () => dialog.close() }, 'Cancel'),
  h('button', { type: 'submit', className: 'button primary' }, action));

/** Closes the dialog once `save` has worked, and says why if it has not. */
function submitTo(form, dialog, problem, save) {
  form.addEventListener('submit', async (event) => {
    event.preventDefault();
    try {
      await save();
      dialog.close();
    } catch (error) {
      problem.textContent = error.message;
    }
  });
}

/** Opens the form with an existing rule, or with the start of a new one. */
export function editRule(start = {}) {
  const rule = { ...NEW_RULE, ...start, fault: { ...NEW_RULE.fault, ...start.fault } };
  const dialog = byId('rule-dialog');
  const problem = h('p', { className: 'error', role: 'alert' });

  const number = (name, label, value, options = {}) => h('div', { className: 'field' },
    h('label', { htmlFor: `rule-${name}` }, label),
    h('input', { type: 'number', id: `rule-${name}`, name, value: value ?? '', step: 1, ...options }));

  const settings = {
    delay: h('div', { className: 'halves' },
      number('delayMs', 'Hold for (ms)', rule.fault.delayMs, { min: 0, max: 300000, required: true }),
      number('jitterMs', 'Vary by up to (ms)', rule.fault.jitterMs, { min: 0, max: 300000, required: true })),
    status: h('div', { className: 'halves' },
      number('statusCode', 'Status code', rule.fault.statusCode, { min: 400, max: 599, required: true }),
      number('retryAfterSeconds', 'Retry-After (s)', rule.fault.retryAfterSeconds, { min: 0, max: 3600, placeholder: 'Not sent' })),
    drip: number('bytesPerSecond', 'Bytes per second', rule.fault.bytesPerSecond, { min: 10, max: 1000000, required: true }),
    mangle: h('div', { className: 'field' },
      h('label', { htmlFor: 'rule-mangle' }, 'How'),
      h('select', { id: 'rule-mangle', name: 'mangle' }, Object.entries(MANGLES).map(([value, label]) =>
        h('option', { value, selected: value === rule.fault.mangle }, label)))),
  };

  const showSettings = (kind) => Object.entries(settings).forEach(([name, element]) => {
    element.hidden = name !== kind;
    element.querySelectorAll('input, select').forEach((input) => { input.disabled = name !== kind; });
  });

  const chanceOutput = h('output', { htmlFor: 'rule-chance' }, `${rule.chance}%`);

  const form = h('form', { method: 'dialog' },
    h('h2', { id: 'rule-dialog-title' }, rule.id ? 'Edit fault' : 'Add a fault'),
    h('fieldset', { className: 'field' },
      h('legend', {}, 'What goes wrong'),
      h('div', { className: 'kinds' }, Object.entries(KINDS).map(([kind, { label, note }]) => h('label', {},
        h('input', { type: 'radio', name: 'kind', value: kind, checked: kind === rule.fault.kind, onchange: () => showSettings(kind) }),
        h('span', {}, h('strong', {}, label), h('span', { className: 'note' }, note)))))),
    Object.values(settings),
    h('div', { className: 'pair' },
      h('div', { className: 'field' },
        h('label', { htmlFor: 'rule-method' }, 'Method'),
        h('select', { id: 'rule-method', name: 'method' }, METHODS.map((method) =>
          h('option', { value: method, selected: method === rule.method }, method === '*' ? 'Any' : method)))),
      h('div', { className: 'field' },
        h('label', { htmlFor: 'rule-path' }, 'Path'),
        h('input', { type: 'text', id: 'rule-path', name: 'path', value: rule.path, required: true, pattern: '/.*', spellcheck: false, title: 'Start the path with /', 'aria-describedby': 'rule-path-note' }),
        h('span', { className: 'note', id: 'rule-path-note' }, '* is one part of a path, ** is any number of parts.'))),
    h('div', { className: 'halves' },
      h('div', { className: 'field' },
        h('label', { htmlFor: 'rule-chance' }, 'How often: ', chanceOutput),
        h('input', { type: 'range', id: 'rule-chance', name: 'chance', min: 1, max: 100, value: rule.chance, oninput: (event) => { chanceOutput.value = `${event.target.value}%`; } })),
      number('maxHits', 'Stop after (hits)', rule.maxHits, { min: 1, placeholder: 'Never' })),
    h('div', { className: 'field' },
      h('label', { htmlFor: 'rule-name' }, 'Name'),
      h('input', { type: 'text', id: 'rule-name', name: 'name', value: rule.name, maxLength: 80, placeholder: 'Payments are down' })),
    problem,
    dialogFoot(dialog, rule.id ? 'Save' : 'Add fault'));

  submitTo(form, dialog, problem, () => {
    const changed = readForm(form, rule);
    return rule.id ? send('PUT', `/rules/${rule.id}`, changed) : send('POST', '/rules', changed);
  });

  showSettings(rule.fault.kind);
  dialog.replaceChildren(form);
  dialog.showModal();
}

function readForm(form, rule) {
  const data = Object.fromEntries(new FormData(form));
  const whole = (name) => (data[name] === undefined || data[name] === '' ? null : Number(data[name]));
  const kind = data.kind;
  const fault = { ...rule.fault, kind };
  if (kind === 'delay') Object.assign(fault, { delayMs: whole('delayMs'), jitterMs: whole('jitterMs') });
  if (kind === 'status') Object.assign(fault, { statusCode: whole('statusCode'), retryAfterSeconds: whole('retryAfterSeconds') });
  if (kind === 'drip') fault.bytesPerSecond = whole('bytesPerSecond');
  if (kind === 'mangle') fault.mangle = data.mangle;

  return {
    ...rule, fault, method: data.method, path: data.path, chance: whole('chance'), maxHits: whole('maxHits'),
    name: data.name.trim() || `${KINDS[kind].label} on ${data.path}`.slice(0, 80),
  };
}

/** A file to keep beside the code, for `run --rules` on a build server. The ids belong to this Gadbad only. */
export function saveRules(rules) {
  const kept = rules.map(({ rule: { id, ...rest } }) => rest);
  const url = URL.createObjectURL(new Blob([`${JSON.stringify(kept, null, 2)}\n`], { type: 'application/json' }));
  h('a', { href: url, download: 'faults.json' }).click();
  URL.revokeObjectURL(url);
}
