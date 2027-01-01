using System.Text;
using System.Text.RegularExpressions;
using Ngrep.Cli;

namespace Ngrep.Tests;

/// <summary>Context, <c>-o</c>, and <c>--vimgrep</c> rows are copied from the file bytes. Each is checked against rows built from the lines.</summary>
public class RawOutputTests
{
    private static readonly string[] Words = ["TODO", "foo", "TODOfoo", "é", "中", "x", "  ", "todo", "𝒳", "\uFEFF", "fooTODO fooTODO", ""];

    private static readonly (string Pattern, string[] Options)[] Patterns =
    [
        ("TODO", []), ("TODO", ["-F"]), ("todo", ["-i"]), ("TODO", ["-w"]), (@"\bfoo", []), ("TODO|foo", []),
        (@"fo+\w*", []), (@"[a-z]+", []), (@"foo\b.*", []), ("é", []), ("^foo", []), (@"(?<=x)TODO", ["-P"]),
    ];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Rows_agree_with_rows_built_from_the_lines(int seed)
    {
        var random = new Random(seed);
        using var root = new TempDirectory();
        var path = Path.Combine(root.Path, "f.txt");
        for (var round = 0; round < 40; round++)
        {
            var newline = random.Next(2) == 0 ? "\n" : "\r\n";
            var lines = Enumerable.Range(0, random.Next(1, 30))
                .Select(_ => random.Next(3) == 0 ? "plain" : string.Concat(Enumerable.Range(0, random.Next(4)).Select(_ => Words[random.Next(Words.Length)])).TrimStart('\uFEFF') + "|")
                .ToArray();
            var text = string.Join(newline, lines) + (random.Next(2) == 0 ? newline : "");
            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: random.Next(2) == 0));
            foreach (var (pattern, options) in Patterns)
            {
                var (before, after) = (random.Next(3), random.Next(1, 4));
                int? max = random.Next(3) == 0 ? random.Next(1, 4) : null;
                string[] limit = max is { } m ? ["-m", m.ToString()] : [];
                Check(Context(lines, pattern, options, before, after, max), [.. options, .. limit, "-n", "--column", "-B", $"{before}", "-A", $"{after}", "-e", pattern, path]);
                Check(Hits(lines, pattern, options, max, static (_, hit) => hit.Value), [.. options, .. limit, "-n", "--column", "-o", "-e", pattern, path]);
                Check(Hits(lines, pattern, options, max, static (line, _) => line, "f.txt:"), [.. options, .. limit, "--vimgrep", "-e", pattern, path]);
            }
        }
    }

    [Fact]
    public void Context_keeps_invalid_utf8_on_the_decoded_path()
    {
        using var root = new TempDirectory();
        var path = Path.Combine(root.Path, "f.txt");
        File.WriteAllBytes(path, [.. "a\n"u8, 0xFF, .. "\nTODO\nb\n"u8]);
        Assert.Equal("2-\uFFFD\n3:TODO\n4-b\n", Run("-n", "--no-column", "-C1", "TODO", path));
    }

    [Fact]
    public void Inverted_context_prints_the_matching_lines_as_context()
    {
        using var root = new TempDirectory();
        var path = Path.Combine(root.Path, "f.txt");
        File.WriteAllText(path, "TODO 1\nTODO 2\nkeep\nTODO 3\nTODO 4\nTODO 5\nTODO 6\nlast");
        Assert.Equal("2-TODO 2\n3:keep\n4-TODO 3\n--\n7-TODO 6\n8:last\n", Run("-n", "--no-column", "-v", "-C1", "TODO", path));
    }

    [Theory]
    [InlineData("-C0")]
    [InlineData("--vimgrep")]
    public void Columns_count_characters_when_a_match_crosses_lines(string option)
    {
        using var root = new TempDirectory();
        var path = Path.Combine(root.Path, "f.txt");
        File.WriteAllText(path, "straße foo bar\nreturn\n");
        Assert.EndsWith("1:8:straße foo bar\n", Run("-n", "--column", option, "-U", "--multiline-dotall", "foo.*?return", path));
    }

    private static void Check(string expected, string[] args)
    {
        var actual = Run(args);
        Assert.True(expected == actual, $"{string.Join(' ', args)}\nexpected:\n{expected}\nactual:\n{actual}");
    }

    private static string Hits(string[] lines, string pattern, string[] options, int? max, Func<string, Match, string> body, string prefix = "")
    {
        var output = new StringBuilder();
        var matched = 0;
        for (var i = 0; i < lines.Length && matched != max; i++)
        {
            var hits = Expression(pattern, options).Matches(lines[i]);
            matched += hits.Count > 0 ? 1 : 0;
            foreach (Match hit in hits)
            {
                output.Append(prefix).Append(i + 1).Append(':').Append(hit.Index + 1).Append(':').Append(body(lines[i], hit)).Append('\n');
            }
        }

        return output.ToString();
    }

    private static string Context(string[] lines, string pattern, string[] options, int before, int after, int? max)
    {
        var hits = lines.Select(line => Expression(pattern, options).Match(line)).ToArray();
        var rows = Enumerable.Range(0, lines.Length).Where(i => hits[i].Success).Take(max ?? int.MaxValue).ToHashSet();
        var output = new StringBuilder();
        var last = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!rows.Any(row => row - before <= i && i <= row + after))
            {
                continue;
            }

            if (last >= 0 && i > last + 1)
            {
                output.Append("--\n");
            }

            last = i;
            output.Append(rows.Contains(i) ? $"{i + 1}:{hits[i].Index + 1}:{lines[i]}\n" : $"{i + 1}-{lines[i]}\n");
        }

        return output.ToString();
    }

    private static Regex Expression(string pattern, string[] options) => new(
        options.Contains("-w") ? $@"(?<!\w){pattern}(?!\w)" : pattern,
        RegexOptions.CultureInvariant | (options.Contains("-i") ? RegexOptions.IgnoreCase : RegexOptions.None));

    private static string Run(params string[] args)
    {
        var original = Console.Out;
        using var output = new StringWriter { NewLine = "\n" };
        Console.SetOut(output);
        try
        {
            NgrepCli.Run(["--no-config", .. args]).GetAwaiter().GetResult();
            return output.ToString().Replace("\r\n", "\n");
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ngrep-raw-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
