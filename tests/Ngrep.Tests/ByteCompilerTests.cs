using System.Text;
using System.Text.RegularExpressions;
using Ngrep.Search;

namespace Ngrep.Tests;

/// <summary>
/// The .NET engine is only constructed when a file needs it, so the byte compiler has to
/// reject every pattern .NET rejects and agree with it on the patterns it accepts.
/// </summary>
public sealed class ByteCompilerTests
{
    private static readonly string[] Tokens =
    [
        "a", "b", "A", "1", "_", " ", "-", ".", "^", "$", "|", "(", ")", "(?:", "[", "]", "[^", "*", "+", "?", "{", "}", "{2}", "{1,2}", "{0,}", "{2,1}", ",",
        "\\", "\\d", "\\D", "\\w", "\\W", "\\s", "\\S", "\\b", "\\B", "\\n", "\\r", "\\t", "\\x41", "\\x4", "\\u0041", "\\p{Lu}", "\\P{L}", "\\p", "\\cA",
        "\\0", "\\1", "\\k", "\\_", "\\-", "\\]", "\\[", "\\.", "\\q", "\\A", "\\z", "\\Z", "\\G", "[a-c]", "[^a]", "[\\s-]", "[-a]", "[]a]", "[a-\\d]", "[\\b]",
        "[[:alpha:]]", "[a-z-[b]]", "#", "/", "é", "ab", "\\bab\\b", "^[ab]*1", "^\\s*A", "(?:ab|a|b1)",
    ];

    private static readonly string[] Texts = ["a", "b", "A", "B", "1", "_", " ", "\n", "\r\n", "-", "{2}", "p{Lu}", "ab", "aa", "]", "[", "\t"];

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Accepted_patterns_are_valid_and_agree_with_the_regex_engine(bool ignoreCase, bool dotAll)
    {
        var random = new Random(ignoreCase ? 11 : 12);
        var accepted = 0;
        for (var round = 0; round < 15000; round++)
        {
            var pattern = string.Concat(Enumerable.Range(0, random.Next(1, 7)).Select(_ => Tokens[random.Next(Tokens.Length)]));
            if (!ByteAutomaton.TryCompile(pattern, new ByteAutomaton.Options(ignoreCase, dotAll), out var program))
            {
                continue;
            }

            accepted++;
            // .NET 11.0.0 has span bugs in both engines: NonBacktracking misses matches of 1?[-a], and the
            // interpreter treats the loop in A+\W{1,2}\B as atomic. They fail on different patterns, so a
            // result has to agree with at least one of them.
            var options = RegexOptions.CultureInvariant | RegexOptions.Multiline
                | (ignoreCase ? RegexOptions.IgnoreCase : 0) | (dotAll ? RegexOptions.Singleline : 0);
            Regex[] engines;
            try
            {
                engines = [new Regex(pattern, options | RegexOptions.NonBacktracking), new Regex(pattern, options)];
            }
            catch (Exception ex)
            {
                Assert.Fail($"'{pattern}' compiled to bytes but .NET rejects it: {ex.Message}");
                return;
            }

            for (var i = 0; i < 3; i++)
            {
                var text = string.Concat(Enumerable.Range(0, random.Next(0, 14)).Select(_ => Texts[random.Next(Texts.Length)]));
                var hits = new List<ByteMatch>();
                program.Collect(Encoding.ASCII.GetBytes(text), allowNewline: true, stopAtFirst: false, hits);
                Assert.True(
                    engines.Any(regex => Spans(regex, text).SequenceEqual(hits)),
                    $"'{pattern}' on '{Regex.Escape(text)}'\nexpected {string.Join(' ', Spans(engines[1], text))}\nactual   {string.Join(' ', hits)}");
            }
        }

        Assert.True(accepted > 700, $"only {accepted} patterns compiled");
    }

    private static List<ByteMatch> Spans(Regex regex, string text)
    {
        var spans = new List<ByteMatch>();
        foreach (var match in regex.EnumerateMatches(text))
        {
            spans.Add(new ByteMatch(match.Index, match.Length));
        }

        return spans;
    }
}
