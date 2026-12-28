/** Creates an element. Text is always set as text, never as HTML, because captured traffic can't be trusted. */
export function h(tag, properties = {}, ...children) {
  const element = document.createElement(tag);
  setAll(element, properties);
  element.append(...children.flat().filter((child) => child !== null && child !== undefined && child !== false));
  return element;
}

export function svg(tag, attributes = {}, ...children) {
  const element = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value);
  element.append(...children);
  return element;
}

/**
 * Makes a list show `items`, and rebuilds only the rows whose signature changed. Live data arrives several
 * times a second, and replacing a row would drop its focus or swallow a click that was under way.
 */
export function showList(list, items, { key, signature, create }) {
  const old = new Map([...list.children].map((row) => [row.listKey, row]));
  const rows = items.map((item) => {
    const mark = signature(item);
    const known = old.get(key(item));
    if (known?.listSignature === mark) return known;
    const row = create(item);
    row.listKey = key(item);
    row.listSignature = mark;
    return row;
  });

  const wanted = new Set(rows);
  for (const row of [...list.children]) if (!wanted.has(row)) row.remove();
  rows.forEach((row, index) => {
    if (list.children[index] !== row) list.insertBefore(row, list.children[index] ?? null);
  });
}

export const byId = (id) => document.getElementById(id);

function setAll(element, properties) {
  for (const [name, value] of Object.entries(properties)) {
    if (value === undefined || value === null) continue;
    if (name in element && !name.includes('-')) element[name] = value;
    else element.setAttribute(name, value);
  }
}

let hideToast;

/** Shows a short message at the bottom of the page, with an optional way back. */
export function toast(message, undo) {
  const box = byId('toast');
  box.replaceChildren(h('span', {}, message));
  if (undo) {
    box.append(h('button', { type: 'button', className: 'link', onclick: () => { box.hidden = true; undo(); } }, 'Undo'));
  }
  box.hidden = false;
  clearTimeout(hideToast);
  hideToast = setTimeout(() => { box.hidden = true; }, undo ? 10000 : 4000);
}

export async function copy(text, what) {
  try {
    await navigator.clipboard.writeText(text);
    toast(`Copied ${what}.`);
  } catch {
    toast('The browser did not allow copying.');
  }
}
