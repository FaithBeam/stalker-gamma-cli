using Stalker.Gamma.ModList;

const string usage = """
    Adds the file names and MD5s from ModDB to GAMMA's modpack_maker_list.txt

    Options:
      --output <path>     Where to write the list. It's only written when every line is complete.
      --only <ids>        Only the lines with these download ids, separated by commas
      --compare <url>     A list to compare with. Differences are printed. They fail the run, unless
                          they're only in the address of the addon's page.
      --source <url>      The list to add to [Default: Stalker_GAMMA's on GitHub]
      --delay <seconds>   The pause between requests to ModDB [Default: 1.5]
    """;

var source =
    "https://raw.githubusercontent.com/Grokitach/Stalker_GAMMA/refs/heads/main/G.A.M.M.A/modpack_data/modpack_maker_list.txt";
string? output = null;
string? compare = null;
HashSet<string>? only = null;
var delay = 1.5;
for (var i = 0; i < args.Length; i += 2)
{
    var value = args.ElementAtOrDefault(i + 1);
    switch (args[i])
    {
        case "--output" when value is not null:
            output = value;
            break;
        case "--only" when value is not null:
            only = [.. value.Split(',', StringSplitOptions.TrimEntries)];
            break;
        case "--compare" when value is not null:
            compare = value;
            break;
        case "--source" when value is not null:
            source = value;
            break;
        case "--delay"
            when double.TryParse(
                value,
                System.Globalization.CultureInfo.InvariantCulture,
                out var seconds
            )
                && seconds >= 0:
            delay = seconds;
            break;
        default:
            Console.Error.WriteLine(usage);
            return 2;
    }
}
if (output is not null && only is not null)
{
    Console.Error.WriteLine("--output needs the whole list, so it can't be used with --only");
    return 2;
}

using var http = new HttpClient();
var client = new ModDbClient(TimeSpan.FromSeconds(delay));
try
{
    var lines = await new ModListBuilder(client.FetchAsync).BuildAsync(
        await http.GetStringAsync(source),
        only
    );
    Console.WriteLine($"{lines.Count} lines, {client.Requests} requests to ModDB");
    if (only is not null)
    {
        var missing = only.Except(lines.Select(l => ModListBuilder.DownloadId(l)!)).ToList();
        if (missing.Count > 0)
        {
            throw new ModListException($"Not in the list: {string.Join(", ", missing)}");
        }
    }

    if (output is not null)
    {
        await File.WriteAllTextAsync(output, string.Join('\n', lines));
    }

    if (compare is not null)
    {
        var (differences, addresses) = ModListComparer.Compare(
            lines,
            await http.GetStringAsync(compare),
            only
        );
        Console.WriteLine($"{addresses.Count} lines have another address than in {compare}");
        addresses.ForEach(Console.WriteLine);
        Console.WriteLine($"{differences.Count} lines are different");
        differences.ForEach(Console.WriteLine);
        return differences.Count == 0 ? 0 : 1;
    }
    return 0;
}
catch (Exception e) when (e is ModListException or HttpRequestException)
{
    Console.Error.WriteLine($"Error: {e.Message}");
    return 1;
}
