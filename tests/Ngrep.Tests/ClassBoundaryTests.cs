using System.Text;
using System.Text.RegularExpressions;
using Ngrep.Cli;
using Ngrep.Search;

namespace Ngrep.Tests;

public class ClassBoundaryTests
{
    public static IEnumerable<object[]> BoundaryPatterns()
    {
        foreach (var pattern in Patterns)
        {
            yield return new object[] { pattern, false };
        }

        yield return new object[] { "[a-z]+[0-9]+", true };
        yield return new object[] { "[a-z]{2,4}[0-9]+", true };
    }

    private static readonly string[] Patterns =
    [
        "[a-z]+[0-9]+",
        "[A-Za-z]+[0-9]+",
        "[0-9]+[a-z]+",
        "[a-z][0-9]",
        "[a-z]+[0-9]",
        "[a-z][0-9]+",
        "[a-z]{2,4}[0-9]+",
        "[a-z]+[0-9]{2,4}",
        "[a-z]+?[0-9]+",
        "[a-z]{2,4}?[0-9]+",
        "a+[0-9]+",
        "a[0-9]+",
        @"\d+[A-Z]+",
        "[a-cA-C]+[0-9]+",
        "[A-Z]+[a-z]+",
        "[a-z\\n]+[0-9]+",
        "[a-z]+[0-9\\n]+",
        "[^0-9]+[0-9]+",
    ];

    [Theory]
    [InlineData("[a-z]+[0-9]+")]
    [InlineData("[A-Za-z]+[0-9]+")]
    [InlineData("[0-9]+[a-z]+")]
    [InlineData("[a-z][0-9]")]
    [InlineData("[a-z]+?[0-9]+")]
    [InlineData("[a-z]{2,4}[0-9]+")]
    [InlineData("a+[0-9]+")]
    [InlineData("(?:[a-z]+)(?:[0-9]+)")]
    public void Two_disjoint_classes_use_the_boundary_program(string pattern)
    {
        Assert.IsType<ClassBoundaryProgram>(Compile(pattern, ignoreCase: false));
    }

    [Theory]
    [InlineData("[a-z]*[0-9]+")]
    [InlineData("[a-z]+[0-9]*")]
    [InlineData("[a-z]+[0-9]+?")]
    [InlineData("[a-z]+[a-z0-9]+")]
    [InlineData("[a-z]+[0-9]+[a-z]+")]
    [InlineData("[a-z]+.")]
    [InlineData(@"\w+\d+")]
    public void Overlapping_optional_or_lazy_second_class_stays_off_the_boundary_path(string pattern)
    {
        var program = Compile(pattern, ignoreCase: false);
        Assert.IsNotType<ClassBoundaryProgram>(program);
    }

    [Fact]
    public void Anchors_words_and_literal_prefixes_stay_on_the_old_program()
    {
        Assert.IsType<DfaProgram>(Compile("^[a-z]+[0-9]+$", false));
        Assert.IsType<ClassSequenceProgram>(Compile(@"\b[a-z]+[0-9]+", false));
        Assert.IsType<PikeProgram>(Compile("handle[a-z]+[0-9]+", false));
        Assert.IsType<ClassRunProgram>(Compile("[a-z]+", false));
        Assert.IsType<LiteralAltProgram>(Compile("foo|bar", false));
    }

    [Theory]
    [MemberData(nameof(BoundaryPatterns))]
    public void Spans_match_the_nonbacktracking_engine_across_simd_widths(string pattern, bool ignoreCase)
    {
        var program = Compile(pattern, ignoreCase);
        Assert.IsType<ClassBoundaryProgram>(program);
        var regex = CompileRegex(pattern, ignoreCase);
        foreach (var text in Samples(ignoreCase))
        {
            AssertSpans(program, regex, text, allowNewline: false);
            AssertSpans(program, regex, text, allowNewline: true);
        }
    }

    [Fact]
    public void Stop_at_first_is_the_leftmost_span()
    {
        const string text = "xx abc123 yy def456";
        var program = Compile("[a-z]+[0-9]+", false);
        var hits = new List<ByteMatch>();
        program.Collect(Encoding.ASCII.GetBytes(text), false, stopAtFirst: true, hits);
        var hit = Assert.Single(hits);
        Assert.Equal(3, hit.Index);
        Assert.Equal(6, hit.Length);
    }

    [Fact]
    public void Line_counts_are_distinct_lines_and_honor_the_limit()
    {
        const string text = "abc123 def456\nnope\n\na1\r\nb2 c3\nzzz\n";
        Assert.Equal(3, CountLines("[a-z]+[0-9]+", text, limit: null));
        Assert.Equal(2, CountLines("[a-z]+[0-9]+", text, limit: 2));
        Assert.Equal(0, CountLines("[a-z]+[0-9]+", "no digits\n", limit: null));
        Assert.Equal(0, CountLines("[a-z]+[0-9]+", "", limit: null));
        Assert.Equal(ExpectedLines("[a-z]+[0-9]+", text, allowNewline: false), CountLines("[a-z]+[0-9]+", text, limit: null));

        const string clipped = "abcdefg123456\nxy9\n";
        Assert.Equal(ExpectedLines("[a-z]{2,4}[0-9]{1,2}", clipped, false), CountLines("[a-z]{2,4}[0-9]{1,2}", clipped, null));
    }

    [Fact]
    public void Raw_rows_keep_the_first_column_on_each_line_and_drop_cr()
    {
        const string text = "xx abc123 def456\r\nnope\r\n\r\na1\r\n";
        var rows = RawRows("[a-z]+[0-9]+", text, limit: null);
        Assert.Equal(["xx abc123 def456", "a1"], rows.Select(row => row.Text).ToArray());
        Assert.Equal([1, 4], rows.Select(row => row.Line).ToArray());
        Assert.Equal([4, 1], rows.Select(row => row.Column).ToArray());

        var limited = RawRows("[a-z]+[0-9]+", text, limit: 1);
        Assert.Equal(["xx abc123 def456"], limited.Select(row => row.Text).ToArray());
    }

    [Fact]
    public void Word_flag_agrees_with_the_string_engine()
    {
        const string text = "abc123\nba1c\n(a1)\n_a2\na3_\nzz a4.\n";
        AssertSameMatches("[a-z]+[0-9]+", text, word: true, line: false, invert: false, before: 0, after: 0);
    }

    [Fact]
    public void Line_regexp_invert_and_context_stay_on_the_string_engine()
    {
        const string text = "abc123\nxx abc123\nplain\n";
        AssertSameMatches("[a-z]+[0-9]+", text, word: false, line: true, invert: false, before: 0, after: 0);
        AssertSameMatches("[a-z]+[0-9]+", text, word: false, line: false, invert: true, before: 0, after: 0);
        AssertSameMatches("[a-z]+[0-9]+", text, word: false, line: false, invert: false, before: 1, after: 1);
    }

    [Fact]
    public void Non_ascii_keeps_the_character_column()
    {
        using var tree = new TempDir();
        File.WriteAllText(tree.File("u.txt"), "é abc123\n");
        var found = Searcher.Search(new SearchQuery
        {
            Pattern = "[a-z]+[0-9]+",
            Path = tree.Root,
            Regex = true,
            NoIgnore = true,
            MaxDegreeOfParallelism = 1,
        }).GetAwaiter().GetResult();
        var match = Assert.Single(found.Matches);
        Assert.Equal(1, match.Line);
        Assert.Equal(3, match.Column);
        Assert.Equal("abc123", match.Text);
        Assert.Equal("é abc123", match.LineText);
    }

    [Fact]
    public void Cli_count_list_and_text_agree_on_lines()
    {
        using var tree = new TempDir();
        File.WriteAllText(tree.File("a.txt"), "abc123 def456\nnope\na1\n");
        File.WriteAllText(tree.File("b.txt"), "plain\nlate xyz9\n");
        File.WriteAllText(tree.File("c.txt"), "none\n");

        using var capture = new Capture();
        Assert.Equal(ExitCodes.Success, NgrepCli.Run(["[a-z]+[0-9]+", tree.Root, "-c", "-j", "1"]).GetAwaiter().GetResult());
        Assert.Equal("a.txt:2\nb.txt:1", capture.Stdout.Trim().Replace("\r", ""));

        capture.Clear();
        Assert.Equal(ExitCodes.Success, NgrepCli.Run(["[a-z]+[0-9]+", tree.Root, "-l", "-j", "1"]).GetAwaiter().GetResult());
        Assert.Equal("a.txt\nb.txt", capture.Stdout.Trim().Replace("\r", ""));

        capture.Clear();
        Assert.Equal(ExitCodes.Success, NgrepCli.Run(["[a-z]+[0-9]+", tree.Root, "-j", "1", "--no-heading"]).GetAwaiter().GetResult());
        Assert.Contains("a.txt:1:1:abc123 def456", capture.Stdout, StringComparison.Ordinal);
        Assert.Contains("a.txt:3:1:a1", capture.Stdout, StringComparison.Ordinal);
        Assert.Contains("b.txt:2:6:late xyz9", capture.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("a.txt:1:8:", capture.Stdout, StringComparison.Ordinal);
    }

    private static IEnumerable<string> Samples(bool ignoreCase)
    {
        yield return "";
        yield return "a";
        yield return "1";
        yield return "a1";
        yield return "1a";
        yield return "aa11";
        yield return "a1b2";
        yield return "abc123def456";
        yield return "abc123\ndef456\n";
        yield return "abc123\r\ndef456\r\n";
        yield return "\n\nabc123\n\n";
        yield return "ab\n12\ncd34";
        yield return "abc123\n456";
        yield return "no digits here\n";
        yield return "ABC123 mixed a9";
        if (ignoreCase)
        {
            yield return "AbC12 xyz9 QQ";
        }

        for (var pad = 0; pad <= 96; pad++)
        {
            yield return new string('x', pad) + "abc123" + new string('y', pad % 7) + "Z9";
            yield return new string('\n', pad % 3) + new string('Q', pad) + "a1";
        }

        var rng = new Random(7);
        for (var n = 0; n < 24; n++)
        {
            var length = rng.Next(0, 600);
            var chars = new char[length];
            for (var i = 0; i < length; i++)
            {
                chars[i] = rng.Next(12) == 0 ? '\n' : (char)rng.Next(32, 127);
            }

            yield return new string(chars);
        }

        var wide = new char[4096];
        for (var i = 0; i < wide.Length; i++)
        {
            wide[i] = (i % 17) == 0 ? '\n' : (char)('a' + (i % 26));
            if ((i % 29) == 0)
            {
                wide[i] = (char)('0' + (i % 10));
            }
        }

        yield return new string(wide);
    }

    private static void AssertSpans(ByteProgram program, Regex regex, string text, bool allowNewline)
    {
        var expected = ExpectedSpans(regex, text, allowNewline);
        var hits = new List<ByteMatch>();
        program.Collect(Encoding.ASCII.GetBytes(text), allowNewline, stopAtFirst: false, hits);
        var actual = hits.Select(hit => $"{hit.Index}:{hit.Length}:{Slice(text, hit.Index, hit.Length)}").ToArray();
        Assert.Equal(expected, actual);
    }

    private static string[] ExpectedSpans(Regex regex, string text, bool allowNewline)
    {
        var expected = new List<string>();
        foreach (var match in regex.EnumerateMatches(text))
        {
            if (!allowNewline && match.Length > 0 && text.IndexOf('\n', match.Index, match.Length) >= 0)
            {
                continue;
            }

            expected.Add($"{match.Index}:{match.Length}:{text.Substring(match.Index, match.Length)}");
        }

        return expected.ToArray();
    }

    private static int ExpectedLines(string pattern, string text, bool allowNewline)
    {
        var lines = new HashSet<int>();
        foreach (var span in ExpectedSpans(CompileRegex(pattern, false), text, allowNewline))
        {
            var index = int.Parse(span.Split(':')[0], System.Globalization.CultureInfo.InvariantCulture);
            lines.Add(text.AsSpan(0, index).Count('\n') + 1);
        }

        return lines.Count;
    }

    private static int CountLines(string pattern, string text, int? limit)
    {
        var plan = MatchPlan.Create(new SearchQuery
        {
            Pattern = pattern,
            Path = ".",
            Regex = true,
            Report = ReportMode.Count,
            NeedLineText = false,
            NeedMatchText = false,
            MaxCount = limit,
            MaxDegreeOfParallelism = 1,
        });
        Assert.True(plan.CountLinesOnly);
        var bytes = Encoding.ASCII.GetBytes(text);
        Assert.True(MatchPlan.TryCollectMeta(bytes, "a.txt", plan, [], null, out _, out var lines));
        Assert.True(lines >= 0);
        return lines;
    }

    private static List<(int Line, int Column, string Text)> RawRows(string pattern, string text, int? limit)
    {
        var plan = MatchPlan.Create(new SearchQuery
        {
            Pattern = pattern,
            Path = ".",
            Regex = true,
            OneRowPerLine = true,
            RawTextLines = true,
            NeedLineText = false,
            NeedMatchText = false,
            MaxCount = limit,
            MaxDegreeOfParallelism = 1,
        });
        Assert.True(plan.RawTextLines);
        Assert.True(plan.OneRowPerLine);
        var raw = new RawSink();
        var bytes = Encoding.ASCII.GetBytes(text);
        Assert.True(MatchPlan.TryCollectMeta(bytes, "a.txt", plan, [], raw, out _, out _));
        return raw.Rows.Select(row => (
            row.Line,
            row.Column,
            Encoding.ASCII.GetString(raw.Buffer.WrittenSpan.Slice(row.Start, row.Length)))).ToList();
    }

    private static void AssertSameMatches(string pattern, string text, bool word, bool line, bool invert, int before, int after)
    {
        using var tree = new TempDir();
        File.WriteAllText(tree.File("a.txt"), text);
        var found = Searcher.Search(new SearchQuery
        {
            Pattern = pattern,
            Path = tree.Root,
            Regex = true,
            NoIgnore = true,
            WordRegexp = word,
            LineRegexp = line,
            InvertMatch = invert,
            BeforeContext = before,
            AfterContext = after,
            MaxDegreeOfParallelism = 1,
        }).GetAwaiter().GetResult();

        var plan = MatchPlan.Create(new SearchQuery
        {
            Pattern = pattern,
            Path = tree.Root,
            Regex = true,
            WordRegexp = word,
            LineRegexp = line,
            InvertMatch = invert,
            BeforeContext = before,
            AfterContext = after,
            MaxDegreeOfParallelism = 1,
        });
        if (line || invert || before > 0 || after > 0)
        {
            Assert.False(MatchPlan.TryCollectMeta(Encoding.ASCII.GetBytes(text), "a.txt", plan, [], null, out _, out _));
        }

        var expected = new List<SearchMatch>();
        MatchPlan.Collect(text, "a.txt", plan, expected);
        Assert.Equal(Describe(expected), found.Matches.Select(DescribeMatch).ToArray());
    }

    private static string DescribeMatch(SearchMatch match)
    {
        var before = match.Before == null ? "" : string.Join(",", match.Before.Select(line => line.Line + ":" + line.Text));
        var after = match.After == null ? "" : string.Join(",", match.After.Select(line => line.Line + ":" + line.Text));
        return $"{match.Line}:{match.Column}:{match.Text}:{match.LineText}:{before}:{after}";
    }

    private static string[] Describe(IEnumerable<SearchMatch> matches) => matches.Select(DescribeMatch).ToArray();

    private static string Slice(string text, int index, int length) => text.Substring(index, length);

    private static ByteProgram Compile(string pattern, bool ignoreCase)
    {
        Assert.True(ByteAutomaton.TryCompile(pattern, new ByteAutomaton.Options(ignoreCase, false), out var program), pattern);
        return program;
    }

    private static Regex CompileRegex(string pattern, bool ignoreCase)
    {
        var options = RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.NonBacktracking;
        if (ignoreCase)
        {
            options |= RegexOptions.IgnoreCase;
        }

        return new Regex(pattern, options, TimeSpan.FromSeconds(5));
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir() => Root = Directory.CreateTempSubdirectory("ngrep-boundary-").FullName;

        public string Root { get; }

        public string File(string relative)
        {
            var path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return path;
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class Capture : IDisposable
    {
        private readonly StringWriter _stdout = new();
        private readonly StringWriter _stderr = new();
        private readonly TextWriter _oldOut = Console.Out;
        private readonly TextWriter _oldErr = Console.Error;

        public Capture()
        {
            Console.SetOut(_stdout);
            Console.SetError(_stderr);
        }

        public string Stdout => _stdout.ToString();

        public void Clear()
        {
            _stdout.GetStringBuilder().Clear();
            _stderr.GetStringBuilder().Clear();
        }

        public void Dispose()
        {
            Console.SetOut(_oldOut);
            Console.SetError(_oldErr);
        }
    }
}
