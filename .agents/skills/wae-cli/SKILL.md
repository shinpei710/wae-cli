---
name: wae-cli
description: Inspect, edit, and validate Westwood mission maps for Red Alert 2, Yuri's Revenge, Tiberian Sun, and their mods. Use for campaign triggers, events, actions, tags, waypoints, teams, scripts, mission chains, and JSON patch previews even when the file only ends in .map, .mpr, or .yrm.
license: GPL-3.0-or-later
compatibility: Requires either the WAE tools in DeepSeek Harness or .NET 8 and the wae-cli.dll from the project's portable release.
---

# WAE CLI

Use this skill to edit an existing map file's mission logic. Terrain packs, previews, and other unchanged map text are preserved in a mission edit. Use World-Altering Editor for visual terrain work and the target game for playtesting.

## Choose the entry point

- In DeepSeek Harness, prefer `wae_inspect`, `wae_catalog`, `wae_patch_schema`, `wae_apply`, and `wae_validate` when available.
- In a shell, run `dotnet "$WAE_CLI_DLL"` followed by the corresponding CLI command. Set `WAE_CLI_DLL` to the absolute path of the DLL extracted from the [portable release](https://github.com/shinpei710/wae-cli/releases/latest), or use that DLL path directly after `dotnet`.

## Inspect and plan

1. Inspect the source map and capture its SHA-256. Query specific sections or triggers when a summary is insufficient.
2. Use the target game's profile (`ra2`, `yr`, or `ts`) for opcode lookups. An ambiguous `.map` or `.mpr` extension alone cannot determine the target game. For mods, keep the same `events_path` and `actions_path` (CLI `--events` and `--actions`) throughout the edit.
3. Query the catalog for event/action IDs and their parameter positions. Consult the patch schema before creating a version-1 document. Use `upsert-trigger` for a whole trigger with its events and actions, `set-waypoint` for a waypoint, and `set` or `remove` for individual INI records such as teams and scripts.

```sh
dotnet "$WAE_CLI_DLL" inspect mission.map --game ra2
dotnet "$WAE_CLI_DLL" inspect mission.map --game ra2 --trigger 01000000
dotnet "$WAE_CLI_DLL" catalog --game ra2 --kind action --query "Create Team"
dotnet "$WAE_CLI_DLL" schema
```

## Preview, apply, and verify

1. Use `wae_apply` with `dry_run: true` (the default), or pass `--dry-run` to the CLI. Keep the same source SHA-256 and inspect the returned `changes` and `issues`. Diagnose warnings about unknown opcodes by checking the game profile or mod definitions.
2. When the user wants the edited map written, repeat the patch with the same source hash and a new output path. Use `dry_run: false` in DSH. The CLI checks references before writing and refuses to overwrite the source or an existing destination.
3. Validate and inspect the output. Report its path and any remaining warnings. A stale hash or failed `test` means the agent should reread the source and re-evaluate the patch.

```sh
dotnet "$WAE_CLI_DLL" apply mission.map --game ra2 --patch patch.json --expect-sha256 "$SOURCE_SHA256" --dry-run
dotnet "$WAE_CLI_DLL" apply mission.map --game ra2 --patch patch.json --expect-sha256 "$SOURCE_SHA256" --output mission-edited.map
dotnet "$WAE_CLI_DLL" validate mission-edited.map --game ra2
```

Check `ok`, `data`, and `error` in the CLI JSON. DSH also includes `exitCode`. Exit code 3 signals validation errors, 4 a conflict, 2 malformed input, and 5 an I/O failure.
