namespace RHI.Core.Tests;

/// <summary>
/// The one way a test finds the repository's own files (RHI0004). Reading source text is the exception: a rule about how
/// code is written belongs in <c>src/RHI.Analyzers</c>. What still reads repository files here reads product inputs
/// (language files, packaging scripts, desktop entries) or guards a catalogue no analyzer can see whole.
/// </summary>
internal static class RepoFiles
{
    public static string Root { get; } = Find();

    public static string PathOf(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "RHI-Linux.sln"))) return dir.FullName;
        throw new InvalidOperationException("repository root not found above " + AppContext.BaseDirectory);
    }
}
