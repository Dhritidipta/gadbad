import { get, send } from './api.js';
import { byId, copy, h, toast } from './dom.js';
import { editRule } from './rules.js';
import { describeOutcome, duration } from './words.js';

export async function openDetail(id) {
  let view;
  try {
    view = await get(`/traffic/${id}`);
  } catch {
    toast('That request is no longer kept.');
    return;
  }

  const { exchange, detail, snippets, canResend } = view;
  const dialog = byId('detail');
  const close = () => dialog.close();

  dialog.replaceChildren(
    h('div', { className: 'drawer-head' },
      h('h2', { id: 'detail-title' }, `${exchange.method} ${exchange.path}${exchange.query}`),
      h('button', { type: 'button', className: 'button quiet', onclick: close }, 'Close')),
    h('ol', { className: 'story' }, story(exchange).map(([at, text]) =>
      h('li', {}, h('span', { className: 'at' }, duration(at)), h('span', {}, text)))),
    h('div', { className: 'dialog-foot' },
      h('button', { type: 'button', className: 'button', disabled: !canResend, onclick: () => resend(id) }, 'Send again'),
      h('button', { type: 'button', className: 'button', onclick: () => { close(); editRule({ method: exchange.method, path: exchange.path }); } }, 'Add a fault here'),
      h('button', { type: 'button', className: 'link', onclick: () => copy(snippets.cSharp, 'as C#') }, 'Copy as C#'),
      h('button', { type: 'button', className: 'link', onclick: () => copy(snippets.powerShell, 'as PowerShell') }, 'Copy as PowerShell'),
      h('button', { type: 'button', className: 'link', onclick: () => copy(snippets.curl, 'as curl') }, 'Copy as curl')),
    ...part('Answer', detail.responseHeaders, detail.responseBody),
    ...part('Request', detail.requestHeaders, detail.requestBody));

  if (!dialog.open) dialog.showModal();
  dialog.scrollTop = 0;
}

async function resend(id) {
  toast('Sending it again.');
  try {
    await send('POST', `/traffic/${id}/resend`);
  } catch (error) {
    toast(error.message);
  }
}

/** Tells what happened to a request, step by step. */
function story(exchange) {
  const steps = [[0, `${exchange.client || 'The client'} asked.`]];
  for (const fault of exchange.faults) steps.push([0, `The fault "${fault.name}" struck.`]);
  if (exchange.forwardedMs !== null) steps.push([exchange.forwardedMs, 'Gadbad passed it to the API.']);
  if (exchange.answeredMs !== null) steps.push([exchange.answeredMs, 'The API began to answer.']);
  if (exchange.finishedMs !== null) steps.push([exchange.finishedMs, `${describeOutcome(exchange).text}.`]);
  return steps;
}

function part(title, headers, body) {
  return [
    h('h3', {}, title),
    headers.length === 0
      ? h('p', { className: 'note' }, 'There was none.')
      : h('dl', { className: 'headers' }, headers.map(({ key, value }) => h('div', {}, h('dt', {}, key), h('dd', {}, value)))),
    bodyBlock(body),
  ];
}

function bodyBlock({ text, length, truncated }) {
  if (length === 0) return null;
  if (text === null) return h('p', { className: 'note' }, `${length} bytes that are not text.`);
  return h('div', {},
    h('pre', { tabIndex: 0 }, truncated ? text : pretty(text)),
    truncated && h('p', { className: 'note' }, `The first part of ${length} bytes.`));
}

function pretty(text) {
  try {
    return JSON.stringify(JSON.parse(text), null, 2);
  } catch {
    return text;
  }
}
