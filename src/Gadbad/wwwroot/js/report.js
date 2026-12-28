import { VERDICTS, duration } from './words.js';

const EXAMPLES = 10;

/** Writes the judgements as Markdown, ready for a pull request or an issue. */
export function writeReport(incidents, rules) {
  const byClient = Map.groupBy(incidents, (incident) => incident.client || 'unnamed client');
  const lines = ['## How the app coped with failures', ''];

  const inUse = rules.filter(({ rule, hits }) => rule.enabled && hits > 0);
  if (inUse.length > 0) {
    lines.push('Faults used:', '', ...inUse.map(({ rule, hits }) =>
      `- ${escape(rule.name)}: ${rule.chance}% of ${rule.method === '*' ? 'any method' : rule.method} \`${rule.path}\`, struck ${hits} times`), '');
  }

  lines.push('| Client | Good | Shaky | Bad |', '| --- | --- | --- | --- |');
  for (const [client, group] of byClient) {
    const count = (verdict) => group.filter((incident) => incident.verdict === verdict).length;
    lines.push(`| ${escape(client)} | ${count('good')} | ${count('shaky')} | ${count('bad')} |`);
  }

  const problems = incidents.filter((incident) => incident.verdict === 'bad' || incident.verdict === 'shaky');
  if (problems.length > 0) {
    lines.push('', '### What to look at', '');
    for (const incident of problems.slice(0, EXAMPLES)) {
      const first = incident.attempts[0];
      const last = incident.attempts.at(-1);
      const span = Date.parse(last.startedAt) + (last.finishedMs ?? 0) - Date.parse(first.startedAt);
      lines.push(`- **${incident.headline}** \`${incident.method} ${incident.path}\` (${escape(incident.client || 'unnamed client')}, ${incident.attempts.length} attempts in ${duration(span)})`);
      lines.push(...incident.findings.filter((finding) => finding.verdict === 'bad' || finding.verdict === 'shaky')
        .map((finding) => `  - ${VERDICTS[finding.verdict].label}: ${finding.text}`));
    }
    if (problems.length > EXAMPLES) lines.push('', `And ${problems.length - EXAMPLES} more.`);
  }

  return `${lines.join('\n')}\n`;
}

const escape = (text) => text.replace(/[\\|*_`[\]<>]/g, '\\$&');
