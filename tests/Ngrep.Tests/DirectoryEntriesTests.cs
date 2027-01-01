using Ngrep.Ignore;

namespace Ngrep.Tests;

public class DirectoryEntriesTests
{
    [Fact]
    public void Managed_listing_reports_what_the_directory_holds()
    {
        var root = Directory.CreateTempSubdirectory("ngrep-list-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "a.txt"), "");
            File.WriteAllText(Path.Combine(root, ".hidden"), "");
            Directory.CreateDirectory(Path.Combine(root, "sub", "deeper"));
            Directory.CreateDirectory(Path.Combine(root, ".dot"));
            List<(string, DirentKind)> expected = [(".dot", DirentKind.Directory), (".hidden", DirentKind.File), ("a.txt", DirentKind.File), ("sub", DirentKind.Directory)];
            if (!OperatingSystem.IsWindows())
            {
                File.CreateSymbolicLink(Path.Combine(root, "to-file"), "a.txt");
                File.CreateSymbolicLink(Path.Combine(root, "to-nothing"), "missing");
                Directory.CreateSymbolicLink(Path.Combine(root, "to-sub"), "sub");
                expected.AddRange([("to-file", DirentKind.Symlink), ("to-nothing", DirentKind.Symlink), ("to-sub", DirentKind.Symlink)]);
            }

            var sink = new Sink([]);
            Assert.True(DirectoryEntries.ListManaged(root, ref sink, CancellationToken.None));
            Assert.Equal(expected, sink.Entries.OrderBy(static entry => entry.Name, StringComparer.Ordinal));

            sink = new Sink([]);
            Assert.True(DirectoryEntries.TryList(root, ref sink));
            Assert.Equal(expected, sink.Entries.OrderBy(static entry => entry.Name, StringComparer.Ordinal));
            Assert.False(DirectoryEntries.ListManaged(Path.Combine(root, "missing"), ref sink, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private readonly struct Sink(List<(string Name, DirentKind Kind)> entries) : IDirentSink
    {
        public List<(string Name, DirentKind Kind)> Entries => entries;

        public void OnEntry(string name, DirentKind kind, bool hiddenAttribute) => entries.Add((name, kind));
    }
}
