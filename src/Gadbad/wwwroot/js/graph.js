import { byId } from './dom.js';
import { describeOutcome, duration, time } from './words.js';

const MS_PER_PIXEL = 18;
const LABEL_WIDTH = 84;
const LEG = 6; // The least width of a leg, so that a fast request still looks like a journey.
const LANES = 5; // Requests held at the same time sit side by side.
const LANE_GAP = 5;
const HIT_DISTANCE = 12;

/**
 * Draws requests the way railways plan trains: time runs across, places run down, and each request is a
 * line between your app, Gadbad and the API.
 */
export class Graph {
  #canvas = byId('graph');
  #tip = byId('graph-tip');
  #context = this.#canvas.getContext('2d');
  #exchanges;
  #colours;
  #pausedAt = null;
  #paths = [];
  #hovered = null;
  #stepped = matchMedia('(prefers-reduced-motion: reduce)');

  constructor(exchanges, onOpen) {
    this.#exchanges = exchanges;
    this.#readColours();
    matchMedia('(prefers-color-scheme: dark)').addEventListener('change', () => this.#readColours());
    new ResizeObserver(() => this.#resize()).observe(this.#canvas);
    this.#canvas.addEventListener('pointermove', (event) => this.#hover(event));
    this.#canvas.addEventListener('pointerleave', () => { this.#hovered = null; this.#tip.hidden = true; });
    this.#canvas.addEventListener('click', () => { if (this.#hovered) onOpen(this.#hovered); });
    document.fonts.ready.then(() => this.#frame());
  }

  togglePause() {
    this.#pausedAt = this.#pausedAt === null ? Date.now() : null;
    return this.#pausedAt !== null;
  }

  #readColours() {
    const style = getComputedStyle(document.documentElement);
    const read = (name) => style.getPropertyValue(`--${name}`).trim();
    this.#colours = Object.fromEntries(['ink', 'ink-soft', 'grid', 'rule', 'red', 'amber-mark', 'blue', 'sheet'].map((n) => [n, read(n)]));
  }

  #resize() {
    const scale = devicePixelRatio || 1;
    this.#canvas.width = this.#canvas.clientWidth * scale;
    this.#canvas.height = this.#canvas.clientHeight * scale;
    this.#context.setTransform(scale, 0, 0, scale, 0, 0);
    this.#draw();
  }

  #frame = () => {
    this.#draw();
    if (this.#stepped.matches) setTimeout(() => requestAnimationFrame(this.#frame), 1000);
    else requestAnimationFrame(this.#frame);
  };

  #draw() {
    const context = this.#context;
    const width = this.#canvas.clientWidth;
    const height = this.#canvas.clientHeight;
    const now = this.#pausedAt ?? Date.now();
    const place = {
      left: LABEL_WIDTH,
      right: width - 24,
      span: (width - 24 - LABEL_WIDTH) * MS_PER_PIXEL,
      app: 22,
      gadbad: Math.round(height * 0.46),
      api: height - 44,
      bottom: height,
    };
    place.x = (at) => place.right - (now - at) / MS_PER_PIXEL;

    context.clearRect(0, 0, width, height);
    this.#drawPaper(place, now);

    context.save();
    context.beginPath();
    context.rect(place.left, 0, width - place.left, height);
    context.clip();
    this.#paths = [];
    for (const exchange of this.#exchanges.values()) {
      const start = Date.parse(exchange.startedAt);
      const end = exchange.finishedMs === null ? now : start + exchange.finishedMs;
      if (end < now - place.span || start > now) continue;
      this.#drawExchange(exchange, start, place, now);
    }
    context.restore();
    this.#drawLabels(place);
  }

  #drawPaper(place, now) {
    const context = this.#context;
    for (let at = Math.ceil((now - place.span) / 1000) * 1000; at <= now; at += 1000) {
      const x = Math.round(place.x(at)) + 0.5;
      const major = at % 5000 === 0;
      this.#line([[x, place.app], [x, place.api + (major ? 8 : 0)]], major ? 'rule' : 'grid', 1);
      if (major && x > place.left + 24) {
        context.fillStyle = this.#colours['ink-soft'];
        context.font = '12px "Spline Sans Mono", monospace';
        context.textAlign = 'center';
        context.fillText(time(at), Math.min(x, place.right - 12), place.bottom - 12);
      }
    }
    for (const y of [place.app, place.gadbad, place.api]) this.#line([[place.left, y], [place.right + 24, y]], 'ink-soft', 1.5);
  }

  #drawLabels(place) {
    const context = this.#context;
    context.textAlign = 'right';
    context.fillStyle = this.#colours.ink;
    context.font = '600 14px Mukta, sans-serif';
    context.fillText('Your app', place.left - 10, place.app + 5);
    context.fillText('Gadbad', place.left - 10, place.gadbad + 5);
    context.fillText('API', place.left - 10, place.api + 5);
  }

  #drawExchange(exchange, start, place, now) {
    const at = (ms) => place.x(start + ms);
    const held = exchange.faults.some((fault) => fault.kind === 'delay');
    const lane = place.gadbad + ((exchange.id % LANES) - Math.floor(LANES / 2)) * LANE_GAP;
    const { outcome, forwardedMs, answeredMs, finishedMs } = exchange;
    const finished = finishedMs !== null;
    const colour = { bad: 'red', tape: 'blue' }[describeOutcome(exchange).tone] ?? 'ink';
    const weight = this.#hovered === exchange.id ? 4 : 2;
    const dash = outcome === 'replayed' ? [5, 3] : [];

    const points = [[at(0), place.app], [at(0) + LEG, lane]];
    const last = () => points.at(-1);
    const go = (x, y) => points.push([Math.max(x, last()[0]), y]);
    let cross = null;

    // Wait at Gadbad until the request leaves it, or until now.
    const leavesAt = forwardedMs ?? finishedMs ?? now - start;
    const arrived = last()[0];
    go(at(leavesAt) - (forwardedMs === null && finished ? LEG : 0), lane);
    const heldLine = [[arrived, lane], last()];

    if (forwardedMs !== null) {
      go(last()[0] + LEG, place.api);
      go(at(answeredMs ?? finishedMs ?? now - start) - 2 * LEG, place.api);
      if (answeredMs !== null) go(last()[0] + LEG, lane);
    }

    if (outcome === 'dropped' || outcome === 'answerLost') {
      cross = last();
    } else if (outcome === 'cutOff') {
      go(Math.max(at(finishedMs), last()[0] + LEG / 2), (lane + place.app) / 2);
      cross = last();
    } else if (outcome === 'clientGone') {
      cross = last();
    } else if (finished) {
      if (outcome === 'apiDown') go(last()[0] + LEG, lane);
      go(Math.max(at(finishedMs), last()[0] + LEG), place.app);
    } else if (answeredMs !== null) {
      go(at(now - start), lane);
    }

    if (held) this.#line(heldLine, 'amber-mark', weight + 5);
    this.#line(points, colour, weight, dash);
    if (cross) this.#cross(cross, colour);
    this.#paths.push({ id: exchange.id, points });
  }

  #line(points, colour, width, dash = []) {
    const context = this.#context;
    context.beginPath();
    points.forEach(([x, y], index) => (index === 0 ? context.moveTo(x, y) : context.lineTo(x, y)));
    context.strokeStyle = this.#colours[colour];
    context.lineWidth = width;
    context.lineJoin = 'round';
    context.setLineDash(dash);
    context.stroke();
    context.setLineDash([]);
  }

  #cross([x, y], colour) {
    const size = 5;
    // A gap in the paper keeps the cross clear of the line below it.
    this.#line([[x - size, y - size], [x + size, y + size]], 'sheet', 7);
    this.#line([[x + size, y - size], [x - size, y + size]], 'sheet', 7);
    this.#line([[x - size, y - size], [x + size, y + size]], colour, 3);
    this.#line([[x + size, y - size], [x - size, y + size]], colour, 3);
  }

  #hover(event) {
    const { offsetX: x, offsetY: y } = event;
    let nearest = { id: null, distance: HIT_DISTANCE };
    for (const { id, points } of this.#paths) {
      for (let i = 1; i < points.length; i++) {
        const distance = distanceToSegment(x, y, points[i - 1], points[i]);
        if (distance < nearest.distance) nearest = { id, distance };
      }
    }

    this.#hovered = nearest.id;
    this.#canvas.style.cursor = nearest.id ? 'pointer' : '';
    this.#tip.hidden = !nearest.id;
    if (!nearest.id) return;

    const exchange = this.#exchanges.get(nearest.id);
    const took = exchange.finishedMs === null ? '' : `, ${duration(exchange.finishedMs)}`;
    this.#tip.textContent = `${exchange.method} ${exchange.path}: ${describeOutcome(exchange).text}${took}`;
    this.#tip.style.left = `${Math.min(x + 14, this.#canvas.clientWidth - this.#tip.offsetWidth - 8)}px`;
    this.#tip.style.top = `${Math.min(y + 14, this.#canvas.clientHeight - this.#tip.offsetHeight - 4)}px`;
  }
}

function distanceToSegment(x, y, [x1, y1], [x2, y2]) {
  const dx = x2 - x1;
  const dy = y2 - y1;
  const lengthSquared = dx * dx + dy * dy;
  const along = lengthSquared === 0 ? 0 : Math.max(0, Math.min(1, ((x - x1) * dx + (y - y1) * dy) / lengthSquared));
  return Math.hypot(x - (x1 + along * dx), y - (y1 + along * dy));
}
