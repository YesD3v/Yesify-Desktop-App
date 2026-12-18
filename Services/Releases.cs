// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

namespace Yesify.Services;

/// <summary>An artist whose new music is watched for.</summary>
public sealed class FollowedArtist
{
    /// <summary>Their YouTube Music channel.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ImageUrl { get; set; }
    /// <summary>You follow them; otherwise they're watched because you play them a lot.</summary>
    public bool IsChosen { get; set; }
    /// <summary>What they had out already: ids, and "t:" and the title (the same album is sometimes put up again).</summary>
    public HashSet<string> Seen { get; set; } = [];
    public DateTime CheckedUtc { get; set; }
}

public sealed class FoundRelease
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>"Album", "Single" or "EP".</summary>
    public string Kind { get; set; } = "Album";
    public string Artist { get; set; } = "";
    public string ArtistId { get; set; } = "";
    public string? ImageUrl { get; set; }
    public DateTime FoundUtc { get; set; }
}

/// <summary>
/// Watches artists for new albums, EPs and singles: looks at their YouTube Music page now and then and remembers
/// what was there before. The first look only remembers.
/// </summary>
public sealed class Releases
{
    private const string StoreFile = "releases.json";

    public sealed class Data
    {
        public List<FollowedArtist> Artists { get; set; } = [];
        public List<FoundRelease> Found { get; set; } = [];
        public DateTime CheckedUtc { get; set; }
    }

    private readonly Data _data = Storage.Load<Data>(StoreFile);
    private readonly object _gate = new();

    public IReadOnlyList<FollowedArtist> Artists { get { lock (_gate) return _data.Artists.ToList(); } }

    /// <summary>What came out lately, the latest first.</summary>
    public IReadOnlyList<FoundRelease> Found { get { lock (_gate) return _data.Found.ToList(); } }

    public DateTime CheckedUtc => _data.CheckedUtc;

    public bool Follows(string? id) { lock (_gate) return id != null && _data.Artists.Any(a => a.Id == id && a.IsChosen); }

    public void Follow(string id, string name, string? image)
    {
        lock (_gate)
        {
            if (_data.Artists.FirstOrDefault(a => a.Id == id) is { } had) (had.IsChosen, had.Name, had.ImageUrl) = (true, name, image ?? had.ImageUrl);
            else _data.Artists.Insert(0, new FollowedArtist { Id = id, Name = name, ImageUrl = image, IsChosen = true });
        }
        Save();
    }

    public void Unfollow(string id)
    {
        lock (_gate) _data.Artists.RemoveAll(a => a.Id == id);
        Save();
    }

    /// <summary>The artists you play a lot, watched along with those you follow (none: they're let go of).</summary>
    public void Watch(IReadOnlyList<(string Id, string Name, string? Image)> played)
    {
        lock (_gate)
        {
            var ids = played.Select(p => p.Id).ToHashSet();
            _data.Artists.RemoveAll(a => !a.IsChosen && !ids.Contains(a.Id));
            foreach (var (id, name, image) in played)
                if (_data.Artists.All(a => a.Id != id)) _data.Artists.Add(new FollowedArtist { Id = id, Name = name, ImageUrl = image });
        }
        Save();
    }

    /// <summary>Looks at every artist's page, one after the other. Returns what's new since the last time.</summary>
    public async Task<List<FoundRelease>> CheckAsync(YouTubeMusicService music, CancellationToken ct)
    {
        var fresh = new List<FoundRelease>();
        var failed = 0;
        foreach (var artist in Artists.OrderBy(a => a.CheckedUtc))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var page = await music.ArtistAsync(artist.Id, ct, fans: false);
                fresh.AddRange(Compare(artist, page, DateTime.UtcNow));
                failed = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                Log.Info("releases", $"{artist.Name}: {Log.Describe(e)}");
                if (++failed >= 3) break; // no connection: the rest another time
            }
            await Task.Delay(600, ct); // (no hurry)
        }
        lock (_gate)
        {
            if (failed < 3) _data.CheckedUtc = DateTime.UtcNow;
            _data.Found.RemoveAll(f => fresh.Any(n => n.Id == f.Id));
            _data.Found.InsertRange(0, fresh);
            _data.Found.RemoveAll(f => DateTime.UtcNow - f.FoundUtc > TimeSpan.FromDays(120));
        }
        Save();
        return fresh;
    }

    internal static List<FoundRelease> Compare(FollowedArtist artist, MusicPage page, DateTime now)
    {
        var first = artist.Seen.Count == 0;
        var fresh = new List<FoundRelease>();
        var items = page.Sections.Where(s => s.KeptTitle.Contains("Album", StringComparison.OrdinalIgnoreCase) || s.KeptTitle.Contains("Single", StringComparison.OrdinalIgnoreCase))
            .SelectMany(s => s.Items).Where(i => i.Kind == HomeItemKind.MusicAlbum && i.Id != null).ToList();
        foreach (var item in items)
        {
            var title = "t:" + new string(item.Title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            var known = artist.Seen.Contains(item.Id!) || artist.Seen.Contains(title);
            artist.Seen.Add(item.Id!);
            artist.Seen.Add(title);
            if (known || first) continue;
            // An old record that's only new to the page isn't news.
            var years = new[] { now.Year.ToString(), now.Month <= 2 ? (now.Year - 1).ToString() : "" }.Where(y => y.Length > 0).ToList();
            if (!years.Any(y => item.KeptSubtitle.Contains(y))) continue;
            fresh.Add(new FoundRelease
            {
                Id = item.Id!, Title = item.Title, Artist = artist.Name, ArtistId = artist.Id, ImageUrl = item.ImageUrl, FoundUtc = now,
                Kind = item.KeptSubtitle.Contains("Single") ? "Single" : item.KeptSubtitle.Contains("EP") ? "EP" : "Album",
            });
        }
        artist.CheckedUtc = now;
        return fresh;
    }

    private void Save()
    {
        lock (_gate)
        {
            // (The lists go on changing while it's written.)
            var copy = System.Text.Json.JsonSerializer.SerializeToNode(_data);
            Storage.SaveInBackground(StoreFile, copy);
        }
    }
}
