using MapEditorLibrary.GameMath;
using static MapEditorCli.TriggerCatalog;

namespace MapEditorCli;

internal sealed record MapIssue(string Severity, string Code, string Section, string Key, string Message);

internal sealed class Mission(IniDocument document, TriggerCatalog catalog)
{
    private static readonly string[] ObjectSections = ["Structures", "Units", "Infantry", "Aircraft", "Terrain", "Smudge"];
    private static readonly string[] ScenarioSections =
        ["Houses", "Countries", "Waypoints", "VariableNames", "Triggers", "Events", "Actions", "Tags", "CellTags",
         "TeamTypes", "TaskForces", "ScriptTypes", "AITriggerTypes", .. ObjectSections];

    public object Summary() => new
    {
        encoding = document.EncodingName,
        basic = new
        {
            name = document.Get("Basic", "Name"),
            author = document.Get("Basic", "Author"),
            player = document.Get("Basic", "Player"),
            multiplayerOnly = document.Get("Basic", "MultiplayerOnly"),
            nextScenario = document.Get("Basic", "NextScenario"),
            altNextScenario = document.Get("Basic", "AltNextScenario")
        },
        map = new
        {
            theater = document.Get("Map", "Theater"),
            size = Rectangle("Size"),
            localSize = Rectangle("LocalSize")
        },
        counts = ScenarioSections.ToDictionary(name => name, name => document.Entries(name).Count()),
        packedSections = document.SectionNames.Where(name => name.EndsWith("Pack", StringComparison.OrdinalIgnoreCase) ||
                                                             name.Equals("IsoMapPack5", StringComparison.OrdinalIgnoreCase)).ToArray(),
        sections = document.SectionNames.ToArray()
    };

    public object Trigger(string id)
    {
        string header = document.Get("Triggers", id) ?? throw new CliException("entry_not_found", $"Trigger '{id}' does not exist.");
        string? eventText = document.Get("Events", id);
        string? actionText = document.Get("Actions", id);
        string[] fields = header.Split(',');

        return new
        {
            id,
            name = fields.Length >= 3 ? fields[2] : null,
            house = fields[0],
            linkedTrigger = fields.Length >= 2 ? fields[1] : null,
            events = catalog.Decode(eventText, true),
            actions = catalog.Decode(actionText, false),
            tags = document.Entries("Tags").Where(entry => entry.Value.Split(',').Last().Equals(id, StringComparison.OrdinalIgnoreCase)).ToArray(),
            raw = new { trigger = header, events = eventText, actions = actionText }
        };
    }

    public List<MapIssue> Validate()
    {
        var issues = new List<MapIssue>();
        int[]? size = Rectangle("Size");
        if (size is null || size[2] <= 0 || size[3] <= 0)
            issues.Add(new MapIssue("error", "invalid_map_size", "Map", "Size", "Expected four integers with positive width and height."));

        int[]? localSize = Rectangle("LocalSize");
        if (localSize is null || localSize[2] <= 0 || localSize[3] <= 0)
            issues.Add(new MapIssue("error", "invalid_local_size", "Map", "LocalSize", "Expected four integers with positive width and height."));

        if (string.IsNullOrWhiteSpace(document.Get("Map", "Theater")))
            issues.Add(new MapIssue("error", "missing_theater", "Map", "Theater", "The map needs a theater."));

        foreach (string section in new[] { "Map", "Basic" }.Concat(ScenarioSections))
        {
            foreach (var group in document.Entries(section).GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (group.Skip(1).Any())
                    issues.Add(new MapIssue("warning", "duplicate_key", section, group.Key, "The key appears more than once."));
            }
        }

        foreach (var trigger in document.Entries("Triggers"))
        {
            string[] fields = trigger.Value.Split(',');
            if (fields.Length < 8)
                issues.Add(new MapIssue("error", "invalid_trigger", "Triggers", trigger.Key, "Expected owner, link, name and five flags."));
            else
                CheckReference(issues, trigger, "Triggers", fields[1].Trim(), "linked_trigger");

            ValidateSteps(issues, trigger.Key, "Events", true);
            ValidateSteps(issues, trigger.Key, "Actions", false);
        }

        foreach (string section in new[] { "Events", "Actions" })
        {
            foreach (var entry in document.Entries(section))
                CheckReference(issues, entry, "Triggers", entry.Key, "orphan_trigger_record", allowNone: false);
        }

        foreach (var tag in document.Entries("Tags"))
        {
            string[] fields = tag.Value.Split(',');
            if (fields.Length != 3 || !TryInteger(fields[0], out int repeats) || repeats is < 0 or > 2)
                issues.Add(new MapIssue("error", "invalid_tag", "Tags", tag.Key, "Expected repetition (0–2), name and trigger ID."));
            else
                CheckReference(issues, tag, "Triggers", fields[2].Trim(), "missing_tag_trigger", allowNone: false);
        }

        foreach (var entry in document.Entries("CellTags"))
        {
            CheckCell(issues, entry, entry.Key, size);
            CheckReference(issues, entry, "Tags", entry.Value, "missing_cell_tag", allowNone: false);
        }

        foreach (var entry in document.Entries("Waypoints"))
        {
            if (!TryInteger(entry.Key, out int number) || number < 0)
                issues.Add(new MapIssue("error", "invalid_waypoint", "Waypoints", entry.Key, "The waypoint ID must be a non-negative integer."));

            CheckCell(issues, entry, entry.Value, size);
        }

        foreach (var entry in document.Entries("VariableNames"))
        {
            string[] fields = entry.Value.Split(',');
            if (!TryInteger(entry.Key, out int number) || number < 0 || fields.Length != 2 ||
                string.IsNullOrWhiteSpace(fields[0]) || !TryInteger(fields[1], out _))
                issues.Add(new MapIssue("error", "invalid_variable", "VariableNames", entry.Key, "Expected a numeric ID and a name,initial-value pair."));
        }

        foreach (string section in new[] { "Houses", "Countries", "TeamTypes", "TaskForces", "ScriptTypes" })
        {
            foreach (var entry in document.Entries(section))
            {
                if (!document.HasSection(entry.Value))
                    issues.Add(new MapIssue("warning", "missing_listed_section", section, entry.Key, $"The listed section [{entry.Value}] is absent from the map."));

                if (section == "TeamTypes" && document.Get(entry.Value, "Tag") is string tag)
                    CheckReference(issues, entry, "Tags", tag, "missing_team_tag");
            }
        }

        return issues;
    }

    private void ValidateSteps(List<MapIssue> issues, string triggerId, string section, bool isEvent)
    {
        var entry = new IniEntry(section, triggerId, document.Get(section, triggerId) ?? string.Empty, 0);
        var list = catalog.Decode(document.Get(section, triggerId), isEvent);
        if (list.Issue is not null)
        {
            issues.Add(new MapIssue(list.UnknownOpcode ? "warning" : "error", list.UnknownOpcode ? "unknown_event" : "invalid_trigger_steps",
                section, triggerId, list.Issue));
            return;
        }

        foreach (var step in list.Items!)
        {
            var definitions = isEvent ? catalog.Events : catalog.Actions;
            if (!definitions.TryGetValue(step.Id, out var definition))
            {
                issues.Add(new MapIssue("warning", "unknown_action", section, triggerId, $"No definition for action opcode {step.Id} in this profile."));
                continue;
            }

            for (int index = 0; index < definition.Parameters.Length; index++)
            {
                string value = step.Parameters[index].Trim();
                switch (definition.Parameters[index].Type)
                {
                    case "Trigger":
                        CheckReference(issues, entry, "Triggers", value, "missing_step_trigger");
                        break;
                    case "Tag":
                        CheckReference(issues, entry, "Tags", value, "missing_step_tag");
                        break;
                    case "LocalVariable":
                        CheckReference(issues, entry, "VariableNames", value, "missing_local_variable");
                        break;
                    case "Waypoint":
                        CheckReference(issues, entry, "Waypoints", value, "missing_waypoint");
                        break;
                    case "WaypointZZ":
                        if (TryAlphabeticalWaypoint(value, out int waypoint))
                            CheckReference(issues, entry, "Waypoints", Integer(waypoint), "missing_waypoint");
                        else if (!IsNone(value))
                            issues.Add(new MapIssue("warning", "invalid_waypoint_reference", section, triggerId, $"Invalid alphabetical waypoint '{value}'."));
                        break;
                    // A team can come from the external AI configuration.
                }
            }
        }
    }

    private void CheckReference(List<MapIssue> issues, IniEntry entry, string section, string target, string code, bool allowNone = true)
    {
        if (allowNone && IsNone(target))
            return;

        if (document.Get(section, target) is null)
            issues.Add(new MapIssue("error", code, entry.Section, entry.Key, $"[{section}] has no entry '{target}'."));
    }

    private static bool IsNone(string target) =>
        target.Length == 0 || target.Equals("<none>", StringComparison.OrdinalIgnoreCase) ||
        target.Equals("none", StringComparison.OrdinalIgnoreCase) || target == "-1";

    private static void CheckCell(List<MapIssue> issues, IniEntry entry, string encoded, int[]? size)
    {
        if (!TryInteger(encoded, out int cell) || cell < 1001 || cell % 1000 == 0)
        {
            issues.Add(new MapIssue("error", "invalid_cell", entry.Section, entry.Key, $"'{encoded}' is not a packed cell (Y×1000+X)."));
        }
        else if (size is not null && !MapCellBounds.Contains(size[2], size[3], cell % 1000, cell / 1000))
        {
            issues.Add(new MapIssue("error", "out_of_bounds", entry.Section, entry.Key, $"Cell {cell % 1000},{cell / 1000} lies outside the isometric map."));
        }
    }

    private static bool TryAlphabeticalWaypoint(string value, out int waypoint)
    {
        waypoint = 0;
        if (value.Length is 0 or > 4)
            return false;

        foreach (char c in value.ToUpperInvariant())
        {
            if (c is < 'A' or > 'Z')
                return false;
            waypoint = waypoint * 26 + c - 'A' + 1;
        }

        waypoint--;
        return true;
    }

    private int[]? Rectangle(string key)
    {
        string[]? parts = document.Get("Map", key)?.Split(',');
        if (parts?.Length != 4)
            return null;

        var values = new int[4];
        for (int i = 0; i < values.Length; i++)
        {
            if (!TryInteger(parts[i], out values[i]))
                return null;
        }

        return values;
    }
}
