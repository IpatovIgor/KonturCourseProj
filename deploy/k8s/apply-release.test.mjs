import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { createServer } from 'node:http'
import { mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import test from 'node:test'

const bash = process.env.BASH_PATH || 'bash'
const script = fileURLToPath(new URL('./apply-release.sh', import.meta.url)).replaceAll('\\', '/')

async function runRelease(failApp = '', baseUrl) {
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
      if (name === 'curl' && baseUrl) continue
      writeFileSync(join(directory, 'bin', name), content, { mode: 0o755 })
    }
    const releaseScript = baseUrl ? join(directory, 'apply-release.sh').replaceAll('\\', '/') : script
    if (baseUrl) {
      writeFileSync(releaseScript, readFileSync(script, 'utf8')
        .replace('base_url=https://habit-tracker.duckdns.org', `base_url=${baseUrl}`))
    }
    const result = await new Promise((resolve, reject) => {
      const child = spawn(bash, ['-c',
        'export PATH="$PWD/bin:$PATH"; bash "$1" release.yaml', 'test', releaseScript], {
        cwd: directory,
        env: {
          ...process.env,
          RELEASE_TEST_LOG: join(directory, 'commands.log').replaceAll('\\', '/'),
          RELEASE_TEST_FAIL_APP: failApp,
        },
        timeout: 60000,
      })
      let output = ''
      child.stdout.on('data', data => { output += data })
      child.stderr.on('data', data => { output += data })
      child.once('error', reject)
      child.once('close', status => resolve({ status, output }))
    })
    return {
      status: result.status,
      output: result.output,
      commands: readFileSync(join(directory, 'commands.log'), 'utf8').trim().split('\n'),
    }
  } finally {
    rmSync(directory, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 })
  }
}

test('release waits for Notifications and WebAPI before updating Worker', async () => {
  const result = await runRelease()
  assert.equal(result.status, 0, result.output)
  const rolloutCommands = result.commands.filter(command =>
    /apply .* -l app=|rollout status .*--timeout=300s/.test(command))
  assert.deepEqual(rolloutCommands.map(command => command.match(/(?:-l app=|deployment\/)(\w+)/)[1]), [
    'notifications', 'notifications', 'webapi', 'webapi', 'worker', 'worker', 'frontend', 'frontend',
  ])
})

test('failed WebAPI rollout stops release before Worker update and restores resources', async () => {
  const result = await runRelease('webapi')
  assert.equal(result.status, 1, result.output)
  assert.ok(result.commands.some(command => command.includes('deployment/webapi --timeout=300s')))
  assert.ok(result.commands.every(command => !command.includes('-l app=worker')))
  assert.ok(result.commands.some(command => / apply -f .*\/previous\.json$/.test(command)))
  assert.match(result.output, /Restoring the previous application resources/)
})

test('HTTP smoke retries a transient gateway error with a response body', async () => {
  let frontendRequests = 0
  const server = createServer((request, response) => {
    if (request.url === '/') {
      response.writeHead(++frontendRequests === 1 ? 502 : 200)
      response.end(frontendRequests === 1 ? 'Bad Gateway' : 'Ready')
    } else {
      response.writeHead(401)
      response.end('Unauthorized')
    }
  })
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  try {
    const result = await runRelease('', `http://127.0.0.1:${server.address().port}`)
    assert.equal(result.status, 0, result.output)
    assert.equal(frontendRequests, 2)
    assert.doesNotMatch(result.output, /Restoring the previous application resources/)
  } finally {
    await new Promise(resolve => server.close(resolve))
  }
})

test('HTTP smoke rejects an unexpected status and restores the previous release', async () => {
  const server = createServer((_request, response) => {
    response.writeHead(403)
    response.end('Forbidden')
  })
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  try {
    const result = await runRelease('', `http://127.0.0.1:${server.address().port}`)
    assert.equal(result.status, 1, result.output)
    assert.match(result.output, /Expected HTTP 200 for the frontend, got 403/)
    assert.ok(result.commands.some(command => / apply -f .*\/previous\.json$/.test(command)))
  } finally {
    await new Promise(resolve => server.close(resolve))
  }
})
