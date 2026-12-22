using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace StageTourTourFilter
{
    public class SongLite
    {
        public string Id = "", Title = "", Source = "";
        public string[] Artists = new string[0];
        public string[] Genres = new string[0];
        public int Year;
        public float Band;
        public bool Visible;
        public bool PartsKnown;
        public bool Official { get { return !Id.StartsWith("custom_", StringComparison.Ordinal); } }
        public bool Lead, Rhythm, Drums, Keys, Vocals;   // which parts the song has (from the game's own data)
        public string Decade { get { return Year >= 1900 ? (Year / 10 * 10) + "s" : ""; } }
    }

    public class SetlistInfo
    {
        public string Name = "", Path = "";
        public List<string> Hashes = new List<string>();
        public HashSet<string> Ids = new HashSet<string>(StringComparer.Ordinal);
        public int Found;
    }

    public class Library
    {
        public readonly List<SongLite> Songs = new List<SongLite>();
        public Settings Cfg;                 // the mod's settings (for the parts rule)
        public bool PartsReliable;           // false when the parts could not be read: the parts rule is then ignored

        public bool PartsOk(SongLite s) { return PartsOk(s, Cfg); }

        public bool PartsOk(SongLite s, Settings cfg)
        {
            if (!PartsReliable || cfg == null) return true;
            if (!cfg.AllowLead && !cfg.AllowBass) return true;       // both off: the rule is off
            return (cfg.AllowLead && s.Lead) || (cfg.AllowBass && s.Rhythm);      // ANY allowed part is enough
        }
        public bool IndexDone;

        public List<KeyValuePair<string, int>> ArtistCounts = new List<KeyValuePair<string, int>>();
        public List<KeyValuePair<string, int>> GenreCounts = new List<KeyValuePair<string, int>>();
        public List<KeyValuePair<string, int>> YearCounts = new List<KeyValuePair<string, int>>();
        public List<KeyValuePair<string, int>> DecadeCounts = new List<KeyValuePair<string, int>>();
        public List<KeyValuePair<string, int>> SourceCounts = new List<KeyValuePair<string, int>>();

        public readonly List<SetlistInfo> Setlists = new List<SetlistInfo>();

        // md5 of notes.chart / notes.mid  ->  our song id
        private Dictionary<string, string> _hashToId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _hashesDone, _hashesRunning;
        private int _hashed;
        public bool HashesDone { get { return _hashesDone; } }
        public bool HashesRunning { get { return _hashesRunning; } }
        public int HashedFiles { get { return _hashed; } }

        // ---------- counts ----------
        private static List<KeyValuePair<string, int>> Sorted(Dictionary<string, int> d, bool numeric)
        {
            var l = d.ToList();
            if (numeric) l.Sort((a, b) => string.CompareOrdinal(b.Key, a.Key));      // newest first
            else l.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
            return l;
        }

        public void BuildCounts()
        {
            var ar = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var ge = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var ye = new Dictionary<string, int>(StringComparer.Ordinal);
            var de = new Dictionary<string, int>(StringComparer.Ordinal);
            var so = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in Songs)
            {
                if (!PartsOk(s)) continue;      // counts show the songs the Tour can actually use
                foreach (var a in s.Artists.Distinct(StringComparer.OrdinalIgnoreCase)) { string ak = a + (s.Official ? "|official" : "|custom"); int n; ar.TryGetValue(ak, out n); ar[ak] = n + 1; }
                foreach (var g in s.Genres.Distinct(StringComparer.OrdinalIgnoreCase)) { int n; ge.TryGetValue(g, out n); ge[g] = n + 1; }
                if (s.Source.Length > 0) { int n; so.TryGetValue(s.Source, out n); so[s.Source] = n + 1; }
                if (s.Year >= 1900) { string y = s.Year.ToString(); int n; ye.TryGetValue(y, out n); ye[y] = n + 1;
                    string dc = s.Decade; int m; de.TryGetValue(dc, out m); de[dc] = m + 1; }
            }
            ArtistCounts = Sorted(ar, false);
            GenreCounts = Sorted(ge, false);
            YearCounts = Sorted(ye, true);
            DecadeCounts = Sorted(de, true);
            SourceCounts = Sorted(so, false);
        }

        // ---------- filter ----------
        private static bool Any(string[] arr, HashSet<string> set)
        {
            foreach (var a in arr) if (set.Contains(a)) return true;
            return false;
        }

        public bool Passes(SongLite s, Settings S, HashSet<string> setlistIds)
        {
            if (S.BandActive && (s.Band < S.BandMin || s.Band > S.BandMax)) return false;
            if (!PartsOk(s, S)) return false;

            bool hasCat = S.Artists.Count > 0 || S.Genres.Count > 0 || S.Years.Count > 0 || S.Decades.Count > 0 || S.Sources.Count > 0 || S.Setlists.Count > 0;
            bool hasCombo = S.Combos.Count > 0;
            if (!hasCat && !hasCombo) return true;

            if (hasCat)
            {
                // Tab picks are OR'd: a song passes if it matches ANY pick on ANY tab (1980s decade + Rock genre = 1980s songs AND rock songs).
                // For "rock songs from the 1980s" use a combo.
                if (S.Artists.Count > 0 && ArtistPicked(s, S.Artists)) return true;
                if (S.Genres.Count > 0 && Any(s.Genres, S.Genres)) return true;
                if (S.Years.Count > 0 && s.Year > 0 && S.Years.Contains(s.Year.ToString())) return true;
                if (S.Decades.Count > 0 && s.Year > 0 && S.Decades.Contains(s.Decade)) return true;
                if (S.Sources.Count > 0 && S.Sources.Contains(s.Source)) return true;
                if (setlistIds != null && setlistIds.Contains(s.Id)) return true;      // songs of the chosen Clone Hero setlists
            }
            if (hasCombo)
            {
                foreach (var c in S.Combos)
                    if (ComboMatches(s, c)) return true;
            }
            return false;
        }

        // ---------- artists come in two kinds: the game's own songs ("|official") and your custom songs ("|custom") ----------
        public static string ArtistLabel(string key)
        {
            if (key.EndsWith("|official", StringComparison.Ordinal)) return key.Substring(0, key.Length - 9) + "   [Stage Tour official]";
            if (key.EndsWith("|custom", StringComparison.Ordinal)) return key.Substring(0, key.Length - 7) + "   [custom]";
            return key;
        }

        private static bool ArtistPicked(SongLite s, HashSet<string> set)
        {
            string tag = s.Official ? "|official" : "|custom";
            foreach (var a in s.Artists)
                if (set.Contains(a + tag) || set.Contains(a)) return true;
            return false;
        }

        private static bool ArtistKeyMatches(SongLite s, string key)
        {
            string name = key;
            bool? official = null;
            if (key.EndsWith("|official", StringComparison.Ordinal)) { name = key.Substring(0, key.Length - 9); official = true; }
            else if (key.EndsWith("|custom", StringComparison.Ordinal)) { name = key.Substring(0, key.Length - 7); official = false; }
            if (official.HasValue && official.Value != s.Official) return false;
            return s.Artists.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        }

        // ---------- combos: any mix of when / genre / artist / source / setlist ----------
        // Stored as "when=1980s<TAB>genre=Rock<TAB>artist=Green Day<TAB>source=...<TAB>setlist=...". Old "1980s|Rock" still reads.
        private static void ParseCombo(string combo, out string when, out string genre, out string artist, out string source, out string setlist)
        {
            when = genre = artist = source = setlist = "";
            if (combo.IndexOf('=') < 0)
            {
                int bar = combo.IndexOf('|');
                if (bar > 0) { when = combo.Substring(0, bar); genre = combo.Substring(bar + 1); if (genre == "*") genre = ""; }
                return;
            }
            foreach (var part in combo.Split('\t'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string k = part.Substring(0, eq), v = part.Substring(eq + 1);
                if (k == "when") when = v; else if (k == "genre") genre = v; else if (k == "artist") artist = v;
                else if (k == "source") source = v; else if (k == "setlist") setlist = v;
            }
        }

        public static string BuildCombo(string when, string genre, string artist, string source, string setlist)
        {
            var parts = new List<string>();
            if (when.Length > 0) parts.Add("when=" + when);
            if (genre.Length > 0) parts.Add("genre=" + genre);
            if (artist.Length > 0) parts.Add("artist=" + artist);
            if (source.Length > 0) parts.Add("source=" + source);
            if (setlist.Length > 0) parts.Add("setlist=" + setlist);
            return string.Join("\t", parts.ToArray());
        }

        public static string ComboText(string combo)
        {
            string when, genre, artist, source, setlist;
            ParseCombo(combo, out when, out genre, out artist, out source, out setlist);
            var parts = new List<string>();
            if (when.Length > 0) parts.Add(when);
            if (genre.Length > 0) parts.Add(genre);
            if (artist.Length > 0) parts.Add(ArtistLabel(artist));
            if (source.Length > 0) parts.Add(source);
            if (setlist.Length > 0) parts.Add("setlist " + setlist);
            return parts.Count == 0 ? "(empty)" : string.Join("  +  ", parts.ToArray());
        }

        public bool ComboMatches(SongLite s, string combo)
        {
            string when, genre, artist, source, setlist;
            ParseCombo(combo, out when, out genre, out artist, out source, out setlist);
            if ((when + genre + artist + source + setlist).Length == 0) return false;
            if (when.Length > 0 && !(s.Year > 0 && (when == s.Year.ToString() || when == s.Decade))) return false;
            if (genre.Length > 0 && !s.Genres.Any(g => g.Equals(genre, StringComparison.OrdinalIgnoreCase))) return false;
            if (artist.Length > 0 && !ArtistKeyMatches(s, artist)) return false;
            if (source.Length > 0 && !string.Equals(s.Source, source, StringComparison.OrdinalIgnoreCase)) return false;
            if (setlist.Length > 0)
            {
                var sl = Setlists.FirstOrDefault(x => x.Name.Equals(setlist, StringComparison.OrdinalIgnoreCase));
                if (sl == null || !sl.Ids.Contains(s.Id)) return false;
            }
            return true;
        }

        // ---------- song ids (same scheme as the custom songs mod) ----------
        public static string IdFor(string folder)
        {
            string full = System.IO.Path.GetFullPath(folder).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar).ToLowerInvariant();
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes(full));
                return "custom_" + BitConverter.ToString(h).Replace("-", "").ToLowerInvariant().Substring(0, 16);
            }
        }

        // ---------- sources (read from each custom song's own song.ini, read-only) ----------
        private static readonly Dictionary<string, string> KnownSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "gh1", "Guitar Hero" }, { "gh2", "Guitar Hero II" }, { "gh3", "Guitar Hero III: Legends of Rock" },
            { "gh80", "Guitar Hero Encore: Rocks the 80s" }, { "ghwt", "Guitar Hero: World Tour" }, { "gha", "Guitar Hero: Aerosmith" },
            { "ghm", "Guitar Hero: Metallica" }, { "ghsh", "Guitar Hero: Smash Hits" }, { "ghvh", "Guitar Hero: Van Halen" },
            { "ghwor", "Guitar Hero: Warriors of Rock" }, { "ghl", "Guitar Hero Live" },
            { "rb1", "Rock Band" }, { "rb2", "Rock Band 2" }, { "rb3", "Rock Band 3" }, { "rb4", "Rock Band 4" },
            { "tbrb", "The Beatles: Rock Band" }, { "gdrb", "Green Day: Rock Band" }, { "lrb", "Lego Rock Band" },
            { "gh80s", "Guitar Hero Encore: Rocks the 80s" }, { "ghgh", "Guitar Hero" }, { "ghtunes", "GH Tunes" },
            { "rb", "Rock Band" }, { "rbn", "Rock Band Network" }, { "rb3dlc", "Rock Band 3 DLC" }, { "rbdlc", "Rock Band DLC" },
            { "rbacdc", "Rock Band: AC/DC Live Track Pack" }, { "rbtp", "Rock Band Track Pack" },
            { "custom", "Custom" },
        };

        private Dictionary<string, string> _idToSource = new Dictionary<string, string>(StringComparer.Ordinal);
        private volatile bool _sourcesDone, _sourcesRunning;
        public bool SourcesDone { get { return _sourcesDone; } }

        public static string SourceLabel(string raw)
        {
            raw = (raw ?? "").Trim().Trim('"');
            if (raw.Length == 0) return "(no source)";
            string name;
            return KnownSources.TryGetValue(raw, out name) ? name : raw;
        }

        public void StartSourceScan(List<string> roots)
        {
            if (_sourcesRunning || _sourcesDone) return;
            _sourcesRunning = true;
            var list = roots.ToList();
            var t = new Thread(() =>
            {
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                var rawSrc = new Dictionary<string, string>(StringComparer.Ordinal);   // song id -> 'source =' value
                var rawIcon = new Dictionary<string, string>(StringComparer.Ordinal);  // song id -> 'icon =' value
                var iconCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var root in list)
                    {
                        if (!Directory.Exists(root)) continue;
                        foreach (var dir in new[] { root }.Concat(SafeDirs(root)))
                        {
                            try
                            {
                                if (!File.Exists(System.IO.Path.Combine(dir, "notes.chart")) && !File.Exists(System.IO.Path.Combine(dir, "notes.mid"))) continue;
                                string src = "", icon = "";
                                string ini = System.IO.Path.Combine(dir, "song.ini");
                                if (File.Exists(ini))
                                    foreach (var line in File.ReadLines(ini))
                                    {
                                        int eq = line.IndexOf('=');
                                        if (eq <= 0) continue;
                                        string key = line.Substring(0, eq).Trim();
                                        if (key.Equals("source", StringComparison.OrdinalIgnoreCase)) src = line.Substring(eq + 1).Trim().Trim('"');
                                        else if (key.Equals("icon", StringComparison.OrdinalIgnoreCase)) icon = line.Substring(eq + 1).Trim().Trim('"');
                                    }
                                string id = IdFor(dir);
                                rawSrc[id] = src;
                                rawIcon[id] = icon;
                                if (icon.Length > 0) { int n; iconCounts.TryGetValue(icon, out n); iconCounts[icon] = n + 1; }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
                // Clone Hero keeps a song's source in 'icon' (e.g. gh3, rb3, gdrb); 'source' is used by some packs. Known ids get a nice name.
                // Charters also put their own name in 'icon', so an unknown icon only counts as a source when many songs share it.
                const int UnknownIconMin = 25;
                foreach (var kv in rawSrc)
                {
                    string raw = kv.Value;
                    if (raw.Length == 0)
                    {
                        string ic = rawIcon[kv.Key];
                        if (ic.Length > 0 && (KnownSources.ContainsKey(ic) || (iconCounts.ContainsKey(ic) && iconCounts[ic] >= UnknownIconMin))) raw = ic;
                    }
                    map[kv.Key] = SourceLabel(raw);
                }
                try
                {
                    string dirOut = HashCachePath == null ? null : System.IO.Path.GetDirectoryName(HashCachePath);
                    if (!string.IsNullOrEmpty(dirOut))
                    {
                        var rep = new List<string> { "BackStage Pass: 'icon =' values found in your song.ini files (count, id, shown as a source?)" };
                        foreach (var kv in iconCounts.OrderByDescending(k => k.Value).Take(300))
                            rep.Add(kv.Value + "\t" + kv.Key + "\t" + (KnownSources.ContainsKey(kv.Key) ? "yes: " + KnownSources[kv.Key] : (kv.Value >= UnknownIconMin ? "yes (shared by many songs)" : "no")));
                        File.WriteAllLines(System.IO.Path.Combine(dirOut, "StageTourTourFilter.sources.txt"), rep);
                    }
                }
                catch { }
                _idToSource = map;
                _sourcesRunning = false;
                _sourcesDone = true;
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        /// <summary>Fills in each song's source; returns how many custom songs were found in their folders.</summary>
        public int ApplySources()
        {
            int matched = 0;
            foreach (var s in Songs)
            {
                if (s.Id.StartsWith("custom_", StringComparison.Ordinal))
                {
                    string src;
                    if (_idToSource.TryGetValue(s.Id, out src)) { s.Source = src; matched++; }
                    else s.Source = "(no source)";
                }
                else s.Source = "Stage Tour (official)";
            }
            return matched;
        }

        // ---------- setlists ----------
        public void FindSetlists(IEnumerable<string> roots)
        {
            Setlists.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                try
                {
                    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                    foreach (var f in Directory.EnumerateFiles(root, "*.setlist", SearchOption.AllDirectories))
                    {
                        string name = System.IO.Path.GetFileNameWithoutExtension(f);
                        if (!seen.Add(name)) continue;
                        var info = ParseSetlist(f);
                        if (info != null) Setlists.Add(info);
                    }
                }
                catch { }
            }
            Setlists.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }

        public static SetlistInfo ParseSetlist(string path)
        {
            try
            {
                using (var br = new BinaryReader(File.OpenRead(path)))
                {
                    br.ReadUInt32();                       // magic
                    uint count = br.ReadUInt32();
                    var info = new SetlistInfo { Name = System.IO.Path.GetFileNameWithoutExtension(path), Path = path };
                    for (uint i = 0; i < count && br.BaseStream.Position < br.BaseStream.Length; i++)
                    {
                        int len = br.ReadByte();
                        var bytes = br.ReadBytes(len);
                        br.ReadUInt16();                   // always 100
                        info.Hashes.Add(Encoding.ASCII.GetString(bytes).ToLowerInvariant());
                    }
                    return info;
                }
            }
            catch { return null; }
        }

        // ---------- chart hashing (background, read-only) ----------
        public void StartHashing(List<string> songFolders)
        {
            if (_hashesRunning || _hashesDone) return;
            _hashesRunning = true;
            var roots = songFolders.ToList();
            string cachePath = HashCachePath;
            var t = new Thread(() =>
            {
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                // hashes remembered from earlier starts: path -> [size, last write, md5]; only new or changed charts are read again
                var old = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                var fresh = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (cachePath.Length > 0 && File.Exists(cachePath))
                        foreach (var line in File.ReadAllLines(cachePath))
                        {
                            var p = line.Split('\t');
                            if (p.Length == 4) old[p[0]] = new[] { p[1], p[2], p[3] };
                        }
                }
                catch { }
                int computed = 0;
                try
                {
                    foreach (var root in roots)
                    {
                        if (!Directory.Exists(root)) continue;
                        IEnumerable<string> dirs = new[] { root }.Concat(SafeDirs(root));
                        foreach (var dir in dirs)
                        {
                            foreach (var name in new[] { "notes.chart", "notes.mid" })
                            {
                                string f = System.IO.Path.Combine(dir, name);
                                try
                                {
                                    var fi = new FileInfo(f);
                                    if (!fi.Exists) continue;
                                    string size = fi.Length.ToString(), ticks = fi.LastWriteTimeUtc.Ticks.ToString();
                                    string[] c;
                                    string h;
                                    if (old.TryGetValue(f, out c) && c[0] == size && c[1] == ticks) h = c[2];
                                    else
                                    {
                                        using (var md5 = MD5.Create())
                                        using (var fs = File.OpenRead(f))
                                            h = BitConverter.ToString(md5.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                                        computed++;
                                        if (computed % 2000 == 0) SaveHashCache(cachePath, fresh);
                                    }
                                    fresh[f] = new[] { size, ticks, h };
                                    map[h] = IdFor(dir);
                                    Interlocked.Increment(ref _hashed);
                                }
                                catch { }
                            }
                        }
                    }
                }
                catch { }
                if (computed > 0 || fresh.Count != old.Count) SaveHashCache(cachePath, fresh);
                _hashToId = map;
                _hashesRunning = false;
                _hashesDone = true;
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        public static string HashCachePath = "";

        private static void SaveHashCache(string path, Dictionary<string, string[]> data)
        {
            if (path == null || path.Length == 0) return;
            try
            {
                var lines = new List<string>();
                foreach (var kv in data.ToList()) lines.Add(kv.Key + "\t" + kv.Value[0] + "\t" + kv.Value[1] + "\t" + kv.Value[2]);
                string tmp = path + ".tmp";
                File.WriteAllLines(tmp, lines.ToArray());
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
        }

        // ---------- which parts each custom song has: read from the custom songs mod's own scan cache (read-only) ----------
        // bit 1 = lead guitar, bit 2 = bass or rhythm, bit 4 = drums
        public Dictionary<string, byte> PartFlags = new Dictionary<string, byte>(StringComparer.Ordinal);

        public static Dictionary<string, byte> ReadSongCacheParts(string path)
        {
            var map = new Dictionary<string, byte>(StringComparer.Ordinal);
            if (!File.Exists(path)) return map;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var r = new BinaryReader(fs))
                {
                    if (r.ReadInt32() != 0x43535453 || r.ReadInt32() != 2) return map;      // "STSC", version 2
                    int count = r.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        string folder = r.ReadString();
                        r.ReadInt64(); r.ReadInt64(); r.ReadInt64(); r.ReadInt64();
                        if (r.ReadBoolean()) r.ReadString();
                        r.ReadString();
                        bool lead = r.ReadBoolean();
                        sbyte second = r.ReadSByte();
                        r.ReadInt64(); r.ReadSingle(); r.ReadInt32();
                        int hl = r.ReadInt32(); fs.Seek(hl, SeekOrigin.Current);
                        SkipRadars(r, fs); SkipRadars(r, fs);
                        bool drums = r.ReadBoolean(); r.ReadBoolean();
                        SkipRadars(r, fs);
                        map[IdFor(folder)] = (byte)((lead ? 1 : 0) | (second >= 0 ? 2 : 0) | (drums ? 4 : 0));
                    }
                }
            }
            catch { map.Clear(); }
            return map;
        }

        private static void SkipRadars(BinaryReader r, FileStream fs)
        {
            for (int i = 0; i < 4; i++)
            {
                int len = r.ReadInt32();
                if (len > 0) fs.Seek(len, SeekOrigin.Current);
            }
        }

        private static IEnumerable<string> SafeDirs(string root)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string d = stack.Pop();
                string[] subs;
                try { subs = Directory.GetDirectories(d); } catch { continue; }
                foreach (var s in subs) { stack.Push(s); yield return s; }
            }
        }

        public void ResolveSetlists()
        {
            var have = new HashSet<string>(Songs.Select(s => s.Id), StringComparer.Ordinal);
            foreach (var sl in Setlists)
            {
                sl.Ids.Clear();
                foreach (var h in sl.Hashes)
                {
                    string id;
                    if (_hashToId.TryGetValue(h, out id) && have.Contains(id)) sl.Ids.Add(id);
                }
                sl.Found = sl.Ids.Count;
            }
        }
    }
}
