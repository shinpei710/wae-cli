using System.Globalization;
using MapEditorLibrary.Models.MapFormat;
using MapEditorLibrary.Models.Enums;

namespace MapEditorCli;

internal sealed record ParameterDefinition(int Position, string Type, string DefaultValue, bool Fixed);
internal sealed record OpcodeDefinition(int Id, string Key, string Name, string Description, bool Available, ParameterDefinition[] Parameters);
internal sealed record TriggerStep(int Id, string? Name, string[] Parameters);
internal sealed record StepList(TriggerStep[]? Items, string? Issue, bool UnknownOpcode = false);

internal sealed class TriggerCatalog
{
    private TriggerCatalog(string profile, Dictionary<int, OpcodeDefinition> events, Dictionary<int, OpcodeDefinition> actions)
    {
        Profile = profile;
        Events = events;
        Actions = actions;
    }

    public string Profile { get; }
    public Dictionary<int, OpcodeDefinition> Events { get; }
    public Dictionary<int, OpcodeDefinition> Actions { get; }

    public static TriggerCatalog Load(string? game, string? mapPath, string? eventFile, string? actionFile)
    {
        game ??= "auto";
        if (game == "auto" && string.Equals(Path.GetExtension(mapPath), ".yrm", StringComparison.OrdinalIgnoreCase))
            game = "yr";
        if (game is not ("auto" or "ra2" or "yr" or "ts"))
            throw new CliException("usage", "--game must be auto, ra2, yr or ts.");

        var events = LoadKind(game, eventFile, true);
        var actions = LoadKind(game, actionFile, false);

        return new TriggerCatalog(game, events, actions);
    }

    private static Dictionary<int, OpcodeDefinition> LoadKind(string game, string? file, bool isEvent)
    {
        if (file is not null)
            return ReadDefinitions(IniDocument.FromBytes(File.ReadAllBytes(file), null), isEvent);

        string name = isEvent ? "Events.ini" : "Actions.ini";
        var yr = ReadDefinitions(ReadResource("Yr" + name), isEvent);
        var ts = game is "auto" or "ts" ? ReadDefinitions(ReadResource("Ts" + name), isEvent) : null;
        // EA's FAData.ini marks events 58–61 and actions 130–145 as requiring YR.
        int vanillaLimit = isEvent ? (game == "yr" ? 62 : 58) : (game == "yr" ? 146 : 130);
        var redAlert = yr.Where(pair => pair.Key < vanillaLimit);
        if (game == "ts")
            return ts!;
        if (game == "auto")
        {
            redAlert = redAlert.Where(pair => ts!.TryGetValue(pair.Key, out var other) &&
                pair.Value.Key == other.Key && pair.Value.Parameters.SequenceEqual(other.Parameters));
        }

        return redAlert.ToDictionary();
    }

    private static IniDocument ReadResource(string name)
    {
        using var stream = typeof(TriggerCatalog).Assembly.GetManifestResourceStream(name);
        using var buffer = new MemoryStream();
        stream!.CopyTo(buffer);

        return IniDocument.FromBytes(buffer.ToArray(), null);
    }

    private static Dictionary<int, OpcodeDefinition> ReadDefinitions(IniDocument ini, bool isEvent)
    {
        var result = new Dictionary<int, OpcodeDefinition>();
        int index = -1;
        foreach (string name in ini.SectionNames)
        {
            index++;
            if (name == "INISystem")
                continue;

            string idText = ini.Get(name, "IDOverride") ?? Integer(index);
            if (!TryInteger(idText, out int id) || id < 0)
                throw new CliException("invalid_catalog", $"Invalid IDOverride '{idText}' in [{name}].");

            var parameters = new List<ParameterDefinition>();
            for (int position = 1; position <= (isEvent ? 4 : TriggerActionFormat.ParameterCount); position++)
            {
                string type = ini.Get(name, $"P{position}Type") ?? nameof(TriggerParamType.Unused);
                if (!Enum.TryParse(type, out TriggerParamType parsedType) ||
                    (!Enum.IsDefined(parsedType) && (int)parsedType >= 0))
                    throw new CliException("invalid_catalog", $"Unknown parameter type '{type}' in [{name}] P{position}Type.");

                if (isEvent && position > 2 && parsedType == TriggerParamType.Unused)
                    continue;

                bool fixedValue = (int)parsedType < 0 || parsedType == TriggerParamType.Unused;
                string defaultValue = "0";
                if ((int)parsedType < 0)
                {
                    bool reverse = !IsFalse(ini.Get(name, $"P{position}ReverseNegative"));
                    int value = (int)parsedType;
                    defaultValue = (reverse ? Math.Abs((long)value) : value).ToString(CultureInfo.InvariantCulture);
                }
                else if (!isEvent && position == TriggerActionFormat.ParameterCount &&
                         parsedType is TriggerParamType.Unused or TriggerParamType.WaypointZZ)
                {
                    defaultValue = "A";
                }

                string typeName = (int)parsedType < 0 ? "Constant" : parsedType.ToString();
                parameters.Add(new ParameterDefinition(position, typeName, defaultValue, fixedValue));
            }

            var definition = new OpcodeDefinition(id, name, ini.Get(name, "Name") ?? name,
                ini.Get(name, "Description") ?? string.Empty, !IsFalse(ini.Get(name, "Available")), parameters.ToArray());
            if (!result.TryAdd(id, definition))
                throw new CliException("invalid_catalog", $"Duplicate opcode ID {id} in [{name}].");
        }

        if (result.Count == 0)
            throw new CliException("invalid_catalog", "The trigger catalog contains no definitions.");

        return result;
    }

    public StepList Decode(string? csv, bool isEvent)
    {
        if (csv is null)
            return new StepList(null, "Missing record.");

        string[] fields = csv.Split(',');
        if (!TryInteger(fields[0], out int count) || count < 0 || count > (fields.Length - 1) / (isEvent ? 3 : TriggerActionFormat.FieldCount))
            return new StepList(null, "Invalid count or incomplete records.");

        var result = new List<TriggerStep>(count);
        int cursor = 1;
        for (int index = 0; index < count; index++)
        {
            if (cursor >= fields.Length || !TryInteger(fields[cursor], out int opcode) || opcode < 0)
                return new StepList(null, $"Invalid opcode at record {index + 1}.");

            if (isEvent)
            {
                if (!Events.TryGetValue(opcode, out var definition))
                    return new StepList(null, $"Unknown event opcode {opcode}. Select a game or supply --events to decode its parameter count.", true);

                int countForOpcode = definition.Parameters.Length;
                if (fields.Length - cursor - 1 < countForOpcode)
                    return new StepList(null, $"Incomplete parameters for event {opcode} at record {index + 1}.");

                result.Add(new TriggerStep(opcode, definition.Name, fields[(cursor + 1)..(cursor + 1 + countForOpcode)]));
                cursor += countForOpcode + 1;
            }
            else
            {
                // Use the same fixed-width decoder as the WAE editor.
                var action = TriggerActionFormat.Parse(fields, cursor);
                if (action is null)
                    return new StepList(null, $"Incomplete parameters for action {opcode} at record {index + 1}.");

                result.Add(new TriggerStep(opcode, Actions.GetValueOrDefault(opcode)?.Name, action.Value.Parameters));
                cursor += TriggerActionFormat.FieldCount;
            }
        }

        return cursor == fields.Length ? new StepList(result.ToArray(), null) : new StepList(null, "Trailing fields after the declared records.");
    }

    public static bool TryInteger(string text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    public static string Integer(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static bool IsFalse(string? value) => value?.ToLowerInvariant() is "no" or "false" or "0";
}
