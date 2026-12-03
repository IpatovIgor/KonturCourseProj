import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import test from 'node:test'

const bash = process.env.BASH_PATH || 'bash'
const script = fileURLToPath(new URL('./apply-release.sh', import.meta.url)).replaceAll('\\', '/')

function runRelease(failApp = '') {
  const directory = mkdtempSync(join(tmpdir(), 'kontur-release-test-'))
  try {
    mkdirSync(join(directory, 'bin'))
    writeFileSync(join(directory, 'release.yaml'), 'kind: List\nitems: []\n')
    const commands = {
      kubectl: `#!/usr/bin/env bash
printf '%s\\n' "$*" >> "$RELEASE_TEST_LOG"
case "$*" in
  'config current-context') echo test-context ;;
  *' get -f '*) echo '{"items":[]}' ;;
  *"rollout status deployment/$RELEASE_TEST_FAIL_APP --timeout=300s") exit 1 ;;
esac
`,
      jq: '#!/usr/bin/env bash\ncat\n',
      curl: `#!/usr/bin/env bash
case "$*" in
  */api/*) printf 401 ;;
  *) printf 200 ;;
esac
`,
    }
    for (const [name, content] of Object.entries(commands)) {
      writeFileSync(join(directory, 'bin', name), content, { mode: 0o755 })
    }
    const result = spawnSync(bash, ['-c',
      'export PATH="$PWD/bin:$PATH"; bash "$1" release.yaml', 'test', script], {
      cwd: directory,
      env: {
        ...process.env,
        RELEASE_TEST_LOG: join(directory, 'commands.log').replaceAll('\\', '/'),
        RELEASE_TEST_FAIL_APP: failApp,
      },
      encoding: 'utf8',
      timeout: 60000,
    })
    assert.ifError(result.error)
    return {
      status: result.status,
      output: result.stdout + result.stderr,
      commands: readFileSync(join(directory, 'commands.log'), 'utf8').trim().split('\n'),
    }
  } finally {
    rmSync(directory, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 })
  }
}

test('release waits for Notifications and WebAPI before updating Worker', () => {
  const result = runRelease()
  assert.equal(result.status, 0, result.output)
  const rolloutCommands = result.commands.filter(command =>
    /apply .* -l app=|rollout status .*--timeout=300s/.test(command))
  assert.deepEqual(rolloutCommands.map(command => command.match(/(?:-l app=|deployment\/)(\w+)/)[1]), [
    'notifications', 'notifications', 'webapi', 'webapi', 'worker', 'worker', 'frontend', 'frontend',
  ])
})

test('failed WebAPI rollout stops release before Worker update and restores resources', () => {
  const result = runRelease('webapi')
  assert.equal(result.status, 1, result.output)
  assert.ok(result.commands.some(command => command.includes('deployment/webapi --timeout=300s')))
  assert.ok(result.commands.every(command => !command.includes('-l app=worker')))
  assert.ok(result.commands.some(command => / apply -f .*\/previous\.json$/.test(command)))
  assert.match(result.output, /Restoring the previous application resources/)
})
