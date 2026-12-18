// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Yesify.Models;

namespace Yesify.Services;

/// <summary>
/// Lyrics in your language (Settings, Lyrics). Only when it's switched on are the words of a song sent to
/// Google Translate's public web address; nothing else about you or the song goes with them.
/// </summary>
public sealed class Translator
{
    public static readonly (string Code, string Name)[] Languages =
    [
        ("en", "English"), ("fr", "Français"), ("es", "Español"), ("de", "Deutsch"), ("it", "Italiano"), ("pt", "Português"), ("nl", "Nederlands"),
        ("pl", "Polski"), ("sv", "Svenska"), ("tr", "Türkçe"), ("ru", "Русский"), ("uk", "Українська"), ("ar", "العربية"), ("hi", "हिन्दी"),
        ("ja", "日本語"), ("ko", "한국어"), ("zh-CN", "简体中文"), ("zh-TW", "繁體中文"), ("vi", "Tiếng Việt"), ("id", "Bahasa Indonesia"),
    ];

    private const int MostCharacters = 1800; // per request
    private readonly HttpClient _http = Net.Client(12);

    /// <summary>Fills in each line's <see cref="LyricLine.Translation"/>. Lines already in that language stay alone.</summary>
    public async Task TranslateAsync(IReadOnlyList<LyricLine> lines, string to, CancellationToken ct)
    {
        var todo = lines.Where(l => !l.IsBreak && l.Text.Any(char.IsLetter)).ToList();
        // A chorus is asked for once.
        var texts = todo.Select(l => l.Text.Trim()).Distinct().ToList();
        var found = new Dictionary<string, string>();
        var batch = new List<string>();
        var size = 0;
        foreach (var text in texts)
        {
            if (size + text.Length > MostCharacters && batch.Count > 0)
            {
                await AskAsync(batch, to, found, ct);
                batch.Clear();
                size = 0;
            }
            batch.Add(text);
            size += text.Length + 1;
        }
        if (batch.Count > 0) await AskAsync(batch, to, found, ct);
        ct.ThrowIfCancellationRequested();
        foreach (var line in todo)
            line.Translation = found.TryGetValue(line.Text.Trim(), out var said) && !Same(said, line.Text) ? said : null;
    }

    private static bool Same(string a, string b)
    {
        static string Letters(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return Letters(a) == Letters(b);
    }

    private async Task AskAsync(List<string> lines, string to, Dictionary<string, string> found, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl={Uri.EscapeDataString(to)}&dt=t")
        {
            Content = new FormUrlEncodedContent([new("q", string.Join('\n', lines))]),
        };
        using var answer = await _http.SendAsync(request, ct);
        answer.EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await answer.Content.ReadAsStringAsync(ct));
        if (((string?)json?[2])?.Split('-')[0] == to.Split('-')[0]) return; // it's in that language already
        var text = new StringBuilder();
        foreach (var piece in json?[0]?.AsArray() ?? []) text.Append((string?)piece?[0]);
        var said = text.ToString().Split('\n');
        if (said.Length == lines.Count)
        {
            for (var i = 0; i < lines.Count; i++) found[lines[i]] = said[i].Trim();
            return;
        }
        // Lines ran together: ask for smaller pieces, so every line keeps its own.
        if (lines.Count == 1)
        {
            found[lines[0]] = text.ToString().Replace('\n', ' ').Trim();
            return;
        }
        var half = lines.Count / 2;
        await AskAsync(lines[..half], to, found, ct);
        await AskAsync(lines[half..], to, found, ct);
    }
}
