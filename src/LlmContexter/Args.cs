namespace LlmContexter;

/// <summary>
/// Command arguments split into positionals and flags. A value flag consumes the
/// next token, a switch consumes none. Any other token starting with '-' is
/// rejected with the command's usage, as is a value flag with nothing after it.
/// </summary>
internal sealed class Args
{
    private readonly Dictionary<string, string?> _flags;

    public IReadOnlyList<string> Positionals { get; }

    private Args(List<string> positionals, Dictionary<string, string?> flags)
    {
        Positionals = positionals;
        _flags = flags;
    }

    public static Args Parse(string[] rest, string usage, string[] valueFlags, string[] switches)
    {
        var positionals = new List<string>();
        var flags = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var i = 0; i < rest.Length; i++)
        {
            var token = rest[i];
            if (valueFlags.Contains(token))
            {
                if (i + 1 >= rest.Length)
                {
                    throw new ContexterError($"flag '{token}' needs a value\n{usage}");
                }
                flags[token] = rest[++i];
            }
            else if (switches.Contains(token))
            {
                flags[token] = null;
            }
            else if (token.StartsWith('-'))
            {
                throw new ContexterError($"unknown argument '{token}'\n{usage}");
            }
            else
            {
                positionals.Add(token);
            }
        }
        return new Args(positionals, flags);
    }

    public bool Has(string flag) => _flags.ContainsKey(flag);

    public string? Value(string flag) => _flags.GetValueOrDefault(flag);

    public int? Int(string flag, int min)
    {
        var raw = Value(flag);
        if (raw is null)
        {
            return null;
        }
        return int.TryParse(raw, out var n) && n >= min
            ? n
            : throw new ContexterError($"{flag} needs a whole number of at least {min} (got '{raw}')");
    }

    /// <summary>The single positional, or the usage error when there is none or more than one.</summary>
    public string One(string usage) =>
        Positionals.Count == 1 ? Positionals[0] : throw new ContexterError(usage);
}
