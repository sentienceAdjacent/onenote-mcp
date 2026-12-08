// Tests for check-install-commands.mjs: node --test scripts/
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { commandsIn, compare, section } from './check-install-commands.mjs';

const README = [
  '# Project',
  '',
  '## Install',
  '',
  '```text',
  '/plugin marketplace add example/plugins',
  '/plugin install tool@example',
  '```',
  '',
  '### Uninstall',
  '',
  'Run `claude plugin uninstall tool@example`.',
  '',
  '## For agents installing this',
  '',
  '1. Run `claude plugin marketplace add example/plugins` and then `claude plugin install tool@example`.',
  '2. Check it with `get_hierarchy`.',
  '',
  '## Files it uses',
  '',
  'Outside both sections: `claude plugin list`.',
].join('\r\n');

const AGENTS = ['---', 'title: For agents', '---', '', '- `claude plugin marketplace add example/plugins`', '- `claude plugin install tool@example`', ''].join('\n');
const INSTALL = { name: 'claude-code.md', text: ['---', 'title: x', '---', '', '```text', '/plugin marketplace add example/plugins', '/plugin install tool@example', '```', '', 'Remove it: `claude plugin uninstall tool@example`.'].join('\n') };

test('finds commands in code spans and fenced lines, CRLF or not, and skips other code', () => {
  assert.deepEqual(commandsIn(section(README, 'Install')), [
    '/plugin marketplace add example/plugins',
    '/plugin install tool@example',
    'claude plugin uninstall tool@example',
  ]);
  assert.deepEqual(commandsIn('Use `get_hierarchy` and `dotnet --list-sdks`.'), ['dotnet --list-sdks']);
  assert.deepEqual(commandsIn('```powershell\n    Invoke-WebRequest x\n$other = 1\n```'), ['Invoke-WebRequest x']);
});

test('a section runs to the next level-2 heading and is null when absent', () => {
  assert.ok(section(README, 'Install').includes('### Uninstall'));
  assert.ok(!section(README, 'Install').includes('For agents'));
  assert.equal(section(README, 'Nope'), null);
});

test('agree: no problems', () => {
  assert.deepEqual(compare({ readme: README, agents: AGENTS, installPages: [INSTALL] }), []);
});

test('README-only: a README agent command missing from the page is named with the page', () => {
  const agents = AGENTS.replace('- `claude plugin install tool@example`\n', '');
  const problems = compare({ readme: README, agents, installPages: [INSTALL] });
  assert.equal(problems.length, 1);
  assert.match(problems[0], /^for-agents\.md is missing "claude plugin install tool@example"/);
});

test('site-only: an agent-page command missing from the README is named with the README', () => {
  const agents = AGENTS + '- `claude plugin update tool@example`\n';
  const problems = compare({ readme: README, agents, installPages: [INSTALL] });
  assert.equal(problems.length, 1);
  assert.match(problems[0], /^README\.md "For agents installing this" is missing "claude plugin update tool@example"/);
});

test('site-only: an install-page command missing from README Install is named with the README and the page', () => {
  const page = { name: 'desktop-app.mdx', text: INSTALL.text + '\n\nThen `/plugin marketplace update example`.' };
  const problems = compare({ readme: README, agents: AGENTS, installPages: [page] });
  assert.equal(problems.length, 1);
  assert.match(problems[0], /README\.md "Install" is missing "\/plugin marketplace update example" \(on desktop-app\.mdx\)/);
});

test('a changed command shows on both sides', () => {
  const readme = README.replace('`claude plugin install tool@example`', '`claude plugin install tool@example --scope user`');
  const problems = compare({ readme, agents: AGENTS, installPages: [INSTALL] });
  assert.equal(problems.length, 2);
});

test('a missing README section throws', () => {
  assert.throws(() => compare({ readme: '# x\n\n## Install\n', agents: AGENTS, installPages: [] }), /For agents installing this/);
});

test('the real README and site agree (the CLI exits 0)', () => {
  const script = fileURLToPath(new URL('./check-install-commands.mjs', import.meta.url));
  const run = spawnSync(process.execPath, [script], { encoding: 'utf8' });
  assert.equal(run.status, 0, run.stderr);
});
