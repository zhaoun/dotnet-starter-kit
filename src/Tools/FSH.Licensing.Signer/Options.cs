namespace FSH.Licensing.Signer;

/// <summary>
/// A dumb <c>--name value</c> reader. No parsing framework: the signing tool must stay runnable years
/// after anyone who could upgrade its dependencies has gone, and every dependency is a way for it to
/// break.
/// </summary>
internal sealed class Options
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    private Options()
    {
    }

    internal static Options Parse(string[] args)
    {
        var options = new Options();

        // A while loop rather than a for with an in-body increment: every flag consumes either one token
        // (a switch) or two (a value), and the index has to move by whatever was actually consumed.
        var index = 1;
        while (index < args.Length - 1)
        {
            if (args[index].StartsWith("--", StringComparison.Ordinal))
            {
                options._values[args[index][2..]] = args[index + 1];
                index += 2;
                continue;
            }

            index++;
        }

        return options;
    }

    internal string? GetValue(string name) => _values.GetValueOrDefault(name);

    internal bool TryGetValue(string name, out string value) => _values.TryGetValue(name, out value!);

    internal string Required(string name) =>
        _values.GetValueOrDefault(name) ?? throw new ArgumentException($"--{name} is required.");
}
