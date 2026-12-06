---
name: wae-cli
description: Inspect, edit, and validate Westwood mission maps for Red Alert 2, Yuri's Revenge, Tiberian Sun, and their mods. Use for campaign triggers, events, actions, tags, waypoints, teams, scripts, mission chains, FMV references, independent campaign packaging, and JSON patch previews even when the file only ends in .map, .mpr, or .yrm.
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

## Package and playtest a campaign with video

1. Confirm the target game and how it loads custom campaigns. The verified example below uses Yuri's Revenge 1.001 with Ares 3.0p1. For RA2, TS, or a mod, confirm the launcher, scenario chain, and movie format for that runtime.
2. Use the usual preview and write workflow to set `[Basic] Brief` and `Win` to the movie filename stems. In the YR example, the first map sets `SkipMapSelect=yes` and `NextScenario` to the second map's filename. The final map sets `EndOfGame=yes` and references the victory movie in `Win`. Use `wae_inspect` with `section: "Basic"` and `wae_validate` for each output map. [Scenario attributes](https://modenc.renegadeprojects.com/Basic)
3. Register the new campaign under a unique ID in `battlemd.ini` and append it to `[Battles]`. Set `Scenario` to the first map and `Description` to its display label. The drop-in example uses `CD=-1`. Keep the installed game's existing entries intact. Enable `[UISettings] CampaignList=yes` in `uimd.ini`. In the tested installation, putting the merged `uimd.ini` and `battlemd.ini` alongside `gamemd.exe` made the list appear. Register movie stems under `[Movies]` in the locally merged `artmd.ini`. Use an additional `stringtable##.csf` for custom labels. [Ares campaign list](https://ares-developers.github.io/Ares-docs/ui-features/campaignlist.html) · [Additional string tables](https://ares-developers.github.io/Ares-docs/new/misc/stringtableenhancements.html)
4. Package original maps and Bink `.bik` assets in an unused `expandmd##.mix` slot. Higher-numbered expansion archives load first, so a later movie-only patch can use the same movie names in a higher unused slot. Keep the shipped game archives intact. For a Windows drop-in package, bundle compatible Ares and Syringe versions and ship a launcher that passes `"gamemd.exe"` with literal quotes in the Windows command line. Run it from the game directory. For Steam or EA App installations, use the official 0.7.3.0 yr Syringe update. [MIX loading order](https://modenc.renegadeprojects.com/MIX) · [Ares 3.0p1 and Syringe](https://launchpad.net/ares/3.0/3.0p1)

### Troubleshoot silent Bink movies

- If units speak and the film is silent, compare a stock film on the same game installation and inspect the current expansion archive load order. `syringe.log` records whether Ares was applied. Enable Ares `-LOG` when diagnosing and inspect the current `debug/debug.log` for `CampaignList is ON`, the scenario filename, and the movie playback call. Reselect the campaign from **New Campaign** to replay the briefing.
- Read the Bink track headers from the target game's own movie archive, such as `movmd03.mix` for YR. Capture the Bink version, codec, sample rate, channel count, track ID, and raw flags. A small metadata report is sufficient for comparison. In the verified YR installation the 24 sampled stock clips used `BIKi` at 15 fps and RDFT audio at 44,100 Hz, stereo, track ID `0`, with flags `0xE000` and `0x00021C00` in the 32-bit track header field before the sample rate. The first DCT build and the 22,050 Hz mono RDFT patch were silent in that installation. Re-encoding to the observed stock stereo format restored audible playback during the playtest.
- Verify that a media-only update preserves the video frames and that all audio can be decoded. Use a compatible legacy Bink decoder to check actual PCM when available, then verify audible briefing and victory movies in the game. Also verify the independent menu entry, objectives, mission transition, and campaign completion during a playthrough. Record which of these you observed.
