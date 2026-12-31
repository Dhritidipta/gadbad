import { byId, h } from './dom.js';
import { editRule } from './rules.js';
import { TROUBLES, VERDICTS } from './words.js';

let shown = '';

/** Draws the map of endpoints and trouble. An empty square is a button that prepares the missing fault. */
export function renderCoverage(rows) {
  // Rebuilding a table that has not changed would drop the focus from its buttons.
  const signature = JSON.stringify(rows.map(({ method, path, cells }) => [method, path, cells]));
  if (signature === shown) return;
  shown = signature;

  byId('coverage-note').hidden = rows.length === 0;
  byId('coverage-empty').hidden = rows.length > 0;
  byId('coverage').hidden = rows.length === 0;
  byId('coverage').replaceChildren(
    h('thead', {}, h('tr', {},
      h('th', { scope: 'col' }, 'Endpoint'),
      Object.values(TROUBLES).map(({ label }) => h('th', { scope: 'col' }, label)))),
    h('tbody', {}, rows.map(endpointRow)));
}

function endpointRow(row) {
  return h('tr', {},
    h('th', { scope: 'row' }, h('b', {}, row.method), ` ${row.path}`),
    Object.keys(TROUBLES).map((trouble) => h('td', {}, square(row, trouble))));
}

function square(row, trouble) {
  const cell = row.cells.find((candidate) => candidate.trouble === trouble);
  if (!cell) return h('span', { className: 'note' }, 'n/a');
  if (cell.times > 0) return triedMark(cell);
  return h('button', {
    type: 'button', className: 'link', 'aria-label': `Try "${TROUBLES[trouble].label}" on ${row.method} ${row.path}`,
    onclick: () => editRule({ method: row.method, path: row.path, maxHits: 1, fault: TROUBLES[trouble].fault }),
  }, 'Try it');
}

function triedMark({ times, verdict }) {
  const count = `${times} ${times === 1 ? 'time' : 'times'}`;
  if (!verdict) return h('span', {}, count);
  const { mark, label } = VERDICTS[verdict];
  return h('span', { className: `verdict-${verdict}` },
    h('span', { className: 'mark', 'aria-hidden': 'true' }, mark), ` ${label}, `, h('span', { className: 'note' }, count));
}
