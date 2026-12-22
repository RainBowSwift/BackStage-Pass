using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace StageTourTourFilter
{
    public class Settings
    {
        public bool Repeat = false;
        public bool ShowButton = true;
        public bool AllowLead = true;          // a song with a lead guitar part may go in the Tour pool
        public bool AllowBass = true;          // a song with a bass / rhythm part may go in the Tour pool
        public bool ShowEverywhere = false;      // false = the panel only exists in the Tour menu
        public int MinPool = 6;
        public float BandMin = 0f, BandMax = 25f;
        public float UiScale = 1.4f;
        public HashSet<string> Setlists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // Clone Hero setlists whose songs join the pool
        public List<string> SetlistFolders = new List<string>();

        public HashSet<string> Artists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Genres = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Years = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> Decades = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> Sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<string> Combos = new List<string>();   // "1980s|Rock" or "2014|*"

        public bool BandActive { get { return BandMin > 0.01f || BandMax < 24.99f; } }

        public bool AnyActive
        {
            get
            {
                return Artists.Count > 0 || Genres.Count > 0 || Years.Count > 0 || Decades.Count > 0 || Sources.Count > 0
                    || Combos.Count > 0 || Setlists.Count > 0 || BandActive || AllowLead || AllowBass;
            }
        }

        public void ClearFilters()
        {
            Artists.Clear(); Genres.Clear(); Years.Clear(); Decades.Clear(); Sources.Clear(); Combos.Clear();
            Setlists.Clear(); BandMin = 0f; BandMax = 25f;
        }

        public void Load(string path)
        {
            if (!File.Exists(path)) return;
            LoadLines(File.ReadAllLines(path));
        }

        public void LoadLines(IEnumerable<string> lines)
        {
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "repeat": Repeat = v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1"; break;
                    case "showbutton": ShowButton = !(v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0"); break;
                    case "allowlead": AllowLead = !(v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0"); break;
                    case "allowbass": AllowBass = !(v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0"); break;
                    case "showeverywhere": ShowEverywhere = v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1"; break;
                    case "source": if (v.Length > 0) Sources.Add(v); break;
                    case "minpool": { int n; if (int.TryParse(v, out n)) MinPool = Math.Max(3, Math.Min(30, n)); break; }
                    case "bandmin": BandMin = F(v, BandMin); break;
                    case "bandmax": BandMax = F(v, BandMax); break;
                    case "uiscale": UiScale = Math.Max(0.8f, Math.Min(2.5f, F(v, UiScale))); break;
                    case "setlist": if (v.Length > 0) Setlists.Add(v); break;
                    case "setlistfolder": if (v.Length > 0) SetlistFolders.Add(v); break;
                    case "artist":
                        if (v.Length == 0) break;
                        if (v.EndsWith("|official", StringComparison.Ordinal) || v.EndsWith("|custom", StringComparison.Ordinal)) Artists.Add(v);
                        else { Artists.Add(v + "|official"); Artists.Add(v + "|custom"); }      // an older pick covers both kinds
                        break;
                    case "genre": if (v.Length > 0) Genres.Add(v); break;
                    case "year": if (v.Length > 0) Years.Add(v); break;
                    case "decade": if (v.Length > 0) Decades.Add(v); break;
                    case "combo": if (v.Length > 0 && !Combos.Contains(v)) Combos.Add(v); break;
                }
            }
            if (BandMin > BandMax) { BandMin = 0f; BandMax = 25f; }
        }

        // ---- loadouts: everything you PICKED (not the panel look): tabs, combos, setlists, parts, difficulty, repeat, fallback size ----
        public List<string> FilterLines()
        {
            var l = new List<string>();
            l.Add("Repeat=" + (Repeat ? "true" : "false"));
            l.Add("AllowLead=" + (AllowLead ? "true" : "false"));
            l.Add("AllowBass=" + (AllowBass ? "true" : "false"));
            l.Add("MinPool=" + MinPool);
            l.Add("BandMin=" + BandMin.ToString(CultureInfo.InvariantCulture));
            l.Add("BandMax=" + BandMax.ToString(CultureInfo.InvariantCulture));
            foreach (var sl in Setlists) l.Add("Setlist=" + sl);
            foreach (var a in Artists) l.Add("Artist=" + a);
            foreach (var g in Genres) l.Add("Genre=" + g);
            foreach (var y in Years) l.Add("Year=" + y);
            foreach (var d in Decades) l.Add("Decade=" + d);
            foreach (var so in Sources) l.Add("Source=" + so);
            foreach (var c in Combos) l.Add("Combo=" + c);
            return l;
        }

        // Builds a standalone Settings from a loadout's saved lines.
        public static Settings FromFilterLines(IEnumerable<string> lines)
        {
            var t = new Settings();
            t.LoadLines(lines);
            return t;
        }

        // Replaces this Settings' picks with another's (the panel look and folders are left alone).
        public void CopyFiltersFrom(Settings t)
        {
            Repeat = t.Repeat; AllowLead = t.AllowLead; AllowBass = t.AllowBass; MinPool = t.MinPool;
            BandMin = t.BandMin; BandMax = t.BandMax;
            Setlists.Clear(); foreach (var x in t.Setlists) Setlists.Add(x);
            Artists.Clear(); foreach (var x in t.Artists) Artists.Add(x);
            Genres.Clear(); foreach (var x in t.Genres) Genres.Add(x);
            Years.Clear(); foreach (var x in t.Years) Years.Add(x);
            Decades.Clear(); foreach (var x in t.Decades) Decades.Add(x);
            Sources.Clear(); foreach (var x in t.Sources) Sources.Add(x);
            Combos.Clear(); foreach (var x in t.Combos) Combos.Add(x);
        }

        private static float F(string v, float d)
        {
            float f;
            return float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : d;
        }

        public void Save(string path)
        {
            var l = new List<string>();
            l.Add("; BackStage Pass settings. Edit in-game with F9, or here while the game is closed.");
            l.Add("Repeat=" + (Repeat ? "true" : "false"));
            l.Add("ShowButton=" + (ShowButton ? "true" : "false"));
            l.Add("AllowLead=" + (AllowLead ? "true" : "false"));
            l.Add("AllowBass=" + (AllowBass ? "true" : "false"));
            l.Add("; ShowEverywhere=true makes the panel available on every screen instead of only in the Tour menu");
            l.Add("ShowEverywhere=" + (ShowEverywhere ? "true" : "false"));
            l.Add("MinPool=" + MinPool);
            l.Add("BandMin=" + BandMin.ToString(CultureInfo.InvariantCulture));
            l.Add("BandMax=" + BandMax.ToString(CultureInfo.InvariantCulture));
            l.Add("UiScale=" + UiScale.ToString(CultureInfo.InvariantCulture));
            foreach (var sl in Setlists) l.Add("Setlist=" + sl);
            l.Add("; extra folders that hold .setlist files (one SetlistFolder= line each)");
            foreach (var f in SetlistFolders) l.Add("SetlistFolder=" + f);
            foreach (var a in Artists) l.Add("Artist=" + a);
            foreach (var g in Genres) l.Add("Genre=" + g);
            foreach (var y in Years) l.Add("Year=" + y);
            foreach (var d in Decades) l.Add("Decade=" + d);
            foreach (var so in Sources) l.Add("Source=" + so);
            foreach (var c in Combos) l.Add("Combo=" + c);
            File.WriteAllLines(path, l.ToArray());
        }
    }
    // A saved set of picks. Stored in UserData\StageTourTourFilter.loadouts.txt as  [Name]  followed by the same Key=Value lines as the ini.
    public class Loadout
    {
        public string Name = "";
        public List<string> Lines = new List<string>();
    }

    public static class LoadoutStore
    {
        public static string CleanName(string n)
        {
            if (n == null) return "";
            n = n.Replace("[", "").Replace("]", "").Replace("\r", " ").Replace("\n", " ").Trim();
            return n.Length > 60 ? n.Substring(0, 60).Trim() : n;
        }

        public static List<Loadout> Load(string path)
        {
            var list = new List<Loadout>();
            if (!File.Exists(path)) return list;
            Loadout cur = null;
            foreach (var raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    cur = new Loadout { Name = CleanName(line.Substring(1, line.Length - 2)) };
                    if (cur.Name.Length > 0) list.Add(cur); else cur = null;
                    continue;
                }
                if (cur != null) cur.Lines.Add(line);
            }
            return list;
        }

        public static void Save(string path, List<Loadout> list)
        {
            var l = new List<string>();
            l.Add("; BackStage Pass loadouts. Made in-game on the Loadouts tab; safe to delete a block here while the game is closed.");
            foreach (var lo in list)
            {
                l.Add("");
                l.Add("[" + lo.Name + "]");
                l.AddRange(lo.Lines);
            }
            File.WriteAllLines(path, l.ToArray());
        }
    }
}
