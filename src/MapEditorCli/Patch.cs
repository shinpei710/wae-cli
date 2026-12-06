using System.Text.Json;
using static MapEditorCli.TriggerCatalog;

namespace MapEditorCli;

internal sealed record Change(string Section, string Key, string? Before, string? After);

internal sealed class Patch(IniDocument document, TriggerCatalog catalog)
{
    private readonly Dictionary<string, Change> edits = new(StringComparer.OrdinalIgnoreCase);

    public Change[] Apply(Stream json)
    {
        using var parsed = JsonDocument.Parse(json);
        var root = Fields(parsed.RootElement, "version", "operations");
        if (IntegerField(root, "version") != 1)
            throw new CliException("invalid_patch", "Unsupported patch version. Expected 1.");

        int index = 0;
        foreach (var operation in ArrayField(root, "operations"))
        {
            try
            {
                Stage(operation);
            }
            catch (CliException error)
            {
                throw new CliException(error.Code, $"operations[{index}]: {error.Message}", error.ExitCode);
            }

            index++;
        }

        var changes = edits.Values.Where(edit => edit.Before != edit.After).ToArray();
        foreach (var change in changes)
            document.Edit(change.Section, change.Key, change.After);

        return changes;
    }

    private void Stage(JsonElement operation)
    {
        var fields = Fields(operation);
        string kind = RequiredText(fields, "op");
        switch (kind)
        {
            case "test":
            case "set":
            case "remove":
                StageIni(kind, operation);
                break;
            case "set-waypoint":
                StageWaypoint(operation);
                break;
            case "upsert-trigger":
                StageTrigger(operation);
                break;
            default:
                throw new CliException("invalid_patch", $"Unknown operation '{kind}'.");
        }
    }

    private void StageIni(string kind, JsonElement operation)
    {
        string[] allowed = kind == "remove" ? ["op", "section", "key"] : ["op", "section", "key", "value"];
        var fields = Fields(operation, allowed);
        string section = Identifier(RequiredText(fields, "section"), "section");
        string key = Identifier(RequiredText(fields, "key"), "key");
        if (kind == "test")
        {
            var expectedField = Required(fields, "value");
            string? expected = expectedField.ValueKind == JsonValueKind.Null ? null : Text(expectedField, "value");
            if (ReadEdit(section, key).After != expected)
                throw new CliException("test_failed", $"The current value of [{section}] {key} differs from the expected value.", 4);
        }
        else
        {
            string? value = kind == "remove" ? null : IniValue(RequiredText(fields, "value"), "value");
            StageValue(section, key, value);
        }
    }

    private void StageWaypoint(JsonElement operation)
    {
        var fields = Fields(operation, "op", "id", "x", "y");
        int id = IntegerField(fields, "id");
        int x = IntegerField(fields, "x");
        int y = IntegerField(fields, "y");
        long packed = (long)y * 1000 + x;
        if (id < 0 || x is < 1 or > 999 || y < 1 || packed > int.MaxValue)
            throw new CliException("invalid_patch", "Waypoint ID must be non-negative and x/y must form a valid packed cell.");

        StageValue("Waypoints", Integer(id), Integer((int)packed));
    }

    private void StageTrigger(JsonElement operation)
    {
        var fields = Fields(operation, "op", "id", "name", "house", "linkedTrigger", "disabled", "easy", "normal", "hard",
            "transferable", "events", "actions", "tag");
        string id = CsvField(Identifier(RequiredText(fields, "id"), "id"), "id");
        string name = CsvField(RequiredText(fields, "name"), "name");
        string house = CsvField(RequiredText(fields, "house"), "house");
        string link = CsvField(OptionalText(fields, "linkedTrigger", "<none>"), "linkedTrigger");
        string[] trigger = [house, link, name, Flag(fields, "disabled", false), Flag(fields, "easy", true),
            Flag(fields, "normal", true), Flag(fields, "hard", true), Flag(fields, "transferable", false)];
        StageValue("Triggers", id, string.Join(',', trigger));
        StageValue("Events", id, EncodeSteps(ArrayField(fields, "events"), catalog.Events));
        StageValue("Actions", id, EncodeSteps(ArrayField(fields, "actions"), catalog.Actions));

        if (fields.TryGetValue("tag", out var tag))
        {
            var tagFields = Fields(tag, "id", "name", "repeat");
            string tagId = CsvField(Identifier(RequiredText(tagFields, "id"), "tag.id"), "tag.id");
            string tagName = CsvField(OptionalText(tagFields, "name", $"{name} Tag"), "tag.name");
            int repeat = tagFields.ContainsKey("repeat") ? IntegerField(tagFields, "repeat") : 0;
            if (repeat is < 0 or > 2)
                throw new CliException("invalid_patch", "tag.repeat must be between 0 and 2.");

            StageValue("Tags", tagId, $"{Integer(repeat)},{tagName},{id}");
        }
    }

    private static string EncodeSteps(JsonElement.ArrayEnumerator steps, Dictionary<int, OpcodeDefinition> catalog)
    {
        var output = new List<string> { "0" };
        int count = 0;
        foreach (var step in steps)
        {
            var fields = Fields(step, "id", "params");
            int opcode = IntegerField(fields, "id");
            if (!catalog.TryGetValue(opcode, out var definition))
                throw new CliException("invalid_patch", $"Unknown opcode {opcode}. Choose the correct --game or use a custom definition file.");

            output.Add(Integer(opcode));
            var positions = definition.Parameters.Select(parameter => "P" + Integer(parameter.Position)).ToArray();
            var parameters = fields.TryGetValue("params", out var element) ? Fields(element, positions) : [];
            for (int index = 0; index < definition.Parameters.Length; index++)
            {
                var parameter = definition.Parameters[index];
                string key = positions[index];
                if (!parameters.TryGetValue(key, out var supplied))
                {
                    if (!parameter.Fixed)
                        throw new CliException("invalid_patch", $"Opcode {opcode} requires {key} ({parameter.Type}).");

                    output.Add(parameter.DefaultValue);
                    continue;
                }

                string value = CsvField(Text(supplied, key), key);
                if (parameter.Fixed && value != parameter.DefaultValue)
                    throw new CliException("invalid_patch", $"Opcode {opcode} requires {key} to be '{parameter.DefaultValue}'.");

                output.Add(value);
            }

            count++;
        }

        output[0] = Integer(count);

        return string.Join(',', output);
    }

    private Change ReadEdit(string section, string key)
    {
        string index = section + "\0" + key;
        if (edits.TryGetValue(index, out var edit))
            return edit;

        string? value = document.Get(section, key);

        return new Change(section, key, value, value);
    }

    private void StageValue(string section, string key, string? value)
    {
        edits[section + "\0" + key] = ReadEdit(section, key) with { After = value };
    }

    private static Dictionary<string, JsonElement> Fields(JsonElement element, params string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new CliException("invalid_patch", "Expected a JSON object.");

        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (allowed.Length > 0 && !allowed.Contains(property.Name, StringComparer.Ordinal))
                throw new CliException("invalid_patch", $"Unknown property '{property.Name}'.");
            if (!result.TryAdd(property.Name, property.Value))
                throw new CliException("invalid_patch", $"Duplicate property '{property.Name}'.");
        }

        return result;
    }

    private static JsonElement Required(Dictionary<string, JsonElement> fields, string key) =>
        fields.TryGetValue(key, out var value) ? value : throw new CliException("invalid_patch", $"Missing '{key}'.");

    private static string RequiredText(Dictionary<string, JsonElement> fields, string key) => Text(Required(fields, key), key);

    private static string OptionalText(Dictionary<string, JsonElement> fields, string key, string fallback) =>
        fields.TryGetValue(key, out var value) ? Text(value, key) : fallback;

    private static string Text(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new CliException("invalid_patch", $"'{key}' must be a string.");

    private static int IntegerField(Dictionary<string, JsonElement> fields, string key)
    {
        var value = Required(fields, key);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
            throw new CliException("invalid_patch", $"'{key}' must be a 32-bit integer.");

        return number;
    }

    private static JsonElement.ArrayEnumerator ArrayField(Dictionary<string, JsonElement> fields, string key)
    {
        var value = Required(fields, key);
        if (value.ValueKind != JsonValueKind.Array)
            throw new CliException("invalid_patch", $"'{key}' must be an array.");

        return value.EnumerateArray();
    }

    private static string Flag(Dictionary<string, JsonElement> fields, string key, bool fallback)
    {
        if (!fields.TryGetValue(key, out var value))
            return fallback ? "1" : "0";

        return value.ValueKind switch
        {
            JsonValueKind.True => "1",
            JsonValueKind.False => "0",
            _ => throw new CliException("invalid_patch", $"'{key}' must be a boolean.")
        };
    }

    private static string Identifier(string text, string name)
    {
        IniValue(text, name);
        if (text.Length == 0 || text.IndexOfAny(['[', ']', '=']) >= 0)
            throw new CliException("invalid_patch", $"'{name}' must be a non-empty INI identifier.");

        return text;
    }

    private static string CsvField(string text, string name)
    {
        IniValue(text, name);
        if (text.Length == 0 || text.Contains(','))
            throw new CliException("invalid_patch", $"'{name}' must be a non-empty map field without commas.");

        return text;
    }

    private static string IniValue(string text, string name)
    {
        if (text != text.Trim() || text.IndexOfAny(['\r', '\n', '\0', ';']) >= 0)
            throw new CliException("invalid_patch", $"'{name}' cannot contain surrounding whitespace, line breaks, NUL or semicolons.");

        return text;
    }
}
