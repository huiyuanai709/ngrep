using System.Text;
using Ngrep.Search;

namespace Ngrep.Tests;

public class LargeFileTests
{
    private static readonly string[] Words = ["TODO", "foo", "TODOlist", "é", "x ", "\t", "\r", "\uFEFF", "", "return", "a-long-run-of-text-that-fills-a-window"];

    private static readonly (string Pattern, bool Regex)[] Patterns =
    [
        ("TODO", false), ("fo+", true), ("^$", true), ("$", true), (@"\bTODO\b", true), (@"^\s*return", true),
        (@"[^x]+\b", true), ("x*", true), (@"TODO\s", true), ("é", false), ("TODO|foo", true), (@"[a-z]+$", true),
    ];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Windows_give_the_result_of_the_whole_file(int seed)
    {
        var random = new Random(seed);
        using var root = new TempDirectory();
        var path = Path.Combine(root.Path, "f.txt");
        for (var round = 0; round < 40; round++)
        {
            var bytes = Content(random);
            File.WriteAllBytes(path, bytes);
            foreach (var (pattern, regex) in Patterns)
            {
                var query = new SearchQuery
                {
                    Path = path,
                    Pattern = pattern,
                    Regex = regex,
                    IgnoreCase = random.Next(4) == 0,
                    WordRegexp = random.Next(4) == 0,
                    InvertMatch = random.Next(4) == 0,
                    MaxCount = random.Next(3) == 0 ? random.Next(1, 6) : null,
                    MaxDegreeOfParallelism = random.Next(1, 4),
                };
                var whole = await Searcher.Search(query);
                var plan = MatchPlan.Create(query) with { Workers = query.MaxDegreeOfParallelism };
                Assert.True(plan.SplitsAtLines);

                var matches = new List<SearchMatch>();
                var result = LargeFile.Collect(new ConfirmFile(path, "f.txt"), plan, random.Next(1, 80), matches, CancellationToken.None);

                Assert.True(result.Examined);
                Assert.Equal(whole.Matches, matches);
                Assert.Equal(whole.Matches.Count > 0, result.Matched);
                Assert.Equal(whole.LinesMatched, result.Lines);
            }
        }
    }

    [Fact]
    public void Rows_of_raw_and_decoded_windows_stay_in_file_order()
    {
        using var root = new TempDirectory();
        var path = Path.Combine(root.Path, "f.txt");
        File.WriteAllBytes(path, [.. "TODO 1\nTODO "u8, 0xFF, .. " 2\nTODO 3\nplain\nTODO 4 TODO\n"u8]);
        var rows = new List<string>();
        var plan = MatchPlan.Create(new SearchQuery
        {
            Path = path,
            Pattern = "TODO",
            OneRowPerLine = true,
            RawTextLines = true,
            Events = new SearchEvents
            {
                WriteRaw = (_, body, lines) =>
                {
                    foreach (var line in lines)
                    {
                        rows.Add($"{line.Line}:{line.Column}:{Encoding.UTF8.GetString(body.Slice(line.Start, line.Length))}");
                    }
                },
            },
        }) with { Workers = 3 };

        var matches = new List<SearchMatch>();
        var result = LargeFile.Collect(new ConfirmFile(path, "f.txt"), plan, 10, matches, CancellationToken.None);

        Assert.Equal(["1:1:TODO 1", "2:1:TODO \uFFFD 2", "3:1:TODO 3", "5:1:TODO 4 TODO"], rows);
        Assert.Empty(matches);
        Assert.Equal(4, result.Lines);
    }

    [Fact]
    public async Task A_file_over_the_split_size_is_searched()
    {
        using var root = new TempDirectory();
        var path = Path.Combine(root.Path, "big.log");
        var line = Encoding.ASCII.GetBytes(new string('a', 127) + "\n");
        var lines = (Ngrep.Text.TextFiles.SplitBytes / line.Length) + 1000;
        using (var stream = File.Create(path))
        {
            for (var i = 0; i < lines; i++)
            {
                stream.Write(line);
            }

            stream.Write("needle\nafter\n"u8);
        }

        var match = Assert.Single((await Searcher.Search(new SearchQuery { Path = root.Path, Pattern = "needle" })).Matches);
        Assert.Equal((lines + 1, 1, (long)lines * line.Length), (match.Line, match.Column, match.Offset));

        // These need the text around a line, so the file is searched in one piece.
        var around = Assert.Single((await Searcher.Search(new SearchQuery { Path = root.Path, Pattern = "needle", AfterContext = 1 })).Matches);
        Assert.Equal("after", Assert.Single(around.After!).Text);
        Assert.Single((await Searcher.Search(new SearchQuery { Path = root.Path, Pattern = @"needle\nafter", Regex = true, Multiline = true })).Matches);
    }

    [Theory]
    [InlineData(nameof(ReportMode.FilesWithMatches))]
    [InlineData(nameof(ReportMode.Quiet))]
    [InlineData(nameof(ReportMode.FilesWithoutMatch))]
    public async Task A_word_after_a_match_inside_a_word_is_found_in_every_report(string report)
    {
        using var root = new TempDirectory();
        File.WriteAllText(Path.Combine(root.Path, "f.txt"), "xFOOx\nx FOO x\n");
        var outcome = await Searcher.Search(new SearchQuery { Path = root.Path, Pattern = "FO+", Regex = true, WordRegexp = true, Report = Enum.Parse<ReportMode>(report) });
        Assert.Equal(1, outcome.FilesMatched);
        Assert.Empty(outcome.FilesWithoutMatch);
    }

    private static byte[] Content(Random random)
    {
        var output = new MemoryStream();
        for (var i = random.Next(1, 60); i > 0; i--)
        {
            output.Write(Encoding.UTF8.GetBytes(Words[random.Next(Words.Length)]));
            if (random.Next(100) == 0)
            {
                output.WriteByte(0xFF);
            }

            if (random.Next(3) == 0)
            {
                output.Write(random.Next(3) == 0 ? "\r\n"u8 : "\n"u8);
            }
        }

        return output.ToArray();
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ngrep-large-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
