namespace StreamIt.Engine.Twitch;

/// <summary>
/// Keeps the Twitch sign-in in a file only the user can read, for the CLI. Every streamit process
/// shares it, so renewals take turns through a lock file next to it.
/// </summary>
public sealed class TwitchSignInFile(string path) : ITwitchSignInStore
{
    private static readonly TimeSpan LockRetry = TimeSpan.FromMilliseconds(100);

    public string Path { get; } = path;

    public async Task<TwitchSignIn?> LoadAsync(CancellationToken ct)
    {
        try
        {
            return TwitchSignIn.FromJson(await File.ReadAllTextAsync(Path, ct));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public async Task SaveAsync(TwitchSignIn signIn, CancellationToken ct)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);

        // Written beside it, private from the start, then moved over it: never half a file, never readable by others.
        var temporary = $"{Path}.{Guid.NewGuid():N}.tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            await using (var writer = new StreamWriter(temporary, options))
                await writer.WriteAsync(signIn.ToJson().AsMemory(), ct);
            File.Move(temporary, Path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public Task DeleteAsync(CancellationToken ct)
    {
        File.Delete(Path);
        return Task.CompletedTask;
    }

    public async Task<IAsyncDisposable> LockAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        while (true)
        {
            try
            {
                return new FileStream($"{Path}.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                await Task.Delay(LockRetry, ct);
            }
        }
    }
}
