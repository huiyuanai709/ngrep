using System.Text;
using Ngrep.Search;

namespace Ngrep.Tests;

/// <summary>A UTF-8 file is matched from its bytes. The rows have to be the ones its decoded text gives.</summary>
public sealed class MixedCharsetTests
{
    private static readonly string[] Patterns =
    [
        @"\w+", @"\W+", @"\bfoo\b", @"\bfoo", @"foo\b", @"\d+", @"\s+foo", @"^\s*foo", @"foo\s*$", @"foo$", "^$", "^", "$", "x*", @"[^a]foo", @"foo[^a]", @"foo.", @".foo",
        @"[a-z]+_[a-z]+", "[a-z]+", @"\w+foo", @"foo\w*", @"foo.*bar", @"^(foo|bar)", @"(foo|bar)\d", @"\S+", @"\B", @"foo\d|\w+bar", @"[0-9]{2}-", @"\p{Lu}\w*", @"\b(foo|bar)\b", @"\b(?:fo|foo)\b", "foo|bar", "fook|bar", "^foo", @"^[ \t]*foo", @"^[ \t]+foo", "k", "k+", @"\bk\b", "é", @"é\w+", @"\w+é",
    ];

    private static readonly string[] Texts =
        ["foo", "bar", "FOO", "_", "a", "x", "12-", " ", "\t", "\n", "\n", "\n", "\r\n", "é", "É", "٢", "中", "𝒳", "\u00a0", "\u2028", "\u0301", "\u212A", "k", "K", "\u200d", "-"];

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Byte_rows_equal_the_rows_of_the_decoded_text(bool word, bool ignoreCase)
    {
        var random = new Random(word ? 3 : 4);
        var taken = 0;
        foreach (var pattern in Patterns)
        {
            var plan = MatchPlan.Create(Query(word, ignoreCase, pattern));
            var counting = MatchPlan.Create(Query(word, ignoreCase, pattern, count: true));
            for (var round = 0; round < 150; round++)
            {
                var text = string.Concat(Enumerable.Range(0, random.Next(1, 24)).Select(_ => Texts[random.Next(Texts.Length)]));
                byte[] bytes = [.. round % 3 == 0 ? Encoding.UTF8.Preamble : [], .. Encoding.UTF8.GetBytes(text)];
                if (Ascii.IsValid(text))
                {
                    continue;
                }

                var actual = new List<SearchMatch>();
                if (!MatchPlan.TryCollectMixed(bytes, "f", plan, actual, null, out var matched, out _)
                    && !MatchPlan.TryCollectBytes(bytes, "f", plan, actual, null, out matched))
                {
                    continue;
                }

                taken++;
                var expected = new List<SearchMatch>();
                MatchPlan.Collect(text, "f", plan, expected);
                var because = $"'{pattern}' on {System.Text.Json.JsonSerializer.Serialize(text)}\nexpected {Rows(expected)}\nactual   {Rows(actual)}";
                Assert.True(Rows(expected) == Rows(actual), because);
                Assert.True(matched == expected.Count > 0, because);
                if (MatchPlan.TryCollectMixed(bytes, "f", counting, [], null, out _, out var lines))
                {
                    Assert.True(lines == expected.Select(static match => match.Line).Distinct().Count(), $"{lines} lines, {because}");
                }
            }
        }

        Assert.True(taken > 2000, $"only {taken} texts were matched from bytes");
    }

    [Theory]
    [InlineData("éTODO", false)]
    [InlineData("TODOé", false)]
    [InlineData("TODO中", false)]
    [InlineData("٣TODO", false)]
    [InlineData("𝒳TODO", true)]
    [InlineData("\u00a0TODO\u2028", true)]
    [InlineData("é TODO é", true)]
    public void Word_literal_reads_the_neighbouring_characters(string text, bool expected)
    {
        foreach (var ignoreCase in new[] { false, true })
        {
            var matches = new List<SearchMatch>();
            var plan = MatchPlan.Create(new SearchQuery { Pattern = ignoreCase ? "todo" : "TODO", Path = ".", Regex = false, WordRegexp = true, IgnoreCase = ignoreCase });
            Assert.True(ByteConfirm.TryHandle(Encoding.UTF8.GetBytes(text), "f", plan, matches, out var matched));
            Assert.Equal(expected, matched);
        }
    }

    private static SearchQuery Query(bool word, bool ignoreCase, string pattern, bool count = false) => new()
    {
        Pattern = pattern,
        Path = ".",
        Report = count ? ReportMode.Count : ReportMode.Matches,
        Regex = true,
        WordRegexp = word,
        IgnoreCase = ignoreCase,
        NeedLineText = !count,
        NeedMatchText = !count,
    };

    private static string Rows(List<SearchMatch> matches) => string.Join(' ', matches.Select(static match => $"{match.Line}:{match.Column}@{match.Offset}[{match.Text}]({match.LineText})"));
}
