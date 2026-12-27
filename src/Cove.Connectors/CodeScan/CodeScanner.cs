using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Cove.Domain.Classification;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.CodeScan;

/// <summary>
/// One place where cryptography is used. <paramref name="Classification"/> is one of <see cref="CryptoClass"/>, from the algorithm
/// registry, and null for a key written in the file: that is not an algorithm. A hash or symmetric cipher whose name COVE cannot read keeps
/// that class, with an <paramref name="UnknownReason"/>. <paramref name="Text"/> is null where the line holds a key or could not be cleaned.
/// </summary>
public sealed record CodeFinding(string Path, int Line, string RuleId, string Function, string? Algorithm, int? KeyBits, string? Classification,
    string? Weakness, string? WeaknessReason, string? UnknownReason, string? Text);

/// <summary>Why COVE cannot judge a use. <see cref="CodeAdvice"/> reads the stored reason, so a changed text needs the old one there too.</summary>
public static class CodeUnknown
{
    public const string InVariable = "The algorithm is in a variable. A review does not follow a value to where it is set.";
    /// <summary>The same reason in its former words, as older reviews have it.</summary>
    public const string InVariableBefore = "The algorithm is in a variable. COVE does not follow a value to where it is set.";
    public const string NoName = "This line does not name an algorithm.";
    public const string Version = "This sets the TLS version. The version alone does not say whether the key exchange is quantum-safe.";
    public const string HashOnly = "This names only the hash. The kind of key decides, and it is not on this line.";
    public const string KeyLike = "The name on this line looks like a key, so it was not kept.";
}

/// <summary>How many uses there are of each class, the ones past the limit included.</summary>
public sealed record CodeCounts(int Classical, int Hybrid, int PostQuantum, int Symmetric, int Hash, int Unknown, int Keys)
{
    public int Total => Classical + Hybrid + PostQuantum + Symmetric + Hash + Unknown + Keys;
}

public sealed record CodeTally(string Name, int Files);

/// <summary>
/// What one scan found. <paramref name="Wrapper"/> is the name of the one folder around the project that the paths leave out, or null;
/// an archive from a code host has its commit in it. <paramref name="Libraries"/> are at most <see cref="CodeScanner.MaxLibraries"/>, the kind that needs a look first.
/// </summary>
public sealed record CodeScanResult(string RuleSetVersion, string RegistryVersion, IReadOnlyList<CodeFinding> Findings, CodeCounts Counts, int FilesRead, int CommentLines,
    IReadOnlyList<CodeTally> Languages, IReadOnlyList<CodeTally> Skipped, string? CutReason,
    IReadOnlyList<CodeLibrary> Libraries, string? LibraryListVersion, string? Wrapper);

/// <summary>The upload cannot be scanned at all. The message is for the person who sent it.</summary>
public sealed class CodeScanException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Why a file was not read.</summary>
public static class CodeSkip
{
    public const string Libraries = "libraries";
    public const string Tests = "tests";
    public const string Minified = "minified";
    public const string Archives = "archives";
    public const string OtherTypes = "otherTypes";
    public const string Binary = "binary";
    public const string TooLarge = "tooLarge";
    public const string Damaged = "damaged";
    public const string NotReached = "notReached";
    public static readonly IReadOnlyList<string> All = [Libraries, Tests, Minified, Archives, OtherTypes, Binary, TooLarge, Damaged, NotReached];
}

/// <summary>
/// Reads a zip of source code from memory and lists where cryptography is used. It finds calls and named algorithms and does not follow a
/// value from line to line. Nothing is extracted: an entry's name is only a label.
/// </summary>
public static partial class CodeScanner
{
    public const int MaxPath = 400;
    public const int MaxAlgorithm = 200;
    public const int MaxLibraries = Domain.Entities.CodeScan.MaxLibraries;
    /// <summary>The most different libraries COVE counts, so that a zip full of made-up names does not fill the memory.</summary>
    private const int MaxCountedLibraries = 100_000;
    /// <summary>A line of script longer than this was written by a tool.</summary>
    private const int MinifiedLine = 5000;
    /// <summary>How the files that only declare libraries stand among the languages.</summary>
    private const string DependencyFileName = "Dependency files";

    /// <summary>What <see cref="CodeScanResult.CutReason"/> says when only the list of libraries has gaps.</summary>
    [GeneratedRegex(@"COVE keeps [^ ]+ libraries of one scan\. It counted (?:at least )?[^ ]+\.|Every library is listed, but not every file that declares it\.|COVE could not read [^ ]+ dependency files?, so libraries can be missing\.|This review lists [^ ]+ of (?:at least )?[^ ]+ libraries\.|[^ ]+ dependency files? could not be read, so libraries can be missing\.")]
    private static partial Regex OnlyLibraries();

    /// <summary>Whether a review left files or findings unread, by the reason it keeps. With gaps in its libraries only, the code itself was read in full.</summary>
    public static bool LeftUnread(string? cutReason) => cutReason is not null && !string.IsNullOrWhiteSpace(OnlyLibraries().Replace(cutReason, ""));

    /// <param name="source">How the zip came, one of <see cref="CodeScanSource"/>: it decides which folder around the project is left out.</param>
    /// <param name="repositoryUrl">The repository the findings will link to, or null.</param>
    public static CodeScanResult Scan(Stream zip, CodeScanOptions limits, string source, string? repositoryUrl, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        if (!ZipDirectory.TryCount(zip, limits.MaxEntries, out var stated, out var tooMany)) throw NotAZip();
        // Before .NET builds an object for each entry, and whatever number the zip states.
        if (tooMany)
            throw new CodeScanException("too_many_files", $"This zip holds {(stated > limits.MaxEntries ? $"{stated:N0}" : $"more than {limits.MaxEntries:N0}")} entries. The limit is {limits.MaxEntries:N0}. Leave out libraries and build output, or upload one part at a time.");
        ZipArchive archive;
        IReadOnlyCollection<ZipArchiveEntry> entries;
        try
        {
            archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
            entries = archive.Entries;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException or NotSupportedException)
        {
            throw NotAZip();
        }
        using (archive)
        {
            var run = new Run(CodeRules.Current, limits, clock, Wrapper(entries, source, repositoryUrl));
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                run.Read(entry, ct);
            }
            return run.Result();
        }
    }

    /// <summary>
    /// The one folder that holds every file, when it is the wrapping and not part of the project: a label leaves it out. Where findings
    /// link to a repository it has to be named as one packs it, because a path that lacks a folder leads nowhere. Without a repository
    /// there are no links, and any such folder goes. What the folder holds never counts, so a label stays the same from review to review.
    /// </summary>
    private static string? Wrapper(IEnumerable<ZipArchiveEntry> entries, string source, string? repositoryUrl)
    {
        string? top = null;
        foreach (var entry in entries)
        {
            if (IsFolder(entry)) continue;
            var parts = WholePath(entry.FullName).Split('/');
            if (IsFromMac(parts)) continue;
            if (parts.Length < 2 || (top ??= parts[0]) != parts[0]) return null;
        }
        if (top is null || RepositoryAddress.IsArchiveFolder(top)) return top;
        return source switch
        {
            CodeScanSource.Repository => top,
            CodeScanSource.Pipeline => null,
            _ => repositoryUrl is null || RepositoryAddress.IsNamedAfter(top, repositoryUrl) ? top : null,
        };
    }

    private static bool IsFolder(ZipArchiveEntry entry) => entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');

    /// <summary>What macOS adds to a zip or a folder on its own. It is no part of the project.</summary>
    private static bool IsFromMac(string[] parts) => parts[0] == "__MACOSX" || parts[^1] == ".DS_Store";

    private static CodeScanException NotAZip() => new("not_a_zip", "This file is not a zip, or it is damaged. Pack the source folder as a zip and upload that.");

    /// <summary>A label that is safe to show: forward slashes, no root, no "..", no control characters.</summary>
    public static string CleanPath(string name) => Shorten(WholePath(name));

    private static string WholePath(string name)
    {
        var parts = name.Replace('\\', '/').Split('/').Select(p => new string([.. p.Where(c => !char.IsControl(c))]).Trim()).Where(p => p.Length > 0 && p is not ("." or ".."));
        return string.Join('/', parts);
    }

    private static string Shorten(string path)
    {
        // The end of a long path says more than its start.
        return path.Length <= MaxPath ? path : "…" + path[^(MaxPath - 1)..];
    }

    private sealed partial class Run(CodeRules rules, CodeScanOptions limits, Stopwatch clock, string? wrapper)
    {
        private readonly List<CodeFinding> _findings = [];
        private readonly Dictionary<string, int> _languages = [];
        private readonly Dictionary<string, int> _skipped = [];
        private readonly Dictionary<string, int> _counts = [];
        private readonly Dictionary<string, IReadOnlyList<CodeRule>> _rulesByKind = [];
        private readonly Dictionary<(string, string, string?, int?), AlgorithmClass> _classes = [];
        /// <summary>For each kind the first declaration of each library, and the further ones. Each list goes up to the limit.</summary>
        private readonly Dictionary<string, (List<CodeLibrary> First, List<CodeLibrary> Again)> _libraries = CodeLibraryKind.All.ToDictionary(k => k, _ => (new List<CodeLibrary>(), new List<CodeLibrary>()));
        private readonly HashSet<(string Ecosystem, string Key)> _known = [];
        private readonly TimeSpan _limit = TimeSpan.FromSeconds(limits.MaxSeconds);
        private long _bytes;
        private int _read, _commentLines, _declarations, _unreadDependencies;
        private string? _stopped;

        private string TimeUp => $"The scan stopped after {limits.MaxSeconds} seconds, so some files were not read.";
        private bool OutOfTime => clock.Elapsed > _limit;

        public void Read(ZipArchiveEntry entry, CancellationToken ct)
        {
            if (IsFolder(entry)) return;
            var whole = WholePath(entry.FullName);
            var folders = whole.Split('/');
            if (IsFromMac(folders)) return;
            // The wrapping is not part of the project, so its name skips nothing. Every other folder counts, also one that the shortened label leaves out.
            var path = wrapper is null ? whole : whole[(wrapper.Length + 1)..];
            var segments = path.Split('/');
            var file = segments[^1];
            bool In(string group) => segments[..^1].Any(s => rules.Skip[group].Contains(s, StringComparer.OrdinalIgnoreCase));
            bool Ends(string group) => rules.Skip[group].Any(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase));

            // Code that a tool wrote is nobody's to fix by hand, like a library: a folder named generated, and files such as x.pb.go.
            if (In(CodeSkip.Libraries) || rules.Matches("generatedFiles", file)) { Skip(CodeSkip.Libraries); return; }
            if (In(CodeSkip.Tests) || segments[..^1].Any(s => rules.Matches("testFolders", s)) || rules.Matches("testFiles", file) || rules.KindOf(file) == "javascript" && rules.Matches("testScripts", file)) { Skip(CodeSkip.Tests); return; }
            if (Ends(CodeSkip.Minified)) { Skip(CodeSkip.Minified); return; }
            if (Ends(CodeSkip.Archives)) { Skip(CodeSkip.Archives); return; }
            var ecosystem = DependencyFiles.EcosystemOf(file, folders.Length > 1 ? folders[^2] : null);
            var kind = rules.KindOf(file);
            if (kind is null && ecosystem is null) { Skip(CodeSkip.OtherTypes); return; }
            // A dependency file that cannot be read is said: without its libraries the review is not complete.
            void SkipUnread(string reason)
            {
                Skip(reason);
                if (ecosystem is not null && reason != CodeSkip.NotReached) _unreadDependencies++;
            }
            if (entry.Length > limits.MaxFileBytes) { SkipUnread(CodeSkip.TooLarge); return; }
            if (_stopped is null && OutOfTime) _stopped = TimeUp;
            if (_stopped is not null) { Skip(CodeSkip.NotReached); return; }

            var (bytes, problem) = Bytes(entry, ct);
            if (bytes is null) { SkipUnread(problem!); return; }
            if (Text(bytes) is not { } text) { SkipUnread(CodeSkip.Binary); return; }
            var starts = SourceText.LineStarts(text);
            if (kind == "javascript" && Enumerable.Range(1, starts.Length).Any(l => (l < starts.Length ? starts[l] : text.Length) - starts[l - 1] > MinifiedLine)) { Skip(CodeSkip.Minified); return; }

            bool Stop()
            {
                ct.ThrowIfCancellationRequested();
                return OutOfTime;
            }
            var label = Shorten(path);
            var declares = ecosystem is not null && Declare(ecosystem, file, label, text, Stop);
            if (kind is null)
            {
                if (!declares) { SkipUnread(CodeSkip.Damaged); return; }
                Count(DependencyFileName);
                return;
            }
            if (ecosystem is not null && !declares) _unreadDependencies++;
            var language = rules.Kinds[kind];
            var (code, commentLines) = SourceText.WithoutComments(text, language.Comments, kind, Stop);
            if (code is null)
            {
                _stopped ??= TimeUp;
                Skip(CodeSkip.NotReached);
                return;
            }
            _commentLines += commentLines;
            Count(language.Name);
            Search(label, kind, text, code, starts, Stop);
        }

        private void Count(string language)
        {
            _read++;
            _languages[language] = _languages.GetValueOrDefault(language) + 1;
        }

        /// <summary>Notes the libraries of one dependency file, each once. False when the file cannot be read as what its name says.</summary>
        private bool Declare(string ecosystem, string file, string path, string text, Func<bool> stop)
        {
            if (DependencyFiles.Read(file, text, stop) is not { } declared) return false;
            foreach (var one in declared.GroupBy(d => CodeLibraries.KeyOf(ecosystem, d.Name), StringComparer.Ordinal))
            {
                var name = one.First().Name;
                if (CodeLibraries.Current.Find(ecosystem, name) is not { } known) continue;
                _declarations++;
                var (first, again) = _libraries[known.Kind];
                // Past the most COVE counts, a new name can no longer be told from a known one. By then the list is long full.
                var list = _known.Count < MaxCountedLibraries && _known.Add((ecosystem, one.Key)) ? first : again;
                if (list.Count < MaxLibraries) list.Add(new(ecosystem, name, one.Select(d => d.Version).FirstOrDefault(v => v is not null), path, known.Kind, known.Purpose));
            }
            if (stop()) _stopped ??= TimeUp;
            return true;
        }

        private void Skip(string reason) => _skipped[reason] = _skipped.GetValueOrDefault(reason) + 1;

        /// <summary>The bytes of one entry, counted as they come. The size in the header is only a claim, so the checksum is compared too.</summary>
        private (byte[]? Bytes, string? Problem) Bytes(ZipArchiveEntry entry, CancellationToken ct)
        {
            using var kept = new MemoryStream();
            var buffer = new byte[81920];
            var crc = 0xFFFFFFFFu;
            try
            {
                using var stream = entry.Open();
                int n;
                while ((n = stream.Read(buffer)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if ((_bytes += n) > limits.MaxUncompressedBytes)
                    {
                        _stopped = $"The files hold more than {limits.MaxUncompressedBytes / (1024 * 1024):N0} MB uncompressed, so some were not read.";
                        return (null, CodeSkip.NotReached);
                    }
                    if (kept.Length + n > limits.MaxFileBytes) return (null, CodeSkip.TooLarge);
                    kept.Write(buffer, 0, n);
                    for (var i = 0; i < n; i++) crc = CrcTable[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or EndOfStreamException or IOException)
            {
                // Encrypted, cut off or packed in a way .NET does not read.
                return (null, CodeSkip.Damaged);
            }
            return ~crc == entry.Crc32 ? (kept.ToArray(), null) : (null, CodeSkip.Damaged);
        }

        private static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256).Select(n =>
        {
            var c = (uint)n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            return c;
        })];

        private static string? Text(byte[] bytes)
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            var text = reader.ReadToEnd();
            return text.Contains('\0') ? null : text;
        }

        /// <summary>A use before it is written down: the line may still turn out to hold a key. <paramref name="Names"/> is what the rule read as names.</summary>
        private sealed record Use(int Line, CodeRule Rule, string? Algorithm, int? Bits, AlgorithmClass? Class, IReadOnlyList<string> Names);

        private void Search(string path, string kind, string text, string code, int[] starts, Func<bool> stop)
        {
            var uses = new List<Use>();
            // Every line a key touches: one written as bytes often runs over several.
            var keyLines = new HashSet<int>();
            var seen = new HashSet<(int, string, string?)>();
            var same = new Dictionary<(int, string, string, string?, string, bool), string>();
            var taken = new HashSet<(string, int)>();
            var once = new HashSet<(int, string, string)>();
            if (!_rulesByKind.TryGetValue(kind, out var own)) _rulesByKind[kind] = own = rules.For(kind);
            string? readable = null, chosen = null, bare = null;
            HashSet<string>? set = null;
            IReadOnlyList<(int Start, int End)>? aside = null;
            // Several rules look for the same import statements.
            var imports = new Dictionary<string, IReadOnlySet<string>>();
            var script = rules.ScriptAside.ContainsKey(kind);
            foreach (var rule in own)
            {
                if (!rule.Raw && !rule.MayBeIn(code)) continue;
                if (rule.Imported is { } from && !imports.ContainsKey(from)) imports[from] = rule.ImportedBy(code)!;
                var imported = rule.Imported is null ? null : imports[rule.Imported];
                if (imported is { Count: 0 }) continue;
                var place = 0;
                // Outside the whole-call rules, a table of names is out before anything else is asked.
                string Named() => readable ??= rules.WithoutTables(kind, code);
                for (var match = rule.Matcher.Match(rule.Raw ? text : imported is not null ? bare ??= rules.BareIn(kind, Named()) : !rule.Named ? code : script ? Named() : chosen ??= rules.WithoutAside(Named())); match.Success; match = match.NextMatch())
                {
                    var skipped = match.Groups["skip"].Success;
                    if (!skipped && rule.EachName is null) Take(match, 0);
                    else if (!skipped) for (var one = rule.EachName!.Match(match.Value); one.Success; one = one.NextMatch()) Take(one, match.Index);
                    if (stop()) break;
                }

                // One name, or one call. The offset is where the text starts that the match was found in.
                void Take(Match match, int offset)
                {
                    var name = match.Groups["alg"] is { Success: true } alg ? alg : match.Groups["list"] is { Success: true } list ? list : match.Groups["var"];
                    var (start, at) = (offset + match.Index + LeadingSpace(match.ValueSpan), offset + name.Index);
                    if (imported?.Contains(name.Value) == false || name.Success && NoUse(name.Value, at)
                        || rule.Asked && CodeCalls.OnlyAsks(code, at) || rule.Row && CodeCalls.IsRow(code, start, offset + match.Index + match.Length)
                        // Two rules can read one name: "sha1" in an HMAC is also a hash. The first rule knows more.
                        || name.Success && rule.Function != CodeFunction.HardCodedKey && !taken.Add((rule.Function, at))) return;
                    var line = SourceText.LineOf(starts, start);
                    // A line of thousands of equal settings is one use, and is not to be read thousands of times.
                    if (name.Success && rule.Function != CodeFunction.HardCodedKey && !once.Add((line, rule.Id, name.Value))) return;
                    foreach (var use in Uses(rule, match, line))
                    {
                        if (rule.Function == CodeFunction.HardCodedKey) keyLines.UnionWith(Enumerable.Range(line, SourceText.LineOf(starts, match.Index + match.Length - 1) - line + 1));
                        // Two rules can find the same call, and one line can hold it twice. It is one use.
                        if (!seen.Add((line, rule.Function, Spelled(use.Algorithm)))) continue;
                        // "RS256" beside "SHA256withRSA" is one algorithm with two names. "RS256" beside "SHA1withRSA" is two, and so is an HMAC with
                        // MD5 beside MD5 itself, which is worse off without a key.
                        if (use is { Class: { } known, Algorithm: { } written })
                        {
                            var key = (line, rule.Function, known.Family, known.Weakness, Sizes(written), known.Weakness is not null && CodeAdvice.IsHmac(rule.Id, written));
                            if (!same.TryAdd(key, rule.Id) && rule.Named && same[key] != rule.Id) continue;
                        }
                        uses.Add(use);
                    }
                }

                bool CalledAt(int end) => end < code.Length && code[end] == '(';

                // A name that is only compared, printed or refused. What is called there is a use, and so is a call the whole rule stands for.
                bool NoUse(string name, int at)
                {
                    if (!script || !rule.Named || CalledAt(at + name.Length)) return false;
                    aside ??= rules.AsideIn(kind, code);
                    while (place < aside.Count && aside[place].End <= at) place++;
                    return place < aside.Count && aside[place].Start <= at || imported is not null && (set ??= CodeRules.SetIn(code)).Contains(name);
                }
                if (stop())
                {
                    _stopped ??= TimeUp;
                    break;
                }
            }

            IReadOnlySet<int>? unsure = null;
            foreach (var line in uses.OrderBy(u => u.Line).GroupBy(u => u.Line))
            {
                // From the text without comments: what someone wrote beside the code is not needed, and may be a password.
                string? kept = null;
                if (_findings.Count < limits.MaxFindings && !keyLines.Contains(line.Key))
                {
                    var read = line.SelectMany(u => u.Names).ToHashSet(StringComparer.Ordinal);
                    // Where a line does not show what is code and what is text, nothing stays but the names the rules read.
                    kept = (unsure ??= TextLines.Of(text, kind)).Contains(line.Key)
                        ? SourceText.OnlyNames(line.Select(u => u.Algorithm).OfType<string>().Distinct(StringComparer.Ordinal))
                        : SourceText.Clean(SourceText.LineAt(code, starts, line.Key), name => read.Contains(name) || AreNames(name), kind);
                }
                foreach (var use in line)
                {
                    var counted = use.Class?.Classification ?? CodeFunction.HardCodedKey;
                    _counts[counted] = _counts.GetValueOrDefault(counted) + 1;
                    if (_findings.Count >= limits.MaxFindings) continue;
                    _findings.Add(new CodeFinding(path, line.Key, use.Rule.Id, use.Rule.Function, use.Algorithm, use.Bits, use.Class?.Classification, use.Class?.Weakness, use.Class?.WeaknessReason, use.Class?.UnknownReason, kept));
                }
            }
        }

        /// <summary>The sizes in a name: "RS256" and "SHA256withRSA" have the same. A name without a size, such as "SHA1", gives all its digits.</summary>
        private static string Sizes(string name) =>
            Digits().Matches(name).Select(m => m.Value).ToList() is var all && all.Exists(d => d.Length > 2) ? string.Join(' ', all.Where(d => d.Length > 2)) : string.Join(' ', all);

        [GeneratedRegex("[0-9]+", RegexOptions.NonBacktracking)]
        private static partial Regex Digits();

        /// <summary>A name for comparing: "RSA_OAEP" is "RSA-OAEP".</summary>
        private static string? Spelled(string? name) => name is null ? null : string.Concat(name.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();

        private static int LeadingSpace(ReadOnlySpan<char> match) => match.Length - match.TrimStart().Length;

        private IEnumerable<Use> Uses(CodeRule rule, Match match, int line)
        {
            if (rule.Function == CodeFunction.HardCodedKey)
            {
                var (called, secret) = (match.Groups["name"], match.Groups["secret"]);
                if (called.Success && (!KeyNames.SaysKey(called.Value) || (secret.Success && (!KeyNames.IsValue(secret.Value) || AreNames(secret.Value))))) yield break;
                // A value without a digit is a name or a placeholder.
                if (!secret.Success || secret.Value.Any(char.IsAsciiDigit)) yield return new(line, rule, null, null, null, []);
                yield break;
            }
            int? bits = match.Groups["bits"].Success ? int.Parse(match.Groups["bits"].ValueSpan, System.Globalization.CultureInfo.InvariantCulture) : null;
            if (match.Groups["list"].Success)
            {
                // A setting that offers several is one use for each verdict: what is quantum-safe in it, and what is not.
                var items = match.Groups["list"].Value.Split([',', ':', ';', '/', ' ', '\t', '\r', '\n', '"', '\'', '[', ']', '(', ')', '{', '}'], StringSplitOptions.RemoveEmptyEntries)
                    .Select(i => rule.Without(i.TrimStart('?', '*', '+'))).Where(i => i.Length > 0 && i[0] is not ('!' or '-')).Distinct(StringComparer.Ordinal).TakeWhile(_ => !OutOfTime).ToList();
                var whole = match.Groups["list"].Value.Trim();
                var names = items.Where(i => !SourceText.LooksLikeKey(i) || IsExactName(i)).ToList();
                IReadOnlyList<string> read = names.Count == items.Count ? [whole, .. names] : names;
                foreach (var group in items.Select(i => (Name: i, Class: Classify(rule, i, null))).GroupBy(i => i.Class.Classification))
                {
                    var worst = group.OrderBy(i => i.Class.Weakness switch { AlgorithmWeakness.Disallowed => 0, AlgorithmWeakness.Weak => 1, _ => 2 }).First().Class;
                    var known = group.Where(i => group.Key != CryptoClass.Unknown || !SourceText.LooksLikeKey(i.Name)).Select(i => i.Name).ToList();
                    yield return new(line, rule, known.Count == 0 ? null : Short(string.Join(", ", known)), null, worst, read);
                }
                yield break;
            }
            if (match.Groups["var"].Success)
            {
                yield return new(line, rule, null, bits, Unread(rule, CodeUnknown.InVariable), []);
                yield break;
            }
            var written = match.Groups["alg"].Success ? match.Groups["alg"].Value.Trim() : null;
            var name = rule.Algorithm?.Replace("{alg}", written, StringComparison.Ordinal) ?? written;
            if (string.IsNullOrEmpty(name))
            {
                yield return new(line, rule, null, bits, Unread(rule, CodeUnknown.NoName), []);
                yield break;
            }
            var found = Classify(rule, name, bits);
            // The registry takes any name as a hash when it is told so. One that looks like a key is not believed.
            if (SourceText.LooksLikeKey(name) && !IsTransformation(name) && (found.UnknownReason is not null || found.Family == name)) yield return new(line, rule, null, bits, Unread(rule, CodeUnknown.KeyLike), []);
            else yield return new(line, rule, Short(name), bits, found, written is null ? [] : [match.Groups["alg"].Value, match.Groups["whole"].Value]);
        }

        private static string Short(string name) => name.Length <= MaxAlgorithm ? name : name[..(MaxAlgorithm - 1)] + "…";
        private static AlgorithmClass Unknown(string reason) => new("", null, "unknown", null, CryptoClass.Unknown, [], "unknown", "", reason);

        /// <summary>
        /// A use whose name COVE cannot read. Where the call takes only hashes or only symmetric encryption, it is one of those whatever the
        /// name: a quantum computer breaks neither, so it is no open question.
        /// </summary>
        private static AlgorithmClass Unread(CodeRule rule, string reason) =>
            Unknown(reason) with { Classification = rule.Function == CodeFunction.Hash ? CryptoClass.HashFunction : rule.Symmetric ? CryptoClass.Symmetric : CryptoClass.Unknown };

        private AlgorithmClass Classify(CodeRule rule, string name, int? bits)
        {
            var key = (rule.Read ?? rule.Function, rule.Without(name), rule.Function, bits);
            return _classes.TryGetValue(key, out var known) ? known : _classes[key] = Judge(rule, key.Item2, bits);
        }

        /// <summary>The verdict is the registry's. This only chooses the question, and words an unknown for someone who reads code.</summary>
        private AlgorithmClass Judge(CodeRule rule, string written, int? bits)
        {
            if (rule.Read == "protocol")
                return AlgorithmRegistry.ClassifyProtocol(rules.Names.GetValueOrDefault(written, written)) is { Classification: not CryptoClass.Unknown } old ? old : Unknown(CodeUnknown.Version);
            // "RSA/ECB/OAEPWithSHA-1AndMGF1Padding" is RSA encryption. The hash in its padding signs nothing.
            if (rule.Function == CodeFunction.Encryption && rule.Read is null) written = written.Split('/')[0].Trim();
            var name = rules.Names.GetValueOrDefault(written, written);
            AlgorithmClass found;
            if (rule.Read == "suite")
            {
                var parts = AlgorithmRegistry.ClassifyCipherSuite(name);
                found = (parts.FirstOrDefault(p => p.Function == CryptoFunction.KeyEstablishment) ?? parts[0]).Algorithm;
            }
            else
            {
                var declared = AlgorithmRegistry.ClassifyDeclared(name, rule.Function == CodeFunction.Hash ? "hash" : null);
                // Only here does the registry judge the size of a key.
                found = bits is not null && declared.Function == CryptoFunction.HandshakeAuthentication ? AlgorithmRegistry.ClassifySignature(name, bits) : declared.Algorithm;
            }
            if (rule.Function == CodeFunction.Signature && found.Classification == CryptoClass.HashFunction) return Unknown(CodeUnknown.HashOnly);
            return found.Classification == CryptoClass.Unknown && (found.UnknownReason is null || found.UnknownReason.Contains("registry version", StringComparison.Ordinal))
                ? Unread(rule, "The list of algorithms does not have this name.")
                : found;
        }

        /// <summary>
        /// Whether a text in quotes is only names the registry lists as they stand, one or several. A family found somewhere inside a text is
        /// not enough: a password can hold one.
        /// </summary>
        private static bool AreNames(string text) =>
            text.Split([',', ':', ' '], StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } parts && parts.All(p => IsExactName(p) || CodeRules.Current.Names.ContainsKey(p) || IsExactName(p.Split('/')[0]) && p.Split('/').Skip(1).All(IsMode));

        private static bool IsExactName(string text) =>
            AlgorithmRegistry.ClassifyDeclared(text).Algorithm.Identity is not null || AlgorithmRegistry.ClassifyCipherSuite(text)[0].Algorithm.Classification != CryptoClass.Unknown;

        /// <summary>A Java name such as Blowfish/CBC/PKCS5Padding or PBEWithHmacSHA1AndAES_128. Only its length and its letters are those of a key.</summary>
        private static bool IsTransformation(string name) => name.StartsWith("PBEWith", StringComparison.OrdinalIgnoreCase) && name.Length < 50 || name.Split('/') is [{ Length: < 16 }, var mode, var padding] && IsMode(mode) && IsMode(padding);

        /// <summary>The second and third part of a Java name such as AES/CBC/PKCS5Padding.</summary>
        private static bool IsMode(string part) => part is "ECB" or "CBC" or "CTR" or "GCM" or "CCM" or "CFB" or "OFB" or "None" or "NONE" or "NoPadding" or "PKCS1Padding" or "PKCS5Padding" or "PKCS7Padding" || part.StartsWith("OAEP", StringComparison.Ordinal) && part.EndsWith("Padding", StringComparison.Ordinal);

        public CodeScanResult Result()
        {
            int Of(string kind) => _counts.GetValueOrDefault(kind);
            var counts = new CodeCounts(Of(CryptoClass.Classical), Of(CryptoClass.Hybrid), Of(CryptoClass.PostQuantum), Of(CryptoClass.Symmetric), Of(CryptoClass.HashFunction), Of(CryptoClass.Unknown), Of(CodeFunction.HardCodedKey));
            var tooMany = counts.Total > _findings.Count ? $"This review lists {limits.MaxFindings:N0} of {counts.Total:N0} findings." : null;
            // Each library once before any a second time, and of both the kind that needs a look first.
            var kept = CodeLibraryKind.All.SelectMany(k => _libraries[k].First).Concat(CodeLibraryKind.All.SelectMany(k => _libraries[k].Again)).Take(MaxLibraries).ToLookup(l => l.Kind);
            var libraries = CodeLibraryKind.All.SelectMany(k => kept[k].OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.DeclaredIn, StringComparer.Ordinal)).ToList();
            var tooManyLibraries = _known.Count > MaxLibraries ? $"This review lists {MaxLibraries:N0} of {(_known.Count < MaxCountedLibraries ? "" : "at least ")}{_known.Count:N0} libraries."
                : _declarations > libraries.Count ? "Every library is listed, but not every file that declares it." : null;
            var unread = _unreadDependencies switch { 0 => null, 1 => "1 dependency file could not be read, so libraries can be missing.", var n => $"{n:N0} dependency files could not be read, so libraries can be missing." };
            return new(rules.Version, AlgorithmRegistry.Version, [.. _findings.OrderBy(f => f.Path, StringComparer.Ordinal).ThenBy(f => f.Line)], counts, _read, _commentLines,
                [.. _languages.OrderByDescending(l => l.Value).ThenBy(l => l.Key, StringComparer.Ordinal).Select(l => new CodeTally(l.Key, l.Value))],
                [.. CodeSkip.All.Where(_skipped.ContainsKey).Select(s => new CodeTally(s, _skipped[s]))],
                string.Join(' ', new[] { _stopped, tooMany, tooManyLibraries, unread }.Where(r => r is not null)) is { Length: > 0 } cut ? cut : null,
                libraries, CodeLibraries.Current.Version, wrapper);
        }
    }
}
