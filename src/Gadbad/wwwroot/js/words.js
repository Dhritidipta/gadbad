/** Turns data into the words and marks that the page shows. */

export const KINDS = {
  delay: { label: 'Delay', note: 'Hold the request first.' },
  status: { label: 'Error status', note: 'The API never sees it.' },
  drop: { label: 'Drop', note: 'Close without an answer.' },
  loseAnswer: { label: 'Lose the answer', note: 'The API does the work, your app never hears.' },
  cutOff: { label: 'Cut off', note: 'Send half the answer.' },
  drip: { label: 'Slow drip', note: 'Send it a little at a time.' },
  mangle: { label: 'Mangle JSON', note: 'Valid, but not as expected.' },
};

export const MANGLES = {
  nulls: 'Turn some values into null',
  missingFields: 'Leave some fields out',
  emptyLists: 'Empty some lists',
  numbersAsText: 'Send some numbers as text',
};

export const VERDICTS = {
  bad: { mark: '×', label: 'bad' },
  shaky: { mark: '!', label: 'shaky' },
  good: { mark: '✓', label: 'good' },
  watching: { mark: '…', label: 'in progress' },
};

/** The kinds of trouble on the map, each with the fault that the page suggests for it. */
export const TROUBLES = {
  slow: { label: 'Slow', fault: { kind: 'delay', delayMs: 15000 } },
  error: { label: 'Error', fault: { kind: 'status', statusCode: 503, retryAfterSeconds: 2 } },
  noAnswer: { label: 'No answer', fault: { kind: 'drop' } },
  lostAnswer: { label: 'Answer lost', fault: { kind: 'loseAnswer' } },
  oddData: { label: 'Odd data', fault: { kind: 'mangle', mangle: 'nulls' } },
};

export function duration(ms) {
  if (ms === null || ms === undefined) return '';
  if (ms < 1000) return `${Math.round(ms)} ms`;
  return `${(ms / 1000).toFixed(ms < 10000 ? 1 : 0)} s`;
}

const clock = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' });
export const time = (date) => clock.format(new Date(date));

export function describeFault(fault) {
  switch (fault.kind) {
    case 'delay':
      return fault.jitterMs
        ? `Hold for ${duration(Math.max(0, fault.delayMs - fault.jitterMs))} to ${duration(fault.delayMs + fault.jitterMs)}`
        : `Hold for ${duration(fault.delayMs)}`;
    case 'status':
      return `Answer ${fault.statusCode}${fault.retryAfterSeconds === null ? '' : `, retry after ${fault.retryAfterSeconds} s`}`;
    case 'drop': return 'Close the connection without an answer';
    case 'loseAnswer': return 'Let the API answer, then lose it';
    case 'cutOff': return 'Close the connection halfway through';
    case 'drip': return `Send ${fault.bytesPerSecond} bytes a second`;
    default: return MANGLES[fault.mangle];
  }
}

/** Says what became of an exchange, and in which tone. */
export function describeOutcome(exchange) {
  const names = exchange.faults.map((fault) => fault.name).join(', ');
  const because = names ? ` by "${names}"` : '';
  switch (exchange.outcome) {
    case 'pending': return { text: exchange.forwardedMs === null ? 'Waiting' : 'Waiting for the API', tone: '' };
    case 'refused': return { text: `Refused with ${exchange.status}${because}`, tone: 'bad' };
    case 'dropped': return { text: `Dropped${because}`, tone: 'bad' };
    case 'answerLost': return { text: `The API answered ${exchange.lostStatus}, and the answer was lost${because}`, tone: 'bad' };
    case 'cutOff': return { text: `Cut off${because}`, tone: 'bad' };
    case 'apiDown': return { text: 'The API did not answer', tone: 'bad' };
    case 'clientGone': return { text: `Client stopped waiting${names ? ` during "${names}"` : ''}`, tone: 'bad' };
    case 'notOnTape': return { text: 'Not on the tape', tone: 'bad' };
    case 'replayed': return { text: `${exchange.status} from the tape${names ? `, after "${names}"` : ''}`, tone: 'tape' };
    default:
      if (names) return { text: `${exchange.status} after "${names}"`, tone: exchange.isFailure ? 'bad' : 'held' };
      return { text: `${exchange.status}`, tone: exchange.isFailure ? 'bad' : '' };
  }
}
