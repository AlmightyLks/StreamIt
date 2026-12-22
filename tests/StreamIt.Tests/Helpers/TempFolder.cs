namespace StreamIt.Tests.Helpers;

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
        var path = System.IO.Path.GetFullPath(relativePath, Path); // With the system's own separators, as the app gives paths
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>
    /// Deletes the folder. Windows can keep a file locked for a moment after the program that used it
    /// has exited, for example while antivirus scans it, so this tries again for up to 2 seconds.
    /// </summary>
    public void Dispose()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 20)
            {
                Thread.Sleep(100);
            }
        }
    }
}
