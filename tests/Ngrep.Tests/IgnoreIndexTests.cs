using Ngrep.Ignore;

namespace Ngrep.Tests;

/// <summary>The indexed rule set must give the answer of testing every rule in file order.</summary>
public sealed class IgnoreIndexTests
{
    private static readonly string[] Pieces =
        ["a", "b", "cs", ".", ".", "*", "*", "?", "**", "/", "/", "[ab]", "[!a]", "[a-c]", "[!/]", "obj", "-", "\\*", "é"];

    private static readonly string[] Names =
        ["a", "b", "c", "a.cs", "b.cs", "a.b.cs", ".cs", "cs", "obj", "obj.a", ".a", "a.", "ab", "abc", "a-b", "*", "a*b", "é.cs", "b.a", "cs.cs"];

    [Fact]
    public void Index_agrees_with_rules_tested_in_order()
    {
        var random = new Random(20270101);
        for (var round = 0; round < 6000; round++)
        {
            var lines = Lines(random);
            var rules = lines.Select(IgnoreRule.TryParse).Where(static rule => rule != null).ToArray();
            var set = IgnoreRuleSet.Parse(string.Join('\n', lines));
            Assert.Equal(rules.Length, set.Count);
            for (var i = 0; i < 12; i++)
            {
                var path = RandomPath(random);
                foreach (var isDirectory in new[] { false, true })
                {
                    bool? expected = null;
                    foreach (var rule in rules)
                    {
                        if (rule!.MatchesRegex(path, isDirectory))
                        {
                            expected = !rule.Negation;
                        }
                    }

                    bool? actual = set.TryDecide(path, isDirectory, out var ignored) ? ignored : null;
                    Assert.True(expected == actual, $"{path} dir={isDirectory} expected {expected} got {actual}\n{string.Join('\n', lines)}");
                }
            }
        }
    }

    [Fact]
    public void Nested_files_and_sources_agree_with_rules_tested_in_order()
    {
        var random = new Random(7);
        string[] bases = ["", "a", "a/b", "obj"];
        for (var round = 0; round < 3000; round++)
        {
            var stack = IgnoreStack.Empty;
            var frames = new List<(IgnoreSource Source, string Base, IgnoreRule[] Rules)>();
            foreach (var at in bases)
            {
                foreach (var source in new[] { IgnoreSource.Exclude, IgnoreSource.Git, IgnoreSource.DotIgnore, IgnoreSource.RgIgnore })
                {
                    if (random.Next(3) != 0)
                    {
                        continue;
                    }

                    var lines = Lines(random);
                    stack = stack.Add(source, at, string.Join('\n', lines));
                    frames.Add((source, at, lines.Select(IgnoreRule.TryParse).OfType<IgnoreRule>().ToArray()));
                }
            }

            for (var i = 0; i < 12; i++)
            {
                var path = RandomPath(random);
                var isDirectory = random.Next(2) == 0;
                Assert.Equal(Reference(frames, path, isDirectory), stack.IsIgnored(path, isDirectory));
            }
        }
    }

    [Theory]
    [InlineData("*.cs", "!keep.cs", "src/keep.cs", false)]
    [InlineData("!keep.cs", "*.cs", "src/keep.cs", true)]
    [InlineData("obj", "!obj/", "obj", true)]
    [InlineData("o*", "!obj", "obj", false)]
    [InlineData("!obj", "o*", "obj", true)]
    public void Last_matching_rule_wins_across_hashed_and_scanned_rules(string first, string second, string file, bool ignored)
    {
        var set = IgnoreRuleSet.Parse($"{first}\n{second}");
        Assert.True(set.TryDecide(file, isDirectory: false, out var decision));
        Assert.Equal(ignored, decision);
    }

    private static bool Reference(List<(IgnoreSource Source, string Base, IgnoreRule[] Rules)> frames, string path, bool isDirectory)
    {
        var slash = path.LastIndexOf('/');
        if (slash > 0 && Reference(frames, path[..slash], true))
        {
            return true;
        }

        for (var source = IgnoreSource.RgIgnore; ; source--)
        {
            bool? state = null;
            foreach (var frame in frames)
            {
                if (frame.Source != source || (frame.Base.Length > 0 && !path.StartsWith(frame.Base + "/", StringComparison.Ordinal)))
                {
                    continue;
                }

                var local = frame.Base.Length == 0 ? path : path[(frame.Base.Length + 1)..];
                foreach (var rule in frame.Rules)
                {
                    if (rule.MatchesRegex(local, isDirectory))
                    {
                        state = !rule.Negation;
                    }
                }
            }

            if (state != null)
            {
                return state.Value;
            }

            if (source == IgnoreSource.IgnoreFile)
            {
                return false;
            }
        }
    }

    private static string[] Lines(Random random)
    {
        var lines = new string[random.Next(1, 9)];
        for (var i = 0; i < lines.Length; i++)
        {
            var body = random.Next(3) switch
            {
                0 => Names[random.Next(Names.Length)],
                1 => "*." + Names[random.Next(Names.Length)],
                _ => string.Concat(Enumerable.Range(0, random.Next(1, 7)).Select(_ => Pieces[random.Next(Pieces.Length)])),
            };
            lines[i] = (random.Next(4) == 0 ? "!" : "") + body + (random.Next(4) == 0 ? "/" : "");
        }

        return lines;
    }

    private static string RandomPath(Random random) =>
        string.Join('/', Enumerable.Range(0, random.Next(1, 4)).Select(_ => Names[random.Next(Names.Length)]));
}
