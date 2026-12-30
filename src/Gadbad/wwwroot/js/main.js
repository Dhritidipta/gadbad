import { get, getText, send } from './api.js';
import { renderCoping } from './coping.js';
import { renderCoverage } from './coverage.js';
import { openDetail } from './detail.js';
import { byId, copy, toast } from './dom.js';
import { Graph } from './graph.js';
import { editRule, keepScene, renderRules, saveRules } from './rules.js';
import { TrafficTable } from './traffic.js';

const KEEP = 1000; // As many as the server keeps.
const exchanges = new Map();
let state;
let targetProblem = '';
let erasing = false;

const graph = new Graph(exchanges, openDetail);
const table = new TrafficTable(exchanges, openDetail);

/** Runs a function soon, and at most once per interval however often it is asked for. */
function throttled(interval, run) {
  let waiting = false;
  return () => {
    if (waiting) return;
    waiting = true;
    setTimeout(() => { waiting = false; run(); }, interval);
  };
}

const refreshTraffic = throttled(100, () => {
  table.render();
  renderChartHint();
});
const refreshCoping = throttled(400, async () => {
  const [incidents, coverage] = await Promise.all([get('/coping'), get('/coverage')]);
  renderCoping(incidents, openDetail);
  renderCoverage(coverage);
});
const refreshState = throttled(100, loadState);

function keep(exchange) {
  exchanges.set(exchange.id, exchange);
  while (exchanges.size > KEEP) exchanges.delete(exchanges.keys().next().value);
}

function listen() {
  const events = new EventSource('/api/events');
  events.addEventListener('ready', loadEverything);
  events.addEventListener('exchange', (event) => {
    const exchange = JSON.parse(event.data);
    keep(exchange);
    refreshTraffic();
    if (exchange.finishedMs !== null) refreshCoping();
    if (exchange.faults.length > 0 || state?.mode === 'record') refreshState();
  });
  events.addEventListener('settings', refreshState);
  events.addEventListener('cleared', () => { exchanges.clear(); refreshTraffic(); refreshCoping(); });
  events.addEventListener('error', () => {
    byId('target-note').textContent = 'Gadbad has stopped. Start it again and this page will reconnect.';
    byId('target-note').classList.add('error');
  });
}

async function loadEverything() {
  exchanges.clear();
  (await get('/traffic')).forEach(keep);
  await loadState();
  refreshTraffic();
  refreshCoping();
}

async function loadState() {
  state = await get('/state');
  byId('copy-proxy').textContent = state.proxyUrl.replace('http://', '');

  const target = byId('target');
  if (document.activeElement !== target) {
    target.value = state.target;
    byId('target-save').hidden = true;
  }
  showTargetNote();
  byId('target-demo').hidden = state.isDemo;

  document.querySelector(`input[name="mode"][value="${state.mode}"]`).checked = true;
  renderTapeNote();
  renderRules(state);

  const sample = byId('sample');
  sample.hidden = !state.isDemo;
  sample.textContent = state.sampleRunning ? 'Stop sample traffic' : 'Send sample traffic';
  sample.classList.toggle('primary', !state.sampleRunning && exchanges.size === 0);
  renderChartHint();
}

function showTargetNote() {
  const note = byId('target-note');
  const hint = state.isDemo ? 'This is a small demo API. Type the address of yours to use it instead.' : '';
  note.classList.toggle('error', targetProblem !== '');
  note.textContent = targetProblem || hint;
}

/** The first click asks, and the second erases, because a tape can't be brought back. */
async function eraseTape() {
  if (erasing) await send('DELETE', '/tape');
  erasing = !erasing;
  renderTapeNote();
}

function renderTapeNote() {
  if (state.tapeCount === 0) erasing = false;
  byId('erase-tape').hidden = state.tapeCount === 0;
  byId('erase-tape').textContent = erasing ? 'Click again to erase it for good' : 'Erase';
  const answers = `${state.tapeCount} ${state.tapeCount === 1 ? 'answer' : 'answers'} on the tape.`;
  const words = {
    live: state.tapeCount ? answers : '',
    record: `${answers} Use your app to add more.`,
    replay: state.tapeCount ? `${answers} Your API can be off.` : 'The tape is empty. Record something first.',
  };
  byId('tape-note').textContent = words[state.mode];
}

function renderChartHint() {
  const hint = byId('chart-empty');
  hint.hidden = exchanges.size > 0 || !state;
  if (hint.hidden) return;
  hint.textContent = state.isDemo
    ? 'Nothing on the line yet. Send sample traffic to watch a careful app and a careless one meet the same faults.'
    : `Nothing on the line yet. Point your app at ${state.proxyUrl} and use it.`;
}

async function connect(url) {
  try {
    await send('PUT', '/target', { url });
    targetProblem = '';
    byId('target').blur();
    toast(`Connected to ${url}.`);
  } catch (error) {
    targetProblem = error.message;
  }
  showTargetNote();
}

function setUpTabs() {
  const tabs = [byId('tab-coping'), byId('tab-coverage'), byId('tab-traffic')];
  const select = (chosen) => tabs.forEach((tab) => {
    const isChosen = tab === chosen;
    tab.setAttribute('aria-selected', isChosen);
    tab.tabIndex = isChosen ? 0 : -1;
    byId(tab.getAttribute('aria-controls')).hidden = !isChosen;
  });
  tabs.forEach((tab, index) => {
    tab.addEventListener('click', () => select(tab));
    tab.addEventListener('keydown', (event) => {
      if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
      const step = event.key === 'ArrowRight' ? 1 : -1;
      const other = tabs[(index + step + tabs.length) % tabs.length];
      select(other);
      other.focus();
    });
  });
}

function setUpControls() {
  byId('copy-proxy').addEventListener('click', () => copy(state.proxyUrl, 'the proxy address'));
  byId('target').addEventListener('input', (event) => {
    byId('target-save').hidden = event.target.value.trim() === state.target;
    targetProblem = '';
    showTargetNote();
  });
  byId('erase-tape').addEventListener('click', eraseTape);
  byId('erase-tape').addEventListener('blur', () => { erasing = false; renderTapeNote(); });
  byId('target-form').addEventListener('submit', (event) => { event.preventDefault(); connect(byId('target').value.trim()); });
  byId('target-demo').addEventListener('click', () => connect(state.demoUrl));
  byId('mode').addEventListener('change', (event) => send('PUT', '/mode', { mode: event.target.value }));
  byId('faults-on').addEventListener('change', (event) => send('PUT', '/faults', { on: event.target.checked }));
  byId('copy-report').addEventListener('click', async () => copy(await getText('/report'), 'the report'));
  byId('add-rule').addEventListener('click', () => editRule());
  byId('keep-scene').addEventListener('click', keepScene);
  byId('save-rules').addEventListener('click', () => saveRules(state.rules));
  byId('sample').addEventListener('click', () => send(state.sampleRunning ? 'DELETE' : 'POST', '/sample'));
  byId('clear').addEventListener('click', () => send('DELETE', '/traffic'));
  byId('pause').addEventListener('click', (event) => {
    const paused = graph.togglePause();
    event.target.textContent = paused ? 'Resume' : 'Pause';
    event.target.setAttribute('aria-pressed', paused);
  });
}

window.addEventListener('unhandledrejection', (event) => {
  event.preventDefault();
  console.warn(event.reason);
  toast(event.reason?.message === 'Failed to fetch' ? 'Gadbad is not answering. Is it still running?' : event.reason?.message ?? 'That did not work.');
});

setUpTabs();
setUpControls();
listen();
// A client that stays quiet has given up, and only the passing of time shows that.
setInterval(() => { if (exchanges.size > 0 && !document.hidden) refreshCoping(); }, 5000);
