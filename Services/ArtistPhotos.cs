// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

namespace Yesify.Services;

/// <summary>
/// The small photo next to an artist's name. Looked up on YouTube Music once per artist and remembered; an
/// artist without one isn't asked for again until the next start.
/// </summary>
public sealed class ArtistPhotos
{
    private const string FileName = "artist-photos.json";
    private const int Most = 800;

    private readonly Dictionary<string, string> _known = Storage.Load<Dictionary<string, string>>(FileName);
    private readonly Dictionary<string, Task<string?>> _asking = [];

    /// <summary>The photo's address, or null. Call it on the UI thread.</summary>
    public Task<string?> GetAsync(YouTubeMusicService music, string artist)
    {
        var name = artist.Trim().ToLowerInvariant();
        if (name.Length == 0 || name is "unknown artist" or "various artists") return Task.FromResult<string?>(null);
        if (_known.TryGetValue(name, out var known)) return Task.FromResult<string?>(known);
        if (_asking.TryGetValue(name, out var asking)) return asking;
        return _asking[name] = AskAsync(music, artist, name);
    }

    private async Task<string?> AskAsync(YouTubeMusicService music, string artist, string name)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var found = await music.FindArtistAsync(artist, limit.Token);
            // Only the very artist: somebody else's face would be worse than none.
            if (found?.ImageUrl is not { } photo || !Same(found.Title, artist)) return null;
            if (_known.Count >= Most) _known.Remove(_known.Keys.First());
            _known[name] = photo;
            Storage.SaveInBackground(FileName, new Dictionary<string, string>(_known));
            return photo;
        }
        catch (Exception e)
        {
            _asking.Remove(name); // the connection, most likely: the next song asks again
            Log.Info("covers", $"no photo of {artist}: {Log.Describe(e)}");
            return null;
        }
    }

    private static bool Same(string a, string b)
    {
        static string Letters(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return Letters(a) == Letters(b);
    }
}
