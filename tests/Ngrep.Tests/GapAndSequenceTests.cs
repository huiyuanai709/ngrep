using System.Text;
using System.Text.RegularExpressions;
using Ngrep.Search;

namespace Ngrep.Tests;

public class GapAndSequenceTests
{
    [Theory]
    [InlineData("foo.*bar")]
    [InlineData("foo.+bar")]
    [InlineData("foo.*?bar")]
    [InlineData("foo.+?bar")]
    [InlineData("foo.{2,}bar")]
    public void Literal_gap_compiles_to_the_gap_program(string pattern)
    {
        Assert.IsType<LiteralGapProgram>(Compile(pattern, dotAll: false));
    }

    [Theory]
    [InlineData(@"\b[A-Z][a-z]+[0-9]{2,}\b")]
    [InlineData(@"\b[A-Z][a-z]+[0-9]{2,}")]
    [InlineData(@"[A-Z][a-z]+[0-9]{2,}\b")]
    [InlineData(@"[A-Z][a-z]+[0-9]{2,}")]
    [InlineData(@"\b[a-z]+[0-9]+")]
    [InlineData(@"\b[a-z]+[0-9]+\b")]
    public void Disjoint_class_runs_with_a_word_edge_use_the_sequence_program(string pattern)
    {
        Assert.IsType<ClassSequenceProgram>(Compile(pattern, dotAll: false));
    }

    [Theory]
    [InlineData("foo.*bar.*baz")]
    [InlineData("foo.bar")]
    [InlineData("(foo|bar).*baz")]
    [InlineData(".*bar")]
    [InlineData("foo.*")]
    [InlineData("^[a-z]+[0-9]+$")]
    [InlineData("[a-z]+[a-z0-9]+")]
    [InlineData("[a-z]+[0-9]+[a-z]+")]
    [InlineData(@"\b[a-z]+[0-9]+?")]
    public void Patterns_outside_the_new_shapes_stay_on_the_previous_engine(string pattern)
    {
        var program = Compile(pattern, dotAll: false);
        Assert.IsNotType<LiteralGapProgram>(program);
        Assert.IsNotType<ClassSequenceProgram>(program);
    }

    [Theory]
    [InlineData("foo.*bar", false)]
    [InlineData("foo.+bar", false)]
    [InlineData("foo.*?bar", false)]
    [InlineData("foo.+?bar", false)]
    [InlineData("foo.{2,}bar", false)]
    [InlineData("foo.*bar", true)]
    public void Literal_gap_spans_match_the_nonbacktracking_engine(string pattern, bool dotAll)
    {
        var program = Compile(pattern, dotAll);
        Assert.IsType<LiteralGapProgram>(program);
        var regex = CompileRegex(pattern, dotAll);
        foreach (var text in GapSamples())
        {
            AssertSpans(program, regex, text, dotAll);
        }
    }

    [Theory]
    [InlineData(@"\b[A-Z][a-z]+[0-9]{2,}\b")]
    [InlineData(@"[A-Z][a-z]+[0-9]{2,}")]
    [InlineData(@"\b[a-z]+[0-9]+\b")]
    public void Class_sequence_spans_match_the_nonbacktracking_engine(string pattern)
    {
        var program = Compile(pattern, dotAll: false);
        Assert.IsType<ClassSequenceProgram>(program);
        var regex = CompileRegex(pattern, dotAll: false);
        foreach (var text in SequenceSamples())
        {
            AssertSpans(program, regex, text, allowNewline: false);
        }
    }

    [Fact]
    public void Utf8_text_keeps_the_character_column()
    {
        var bytes = Encoding.UTF8.GetBytes("éfoo bar\nfoo bär bar\n");
        var matches = new List<SearchMatch>();
        Assert.True(MatchPlan.TryCollectMeta(bytes, "a.txt", Plan("foo.*bar", ReportMode.Matches), matches, null, out var matched, out _));
        Assert.True(matched);
        Assert.Equal(2, matches.Count);
        Assert.Equal(2, matches[0].Column);
        Assert.Equal(1, matches[1].Column);
    }

    [Fact]
    public void Literal_gap_counts_distinct_lines()
    {
        const string text = "foo bar foo bar\nfoo\nbar foo baz bar\nnope\nfooXbar\n";
        var plan = Plan("foo.*bar", ReportMode.Count);
        var bytes = Encoding.ASCII.GetBytes(text);
        Assert.True(MatchPlan.TryCollectMeta(bytes, "a.txt", plan, [], null, out var matched, out var lines));
        Assert.True(matched);
        Assert.Equal(3, lines);
    }

    [Fact]
    public void Class_sequence_counts_and_stops_at_the_first_line()
    {
        const string text = "nope\nAbc12 Def34\nxyz\nZz9\nQwerty10\n";
        var count = Plan(@"\b[A-Z][a-z]+[0-9]{2,}\b", ReportMode.Count);
        var bytes = Encoding.ASCII.GetBytes(text);
        Assert.True(MatchPlan.TryCollectMeta(bytes, "a.txt", count, [], null, out _, out var lines));
        Assert.Equal(2, lines);

        var list = Plan(@"\b[A-Z][a-z]+[0-9]{2,}\b", ReportMode.FilesWithMatches);
        var hits = new List<SearchMatch>();
        Assert.True(MatchPlan.TryCollectMeta(bytes, "a.txt", list, hits, null, out var matched, out _));
        Assert.True(matched);
        var hit = Assert.Single(hits);
        Assert.Equal(2, hit.Line);
        Assert.Equal(1, hit.Column);
    }

    private static void AssertSpans(ByteProgram program, Regex regex, string text, bool allowNewline)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        var hits = new List<ByteMatch>();
        program.Collect(bytes, allowNewline, stopAtFirst: false, hits);
        var actual = hits.Select(hit => $"{hit.Index}:{hit.Length}:{text.Substring(hit.Index, hit.Length)}").ToArray();
        var expected = new List<string>();
        foreach (var match in regex.EnumerateMatches(text))
        {
            if (!allowNewline && match.Length > 0 && text.IndexOf('\n', match.Index, match.Length) >= 0)
            {
                continue;
            }

            expected.Add($"{match.Index}:{match.Length}:{text.Substring(match.Index, match.Length)}");
        }

        Assert.Equal(expected, actual);
    }

    private static IEnumerable<string> GapSamples()
    {
        yield return "";
        yield return "foo";
        yield return "bar";
        yield return "foobar";
        yield return "fooXbar";
        yield return "foo bar";
        yield return "foo bar foo bar";
        yield return "bar foo baz bar";
        yield return "foo\nbar";
        yield return "foo bar\nfoo\nbar foo x bar";
        yield return "xxfooYYYbarzz";
        yield return "foo foo bar";
        yield return "foofoobarbar";
        yield return "foo\r\nbar";
        yield return new string('a', 80) + "foo" + new string('b', 40) + "bar" + new string('c', 10);
    }

    private static IEnumerable<string> SequenceSamples()
    {
        yield return "";
        yield return "Abc12";
        yield return "abc12";
        yield return "Abc1";
        yield return "Abc123def";
        yield return "XAbc12";
        yield return "Abc12.";
        yield return " Abc12 Def34";
        yield return "Abc12\nDef99 zz";
        yield return "_Abc12";
        yield return "ABc12";
        yield return "Abc12Def34";
        yield return "Zz10";
        yield return "nope Abc1234. Qq10";
        yield return "a1 b2 Camel12";
    }

    private static ByteProgram Compile(string pattern, bool dotAll)
    {
        Assert.True(ByteAutomaton.TryCompile(pattern, new ByteAutomaton.Options(false, dotAll), out var program), pattern);
        return program;
    }

    private static Regex CompileRegex(string pattern, bool dotAll)
    {
        var options = RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.NonBacktracking;
        if (dotAll)
        {
            options |= RegexOptions.Singleline;
        }

        return new Regex(pattern, options, TimeSpan.FromSeconds(5));
    }

    private static MatchPlan Plan(string pattern, ReportMode report) =>
        MatchPlan.Create(new SearchQuery
        {
            Pattern = pattern,
            Path = ".",
            Regex = true,
            Report = report,
            NeedLineText = report == ReportMode.FilesWithMatches,
            NeedMatchText = report == ReportMode.FilesWithMatches,
            MaxDegreeOfParallelism = 1,
        });
}
