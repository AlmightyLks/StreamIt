using Streamit.Engine.YouTube;

namespace Streamit.Tests.Helpers;

/// <summary>Stand-ins for yt-dlp: shell scripts, so tests that use one are skipped on Windows.</summary>
internal static class FakeYtDlp
{
    /// <summary>A yt-dlp that prints <paramref name="output"/> whatever it is asked.</summary>
    public static YtDlp Printing(TempFolder folder, string output, string error = "", int exitCode = 0)
    {
        File.WriteAllText(folder.PathTo("out.json"), output);
        File.WriteAllText(folder.PathTo("err.txt"), error);
        return Script(folder, $"cat '{folder.PathTo("out.json")}'\ncat '{folder.PathTo("err.txt")}' >&2\nexit {exitCode}");
    }

    /// <summary>A yt-dlp that runs <paramref name="body"/> as a shell script, with yt-dlp's arguments.</summary>
    public static YtDlp Script(TempFolder folder, string body)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("The stand-in yt-dlp is a shell script.");
            return null!;
        }

        var script = folder.PathTo("yt-dlp");
        File.WriteAllText(script, $"#!/bin/sh\n{body}\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new YtDlp(script);
    }
}
