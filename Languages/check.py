# SPDX-FileCopyrightText: 2026 YesD3v
# SPDX-License-Identifier: GPL-3.0-only
"""Compares the language files with what the code says: python Languages/check.py

Lists the texts a language doesn't have yet, the ones nothing says any more, and translations whose {0} {1} don't fit.
"""
import collections, glob, html, json, os, re, sys


def cs_literals(src):
    """Yields (start, end, kind, text) of every string literal. kind: '' '@' '$' '$@' 'raw'. text is the source between the quotes."""
    i, n = 0, len(src)
    while i < n:
        c = src[i]
        if c == '/' and i+1 < n and src[i+1] == '/':
            j = src.find('\n', i); i = n if j < 0 else j; continue
        if c == '/' and i+1 < n and src[i+1] == '*':
            j = src.find('*/', i+2); i = n if j < 0 else j+2; continue
        if c == "'":
            # a char literal
            j = i+1
            if j < n and src[j] == '\\': j += 2
            else: j += 1
            while j < n and src[j] != "'": j += 1
            i = j+1; continue
        m = re.match(r'(\$+)?"""+', src[i:i+12])
        if m and '"""' in m.group(0):
            q = m.group(0).lstrip('$'); j = src.find(q, i+len(m.group(0)))
            yield (i, j+len(q), 'raw'+m.group(0)[:len(m.group(0))-len(q)], src[i+len(m.group(0)):j]); i = j+len(q); continue
        m = re.match(r'(\$@|@\$|\$|@)?"', src[i:i+3])
        if m:
            kind = ''.join(sorted(m.group(1) or '')); j = i+len(m.group(0)); start = j; depth = 0
            interp = '$' in kind; verb = '@' in kind
            while j < n:
                ch = src[j]
                if depth == 0:
                    if ch == '\\' and not verb: j += 2; continue
                    if ch == '"':
                        if verb and j+1 < n and src[j+1] == '"': j += 2; continue
                        break
                    if interp and ch == '{':
                        if j+1 < n and src[j+1] == '{': j += 2; continue
                        depth = 1
                else:
                    if ch == '{': depth += 1
                    elif ch == '}': depth -= 1
                    elif ch == '"':
                        # a string inside the hole: find its end
                        inner = list(_one(src, j))
                        if inner: j = inner[0]; continue
                    elif ch == "'":
                        k = j+1
                        if src[k] == '\\': k += 2
                        else: k += 1
                        if k < n and src[k] == "'": j = k+1; continue
                j += 1
            yield (i, j+1, kind, src[start:j]); i = j+1; continue
        i += 1

def _one(src, j):
    k = j+1
    while k < len(src):
        if src[k] == '\\': k += 2; continue
        if src[k] == '"': yield k+1; return
        k += 1


def unescape(s):
    return re.sub(r'\\(u[0-9A-Fa-f]{4}|.)', lambda m: chr(int(m.group(1)[1:], 16)) if m.group(1)[0] == 'u' and len(m.group(1)) == 5 else {'n': '\n', 't': '\t', 'r': '\r', '0': '\0'}.get(m.group(1), m.group(1)), s)

def as_format(s):
    """The text between the quotes of $"..." as FormattableString.Format has it."""
    out, i, k = [], 0, 0
    while i < len(s):
        c = s[i]
        if c == '{' and s[i+1:i+2] == '{': out.append('{{'); i += 2; continue
        if c == '}' and s[i+1:i+2] == '}': out.append('}}'); i += 2; continue
        if c != '{': out.append(c); i += 1; continue
        j, depth, spec = i+1, 0, None
        while True:
            ch = s[j]
            if ch == '"':
                j += 1
                while s[j] != '"': j += 2 if s[j] == '\\' else 1
            elif ch == "'":
                j += 1
                while s[j] != "'": j += 2 if s[j] == '\\' else 1
            elif ch in '([{': depth += 1
            elif ch in ')]': depth -= 1
            elif ch == '}' and depth > 0: depth -= 1
            elif ch == '}': break
            elif ch == ':' and depth == 0:
                e = s.index('}', j); spec = s[j:e]; j = e; break
            j += 1
        out.append('{%d%s}' % (k, spec or '')); k += 1; i = j+1
    return ''.join(out)

def holes(s):
    """The expressions in the holes of $"..."."""
    out, i = [], 0
    while i < len(s):
        if s[i] == '{' and s[i+1:i+2] == '{': i += 2; continue
        if s[i] != '{': i += 1; continue
        j, depth = i+1, 0
        while j < len(s):
            ch = s[j]
            if ch == '"':
                j += 1
                while s[j] != '"': j += 2 if s[j] == '\\' else 1
            elif ch in '([{': depth += 1
            elif ch in ')]': depth -= 1
            elif ch == '}':
                if depth == 0: break
                depth -= 1
            j += 1
        out.append(s[i+1:j]); i = j+1
    return out

def collect(root):
    keys = collections.OrderedDict()
    def add(key, where):
        if not re.search(r'[A-Za-z]', re.sub(r'\{[^}]*\}', '', key)) and key not in ('{0}: {1}', '{0:dddd, MMMM d}', '{0} · {1:MMM d}'): return
        keys.setdefault(key, where)
    files = [f for f in glob.glob(root+'/**/*.cs', recursive=True) if not re.search(r'[\\/](obj|bin|publish[^\\/]*)[\\/]', f)]
    for f in sorted(files):
        src = open(f, encoding='utf-8-sig').read(); rel = os.path.relpath(f, root).replace('\\', '/')
        if rel == 'L.cs':
            add('{0} and {1}', rel); continue
        def scan(text, offset=0):
            for a, b, kind, body in cs_literals(text):
                before = text[max(0, a-9):a]
                if re.search(r'L\.T\($', before):
                    place = re.match(r',\s*"(\w+)"\)', text[b:b+20])
                    add(unescape(body), rel)
                elif re.search(r'L\.(F|Keep)\($', before): add(unescape(as_format(body)), rel)
                if '$' in kind and '"' in body:
                    for h in holes(body): scan(h)
        scan(src)
        # (L.T with a choice inside: L.T(x ?? "Your own"))
        for m in re.finditer(r'L\.T\([\w.]+ \?\? "([^"]+)"\)', src): add(m.group(1), rel)
        def table(start, end, pattern, groups):
            a = src.index(start); b = src.index(end, a)
            for m in re.finditer(pattern, src[a:b]):
                for g in groups: add(unescape(m.group(g)), rel)
        if rel == 'SettingsPanel.xaml.cs': table('Titles = new()', '};', r'= \("((?:[^"\\]|\\.)*)", "((?:[^"\\]|\\.)*)"\)', (1, 2))
        if rel == 'ViewModels/MainViewModel.Settings.cs': table('SettingHit[] AllSettings', '];', r'new\("\w+", "([^"]+)", "([^"]+)", "([^"]+)"\)', (1, 2, 3))
        if rel == 'ViewModels/MainViewModel.cs': table('private const string ImportHelp', ';', r'"([^"]+)"', (1,))
        if rel == 'ViewModels/MainViewModel.Taste.cs': table('RowNames =', '];', r'\("([^"]+)", "([^"]+)"\)', (1, 2)); table('(ReleaseRowName', ')', r'"([^"]+)"', (1,))
        if rel == 'ViewModels/MainViewModel.Releases.cs': table('ReleaseRowName = "', ';', r'"([^"]+)"', (1,)); add('As it comes out', rel)
        if rel == 'ViewModels/MainViewModel.Look.cs': table('ReadyThemes', '];', r'Name = "([^"]+)"', (1,))
        if rel == 'ViewModels/MainViewModel.Explore.cs':
            for m in re.finditer(r'Row\("([^"]*)", (?:"([^"]*)")?', src):
                for g in (1, 2):
                    if m.group(g): add(m.group(g), rel)
        if rel == 'ViewModels/MainViewModel.Home.cs': add('Popular', rel)
        if rel == 'Services/Recommender.cs':
            for m in re.finditer(r'(?<!Kept)(?:Title|Subtitle) = "([^"]+)"', src):
                if m.group(1) not in ('Discover Mix',): add(m.group(1), rel)
        if rel == 'Services/YouTubeMusicService.cs': add('Community playlists', rel); add('Made by listeners', rel)
        if rel == 'Services/Equalizer.cs': table('Presets', '];', r'\("([^"]+)",', (1,))
        if rel == 'Services/Charts.cs': table('Lists', '];', r'new\("\w+", "([^"]+)"', (1,))
        if rel == 'Services/Styles.cs': table('public static readonly string[]', '];', r'"([^"]+)"', (1,))
        if rel == 'Services/Shortcuts.cs': table('All', '];', r'new\("\w+", "([^"]+)"', (1,))
        if rel == 'Services/Updater.cs':
            for m in re.finditer(r'new\("([A-Z][^"]+)", [^"]*, "([^"$]+)", (?:true|false)\)', src): add(m.group(1), rel); add(m.group(2), rel)
            for m in re.finditer(r'progress\.Report\(new\("([^"]+)"', src): add(m.group(1), rel)
        if rel == 'Services/NotInterestedService.cs': add('Something on Home', rel); add('Mix', rel)
        if rel == 'ConfirmButton.cs': add('Sure?', rel)
    for k in ['Album', 'Single', 'EP', 'Playlist', 'Artist', 'Song', 'Video', 'Episode', 'Podcast', 'offline', 'saved on this PC']: add(k, 'youtube')
    for w in ['monthly listeners', 'monthly audience', 'subscribers', 'views', 'plays', 'songs', 'tracks', 'videos', 'likes']: add('{0} ' + w, 'youtube')
    add('Playlists by {0}', 'youtube sections')
    for k in ['Top songs', 'Songs', 'Albums', 'Singles & EPs', 'Singles', 'Videos', 'Featured on', 'Fans might also like', 'Live performances', 'Playlists', 'Latest episodes', 'Podcasts', 'Community playlists', 'Featured playlists', 'New releases', 'Trending', 'Charts']: add(k, 'youtube sections')
    for k in ['African', 'Arabic', 'Blues', 'Bollywood & Indian', 'Brazilian', 'Chill', 'Christian & gospel', 'Christmas', 'Classical', 'Commute', 'Country & Americana', 'Dance & electronic', 'Decades', 'Energize', 'Family', 'Feel good', 'Focus', 'Folk & acoustic', 'Francophone', 'Gaming', 'Halloween', 'Hip-hop', 'Indie & alternative', 'J-Pop', 'Jazz', 'K-Pop', 'Latin', 'Mandopop & cantopop', 'Metal', 'Party', 'Pop', 'R&B & soul', 'Reggae & caribbean', 'Rock', 'Romance', 'Sad', 'Sleep', 'Songwriters & producers', 'Soundtracks & musicals', 'Workout']: add(k, 'moods')
    for k in ['Ctrl', 'Shift', 'Alt', 'Win', 'Space', 'Left', 'Right', 'Up', 'Down', 'Enter', 'Backspace', 'Delete', 'Insert', 'Home', 'End', 'Page Up', 'Page Down', 'Caps Lock', 'Play key', 'Next key', 'Previous key']: add('key|' + k, 'keys')
    for f in sorted(glob.glob(root+'/*.xaml')):
        src = re.sub(r'<!--.*?-->', '', open(f, encoding='utf-8-sig').read(), flags=re.S); rel = os.path.basename(f)
        for m in re.finditer(r'"([^"]*)"', src):
            v = html.unescape(m.group(1))
            for t in re.finditer(r"\{local:T '((?:[^'\\]|\\.)*)'\}", v): add(re.sub(r'\\(.)', r'\1', t.group(1)), rel)
        for m in re.finditer(r' Options="([^"{]*)"', src):
            for o in html.unescape(m.group(1)).split('|'):
                if '=' in o: add('choice|' + o.split('=', 1)[1], rel)
        for m in re.finditer(r' Sure="([^"{]*)"', src): add(html.unescape(m.group(1)), rel)
    return keys

def canon(k): return re.sub(r'\{(\d+)[^{}]*\}', r'{\1}', k)


if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    here = os.path.dirname(os.path.abspath(__file__))
    keys = collect(os.path.dirname(here))
    parts = lambda s: sorted(re.findall(r'\{(\d+)', s))
    wrong = 0
    for file in sorted(glob.glob(here + '/*.json')):
        said = json.load(open(file, encoding='utf-8'))
        plain = lambda k: k.split('|', 1)[1] if re.match(r'(choice|key)\|', k) else k
        missing = [k for k in keys if k not in said and plain(k) not in said]
        unused = [k for k in said if k not in keys and not any(plain(x) == k for x in keys)]
        misfit = [k for k, t in said.items() if parts(k) != parts(t)]
        print(f'{os.path.basename(file)}: {len(said)} texts, {len(missing)} missing, {len(unused)} unused, {len(misfit)} with other parts')
        for what, which in (('missing', missing), ('unused', unused), ('parts', misfit)):
            for k in which: print(f'   {what}: {k}')
        wrong += len(missing) + len(misfit)
    sys.exit(1 if wrong else 0)
