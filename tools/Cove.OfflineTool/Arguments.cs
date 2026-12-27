namespace Cove.OfflineTool;

internal sealed class UsageException(string message) : Exception(message);

/// <summary>Options in the order given, because <c>build</c> attaches file details to the preceding <c>--file</c>.</summary>
internal sealed class Arguments
{
    private readonly List<(string Name, string Value)> _options = [];
    private readonly List<string> _positional = [];

    public Arguments(IEnumerable<string> args, params string[] allowed)
    {
        using var items = args.GetEnumerator();
        while (items.MoveNext())
        {
            if (!items.Current.StartsWith("--", StringComparison.Ordinal))
            {
                _positional.Add(items.Current);
                continue;
            }
            var name = items.Current[2..];
            if (!allowed.Contains(name, StringComparer.Ordinal)) throw new UsageException($"Unknown option --{name}.");
            if (!items.MoveNext()) throw new UsageException($"Option --{name} needs a value.");
            _options.Add((name, items.Current));
        }
    }

    public IReadOnlyList<(string Name, string Value)> Options => _options;

    public IReadOnlyList<string> All(string name) => [.. _options.Where(o => o.Name == name).Select(o => o.Value)];

    public string? Optional(string name) => All(name) switch
    {
        [] => null,
        [var one] => one,
        _ => throw new UsageException($"Option --{name} is given more than once."),
    };

    public string Required(string name) => Optional(name) ?? throw new UsageException($"Option --{name} is required.");

    public int Days(string name, int fallback) => Optional(name) is not { } text ? fallback
        : int.TryParse(text, out var days) && days is > 0 and <= 36_500 ? days : throw new UsageException($"Option --{name} needs a number of days from 1 to 36500.");

    public string Package() => _positional is [var one] ? one : throw new UsageException("Give exactly one package file.");

    public void NoPositional()
    {
        if (_positional.Count > 0) throw new UsageException("Unexpected argument.");
    }
}
