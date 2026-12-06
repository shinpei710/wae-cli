using System.Text.Encodings.Web;
using System.Text.Json;

namespace MapEditorCli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };

    private const string Help = """
        wae-cli 0.1.0 — Westwood mission map CLI for RA2, Yuri's Revenge and Tiberian Sun

        wae-cli inspect MAP [--section NAME [--id KEY] | --trigger ID] [--offset N] [--limit N]
        wae-cli catalog [--kind event|action] [--id N] [--query TEXT] [--offset N] [--limit N]
        wae-cli validate MAP
        wae-cli apply MAP --patch FILE|- [--dry-run | --output NEW_MAP] [--expect-sha256 HEX]
        wae-cli schema
        wae-cli --version

        Map and catalog options
          --game auto|ra2|yr|ts     Defaults to auto. Select a game for its full catalog.
          --events FILE            Override the event catalog with a WAE-format INI.
          --actions FILE           Override the action catalog with a WAE-format INI.
          --encoding NAME          Override map encoding, e.g. gb18030 or windows-1252.

        Commands emit a JSON result. Exit codes: 0 success, 2 input/usage, 3 invalid map,
        4 patch conflict, 5 I/O failure. Use schema for the patch document format.
        """;

    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help" || args is [_, "--help"])
        {
            Console.WriteLine(Help);
            return 0;
        }

        try
        {
            return Run(args);
        }
        catch (CliException error)
        {
            return Result(false, error.ExitCode, error: new { error.Code, error.Message });
        }
        catch (JsonException error)
        {
            return Result(false, 2, error: new { code = "invalid_json", error.Message });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Result(false, 5, error: new { code = "io_error", error.Message });
        }
        catch (ArgumentException error)
        {
            return Result(false, 2, error: new { code = "invalid_argument", error.Message });
        }
    }

    private static int Run(string[] args)
    {
        string command = args[0];
        if (command is "--version" or "version")
        {
            Arguments.Parse(args, 0, []);
            return Result(true, 0, new { version = typeof(Program).Assembly.GetName().Version!.ToString(3) });
        }

        if (command == "schema")
        {
            Arguments.Parse(args, 0, []);
            using var stream = typeof(Program).Assembly.GetManifestResourceStream("Patch.schema.json");
            using var schema = JsonDocument.Parse(stream!);
            return Result(true, 0, new { patchSchema = schema.RootElement });
        }

        string[] common = ["game", "events", "actions"];
        var options = command switch
        {
            "catalog" => Arguments.Parse(args, 0, [.. common, "kind", "id", "query", "limit", "offset"]),
            "inspect" => Arguments.Parse(args, 1, [.. common, "encoding", "section", "id", "trigger", "limit", "offset"]),
            "validate" => Arguments.Parse(args, 1, [.. common, "encoding"]),
            "apply" => Arguments.Parse(args, 1, [.. common, "encoding", "patch", "output", "expect-sha256"], "dry-run"),
            _ => throw new CliException("usage", $"Unknown command '{command}'. Run wae-cli --help.")
        };

        var catalog = TriggerCatalog.Load(options["game"], options.MapPath, options["events"], options["actions"]);
        if (command == "catalog")
            return ShowCatalog(options, catalog);

        string mapPath = Path.GetFullPath(options.MapPath!);
        byte[] bytes = File.ReadAllBytes(mapPath);
        string hash = IniDocument.Sha256(bytes);
        var document = IniDocument.FromBytes(bytes, options["encoding"]);
        var mission = new Mission(document, catalog);

        return command switch
        {
            "inspect" => Inspect(options, mapPath, hash, document, mission, catalog),
            "validate" => Validate(mapPath, hash, mission, catalog),
            _ => Apply(options, mapPath, hash, document, mission, catalog)
        };
    }

    private static int ShowCatalog(Arguments options, TriggerCatalog catalog)
    {
        string? kind = options["kind"];
        if (kind is not (null or "event" or "action"))
            throw new CliException("usage", "--kind must be event or action.");

        int? id = options["id"] is null ? null : options.Number("id", 0);
        string? query = options["query"];
        var all = new[] { ("event", catalog.Events), ("action", catalog.Actions) }
            .Where(pair => kind is null || kind == pair.Item1)
            .SelectMany(pair => pair.Item2.Values.OrderBy(definition => definition.Id).Select(definition => new
            {
                kind = pair.Item1,
                definition.Id,
                definition.Key,
                definition.Name,
                definition.Description,
                definition.Available,
                definition.Parameters
            }))
            .Where(item => (id is null || id == item.Id) &&
                (query is null || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 item.Key.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        return Result(true, 0, new { game = catalog.Profile, results = Page(all, options) });
    }

    private static int Inspect(Arguments options, string path, string hash, IniDocument document, Mission mission, TriggerCatalog catalog)
    {
        string? section = options["section"];
        string? trigger = options["trigger"];
        string? id = options["id"];
        if ((trigger is not null && section is not null) || (id is not null && section is null))
            throw new CliException("usage", "Use --trigger ID or --section NAME [--id KEY].");
        if ((options["limit"] is not null || options["offset"] is not null) && (section is null || id is not null))
            throw new CliException("usage", "--limit and --offset require a section listing.");

        object data;
        if (trigger is not null)
        {
            data = mission.Trigger(trigger);
        }
        else if (section is not null)
        {
            if (!document.HasSection(section))
                throw new CliException("section_not_found", $"Section [{section}] does not exist.");

            if (id is null)
            {
                data = Page(document.Entries(section).ToArray(), options);
            }
            else
            {
                string value = document.Get(section, id) ?? throw new CliException("entry_not_found", $"[{section}] {id} does not exist.");
                data = new { section, key = id, value };
            }
        }
        else
        {
            data = mission.Summary();
        }

        return Result(true, 0, new { path, sha256 = hash, game = catalog.Profile, result = data });
    }

    private static object Page<T>(T[] items, Arguments options)
    {
        int offset = options.Number("offset", 0);
        int limit = options.Number("limit", 50, 1, 1000);

        return new { total = items.Length, offset, limit, items = items.Skip(offset).Take(limit).ToArray() };
    }

    private static int Validate(string path, string hash, Mission mission, TriggerCatalog catalog)
    {
        var issues = mission.Validate();
        bool valid = issues.All(issue => issue.Severity != "error");

        return Result(valid, valid ? 0 : 3, new { path, sha256 = hash, game = catalog.Profile, valid, issues });
    }

    private static int Apply(Arguments options, string source, string hash, IniDocument document, Mission mission, TriggerCatalog catalog)
    {
        bool dryRun = options["dry-run"] is not null;
        string patch = options["patch"] ?? throw new CliException("usage", "apply requires --patch FILE or --patch -.");
        string? output = options["output"] is string outputPath ? Path.GetFullPath(outputPath) : null;
        if (!dryRun && output is null)
            throw new CliException("usage", "apply requires --output NEW_MAP or --dry-run.");
        if (output is not null)
            CheckDestination(source, output);

        if (options["expect-sha256"] is string expected)
        {
            if (expected.Length != 64 || !expected.All(Uri.IsHexDigit))
                throw new CliException("usage", "--expect-sha256 must be 64 hexadecimal characters.");
            if (!hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new CliException("source_changed", "The source SHA-256 differs from --expect-sha256.", 4);
        }

        using var json = patch == "-" ? Console.OpenStandardInput() : File.OpenRead(patch);
        var changes = new Patch(document, catalog).Apply(json);
        var issues = mission.Validate();
        bool valid = issues.All(issue => issue.Severity != "error");
        byte[]? outputBytes = valid ? document.ToBytes() : null;
        if (outputBytes is not null && !dryRun)
            WriteNewFile(output!, outputBytes);

        return Result(valid, valid ? 0 : 3, new
        {
            source,
            sourceSha256 = hash,
            output,
            outputSha256 = outputBytes is null ? null : IniDocument.Sha256(outputBytes),
            game = catalog.Profile,
            dryRun,
            written = valid && !dryRun,
            changes,
            issues
        });
    }

    private static void CheckDestination(string source, string output)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(source, output, comparison) || File.Exists(output) || Directory.Exists(output) ||
            new FileInfo(output).LinkTarget is not null)
            throw new CliException("output_exists", $"Output already exists: {output}", 4);
    }

    private static void WriteNewFile(string output, byte[] contents)
    {
        string temp = Path.Combine(Path.GetDirectoryName(output)!, ".wae-cli-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(temp, output, overwrite: false);
            }
            catch (IOException) when (File.Exists(output) || Directory.Exists(output) || new FileInfo(output).LinkTarget is not null)
            {
                throw new CliException("output_exists", $"Output already exists: {output}", 4);
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static int Result(bool ok, int exitCode, object? data = null, object? error = null)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { protocolVersion = 1, ok, data, error }, JsonOptions));
        return exitCode;
    }

    private sealed class Arguments(string? mapPath, Dictionary<string, string> options)
    {
        public string? MapPath { get; } = mapPath;
        public string? this[string name] => options.GetValueOrDefault(name);

        public int Number(string name, int fallback, int min = 0, int max = int.MaxValue)
        {
            if (this[name] is not string text)
                return fallback;
            if (!TriggerCatalog.TryInteger(text, out int number) || number < min || number > max)
                throw new CliException("usage", $"--{name} must be an integer between {min} and {max}.");

            return number;
        }

        public static Arguments Parse(string[] args, int expectedPaths, string[] values, params string[] flags)
        {
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            var paths = new List<string>();
            bool readOptions = true;
            for (int index = 1; index < args.Length; index++)
            {
                string item = args[index];
                if (readOptions && item == "--")
                {
                    readOptions = false;
                    continue;
                }

                if (!readOptions || !item.StartsWith('-'))
                {
                    paths.Add(item);
                    continue;
                }

                string key = item.StartsWith("--", StringComparison.Ordinal) ? item[2..] : item;
                bool isFlag = flags.Contains(key, StringComparer.Ordinal);
                if (!isFlag && !values.Contains(key, StringComparer.Ordinal))
                    throw new CliException("usage", $"Unknown option '{item}'.");
                if (!isFlag && (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal)))
                    throw new CliException("usage", $"Missing value for '{item}'.");
                if (!options.TryAdd(key, isFlag ? "true" : args[++index]))
                    throw new CliException("usage", $"Duplicate option '{item}'.");
            }

            if (paths.Count != expectedPaths)
                throw new CliException("usage", expectedPaths == 0 ? "This command takes no map path." : "This command requires one map path.");

            return new Arguments(paths.SingleOrDefault(), options);
        }
    }
}
