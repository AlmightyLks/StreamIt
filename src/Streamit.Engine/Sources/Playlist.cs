namespace Streamit.Engine.Sources;

/// <summary>
/// The queue of videos to play, in order, looping forever. It can be changed while the stream is
/// live: videos can be added, removed and moved around, and what's left can be shuffled. The video
/// on air keeps playing; every change shows from the next video on.
/// </summary>
public sealed class Playlist : LivestreamSource
{
    private readonly Lock _lock = new();
    private string[] _videos = [];

    /// <summary>The videos in the queue, in play order, as of now.</summary>
    public IReadOnlyList<string> Videos
    {
        get
        {
            lock (_lock)
                return _videos;
        }
    }

    /// <summary>How many videos are queued.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
                return _videos.Length;
        }
    }

    /// <summary>Puts a video at the end of the queue. It can be queued more than once.</summary>
    public void Add(string video)
    {
        lock (_lock)
            _videos = [.. _videos, video];
    }

    /// <summary>
    /// Takes a video out of the queue; true when it was in it. A video already on air keeps
    /// playing; this only stops it from coming round again.
    /// </summary>
    public bool Remove(string video)
    {
        lock (_lock)
        {
            var index = Array.IndexOf(_videos, video);
            if (index < 0)
                return false;

            _videos = [.. _videos[..index], .. _videos[(index + 1)..]];
            return true;
        }
    }

    /// <summary>
    /// Puts a video at position <paramref name="index"/> in the queue, moving the others along.
    /// </summary>
    /// <exception cref="ArgumentException">The video is not in the queue.</exception>
    public void Move(string video, int index)
    {
        lock (_lock)
        {
            var from = Array.IndexOf(_videos, video);
            if (from < 0)
                throw new ArgumentException($"The video is not in the playlist: {video}", nameof(video));

            string[] without = [.. _videos[..from], .. _videos[(from + 1)..]];
            index = Math.Clamp(index, 0, without.Length);
            _videos = [.. without[..index], video, .. without[index..]];
        }
    }

    /// <summary>Puts the queue in a random order.</summary>
    public void Shuffle()
    {
        lock (_lock)
        {
            for (var i = _videos.Length - 1; i > 0; i--)
            {
                var j = Random.Shared.Next(i + 1);
                (_videos[i], _videos[j]) = (_videos[j], _videos[i]);
            }
        }
    }

    /// <summary>
    /// The video after <paramref name="previous"/>. When it is gone from the queue, the queue plays
    /// from the top; at the end of the queue, the pass is over and the stream starts from the top.
    /// </summary>
    public override Task<string?> GetNextVideoAsync(string? previous = null, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            var index = previous is null ? -1 : Array.IndexOf(_videos, previous);
            return Task.FromResult<string?>(index + 1 < _videos.Length ? _videos[index + 1] : null);
        }
    }
}
