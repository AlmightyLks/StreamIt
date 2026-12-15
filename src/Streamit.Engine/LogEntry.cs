using System.Globalization;
using System.Text.RegularExpressions;

namespace Streamit.Engine;

public enum LogSeverity
{
    Information,
    Warning,
    Error,
}

/// <summary>
/// One thing the engine reports. The template names its values, like "Playing {Video} at {Offset}",
/// so a logging library can keep them as separate properties.
/// </summary>
public sealed partial record LogEntry(LogSeverity Severity, string Template, params object?[] Values)
{
    /// <summary>The message with its values filled in.</summary>
    public override string ToString()
    {
        var next = 0;
        return Placeholder().Replace(Template, match => Values[next++] switch
        {
            IFormattable value => value.ToString(match.Groups[1].Success ? match.Groups[1].Value : null, CultureInfo.InvariantCulture),
            var value => value?.ToString() ?? "",
        });
    }

    [GeneratedRegex(@"\{\w+(?::([^}]*))?\}")]
    private static partial Regex Placeholder();
}
