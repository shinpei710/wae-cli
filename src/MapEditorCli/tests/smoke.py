"""End-to-end format and transaction checks. Pass the command used to launch wae-cli."""
import concurrent.futures
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile

LAUNCH = sys.argv[1:]
if not LAUNCH:
    raise SystemExit("Usage: python3 smoke.py dotnet path/to/wae-cli.dll")


def run(*args, status=0, patch=None):
    result = subprocess.run(
        [*LAUNCH, *map(str, args)],
        input=json.dumps(patch) if patch is not None else None,
        encoding="utf-8",
        capture_output=True,
    )
    assert result.returncode == status, (args, result.returncode, result.stdout, result.stderr)
    assert not result.stderr, result.stderr
    payload = json.loads(result.stdout)
    assert payload["protocolVersion"] == 1, payload
    assert payload["ok"] == (status == 0), payload
    return payload


def plan(*operations):
    return {"version": 1, "operations": operations}


assert run("schema")["data"]["patchSchema"]["properties"]["version"]["const"] == 1
for game, event_count in (("ra2", 58), ("yr", 62), ("ts", 81)):
    catalog = run("catalog", "--game", game, "--kind", "event")["data"]["results"]
    assert catalog["total"] == event_count
assert run("catalog", "--game", "yr", "--kind", "event", "--id", 60)["data"]["results"]["total"] == 1
assert run("catalog", "--game", "ra2", "--kind", "event", "--id", 60)["data"]["results"]["total"] == 0
assert run("catalog", "--game", "ra2", "--kind", "action", "--id", 130)["data"]["results"]["total"] == 0
ts_parameters = run("catalog", "--game", "ts", "--query", "CompareGlobalWithConstant")["data"]["results"]["items"][0]["parameters"]
assert len(ts_parameters) == 4

with tempfile.TemporaryDirectory() as directory:
    root = Path(directory)
    source = root / "mission.map"
    output = root / "edited.map"
    text = (
        "; 原创测试地图\r\n"
        "[Basic]\r\n"
        "Name = 测试任务  ; keep this comment\r\n"
        "Player=Americans\r\n"
        "[Map]\r\n"
        "Size=0,0,40,40\r\n"
        "LocalSize=2,3,36,34\r\n"
        "Theater=TEMPERATE\r\n"
        "[IsoMapPack5]\r\n"
        "1=EOpaque+MapData/\r\n"
        "[OverlayPack]\r\n"
        "1=EOpaque+OverlayData/\r\n"
        "[CustomSection]\r\n"
        "Value=原文\r\n"
        "Other=Preserve the final line"
    )
    original = b"\xef\xbb\xbf" + text.encode()
    source.write_bytes(original)

    info = run("inspect", source)["data"]
    assert info["game"] == "auto"
    assert info["sha256"] == hashlib.sha256(original).hexdigest()
    assert info["result"]["basic"]["name"] == "测试任务"
    assert info["result"]["packedSections"] == ["IsoMapPack5", "OverlayPack"]
    paged = run("inspect", source, "--section", "customsection", "--offset", 1, "--limit", 1)["data"]["result"]
    assert paged["total"] == 2 and paged["items"][0]["key"] == "Other"
    assert run("validate", source, "--game", "ra2")["data"]["valid"]

    patch = plan(
        {"op": "test", "section": "basic", "key": "name", "value": "测试任务"},
        {"op": "set", "section": "Basic", "key": "Name", "value": "测试任务二"},
        {"op": "set", "section": "Basic", "key": "NextScenario", "value": "followup.map"},
        {"op": "set-waypoint", "id": 25, "x": 21, "y": 21},
        {"op": "upsert-trigger", "id": "01000000", "name": "Training zone", "house": "Americans",
         "events": [{"id": 13, "params": {"P2": "10"}}],
         "actions": [{"id": 8, "params": {"P7": "Z"}}],
         "tag": {"id": "01000001", "repeat": 0}},
        {"op": "set", "section": "CellTags", "key": "21021", "value": "01000001"},
    )

    planned = run("apply", source, "--game", "ra2", "--patch", "-", "--dry-run",
                  "--expect-sha256", info["sha256"], "--output", output, patch=patch)["data"]
    assert not planned["written"] and not output.exists()
    assert source.read_bytes() == original
    changed = run("apply", source, "--game", "ra2", "--patch", "-", "--output", output, patch=patch)["data"]
    assert changed["written"] and len(changed["changes"]) == 8
    assert changed["outputSha256"] == planned["outputSha256"]
    assert source.read_bytes() == original
    assert output.read_bytes().startswith(b"\xef\xbb\xbf; ")
    assert "Name = 测试任务二  ; keep this comment\r\n".encode() in output.read_bytes()
    assert b"[IsoMapPack5]\r\n1=EOpaque+MapData/\r\n[OverlayPack]\r\n1=EOpaque+OverlayData/\r\n" in output.read_bytes()
    assert b"Other=Preserve the final line\r\n\r\n[Waypoints]" in output.read_bytes()
    assert run("validate", output, "--game", "ra2")["data"]["valid"]
    details = run("inspect", output, "--game", "ra2", "--trigger", "01000000")["data"]["result"]
    assert details["events"]["items"][0]["parameters"] == ["0", "10"]
    assert details["actions"]["items"][0]["parameters"] == ["0", "0", "0", "0", "0", "0", "Z"]
    assert details["tags"][0]["key"] == "01000001"

    replay = root / "replayed.map"
    noop = plan(
        {"op": "remove", "section": "Basic", "key": "Name"},
        {"op": "test", "section": "Basic", "key": "Name", "value": None},
        {"op": "set", "section": "basic", "key": "name", "value": "测试任务二"},
    )
    run("apply", output, "--game", "ra2", "--patch", "-", "--output", replay, patch=noop)
    assert replay.read_bytes() == output.read_bytes()

    rejected = root / "rejected.map"
    error = run("apply", output, "--patch", "-", "--output", rejected, status=4, patch=patch)["error"]
    assert error["code"] == "test_failed"
    error = run("apply", source, "--patch", "-", "--output", rejected,
                "--expect-sha256", "0" * 64, status=4, patch=patch)["error"]
    assert error["code"] == "source_changed"
    assert not rejected.exists()

    bad_ref = plan({"op": "remove", "section": "Waypoints", "key": "25"})
    invalid = run("apply", output, "--game", "ra2", "--patch", "-", "--output", rejected, status=3, patch=bad_ref)["data"]
    assert any(issue["code"] == "missing_waypoint" for issue in invalid["issues"])
    assert not rejected.exists()
    run("apply", source, "--patch", "-", "--output", output, status=4, patch=patch)
    run("apply", source, "--patch", "-", "--output", source, status=4, patch=patch)
    if hasattr(Path, "symlink_to") and sys.platform != "win32":
        symlink = root / "dangling.map"
        symlink.symlink_to(root / "missing-target.map")
        run("apply", source, "--patch", "-", "--output", symlink, status=4, patch=patch)
        assert symlink.is_symlink() and not symlink.exists()

    contest = root / "contest.map"
    argv = [*LAUNCH, "apply", str(source), "--patch", "-", "--output", str(contest)]
    with concurrent.futures.ThreadPoolExecutor() as pool:
        jobs = [pool.submit(subprocess.run, argv, input=json.dumps(plan()), encoding="utf-8", capture_output=True) for _ in range(4)]
        outcomes = [job.result() for job in jobs]
    assert sorted(result.returncode for result in outcomes) == [0, 4, 4, 4]
    assert contest.read_bytes() == original
    assert not list(root.glob(".wae-cli-*.tmp"))

    duplicate = root / "duplicate.map"
    duplicate.write_bytes(original + b"\r\n[Basic]\r\nname=second\r\n")
    ambiguous = plan({"op": "set", "section": "Basic", "key": "Name", "value": "third"})
    assert run("apply", duplicate, "--patch", "-", "--dry-run", status=2, patch=ambiguous)["error"]["code"] == "ambiguous_entry"

    gb = root / "gb.map"
    gb_out = root / "gb-edited.map"
    gb.write_bytes(text.encode("gb18030"))
    replace_name = plan({"op": "set", "section": "Basic", "key": "Name", "value": "新任务"})
    run("apply", gb, "--encoding", "gb18030", "--patch", "-", "--output", gb_out, patch=replace_name)
    assert gb_out.read_bytes() == text.replace("测试任务", "新任务").encode("gb18030")
    assert run("apply", gb, "--patch", "-", "--dry-run", status=2, patch=replace_name)["error"]["code"] == "unrepresentable_text"

    utf16 = root / "utf16.map"
    utf16_out = root / "utf16-edited.map"
    utf16.write_bytes(text.encode("utf-16"))
    run("apply", utf16, "--patch", "-", "--output", utf16_out, patch=replace_name)
    assert utf16_out.read_bytes() == text.replace("测试任务", "新任务").encode("utf-16")

    yr = root / "yr.yrm"
    yr.write_bytes(original)
    yr_out = root / "yr-edited.yrm"
    yr_op = {"op": "upsert-trigger", "id": "E0060", "name": "Test techno", "house": "Americans",
             "events": [{"id": 60, "params": {"P2": "1", "P3": "TESTTYPE"}}], "actions": []}
    run("apply", yr, "--patch", "-", "--output", yr_out, patch=plan(yr_op))
    assert run("inspect", yr_out, "--trigger", "E0060")["data"]["result"]["raw"]["events"] == "1,60,2,1,TESTTYPE"
    unknown = run("validate", yr_out, "--game", "ra2")["data"]["issues"]
    assert any(issue["code"] == "unknown_event" for issue in unknown)

    ts_out = root / "ts-edited.map"
    ts_step = {"id": 58, "params": {"P2": "1", "P3": "0", "P4": "1"}}
    ts_op = {**yr_op, "id": "TS01", "house": "GDI", "events": [ts_step]}
    ts_variable = {"op": "set", "section": "VariableNames", "key": "1", "value": "TEST_LOCAL,0"}
    run("apply", source, "--game", "ts", "--patch", "-", "--output", ts_out, patch=plan(ts_variable, ts_op))
    assert run("inspect", ts_out, "--game", "ts", "--trigger", "TS01")["data"]["result"]["events"]["items"][0]["parameters"] == ["4", "1", "0", "1"]

    custom = root / "Events.ini"
    custom.write_text("[Custom]\nIDOverride=250\nName=Custom event\nP2Type=Number\nP3Type=Techno\n", encoding="utf-8")
    custom_op = {**yr_op, "events": [{"id": 250, "params": {"P2": "1", "P3": "TESTTYPE"}}]}
    custom_map = root / "mod.map"
    run("apply", source, "--game", "yr", "--events", custom, "--patch", "-", "--output", custom_map, patch=plan(custom_op))
    assert run("inspect", custom_map, "--events", custom, "--trigger", "E0060")["data"]["result"]["events"]["items"][0]["name"] == "Custom event"

print("wae-cli integration checks passed")
