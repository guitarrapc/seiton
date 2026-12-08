namespace Seiton.Cli;

/// <summary>Joins repeated <c>--ignore</c> options. The CLI framework keeps only the value of the last one.</summary>
internal static class CliIgnoreArgs
{
    /// <summary>
    /// Returns <paramref name="args"/> with the values of every <c>--ignore</c> joined by commas into the first one. The
    /// framework splits a value at its commas, so the patterns are the same as when each option is read. The arguments
    /// behind <c>--</c> are not options, so they stay as they are. An <c>--ignore</c> behind a file is joined too,
    /// although the framework reads every argument behind the first file as a file. Finding that file would need to
    /// know which options take a value.
    /// </summary>
    internal static string[] MergeRepeated(string[] args)
    {
        var count = 0;
        for (var i = 0; i < args.Length - 1 && args[i] != "--"; i++)
        {
            if (args[i] == "--ignore")
            {
                count++;
                i++;
            }
        }

        if (count < 2)
        {
            return args;
        }

        var merged = new List<string>(args.Length);
        var valueIndex = -1;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--")
            {
                for (; i < args.Length; i++)
                {
                    merged.Add(args[i]);
                }

                break;
            }

            if (args[i] == "--ignore" && i + 1 < args.Length)
            {
                i++;
                if (valueIndex < 0)
                {
                    merged.Add("--ignore");
                    valueIndex = merged.Count;
                    merged.Add(args[i]);
                }
                else
                {
                    merged[valueIndex] += "," + args[i];
                }

                continue;
            }

            merged.Add(args[i]);
        }

        return [.. merged];
    }
}
