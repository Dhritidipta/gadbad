/** A change that the server turned down. `fields` maps field names to messages. */
export class Rejected extends Error {
  constructor(message, fields = {}) {
    super(message);
    this.fields = fields;
  }
}

export async function get(path) {
  return read(await fetch(`/api${path}`));
}

/** For answers that are not JSON. */
export async function getText(path) {
  const response = await fetch(`/api${path}`);
  if (!response.ok) throw new Rejected(`Gadbad answered ${response.status}.`);
  return response.text();
}

export async function send(method, path, body) {
  const headers = { 'X-Gadbad-Client': 'dashboard' };
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  return read(await fetch(`/api${path}`, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) }));
}

async function read(response) {
  const text = await response.text();
  const data = text ? JSON.parse(text) : null;
  if (response.ok) return data;

  const fields = Object.fromEntries(Object.entries(data?.errors ?? {}).map(([name, messages]) => [name, messages[0]]));
  const message = Object.values(fields)[0] ?? data?.detail ?? (typeof data === 'string' ? data : `Gadbad answered ${response.status}.`);
  throw new Rejected(message, fields);
}
