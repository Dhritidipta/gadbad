import { byId, h, showList, svg } from './dom.js';
import { VERDICTS, duration, time } from './words.js';

const SHOWN = 60;
const ORDER = ['good', 'shaky', 'bad', 'watching'];

export function renderCoping(incidents, onOpen) {
  byId('coping-empty').hidden = incidents.length > 0;
  byId('report-foot').hidden = incidents.length === 0;
  byId('reports').replaceChildren(...summarise(incidents).map(reportRow));
  showList(byId('incidents'), incidents.slice(0, SHOWN), {
    key: (incident) => incident.id,
    signature: JSON.stringify,
    create: (incident) => incidentRow(incident, onOpen),
  });
}

function summarise(incidents) {
  const byClient = Map.groupBy(incidents, (incident) => incident.client || 'unnamed client');
  return [...byClient].sort(([a], [b]) => a.localeCompare(b)).map(([client, group]) => ({
    client,
    total: group.length,
    counts: ORDER.map((verdict) => [verdict, group.filter((incident) => incident.verdict === verdict).length]).filter(([, count]) => count > 0),
  }));
}

function reportRow({ client, total, counts }) {
  const bar = h('div', { className: 'bar', 'aria-hidden': 'true' }, counts.map(([verdict, count]) => {
    const part = h('span', { className: `verdict-${verdict}` });
    part.style.flex = `${count / total}`;
    return part;
  }));
  const words = counts.map(([verdict, count]) => `${count} ${VERDICTS[verdict].label}`).join(', ');
  return h('li', {}, h('span', { className: 'report-name' }, client), bar, h('span', { className: 'report-counts' }, words));
}

function incidentRow(incident, onOpen) {
  const { mark, label } = VERDICTS[incident.verdict];
  return h('li', {},
    h('div', {},
      h('h3', { className: `incident-head verdict-${incident.verdict}` },
        h('span', { className: 'mark', 'aria-hidden': 'true' }, mark), incident.headline),
      h('p', { className: 'incident-where' }, `${incident.method} ${incident.path}`),
      h('p', { className: 'incident-when' }, `${incident.client || 'unnamed client'}, ${time(incident.attempts[0].startedAt)}`),
      h('button', { type: 'button', className: 'link', onclick: () => onOpen(incident.id), 'aria-label': `Open the request ${incident.method} ${incident.path}, judged ${label}` }, 'Open the request')),
    h('div', {},
      attemptStrip(incident.attempts),
      h('ul', { className: 'findings' }, incident.findings.map((finding) =>
        h('li', {},
          h('span', { className: `mark verdict-${finding.verdict}`, 'aria-hidden': 'true' }, VERDICTS[finding.verdict].mark),
          finding.text)))));
}

/** Draws attempts along a line. The spaces between them are the pauses, to scale. */
function attemptStrip(attempts) {
  const width = 600;
  const inset = 10;
  const spacing = 16;
  const y = 16;
  const start = Date.parse(attempts[0].startedAt);
  const times = attempts.map((attempt) => {
    const from = Date.parse(attempt.startedAt) - start;
    return { from, to: from + (attempt.finishedMs ?? 0) };
  });
  const span = Math.max(1000, times.at(-1).to);
  // Attempts a millisecond apart would hide each other, so each one keeps a little room.
  const room = width - 2 * inset - spacing * attempts.length;
  const x = (ms, index) => inset + index * spacing + (ms / span) * room;

  const strip = svg('svg', { class: 'attempts', viewBox: `0 0 ${width} 40`, preserveAspectRatio: 'xMinYMid meet', role: 'img' });
  strip.setAttribute('aria-label', `${attempts.length} attempts over ${duration(times.at(-1).to)}`);
  strip.append(svg('line', { class: 'rail', x1: 0, x2: width, y1: y, y2: y }));

  attempts.forEach((attempt, index) => {
    const from = x(times[index].from, index);
    const to = x(times[index].to, index);
    if (to - from > 4) strip.append(svg('line', { class: 'took', x1: from, x2: to, y1: y, y2: y }));
    strip.append(markFor(attempt, to, y));

    const next = times[index + 1];
    const gap = next ? x(next.from, index + 1) - to : 0;
    if (gap > 60) {
      strip.append(svg('text', { x: to + gap / 2, y: y + 20, 'text-anchor': 'middle' }, duration(next.from - times[index].to)));
    }
  });
  return strip;
}

function markFor(attempt, x, y) {
  if (attempt.outcome === 'pending') return svg('circle', { class: 'flying', cx: x, cy: y, r: 5 });
  if (!attempt.isFailure) return svg('circle', { class: 'fine', cx: x, cy: y, r: 6 });
  return svg('path', { class: 'failed', d: `M${x - 5} ${y - 5}l10 10m0-10l-10 10` });
}
