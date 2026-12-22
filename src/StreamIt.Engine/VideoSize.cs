using System.Globalization;

namespace StreamIt.Engine;

/// <summary>
/// A video's width and height in pixels.
/// </summary>
public readonly record struct VideoSize(int Width, int Height)
{
    /// <summary>
    /// Reads sizes written as "1920x1080".
    /// </summary>
    public static bool TryParse(string? text, out VideoSize size)
    {
        size = default;
        if (text?.Split('x', 'X') is not [var width, var height]
            || !int.TryParse(width, NumberStyles.None, CultureInfo.InvariantCulture, out var w)
            || !int.TryParse(height, NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            || w <= 0 || h <= 0 || w % 2 != 0 || h % 2 != 0)
            return false;

        size = new(w, h);
        return true;
    }

    public override string ToString() => $"{Width}x{Height}";
}
