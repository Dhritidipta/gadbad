import { byId, h, showList } from './dom.js';
import { describeOutcome, duration, time } from './words.js';

const SHOWN = 200;

/** The list of requests, newest first. */
export class TrafficTable {
  #exchanges;
  #onOpen;

  constructor(exchanges, onOpen) {
    this.#exchanges = exchanges;
    this.#onOpen = onOpen;
    byId('search').addEventListener('input', () => this.render());
    byId('only-trouble').addEventListener('change', () => this.render());
  }

  render() {
    const search = byId('search').value.trim().toLowerCase();
    const onlyTrouble = byId('only-trouble').checked;
    const matches = [...this.#exchanges.values()].reverse().filter((exchange) =>
      (!onlyTrouble || exchange.isFailure || exchange.faults.length > 0)
      && `${exchange.method} ${exchange.path}${exchange.query} ${exchange.client}`.toLowerCase().includes(search)).slice(0, SHOWN);

    showList(byId('traffic'), matches, {
      key: (exchange) => exchange.id,
      signature: (exchange) => `${exchange.outcome} ${exchange.status} ${exchange.forwardedMs} ${exchange.finishedMs}`,
      create: (exchange) => this.#row(exchange),
    });

    const empty = byId('traffic-empty');
    empty.hidden = matches.length > 0;
    empty.textContent = this.#exchanges.size === 0
      ? 'No requests yet. Point your app at the proxy address at the top of the page.'
      : 'No requests match the filter.';
  }

  #row(exchange) {
    const { text, tone } = describeOutcome(exchange);
    const open = () => this.#onOpen(exchange.id);
    return h('tr', { onclick: open },
      h('td', {}, time(exchange.startedAt)),
      h('td', {},
        h('button', { type: 'button', className: 'request-open', onclick: (event) => { event.stopPropagation(); open(); } },
          h('b', {}, exchange.method), ` ${exchange.path}${exchange.query}`),
        h('span', { className: 'request-client' }, exchange.client)),
      h('td', { className: tone ? `tone-${tone}` : '' }, text),
      h('td', { className: 'number' }, duration(exchange.finishedMs)));
  }
}
