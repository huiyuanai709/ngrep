using System.Text;
using System.Text.Json;
using Ngrep.Cli;
using Ngrep.Search;

namespace Ngrep.Tests;

public class InvertRawTests
{
    [Fact]
    public void Byte_rows_skip_matching_lines_and_a_trailing_cr()
    {
        var bytes = Encoding.UTF8.GetBytes("keep\r\nTODO twice TODO\r\n\r\ncafé\nno-final");
        var raw = new RawSink();
        Assert.True(ByteConfirm.TryHandleRaw(bytes, Plan("TODO"), raw, out var matched));
        Assert.True(matched);
        Assert.Equal(["keep", "", "café", "no-final"], Bodies(raw));
        Assert.Equal([1, 3, 4, 5], raw.Rows.Select(row => row.Line).ToArray());
        Assert.Equal([1, 1, 1, 1], raw.Rows.Select(row => row.Column).ToArray());
    }

    [Fact]
    public void Byte_rows_drop_a_bom_and_honor_max_count()
    {
        var bom = new byte[] { 0xEF, 0xBB, 0xBF };
        var bytes = bom.Concat(Encoding.ASCII.GetBytes("keep\nTODO\nnext\n")).ToArray();
        var raw = new RawSink();
        Assert.True(ByteConfirm.TryHandleRaw(bytes, Plan("TODO", maxCount: 1), raw, out var matched));
        Assert.True(matched);
        Assert.Equal(["keep"], Bodies(raw));
        Assert.Equal(1, Assert.Single(raw.Rows).Line);
    }

    [Fact]
    public void Invalid_utf8_stays_off_the_raw_path()
    {
        var bytes = Encoding.ASCII.GetBytes("keep\n")
            .Concat(new byte[] { 0xFF })
            .Concat(Encoding.ASCII.GetBytes("\nTODO\n"))
            .ToArray();
        var raw = new RawSink();
        Assert.False(ByteConfirm.TryHandleRaw(bytes, Plan("TODO"), raw, out _));
        Assert.Empty(raw.Rows);

        var folded = Encoding.UTF8.GetBytes("café\nTODO\n");
        // No character outside ASCII folds to an ASCII letter, so é does not send the file to the decoder.
        Assert.True(ByteConfirm.TryHandleRaw(folded, Plan("todo", ignoreCase: true), new RawSink(), out _));
        Assert.False(ByteConfirm.TryHandleRaw(Encoding.ASCII.GetBytes("TODOlist\nkeep\n"), Plan("TODO", word: true), new RawSink(), out _));
    }

    [Fact]
    public void Text_output_matches_ndjson_including_crlf_and_a_final_partial_line()
    {
        using var tree = Temp();
        var path = tree.File("mix.txt");
        var bytes = Encoding.UTF8.GetBytes("keep\r\n\r\nTODO twice TODO\ncafé\nno-final");
        File.WriteAllBytes(path, bytes);

        var text = Run("-H", "-v", "TODO", path, "-j", "1");
        var json = Run("-v", "TODO", path, "--format", "ndjson", "-j", "1");
        Assert.Equal(ExitCodes.Success, text.Code);
        Assert.Equal(ExitCodes.Success, json.Code);
        Assert.Equal(LinesOf(text.Stdout), FromNdjson(json.Stdout));
        Assert.Equal(
            "mix.txt:1:1:keep\nmix.txt:2:1:\nmix.txt:4:1:café\nmix.txt:5:1:no-final",
            text.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));

        var bomPath = tree.File("bom.txt");
        File.WriteAllBytes(bomPath, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.ASCII.GetBytes("keep\nTODO\n")).ToArray());
        var bom = Run("-H", "-v", "TODO", bomPath, "-j", "1");
        Assert.Equal("bom.txt:1:1:keep", bom.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));
    }

    [Fact]
    public void Invalid_utf8_text_matches_the_decoded_lines()
    {
        using var tree = Temp();
        var path = tree.File("bad.txt");
        var bytes = Encoding.ASCII.GetBytes("keep\n")
            .Concat(new byte[] { 0xFF })
            .Concat(Encoding.ASCII.GetBytes("\nalso\nTODO\n"))
            .ToArray();
        File.WriteAllBytes(path, bytes);

        var text = Run("-H", "-v", "TODO", path, "-j", "1");
        var json = Run("-v", "TODO", path, "--format", "ndjson", "-j", "1");
        Assert.Equal(ExitCodes.Success, text.Code);
        Assert.Equal(LinesOf(text.Stdout), FromNdjson(json.Stdout));
        Assert.Contains("\uFFFD", text.Stdout, StringComparison.Ordinal);
        Assert.Contains("bad.txt:1:1:keep", text.Stdout, StringComparison.Ordinal);
        Assert.Contains("bad.txt:3:1:also", text.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("TODO", text.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Heading_numbers_columns_filename_and_null_keep_their_shape()
    {
        using var tree = Temp();
        File.WriteAllText(tree.File("a.txt"), "keep\nTODO\n");
        File.WriteAllText(tree.File("b.txt"), "other\n");

        var heading = Run("-v", "TODO", tree.Root, "--heading", "-j", "1");
        Assert.Equal(ExitCodes.Success, heading.Code);
        Assert.Equal(
            "a.txt\n1:1:keep\n\nb.txt\n1:1:other\n",
            heading.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal));

        var single = tree.File("a.txt");
        Assert.Equal("1:1:keep", Run("-v", "TODO", single, "-j", "1").Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));
        Assert.Equal("a.txt:1:1:keep", Run("-H", "-v", "TODO", single, "-j", "1").Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));
        Assert.Equal("1:1:keep\n1:1:other\n", Run("-I", "-v", "TODO", tree.Root, "-j", "1", "-g", "a.txt", "-g", "b.txt").Stdout.Replace("\r\n", "\n", StringComparison.Ordinal));

        var plain = Run("-N", "--no-column", "-H", "-v", "TODO", single, "-j", "1");
        Assert.Equal("a.txt:keep", plain.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));

        var nul = Run("-0", "-v", "TODO", tree.Root, "-j", "1");
        Assert.Equal("a.txt\01:1:keep\nb.txt\01:1:other\n", nul.Stdout);

        var unicode = tree.File("目录/注.txt");
        File.WriteAllText(unicode, "保留\nTODO\n");
        var named = Run("-H", "-v", "TODO", unicode, "-j", "1");
        Assert.Equal("注.txt:1:1:保留", named.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));

        var vim = Run("--vimgrep", "-v", "TODO", single, "-j", "1");
        Assert.Equal("a.txt:1:1:keep", vim.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));
        var colored = Run("--color", "always", "-H", "-v", "TODO", single, "-j", "1");
        Assert.Contains("keep", colored.Stdout, StringComparison.Ordinal);
        Assert.Contains("\u001b", colored.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Max_count_context_word_and_non_literal_regex_stay_exact()
    {
        using var tree = Temp();
        File.WriteAllText(tree.File("a.txt"), "keep1\nTODO\nTODO\nTODO\nkeep2\n");
        File.WriteAllText(tree.File("wide.txt"), "TODO\nTODOlist\nkeep\n");
        File.WriteAllText(tree.File("re.txt"), "ab\na\nxx\nTADO\n");

        var limited = Run("-F", "-v", "-m", "1", "TODO", tree.Root, "-j", "1", "-g", "a.txt");
        Assert.Equal(ExitCodes.Success, limited.Code);
        Assert.Equal("a.txt:1:1:keep1", limited.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));

        var context = Run("-v", "-B", "1", "-A", "1", "TODO", tree.Root, "-j", "1", "-g", "a.txt");
        Assert.Equal(
            "a.txt:1:1:keep1\na.txt-2-TODO\n--\na.txt-4-TODO\na.txt:5:1:keep2",
            context.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));

        var word = Run("-F", "-w", "-v", "TODO", tree.Root, "-j", "1", "-g", "wide.txt");
        Assert.Equal(
            "wide.txt:2:1:TODOlist\nwide.txt:3:1:keep",
            word.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));

        var regex = Run("-v", "T.DO", tree.Root, "-j", "1", "-g", "re.txt");
        Assert.Equal(
            "re.txt:1:1:ab\nre.txt:2:1:a\nre.txt:3:1:xx",
            regex.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));

        var either = Run("-e", "TODO", "-e", "FIXME", "-v", tree.Root, "-j", "1", "-g", "wide.txt");
        Assert.Equal("wide.txt:3:1:keep", either.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));
    }

    [Fact]
    public void Counts_lists_and_exit_codes_follow_the_printed_lines()
    {
        using var tree = Temp();
        File.WriteAllText(tree.File("mixed.txt"), "TODO\nkeep\nTODO\n");
        File.WriteAllText(tree.File("all.txt"), "TODO\nTODO\n");
        File.WriteAllText(tree.File("empty.txt"), "");
        File.WriteAllText(tree.File("later.txt"), "TODO\nTODO\nkeep\n");
        File.WriteAllBytes(tree.File("bin.txt"), "TODO\0keep\n"u8.ToArray());

        var text = Run("-v", "TODO", tree.Root, "-j", "1", "-g", "mixed.txt");
        var count = Run("-v", "-c", "TODO", tree.Root, "-j", "1", "-g", "mixed.txt");
        Assert.Equal(["mixed.txt:2:1:keep"], LinesOf(text.Stdout));
        Assert.Equal("mixed.txt:1", count.Stdout.Trim());

        var folded = Run("-i", "-v", "todo", tree.Root, "-j", "1", "-g", "mixed.txt");
        Assert.Equal(text.Stdout, folded.Stdout);

        var none = Run("-v", "TODO", tree.Root, "-j", "1", "-g", "all.txt");
        Assert.Equal(ExitCodes.NoMatches, none.Code);
        Assert.Equal("", none.Stdout);

        var empty = Run("-v", "TODO", tree.Root, "-j", "1", "-g", "empty.txt");
        Assert.Equal(ExitCodes.NoMatches, empty.Code);

        var listed = Run("-v", "-l", "TODO", tree.Root, "-j", "1");
        Assert.Equal(ExitCodes.Success, listed.Code);
        Assert.Equal(["later.txt", "mixed.txt"], LinesOf(listed.Stdout).OrderBy(path => path, StringComparer.Ordinal).ToArray());

        var without = Run("-v", "--files-without-match", "TODO", tree.Root, "-j", "1");
        Assert.Equal(["all.txt", "empty.txt"], LinesOf(without.Stdout).OrderBy(path => path, StringComparer.Ordinal).ToArray());

        var quietHit = Run("-q", "-v", "TODO", tree.Root, "-j", "1", "-g", "mixed.txt");
        Assert.Equal(ExitCodes.Success, quietHit.Code);
        Assert.Equal("", quietHit.Stdout);
        var quietMiss = Run("-q", "-v", "TODO", tree.Root, "-j", "1", "-g", "all.txt");
        Assert.Equal(ExitCodes.NoMatches, quietMiss.Code);

        var stats = Run("-v", "--stats", "TODO", tree.Root, "-j", "1", "-g", "mixed.txt");
        Assert.Equal(ExitCodes.Success, stats.Code);
        Assert.Contains("lines matched: 1", stats.Stderr, StringComparison.Ordinal);
        Assert.Contains("matches: 1", stats.Stderr, StringComparison.Ordinal);
        Assert.Contains("files matched: 1", stats.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("bin.txt", stats.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Parallel_files_stay_contiguous_and_match_one_worker()
    {
        using var tree = Temp();
        for (var file = 0; file < 8; file++)
        {
            var body = new StringBuilder();
            for (var line = 1; line <= 40; line++)
            {
                body.Append(line == 7 ? "TODO" : $"f{file}-L{line}").Append('\n');
            }

            File.WriteAllText(tree.File($"f{file}.txt"), body.ToString());
        }

        var one = Run("-v", "TODO", tree.Root, "-j", "1");
        var many = Run("-v", "TODO", tree.Root, "-j", "4");
        Assert.Equal(ExitCodes.Success, one.Code);
        Assert.Equal(ExitCodes.Success, many.Code);
        Assert.Equal(
            LinesOf(one.Stdout).OrderBy(line => line, StringComparer.Ordinal).ToArray(),
            LinesOf(many.Stdout).OrderBy(line => line, StringComparer.Ordinal).ToArray());
        AssertContiguous(many.Stdout);

        var big = tree.File("big.txt");
        var expected = new StringBuilder();
        var written = new StringBuilder();
        var kept = 0;
        for (var line = 1; line <= 5000; line++)
        {
            if (line % 100 == 0)
            {
                written.Append("TODO\n");
                continue;
            }

            var text = "L" + line.ToString(System.Globalization.CultureInfo.InvariantCulture);
            written.Append(text).Append('\n');
            kept++;
            expected.Append("big.txt:").Append(line.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(":1:").Append(text).Append('\n');
        }

        File.WriteAllText(big, written.ToString());
        var dumped = Run("-H", "-v", "TODO", big, "-j", "4");
        Assert.Equal(expected.ToString().Replace("\r\n", "\n", StringComparison.Ordinal), dumped.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal));
        var counted = Run("-H", "-v", "-c", "TODO", big, "-j", "1");
        Assert.Equal("big.txt:" + kept.ToString(System.Globalization.CultureInfo.InvariantCulture), counted.Stdout.Trim());
    }

    [Fact]
    public void Fixed_string_and_regex_literal_print_the_same_lines()
    {
        using var tree = Temp();
        File.WriteAllText(tree.File("a.txt"), "Todo\nkeep\nTODO\n");
        var regex = Run("-v", "TODO", tree.Root, "-j", "1");
        var literal = Run("-F", "-v", "TODO", tree.Root, "-j", "1");
        Assert.Equal(regex.Stdout, literal.Stdout);
        Assert.Equal("a.txt:1:1:Todo\na.txt:2:1:keep", regex.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));

        var folded = Run("-i", "-v", "todo", tree.Root, "-j", "1");
        Assert.Equal("a.txt:2:1:keep", folded.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));

        File.WriteAllText(tree.File("u.txt"), "café\nTODO\nkeep\n");
        var unicode = Run("-i", "-v", "todo", tree.Root, "-j", "1", "-g", "u.txt");
        Assert.Equal(
            "u.txt:1:1:café\nu.txt:3:1:keep",
            unicode.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));
    }

    private static void AssertContiguous(string stdout)
    {
        string? current = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in LinesOf(stdout))
        {
            var path = line[..line.IndexOf(':')];
            if (path == current)
            {
                continue;
            }

            Assert.DoesNotContain(path, seen);
            seen.Add(path);
            current = path;
        }
    }

    private static string[] LinesOf(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string[] FromNdjson(string stdout) =>
        LinesOf(stdout).Select(line =>
        {
            using var doc = JsonDocument.Parse(line);
            var row = doc.RootElement;
            return row.GetProperty("path").GetString()
                + ":" + row.GetProperty("line").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ":" + row.GetProperty("column").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ":" + row.GetProperty("text").GetString();
        }).ToArray();

    private static string[] Bodies(RawSink raw) =>
        raw.Rows.Select(row => Encoding.UTF8.GetString(raw.Buffer.WrittenSpan.Slice(row.Start, row.Length))).ToArray();

    private static MatchPlan Plan(string pattern, int? maxCount = null, bool ignoreCase = false, bool word = false) =>
        MatchPlan.Create(new SearchQuery
        {
            Pattern = pattern,
            Path = ".",
            Regex = true,
            InvertMatch = true,
            IgnoreCase = ignoreCase,
            WordRegexp = word,
            RawTextLines = true,
            OneRowPerLine = true,
            NeedLineText = true,
            NeedMatchText = false,
            MaxCount = maxCount,
            MaxDegreeOfParallelism = 1,
        });

    private static RunResult Run(params string[] args)
    {
        using var capture = new Capture();
        var code = NgrepCli.Run(args).GetAwaiter().GetResult();
        return new RunResult(
            code,
            capture.Stdout,
            capture.Stderr.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    private readonly record struct RunResult(int Code, string Stdout, string Stderr);

    private static TempDir Temp() => new();

    private sealed class TempDir : IDisposable
    {
        public TempDir() => Root = Directory.CreateTempSubdirectory("ngrep-invert-").FullName;

        public string Root { get; }

        public string File(string relative)
        {
            var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return path;
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class Capture : IDisposable
    {
        private readonly TextWriter _stdout = Console.Out;
        private readonly TextWriter _stderr = Console.Error;
        private readonly StringWriter _out = new();
        private readonly StringWriter _err = new();

        public Capture()
        {
            Console.SetOut(_out);
            Console.SetError(_err);
        }

        public string Stdout => _out.ToString();

        public string Stderr => _err.ToString();

        public void Dispose()
        {
            Console.SetOut(_stdout);
            Console.SetError(_stderr);
        }
    }
}
