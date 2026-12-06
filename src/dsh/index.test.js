import assert from 'node:assert/strict'
import { execFile } from 'node:child_process'
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import test from 'node:test'
import { apply } from './index.js'

function setup(config, cwd, execute, sandboxMode = 'workspace-write') {
  const tools = new Map()
  const skills = []
  const ctx = {
    tools: { register: definition => tools.set(definition.name, definition) },
    skills: { register: definition => skills.push(definition) },
    workingDirectory: { ensure: async () => cwd },
    shell: { sandboxMode, resolve: request => request, execute },
    get: service => service === 'sandboxPolicy' ? {
      resolve: ({ session }) => ({ mode: sandboxMode, workspaceRoot: cwd, sessionId: session?.id }),
    } : undefined,
  }
  apply(ctx, config)
  return {
    tools,
    skills,
    call: async (name, args) => JSON.parse(await tools.get(name).execute(args, {
      agent: { session: { id: 'map-session' } },
      signal: new AbortController().signal,
    })),
  }
}

test('registers the bundled skill and dedicated tools, and uses the session policy', async () => {
  const cwd = resolve('example workspace')
  const dllPath = resolve("example's path/wae-cli.dll")
  const patch = { version: 1, operations: [] }
  let request
  const host = setup({ dllPath }, cwd, async args => {
    request = args
    return { result: async () => ({
      stdout: { text: '{"protocolVersion":1,"ok":false,"error":null,"data":{"issues":[]}}' },
      exitCode: 3,
    }) }
  })

  assert.deepEqual([...host.tools.keys()], ['wae_inspect', 'wae_catalog', 'wae_validate', 'wae_patch_schema', 'wae_apply'])
  assert.equal(host.skills[0].name, 'wae-cli')
  assert.match(host.skills[0].content, /Preview, apply, and verify/)
  assert.match(host.skills[0].content, /Package and playtest a campaign with video/)
  assert.match(host.skills[0].content, /0xE000/)
  assert.equal((await host.call('wae_apply', { map_path: '--map.yrm', patch })).exitCode, 3)
  assert.equal(request.workdir, cwd)
  assert.equal(request.sandboxPolicy.sessionId, 'map-session')
  assert.equal(request.stdin, JSON.stringify(patch))
  if (process.platform === 'win32') assert.match(request.command, new RegExp(Buffer.from('--dry-run').toString('base64')))
  else assert.match(request.command, /'--dry-run' '--' '--map\.yrm'/)

  await host.call('wae_apply', { map_path: 'map.yrm', patch, dry_run: false, output_path: 'edited.yrm' })
  assert.doesNotMatch(request.command, /--dry-run/)
  if (process.platform === 'win32') assert.match(request.command, new RegExp(Buffer.from('edited.yrm').toString('base64')))
  else assert.match(request.command, /'--output' 'edited\.yrm'/)
})

test('requires a host-configured absolute CLI path', async () => {
  const host = setup({ dllPath: 'relative/wae-cli.dll' }, process.cwd(), () => assert.fail('must not start the shell'))
  await assert.rejects(host.call('wae_patch_schema', {}), /absolute path of wae-cli\.dll/)
})

const dll = process.env.WAE_CLI_DLL
test('previews, applies and validates an original fixture with the real CLI', { skip: !dll }, async () => {
  const directory = await mkdtemp(join(tmpdir(), 'dsh-wae-test-'))
  try {
    const source = "test map's sample.map"
    const original = '[Basic]\nName=Original\n[Map]\nSize=0,0,40,40\nLocalSize=2,3,36,34\nTheater=TEMPERATE\n'
    await writeFile(join(directory, source), original)
    const host = setup({ dllPath: resolve(dll) }, directory, async request => {
      const windows = process.platform === 'win32'
      const shell = windows ? 'pwsh' : 'bash'
      const args = windows ? ['-NoProfile', '-Command', request.command] : ['-c', request.command]
      const result = new Promise((resolveResult, reject) => {
        const child = execFile(shell, args, { cwd: request.workdir, signal: request.signal }, (error, stdout, stderr) => {
          if (error && typeof error.code !== 'number') return reject(error)
          resolveResult({ exitCode: error?.code ?? 0, stdout: { text: stdout }, stderr: { text: stderr } })
        })
        child.stdin.end(request.stdin)
      })
      return { result: () => result }
    })

    const inspected = await host.call('wae_inspect', { map_path: source, game: 'ra2' })
    assert.equal(inspected.data.result.basic.name, 'Original')
    assert.equal((await host.call('wae_catalog', { game: 'ra2', kind: 'event', id: 13 })).data.results.total, 1)
    assert.equal((await host.call('wae_patch_schema', {})).data.patchSchema.properties.version.const, 1)
    const patch = { version: 1, operations: [{ op: 'set', section: 'Basic', key: 'Name', value: "新任务 'alpha'" }] }
    const args = { map_path: source, game: 'ra2', patch, expected_sha256: inspected.data.sha256, output_path: 'edited.map' }
    const preview = await host.call('wae_apply', args)
    assert.equal(preview.data.dryRun, true)
    assert.equal(preview.data.changes[0].after, "新任务 'alpha'")
    await assert.rejects(readFile(join(directory, 'edited.map')), { code: 'ENOENT' })

    const result = await host.call('wae_apply', { ...args, dry_run: false })
    assert.equal(result.data.written, true)
    assert.equal(preview.data.outputSha256, result.data.outputSha256)
    assert.equal(await readFile(join(directory, source), 'utf8'), original)
    assert.equal((await host.call('wae_validate', { map_path: 'edited.map', game: 'ra2' })).data.valid, true)
    const conflict = await host.call('wae_apply', { ...args, dry_run: false })
    assert.equal(conflict.error.code, 'output_exists')
    assert.equal(conflict.exitCode, 4)
  } finally {
    await rm(directory, { recursive: true, force: true })
  }
})
