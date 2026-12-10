using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Ngrep.Search;

namespace Ngrep.Tests;

public class MetaRegexTests
{
    public static IEnumerable<object[]> Patterns()
    {
        var patterns = new[]
        {
            "function",
            "Exception",
            "TODO|FIXME",
            "foo|bar",
            "a|ab",
            "ab|a",
            @"\w+Exception",
            "[A-Za-z]+Exception",
            ".*Exception",
            "foo.*bar",
            "foo.*?bar",
            "[a-z]+[0-9]+",
            "^[a-z]+[0-9]+$",
            "[a-f][0-9][a-f]",
            "NEEDLE[0-9]",
            @"token\s*=\s*[0-9]+",
            @"\bword\b",
            "^bar$",
            "foo$",
            "a*",
            "a+",
            "a+?",
            "a*a",
            "a+a",
            "(ab|a)b",
            "foo|foobar",
            "foobar|foo",
            "^foo",
            @"\bfoo\b",
            "[a-z]*[0-9]",
            "a{2,4}",
            "a{2,4}?",
            "[abc]{8}",
            "n.t",
            @"foo\.bar",
            @"\w+\Z",
            @"^foo\z",
        };
        var texts = new[]
        {
            "",
            "a",
            "aa",
            "aaa",
            "ab",
            "ba",
            "xx",
            "foo bar baz",
            "fooException\nbar Exception baz\nqux123\nabc123def\na1b\nTODO here\nFIXME\nnone\n",
            "function foo\nfunctional\n",
            "NEEDLE\nNEEDLE9\n",
            "foo\nbar\nfooXbar\nfoo bar\n",
            "word wording word\n",
            "token = 1\ntoken=2\nno\n",
            "bar\nbar \n",
            "foo.bar\nfooXbar\n",
            "prefix TODO and FIXME suffix\n",
            new string('x', 40) + "ab12" + new string('y', 20) + "\n" + new string('c', 8) + "\n",
            "fooException\r\nnone\r\nBarException\r\n",
            "aExceptionException\naException bException\nfoo bar bar\nExceptional\n",
        };
        foreach (var pattern in patterns)
        {
            foreach (var text in texts)
            {
                yield return new object[] { pattern, text, false, false };
            }
        }

        yield return new object[] { "exception", "FooException\nEXCEPTION\n", true, false };
        yield return new object[] { "foo.*bar", "foo\nbar", true, true };
    }

    [Theory]
    [MemberData(nameof(Patterns))]
    public void Byte_meta_matches_nonbacktracking(string pattern, string text, bool ignoreCase, bool dotAll)
    {
        var options = new ByteAutomaton.Options(ignoreCase, dotAll);
        Assert.True(ByteAutomaton.TryCompile(pattern, options, out var program), pattern);
        var meta = MetaRegex.Wrap(program, pattern, ignoreCase);
        var bytes = Encoding.ASCII.GetBytes(text);
        var hits = new List<ByteMatch>();
        meta.Collect(bytes, allowNewline: dotAll, stopAtFirst: false, hits);

        var regexOptions = RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.NonBacktracking;
        if (ignoreCase)
        {
            regexOptions |= RegexOptions.IgnoreCase;
        }

        if (dotAll)
        {
            regexOptions |= RegexOptions.Singleline;
        }

        var regex = new Regex(pattern, regexOptions, TimeSpan.FromSeconds(5));
        var expected = new List<string>();
        foreach (var match in regex.EnumerateMatches(text))
        {
            if (!dotAll && text.IndexOf('\n', match.Index, match.Length) >= 0)
            {
                continue;
            }

            expected.Add($"{match.Index}:{match.Length}:{text.Substring(match.Index, match.Length)}");
        }

        var actual = hits.Select(hit => $"{hit.Index}:{hit.Length}:{text.Substring(hit.Index, hit.Length)}").ToArray();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Ascii_search_uses_the_meta_engine_for_suffix_literals()
    {
        var plan = MatchPlan.Create(new SearchQuery
        {
            Pattern = @"\w+Exception",
            Path = ".",
            Regex = true,
            MaxDegreeOfParallelism = 1,
        });
        Assert.NotNull(plan.Metas);
        var bytes = "fooException\nnone\nBarException\n"u8.ToArray();
        var matches = new List<SearchMatch>();
        Assert.True(MatchPlan.TryCollectMeta(bytes, "a.txt", plan, matches, raw: null, out var matched, out _));
        Assert.True(matched);
        Assert.Equal(["fooException", "BarException"], matches.Select(match => match.Text).ToArray());
        Assert.Equal([1, 3], matches.Select(match => match.Line).ToArray());
    }

    [Fact]
    public void Non_ascii_word_pattern_stays_on_the_string_engine()
    {
        using var tree = new TempDir();
        File.WriteAllText(tree.File("a.txt"), "函数Exception\nfooException\n");
        var outcome = Searcher.Search(new SearchQuery
        {
            Pattern = @"\w+Exception",
            Path = tree.Root,
            Regex = true,
            ForceScan = true,
            NoIgnore = true,
            IncludeHidden = true,
            MaxDegreeOfParallelism = 1,
            NeedLineText = true,
            NeedMatchText = true,
        }).GetAwaiter().GetResult();
        Assert.Equal(["函数Exception", "fooException"], outcome.Matches.Select(match => match.Text).ToArray());
    }

    [Fact]
    public void Non_ascii_dot_keeps_the_existing_byte_span()
    {
        // "foo." compiles to a literal prefix plus one byte. The automaton already
        // reports that byte inside a UTF-8 character, and ASCII.GetString prints it
        // as '?'. The meta engine must not take this file (it is not ASCII) and must
        // not retarget the span onto the whole character.
        using var tree = new TempDir();
        File.WriteAllText(tree.File("a.txt"), "fooÄ\n");
        var outcome = Searcher.Search(new SearchQuery
        {
            Pattern = "foo.",
            Path = tree.Root,
            Regex = true,
            ForceScan = true,
            NoIgnore = true,
            IncludeHidden = true,
            MaxDegreeOfParallelism = 1,
            NeedLineText = true,
            NeedMatchText = true,
        }).GetAwaiter().GetResult();
        var hit = Assert.Single(outcome.Matches);
        Assert.Equal("foo?", hit.Text);
        Assert.Equal(1, hit.Column);
    }

    [Fact]
    public void Word_flag_next_to_a_non_ascii_letter_uses_unicode_boundaries()
    {
        using var tree = new TempDir();
        File.WriteAllText(tree.File("a.txt"), "foo函数\nfoo bar\n");
        var outcome = Searcher.Search(new SearchQuery
        {
            Pattern = "foo.",
            Path = tree.Root,
            Regex = true,
            WordRegexp = true,
            ForceScan = true,
            NoIgnore = true,
            IncludeHidden = true,
            MaxDegreeOfParallelism = 1,
            NeedLineText = true,
            NeedMatchText = true,
        }).GetAwaiter().GetResult();
        Assert.Equal(["foo "], outcome.Matches.Select(match => match.Text).ToArray());
    }

    [Fact]
    public void Ascii_word_flag_agrees_with_the_string_engine()
    {
        const string text = "foo bar\nfoobar\nfoo_bar\n(foo)\n";
        var bytes = Encoding.ASCII.GetBytes(text);
        var plan = MatchPlan.Create(new SearchQuery
        {
            Pattern = "foo",
            Path = ".",
            Regex = true,
            WordRegexp = true,
            MaxDegreeOfParallelism = 1,
            NeedMatchText = true,
        });
        // "foo" is verbatim, so the literal scanner handles it. Use a pattern the
        // meta engine keeps so the ASCII -w filter is what is under test.
        plan = MatchPlan.Create(new SearchQuery
        {
            Pattern = "fo.",
            Path = ".",
            Regex = true,
            WordRegexp = true,
            MaxDegreeOfParallelism = 1,
            NeedMatchText = true,
            NeedLineText = true,
        });
        var matches = new List<SearchMatch>();
        Assert.True(MatchPlan.TryCollectMeta(bytes, "a.txt", plan, matches, raw: null, out var matched, out _));
        Assert.True(matched);
        var expected = new List<SearchMatch>();
        MatchPlan.Collect(text, "a.txt", plan, expected);
        Assert.Equal(
            expected.Select(match => $"{match.Line}:{match.Column}:{match.Text}").ToArray(),
            matches.Select(match => $"{match.Line}:{match.Column}:{match.Text}").ToArray());
    }

    [Fact]
    public void Ripgrep_agrees_on_ascii_samples_when_it_is_installed()
    {
        var rg = Which("rg");
        if (rg == null)
        {
            return;
        }

        using var tree = new TempDir();
        File.WriteAllText(tree.File("a.txt"), "fooException\nnone\nabc123\nTODO\nFIXME\nfunction\n");
        foreach (var pattern in new[] { @"\w+Exception", "[a-z]+[0-9]+", "TODO|FIXME", "function" })
        {
            var ours = Searcher.Search(new SearchQuery
            {
                Pattern = pattern,
                Path = tree.Root,
                Regex = true,
                ForceScan = true,
                NoIgnore = true,
                IncludeHidden = true,
                MaxDegreeOfParallelism = 1,
                NeedMatchText = true,
            }).GetAwaiter().GetResult();
            var their = Run(rg, pattern, tree.Root);
            Assert.Equal(their, ours.Matches.Select(match => match.Text).OrderBy(value => value).ToArray());
        }
    }

    private static string[] Run(string rg, string pattern, string root)
    {
        var start = new ProcessStartInfo(rg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("--no-filename");
        start.ArgumentList.Add("--no-heading");
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add("-N");
        start.ArgumentList.Add(pattern);
        start.ArgumentList.Add(root);
        using var process = Process.Start(start);
        Assert.NotNull(process);
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).OrderBy(value => value).ToArray();
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir() => Root = Directory.CreateTempSubdirectory("ngrep-meta-").FullName;

        public string Root { get; }

        public string File(string relative)
        {
            var path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return path;
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private static string? Which(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (var dir in path.Split(Path.PathSeparator))
        {
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
