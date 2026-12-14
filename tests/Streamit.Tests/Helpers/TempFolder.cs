namespace Streamit.Tests.Helpers;

/// <summary>
/// A new, empty folder in the temp directory that deletes itself when disposed.
/// </summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("streamit-tests-").FullName;

    /// <summary>
    /// Returns the full path of a file in this folder, creating any folders on the way.
    /// </summary>
    public string PathTo(string relativePath)
    {
        var path = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        return path;
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
