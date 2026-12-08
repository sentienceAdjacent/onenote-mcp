#!/usr/bin/env node
// Keeps the site's install commands in step with README.md (docs site design, "README changes in scope").
//
// A command is an inline code span, or a line of a fenced code block, that starts with one of PREFIXES.
// - The commands in README "For agents installing this" must be exactly the commands on the For agents page.
// - Every command on the desktop app, Claude Code, For developers and privacy pages must appear in README
//   "Install" (which holds "Uninstall").
// Exits 0 when they agree, 1 naming each command and the file it is missing from, 2 on a missing file or section.
// No dependencies: runs with plain Node.

import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

export const PREFIXES = ['claude ', '/plugin ', '$release', 'foreach', 'Invoke-', '(Get-FileHash', 'git clone', 'dotnet ', 'explorer.exe', '& "'];

const FENCE = /^\s*(`{3,}|~{3,})/;

function isCommand(text) {
  return PREFIXES.some((p) => text.startsWith(p));
}

/** Text with CRLF and CR turned into LF. */
export function normalise(text) {
  return text.replace(/\r\n?/g, '\n');
}

/** Drops a leading --- frontmatter block. */
function withoutFrontmatter(text) {
  const match = /^---\n[\s\S]*?\n---\n/.exec(text);
  return match ? text.slice(match[0].length) : text;
}

/** The commands in a Markdown or MDX text, in order, each once. */
export function commandsIn(markdown) {
  const found = [];
  const add = (c) => {
    if (isCommand(c) && !found.includes(c)) found.push(c);
  };
  let fence = null;
  let prose = [];
  const flushProse = () => {
    // Inline code spans: a run of N backticks up to the next run of exactly N (CommonMark), trimmed of one space each side.
    const text = prose.join('\n');
    const span = /(`+)([\s\S]*?[^`])\1(?!`)/g;
    let m;
    while ((m = span.exec(text))) {
      let code = m[2].replace(/\n/g, ' ');
      if (code.length > 2 && code.startsWith(' ') && code.endsWith(' ')) code = code.slice(1, -1);
      add(code.trim());
    }
    prose = [];
  };
  for (const line of normalise(markdown).split('\n')) {
    const open = FENCE.exec(line);
    if (fence) {
      if (open && open[1][0] === fence[0] && open[1].length >= fence.length && line.trim() === open[1]) {
        fence = null;
        continue;
      }
      add(line.trim());
      continue;
    }
    if (open) {
      flushProse();
      fence = open[1];
      continue;
    }
    if (line.trim() === '') flushProse();
    else prose.push(line);
  }
  flushProse();
  return found;
}

/** The text of the "## <title>" section of a Markdown text, up to the next "## " heading; null when absent. */
export function section(markdown, title) {
  const lines = normalise(markdown).split('\n');
  const start = lines.findIndex((l) => l.trim() === '## ' + title);
  if (start < 0) return null;
  let end = lines.length;
  for (let i = start + 1; i < lines.length; i++) {
    if (/^## /.test(lines[i])) {
      end = i;
      break;
    }
  }
  return lines.slice(start + 1, end).join('\n');
}

export const README_AGENTS = 'For agents installing this';
export const README_INSTALL = 'Install';

/**
 * Compares the texts. installPages is [{ name, text }]. Returns a list of problems, each naming the command
 * and the file it is missing from; empty when they agree. Throws when a README section is missing.
 */
export function compare({ readme, readmeName = 'README.md', agents, agentsName = 'for-agents.md', installPages }) {
  const agentsSection = section(readme, README_AGENTS);
  const installSection = section(readme, README_INSTALL);
  if (agentsSection === null) throw new Error(readmeName + ' has no "## ' + README_AGENTS + '" section');
  if (installSection === null) throw new Error(readmeName + ' has no "## ' + README_INSTALL + '" section');

  const problems = [];
  const readmeAgents = commandsIn(agentsSection);
  const pageAgents = commandsIn(withoutFrontmatter(normalise(agents)));
  for (const c of readmeAgents) {
    if (!pageAgents.includes(c)) problems.push(agentsName + ' is missing ' + JSON.stringify(c) + ' (in ' + readmeName + ' "' + README_AGENTS + '")');
  }
  for (const c of pageAgents) {
    if (!readmeAgents.includes(c)) problems.push(readmeName + ' "' + README_AGENTS + '" is missing ' + JSON.stringify(c) + ' (on ' + agentsName + ')');
  }
  const readmeInstall = commandsIn(installSection);
  for (const page of installPages) {
    for (const c of commandsIn(withoutFrontmatter(normalise(page.text)))) {
      if (!readmeInstall.includes(c)) problems.push(readmeName + ' "' + README_INSTALL + '" is missing ' + JSON.stringify(c) + ' (on ' + page.name + ')');
    }
  }
  return problems;
}

const here = path.dirname(fileURLToPath(import.meta.url));
const repo = path.resolve(here, '..', '..');
const docs = path.join(repo, 'site', 'src', 'content', 'docs');

export const FILES = {
  readme: path.join(repo, 'README.md'),
  agents: path.join(docs, 'for-agents.md'),
  installPages: [
    path.join(docs, 'install', 'desktop-app.mdx'),
    path.join(docs, 'install', 'claude-code.md'),
    path.join(docs, 'install', 'for-developers.md'),
    path.join(docs, 'privacy.md'),
  ],
};

function main() {
  const rel = (p) => path.relative(repo, p).split(path.sep).join('/');
  let problems;
  try {
    problems = compare({
      readme: readFileSync(FILES.readme, 'utf8'),
      readmeName: rel(FILES.readme),
      agents: readFileSync(FILES.agents, 'utf8'),
      agentsName: rel(FILES.agents),
      installPages: FILES.installPages.map((p) => ({ name: rel(p), text: readFileSync(p, 'utf8') })),
    });
  } catch (error) {
    console.error('check-install-commands: ' + (error instanceof Error ? error.message : String(error)));
    process.exit(2);
  }
  if (problems.length > 0) {
    console.error('The site and README.md disagree on install commands:');
    for (const p of problems) console.error('- ' + p);
    process.exit(1);
  }
  console.log('Install commands agree between README.md and the site.');
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) main();
