import { readFileSync } from 'node:fs'
import { isAbsolute } from 'node:path'
import { fileURLToPath } from 'node:url'

export const name = 'dsh-wae-cli'
export const inject = ['tools', 'skills', 'shell', 'workingDirectory']

const text = description => ({ type: 'string', minLength: 1, description })
const catalogOptions = {
  game: { type: 'string', enum: ['auto', 'ra2', 'yr', 'ts'], description: 'Game profile. Choose it explicitly when known.' },
  events_path: text('Path to a complete WAE event definitions INI when using a mod.'),
  actions_path: text('Path to a complete WAE action definitions INI when using a mod.'),
}
const mapOptions = {
  map_path: text('Map path relative to the DSH session directory or an absolute path.'),
  encoding: text('Optional input map encoding, for example gb18030.'),
  ...catalogOptions,
}
const pageOptions = {
  offset: { type: 'integer', minimum: 0 },
  limit: { type: 'integer', minimum: 1, maximum: 1000 },
}
const catalogFlags = { game: '--game', events_path: '--events', actions_path: '--actions' }
const mapFlags = { ...catalogFlags, encoding: '--encoding' }
const pageFlags = { offset: '--offset', limit: '--limit' }

function flags(args, names) {
  return Object.entries(names).flatMap(([key, flag]) =>
    args[key] === undefined ? [] : [flag, String(args[key])])
}

function quoteCommand(argv, windows = process.platform === 'win32') {
  if (windows) {
    // Even typographic quotes are delimiters in PowerShell. Construct arguments from literal data.
    const args = argv.slice(1).map(value => {
      const encoded = Buffer.from(value).toString('base64')
      return "([System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('" + encoded + "')))"
    })
    return "& 'dotnet' " + args.join(' ') + '; exit $LASTEXITCODE'
  }
  return argv.map(value => "'" + value.replaceAll("'", "'\\''") + "'").join(' ')
}

function registerSkill(ctx) {
  const path = fileURLToPath(new URL('../../.agents/skills/wae-cli/SKILL.md', import.meta.url))
  const raw = readFileSync(path, 'utf8')
  const [, metadata, content] = /^---\r?\n([\s\S]+?)\r?\n---\r?\n([\s\S]*)$/.exec(raw) ?? []
  const description = metadata?.match(/^description: ([^\r\n]+)$/m)?.[1]
  if (!description) throw new Error('The bundled wae-cli SKILL.md needs a description.')

  ctx.skills.register({ name: 'wae-cli', description, path, source: 'bundled', provider: name, content: content.trim() })
}

export function apply(ctx, config = {}) {
  const dll = config.dllPath ?? process.env.WAE_CLI_DLL
  registerSkill(ctx)
  const sandboxPolicy = ctx.get('sandboxPolicy')
  if (ctx.shell.sandboxMode !== undefined && sandboxPolicy === undefined) {
    throw new Error('dsh-wae-cli requires the DSH sandbox policy for a sandboxed shell.')
  }

  async function run(argv, execution, stdin) {
    if (typeof dll !== 'string' || !isAbsolute(dll)) {
      throw new Error('Set WAE_CLI_DLL or the dsh-wae-cli dllPath config to the absolute path of wae-cli.dll, then restart DSH.')
    }

    const { agent, signal } = execution
    const workdir = agent === undefined ? undefined : await ctx.workingDirectory.ensure(agent, signal)
    const request = {
      command: quoteCommand(['dotnet', dll, ...argv]),
      workdir,
      signal,
      stdin,
      timeoutMs: 60_000,
      stdoutMaxBytes: 2 * 1024 * 1024,
      env: { DOTNET_NOLOGO: '1', DOTNET_CLI_TELEMETRY_OPTOUT: '1' },
      sandboxPolicy: sandboxPolicy?.resolve({ session: agent?.session }),
    }
    const result = await (await ctx.shell.execute(ctx.shell.resolve(request))).result()
    if (result.aborted) signal?.throwIfAborted()
    if (result.aborted || result.timedOut) throw new Error('WAE CLI did not finish within the execution window.')
    if (result.sandbox?.denied) throw new Error('The DSH sandbox denied the WAE CLI command.')
    if (result.stdout.truncated) throw new Error('WAE CLI output exceeded the capture limit. Query a smaller section or page.')

    let payload
    try {
      payload = JSON.parse(result.stdout.text)
    } catch {
      const detail = result.stderr.text.trim().slice(0, 800)
      throw new Error(detail || 'WAE CLI did not return JSON. Check the DLL path and the .NET 8 runtime.')
    }
    if (payload?.protocolVersion !== 1 || typeof payload.ok !== 'boolean') {
      throw new Error('Expected JSON protocol version 1 from WAE CLI.')
    }

    return JSON.stringify({ ...payload, exitCode: result.exitCode })
  }

  function tool(toolName, description, properties, required, execute) {
    ctx.tools.register({
      name: toolName,
      description,
      parameters: { type: 'object', properties, required, additionalProperties: false },
      output: {
        schema: { type: 'string' },
        render: (_args, value) => [{ type: 'text', text: value }],
      },
      execute,
    })
  }

  tool('wae_inspect', 'Read a Westwood mission map summary, INI section, entry, or decoded trigger. Use the Basic section for movie references and the next scenario. Returns the source SHA-256.',
    { ...mapOptions, section: text('INI section name.'), id: text('Entry key within section.'), trigger: text('Trigger ID.'), ...pageOptions },
    ['map_path'], (args, exec) => run([
      'inspect', ...flags(args, { ...mapFlags, ...pageFlags, section: '--section', id: '--id', trigger: '--trigger' }),
      '--', args.map_path,
    ], exec))

  tool('wae_catalog', 'Find trigger event or action IDs and parameter formats for the chosen game or mod.',
    { ...catalogOptions, ...pageOptions, kind: { type: 'string', enum: ['event', 'action'] }, id: { type: 'integer', minimum: 0 }, query: text('Search by opcode name.') },
    [], (args, exec) => run([
      'catalog', ...flags(args, { ...catalogFlags, ...pageFlags, kind: '--kind', id: '--id', query: '--query' }),
    ], exec))

  tool('wae_validate', 'Validate a mission map and report structural and reference issues. Playtest campaign entries, scenario transitions, and movie playback in the target game.',
    mapOptions, ['map_path'], (args, exec) => run(['validate', ...flags(args, mapFlags), '--', args.map_path], exec))

  tool('wae_patch_schema', 'Read the WAE CLI JSON patch schema before creating a mission edit.',
    {}, [], (_args, exec) => run(['schema'], exec))

  tool('wae_apply', 'Preview a JSON patch by default. Set dry_run to false and provide a new output_path to write the edited map.',
    {
      ...mapOptions,
      patch: {
        type: 'object',
        description: 'Version-1 patch document from wae_patch_schema.',
        properties: {
          version: { type: 'integer', const: 1 },
          operations: { type: 'array', items: { type: 'object', additionalProperties: true } },
        },
        required: ['version', 'operations'],
        additionalProperties: false,
      },
      dry_run: { type: 'boolean', default: true },
      output_path: text('New output map path. Required when dry_run is false.'),
      expected_sha256: { type: 'string', pattern: '^[a-fA-F0-9]{64}$', description: 'Source SHA-256 from wae_inspect or the preview.' },
    },
    ['map_path', 'patch'], (args, exec) => run([
      'apply', '--patch', '-', ...flags(args, { ...mapFlags, output_path: '--output', expected_sha256: '--expect-sha256' }),
      ...(args.dry_run === false ? [] : ['--dry-run']),
      '--', args.map_path,
    ], exec, JSON.stringify(args.patch)))
}
