using System.Text;
using System.Text.RegularExpressions;
using Ngrep.Search;

namespace Ngrep.Tests;

public sealed class LineLocalPatternTests
{
    private static readonly string[] Tokens =
    [
        "a", "b", "A", "1", "_", " ", "-", ".", "^", "$", "|", "(", ")", "(?:", "[", "]", "[^", "*", "+", "?", "{2}", "{1,2}", "{0,}",
        "\\d", "\\D", "\\w", "\\W", "\\s", "\\S", "\\b", "\\B", "\\n", "\\r", "\\x0A", "\\x41", "\\u000a", "\\p{Lu}", "\\P{L}", "\\p{Cc}",
        "\\-", "\\]", "\\[", "\\.", "[a-c]", "[^a]", "[\\s-]", "[^-a]", "[-a]", "[]a]", "[^]a]", "[\\x00-a]", "[\\D]", "[^\\S]", "[^\\s]", "[a-]",
        "[a-z-[b]]", "[\\s\\S-[b]]", "[^a-[b]]", "[\\s\\S]", "(?s)", "(?s:", "(?i)", "(?#.)", "é", "\n",
    ];

    private static readonly string[] Texts = ["a", "b", "A", "1", "_", " ", "\n", "\n", "\r\n", "-", "ab", "aa", "]", "[", "\t", "é"];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Whole_text_matches_equal_the_matches_of_each_line(int seed)
    {
        var random = new Random(seed);
        int rewritten = 0, compiled = 0;
        for (var round = 0; round < 8000; round++)
        {
            var pattern = string.Concat(Enumerable.Range(0, random.Next(1, 6)).Select(_ => Tokens[random.Next(Tokens.Length)]));
            const RegexOptions options = RegexOptions.CultureInvariant | RegexOptions.Multiline;
            Regex[] original;
            try
            {
                original = [new Regex(pattern, options | RegexOptions.NonBacktracking), new Regex(pattern, options)];
            }
            catch (RegexParseException)
            {
                continue;
            }

            var local = LineLocalPattern.Rewrite(pattern);
            Regex[] whole = local == null ? [] : [new Regex(local, options | RegexOptions.NonBacktracking), new Regex(local, options)];
            rewritten += whole.Length > 0 ? 1 : 0;
            var byBytes = ByteAutomaton.TryCompile(pattern, new ByteAutomaton.Options(false, false, CrossLines: false), out var program);
            compiled += byBytes ? 1 : 0;
            for (var i = 0; i < 3; i++)
            {
                var text = string.Concat(Enumerable.Range(0, random.Next(0, 12)).Select(_ => Texts[random.Next(Texts.Length)]));
                var expected = original.Select(regex => PerLine(regex, text)).ToArray();
                if (whole.Length > 0)
                {
                    Assert.True(
                        whole.Any(regex => expected.Any(Spans(regex, text, 0).SequenceEqual)),
                        $"'{Regex.Escape(pattern)}' -> '{local}' on '{Regex.Escape(text)}'\nexpected {string.Join(' ', expected[1])}\nactual   {string.Join(' ', Spans(whole[1], text, 0))}");
                }

                if (byBytes && Ascii.IsValid(text))
                {
                    var hits = new List<ByteMatch>();
                    program.Collect(Encoding.ASCII.GetBytes(text), allowNewline: false, stopAtFirst: false, hits);
                    Assert.True(
                        expected.Any(hits.SequenceEqual),
                        $"bytes '{Regex.Escape(pattern)}' on '{Regex.Escape(text)}'\nexpected {string.Join(' ', expected[1])}\nactual   {string.Join(' ', hits)}");
                }
            }
        }

        Assert.True(rewritten > 600, $"only {rewritten} patterns were rewritten");
        Assert.True(compiled > 600, $"only {compiled} patterns compiled");
    }

    [Theory]
    [InlineData(@"^\s*return", @"^[^\S\n]*return")]
    [InlineData(@"a\W\D", @"a[^\w\n][^\d\n]")]
    [InlineData(@"[^a-z]", @"[^\na-z]")]
    [InlineData(@"[^]-]", @"[^\n\]\-]")]
    [InlineData(@"[\s\S]", @"[\s\S-[\n]]")]
    [InlineData(@"[\w.]+\.cs\b", @"[\w.]+\.cs\b")]
    [InlineData(@"\[^a]", @"\[^a]")]
    [InlineData(@"(?s)a.b", @"(?s)a[^\n]b")]
    [InlineData(@"(?# [ )a", @"(?# [ )a")]
    public void Rewrites_only_what_can_reach_a_line_feed(string pattern, string expected) =>
        Assert.Equal(expected, LineLocalPattern.Rewrite(pattern));

    [Theory]
    [InlineData(@"(?x) a # [")]
    [InlineData(@"a\cJb")]
    [InlineData(@"\012")]
    [InlineData(@"[a-[b-[c]]]")]
    [InlineData(@"[a-[^b]]")]
    public void Leaves_constructs_it_does_not_parse(string pattern) => Assert.Null(LineLocalPattern.Rewrite(pattern));

    private static List<ByteMatch> PerLine(Regex regex, string text)
    {
        var spans = new List<ByteMatch>();
        var start = 0;
        foreach (var line in text.Split('\n'))
        {
            spans.AddRange(Spans(regex, line, start));
            start += line.Length + 1;
        }

        return spans;
    }

    private static List<ByteMatch> Spans(Regex regex, string text, int offset)
    {
        var spans = new List<ByteMatch>();
        foreach (var match in regex.EnumerateMatches(text))
        {
            spans.Add(new ByteMatch(offset + match.Index, match.Length));
        }

        return spans;
    }
}
