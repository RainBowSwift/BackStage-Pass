// BackStage Pass - lets you restrict which songs Tour mode offers (artist / genre / year / decade / combos /
// difficulty / Clone Hero setlists), turn song repeats on or off, and falls back gracefully when the pool gets small.
//
// How it works (no hooks): when a Tour is active the mod puts every song that does NOT match your filter into the Tour's
// own "removed songs" list, which the game already respects when it picks the 3 choices.
//   F9 = open / close the panel (mouse + keyboard).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(StageTourTourFilter.FilterMod), "BackStage Pass", "0.1.0", "local")]

namespace StageTourTourFilter
{
    public class FilterMod : MelonMod
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private readonly Settings S = new Settings();
        private readonly Library Lib = new Library();
        private string _settingsPath;
        private string _userData;

        // ---------- timing / state ----------
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Stopwatch _tick = Stopwatch.StartNew();
        private List<Type> _types;
        private bool _tourActive;
        private IntPtr _appliedPtr = IntPtr.Zero;
        private bool _pendingApply;
        private bool _setlistWaitToastShown;
        private int _lastRemovedCount = -1;
        private readonly HashSet<string> _excludedAll = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _ourAdded = new HashSet<string>(StringComparer.Ordinal);
        private HashSet<string> _passingIds = new HashSet<string>(StringComparer.Ordinal);

        // index building (chunked over frames)
        private bool _indexStarted;
        private List<object> _pending;
        private int _pendIdx;
        private HashSet<string> _visibleIds;
        private int _lastVisibleCount;
        private IntPtr _lastCachePtr = IntPtr.Zero;
        private double _firstSeen = -1;
        private bool _resolved;
        private bool _setlistScanDone;

        // ui
        private bool _open;
        private int _tab;
        private bool _prevCursorVisible;
        private CursorLockMode _prevLock;
        private readonly string[] _search = new string[12];
        private readonly Vector2[] _scroll = new Vector2[12];
        private bool _sortByCount;
        private string _comboLeft = "";
        private string _comboRight = "*";
        private Vector2 _scrollL, _scrollR, _scrollC;
        private int _matchCount, _total;
        private string _toast = "";
        private double _toastUntil;
        private bool _guiErrorLogged;
        private readonly Dictionary<int, List<KeyValuePair<string, int>>> _rowCache = new Dictionary<int, List<KeyValuePair<string, int>>>();
        private readonly Dictionary<int, string> _rowKey = new Dictionary<int, string>();

        // ================= lifecycle =================
        public override void OnInitializeMelon()
        {
            Lib.Cfg = S;
            _userData = Path.Combine(Environment.CurrentDirectory, "UserData");
            Directory.CreateDirectory(_userData);
            _settingsPath = Path.Combine(_userData, "StageTourTourFilter.ini");
            try { S.Load(_settingsPath); } catch (Exception e) { LoggerInstance.Warning("Could not read settings: " + e.Message); }
            _statePath = Path.Combine(_userData, "StageTourTourFilter.state.txt");
            try { if (File.Exists(_statePath)) foreach (var l in File.ReadAllLines(_statePath)) { string id = l.Trim(); if (id.Length > 0) _ourAdded.Add(id); } }
            catch (Exception e) { LoggerInstance.Warning("Could not read filter state: " + e.Message); }
            Library.HashCachePath = Path.Combine(_userData, "StageTourTourFilter.hashes.txt");
            _loadoutsPath = Path.Combine(_userData, "StageTourTourFilter.loadouts.txt");
            try { _loadouts = LoadoutStore.Load(_loadoutsPath); } catch (Exception e) { LoggerInstance.Warning("Could not read loadouts: " + e.Message); }
            LoggerInstance.Msg("BackStage Pass ready. Press F9 to open the panel." + (_loadouts.Count > 0 ? " " + _loadouts.Count + " saved loadout(s)." : ""));
        }

        public override void OnApplicationQuit()
        {
            try { if (_modTouched) ApplyModifiers(true); } catch { }
            SaveSettings();
        }

        // The songs our filter removed from the Tour pool. Remembered across game restarts so that switching loadouts
        // after you come back to a saved Tour still puts the right songs back.
        private string _statePath = "";
        private void SaveState()
        {
            try { File.WriteAllLines(_statePath, _ourAdded.ToArray()); }
            catch (Exception e) { LoggerInstance.Warning("Could not save filter state: " + e.Message); }
        }

        private void SaveSettings()
        {
            try { S.Save(_settingsPath); } catch (Exception e) { LoggerInstance.Warning("Could not save settings: " + e.Message); }
        }

        public override void OnUpdate()
        {
            try
            {
                if (_crowdLock || _octaneLock) CheatFrame();
                StepIndex();
                if (_tick.ElapsedMilliseconds < 250) return;
                _tick.Restart();
                if (_modTouched) ApplyModifiers(false);

                if ((++_tickN & 3) == 0) TrackLibrary();
                if ((_tickN & 1) == 0) UpdateMenuState();
                if (_partsRefreshPending && Lib.IndexDone && _clock.Elapsed.TotalSeconds >= _partsRefreshAt) RefreshPartsFromCache();
                if (Lib.IndexDone && Lib.SourcesDone && !_sourcesApplied) ApplySourcesNow();
                if (Lib.IndexDone && !_setlistScanDone && (S.Setlists.Count > 0 || S.Combos.Any(c => c.Contains("setlist=")))) ScanSetlists();
                if (!_resolved && Lib.HashesDone && Lib.IndexDone) { Lib.ResolveSetlists(); _resolved = true; Recount(); if (_tourActive) _pendingApply = true; }
                object tour = GetTour();
                _tourActive = tour != null;
                if (tour == null) { _appliedPtr = IntPtr.Zero; _lastRemovedCount = -1; return; }

                IntPtr ptr = PtrOf(tour);
                if (ptr != _appliedPtr || _pendingApply)
                {
                    if (TryApply(tour)) { _appliedPtr = ptr; _pendingApply = false; }
                }
                else Maintain(tour);
            }
            catch (Exception e) { LoggerInstance.Error("OnUpdate: " + e.GetType().Name + ": " + e.Message); }
        }

        // On a first run the custom songs mod writes its scan cache a little after the song list appears; read it again once.
        private bool _partsRefreshPending;
        private double _partsRefreshAt;

        private void RefreshPartsFromCache()
        {
            _partsRefreshPending = false;
            try
            {
                Lib.PartFlags = Library.ReadSongCacheParts(Path.Combine(_userData, "StageTourCustomSongs.cache"));
                int fixedN = 0;
                foreach (var s in Lib.Songs)
                {
                    byte f;
                    if (!s.Official && !s.PartsKnown && Lib.PartFlags.TryGetValue(s.Id, out f))
                    {
                        s.Lead = (f & 1) != 0; s.Rhythm = (f & 2) != 0; s.Drums = (f & 4) != 0; s.Keys = false; s.PartsKnown = true; fixedN++;
                    }
                }
                if (fixedN > 0)
                {
                    Lib.PartsReliable = true;
                    Lib.BuildCounts(); _rowCache.Clear(); _rowKey.Clear(); _labelCache.Clear();
                    Recount();
                    if (_tourActive) _pendingApply = true;
                    LoggerInstance.Msg("Parts: read the custom songs cache again; " + fixedN + " more custom songs now have their parts known.");
                }
            }
            catch (Exception e) { LoggerInstance.Warning("Could not refresh parts: " + e.Message); }
        }

        // ================= cheat table helper (F10) =================
        private static IntPtr ClassPtrOfType(Type t)
        {
            try
            {
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(t.TypeHandle);
                var st = typeof(Il2CppClassPointerStore<>).MakeGenericType(t);
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(st.TypeHandle);
                var f = st.GetField("NativeClassPtr", BindingFlags.Public | BindingFlags.Static);
                if (f != null) { var v = f.GetValue(null); if (v is IntPtr ip && ip != IntPtr.Zero) return ip; }
            }
            catch { }
            try
            {
                string ns = t.Namespace ?? "";
                if (ns.StartsWith("Il2Cpp", StringComparison.Ordinal)) ns = ns.Substring(6);
                return CheatProbe.ClassFromName(ns, t.Name);
            }
            catch { return IntPtr.Zero; }
        }

        private void RunCheatProbe()
        {
            try
            {
                var classes = new Dictionary<string, IntPtr>();
                var objects = new Dictionary<string, IntPtr>();
                var gv = FindType("GlobalVariables");
                if (gv != null) classes["GlobalVariables"] = ClassPtrOfType(gv);
                object tour = GetTour();
                objects["Tour"] = tour != null ? PtrOf(tour) : IntPtr.Zero;
                object camp = GlobalVar("Campaign");
                objects["Campaign"] = camp != null ? PtrOf(camp) : IntPtr.Zero;
                string path = Path.Combine(_userData, "StageTour_CheatProbe.txt");
                string msg = CheatProbe.Run(path, classes, objects);
                Toast("Cheat probe done. Send me UserData\\StageTour_CheatProbe.txt");
                LoggerInstance.Msg(msg);
            }
            catch (Exception e)
            {
                Toast("Cheat probe failed: " + e.Message);
                LoggerInstance.Warning("Cheat probe failed: " + e);
            }
        }

        // ================= cheats (F3 crowd energy, F4 octane) and Tour modifiers (F5 all taps, F6 mirror, F7 shuffle) =================
        private bool _crowdLock, _octaneLock;
        private readonly List<IntPtr> _controllers = new List<IntPtr>();
        private double _ctrlFindAt;

        private void CheatFrame()
        {
            try
            {
                double now = _clock.Elapsed.TotalSeconds;
                if (now >= _ctrlFindAt)
                {
                    _ctrlFindAt = now + 1.0;
                    _controllers.Clear();
                    var t = FindType("PlayerController");
                    if (t != null) foreach (var o in FindLive(t)) { IntPtr p = PtrOf(o); if (p != IntPtr.Zero) _controllers.Add(p); }
                }
                foreach (var p in _controllers) Cheats.Apply(p, _crowdLock, _octaneLock);
            }
            catch { }
        }

        private readonly bool[] _modOn = new bool[3];
        private readonly long[] _modBits = new long[3];
        private readonly string[] _modName = { "All Taps", "Mirror Mode", "Note Shuffle" };
        private Type _nmType;
        private int _nmSize = 4;
        private bool _nmInit, _modTouched, _modLoggedWrite;

        private void InitModifiers()
        {
            if (_nmInit) return;
            _nmInit = true;
            try
            {
                _nmType = FindType("NoteModifier");
                if (_nmType == null || !_nmType.IsEnum) { LoggerInstance.Warning("Modifiers: the NoteModifier type was not found."); return; }
                _nmSize = Marshal.SizeOf(Enum.GetUnderlyingType(_nmType));
                var list = new List<string>();
                foreach (var v in Enum.GetValues(_nmType))
                {
                    string n = v.ToString();
                    long bits; try { bits = Convert.ToInt64(v); } catch { bits = unchecked((long)Convert.ToUInt64(v)); }
                    list.Add(n + "=" + bits);
                    string low = n.ToLowerInvariant();
                    if (low.Contains("tap") && _modBits[0] == 0) _modBits[0] = bits;
                    else if (low.Contains("mirror") && _modBits[1] == 0) _modBits[1] = bits;
                    else if (low.Contains("shuffle") && !low.Contains("color") && _modBits[2] == 0) _modBits[2] = bits;
                }
                LoggerInstance.Msg("Modifiers: NoteModifier values (" + _nmSize + " bytes): " + string.Join(", ", list.ToArray()));
                for (int i = 0; i < 3; i++)
                    if (_modBits[i] == 0) LoggerInstance.Warning("Modifiers: no NoteModifier value matched '" + _modName[i] + "'; that key will do nothing.");
            }
            catch (Exception e) { LoggerInstance.Warning("Modifiers: " + e.Message); }
        }

        private void ApplyModifiers(bool clear)
        {
            if (_nmType == null) return;
            long mask = 0, want = 0;
            for (int i = 0; i < 3; i++) { mask |= _modBits[i]; if (!clear && _modOn[i]) want |= _modBits[i]; }
            if (mask == 0) return;
            IntPtr players = PtrOf(GlobalVar("Players"));
            IntPtr prof;
            if (players == IntPtr.Zero || !CheatProbe.ObjField(players, "<MainProfile>k__BackingField", out prof)) return;
            long cur;
            if (!CheatProbe.ReadSized(prof, "_modifiers", _nmSize, out cur)) return;
            long nw = (cur & ~mask) | want;
            if (nw == cur) return;
            if (CheatProbe.WriteSized(prof, "_modifiers", _nmSize, nw) && !_modLoggedWrite)
            {
                _modLoggedWrite = true;
                LoggerInstance.Msg("Modifiers: wrote the player's note modifiers " + cur + " -> " + nw + ".");
            }
        }

        private void CheatKey(KeyCode k)
        {
            if (k == KeyCode.F3) { _crowdLock = !_crowdLock; Toast("Crowd Energy lock: " + (_crowdLock ? "ON (meter stays full)" : "off")); return; }
            if (k == KeyCode.F4) { _octaneLock = !_octaneLock; Toast("Octane Meter lock: " + (_octaneLock ? "ON (meter stays full)" : "off")); return; }
            int i = k == KeyCode.F5 ? 0 : k == KeyCode.F6 ? 1 : 2;
            InitModifiers();
            _modOn[i] = !_modOn[i];
            _modTouched = true;
            string st = _modName[0] + (_modOn[0] ? " ON" : " off") + "   " + _modName[1] + (_modOn[1] ? " ON" : " off") + "   " + _modName[2] + (_modOn[2] ? " ON" : " off");
            Toast(st + "   (applies from the next song)" + (_modBits[i] == 0 ? "   [not available in this game build]" : ""));
            ApplyModifiers(false);
        }

        // ================= gameplay probe (F11): where are the crowd energy and Octane meter? =================
        // exact classes found in StageTour_TypeList.txt that look like the song session, crowd energy and Octane meter
        private static readonly string[] _gpExact = {
            "GameplayManager", "CrowdMeter", "HealthBar", "BaseMeter", "StarPowerProvider",
            "HighwayHealthMeter", "HighwayPowerMeter", "HighwayHudData", "HighwaySpriteMeterHud", "HealthFlash",
            "EngineState", "EngineStats", "EngineParams", "PlayerController", "HighwayController",
            "FiveFretController", "GuitarTrack", "GuitarHitLogic", "PlayerFailStateEvent", "FailMenu",
            "PlayersDisplay", "TourModeStarDisplay", "ScoringConstants", "TourStats", "Band", "PlayData" };
        private static readonly string[] _gpKeys = { "crowdenergy", "octane", "overdrive", "hype", "healthmeter", "powermeter", "healthchange", "healthgain", "healthloss", "failstate" };

        private static List<object> FindLive(Type t)
        {
            var res = new List<object>();
            try
            {
                if (!typeof(UnityEngine.Object).IsAssignableFrom(t)) return res;
                MethodInfo m1 = null, m0 = null;
                foreach (var m in typeof(UnityEngine.Object).GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name != "FindObjectsOfType" || !m.IsGenericMethodDefinition) continue;
                    int n = m.GetParameters().Length;
                    if (n == 0) m0 = m; else if (n == 1 && m.GetParameters()[0].ParameterType == typeof(bool)) m1 = m;
                }
                object arr = null;
                if (m1 != null) arr = m1.MakeGenericMethod(t).Invoke(null, new object[] { true });
                else if (m0 != null) arr = m0.MakeGenericMethod(t).Invoke(null, null);
                var en = arr as System.Collections.IEnumerable;
                if (en != null) foreach (var o in en) { if (o != null) res.Add(o); if (res.Count >= 3) break; }
            }
            catch { }
            return res;
        }

        private void RunGameplayProbe()
        {
            try
            {
                if (_types == null) FindType("GlobalVariables");
                var all = new List<Type>();
                foreach (var t in _types)
                {
                    string n = t.Name;
                    if (n.IndexOf('<') >= 0 || n.IndexOf('`') >= 0 || n.IndexOf('|') >= 0) continue;
                    all.Add(t);
                }
                // full list of game class names, as a fallback if the name search misses
                var names = all.Select(t => (t.Namespace ?? "") + "." + t.Name).OrderBy(x => x).ToArray();
                File.WriteAllLines(Path.Combine(_userData, "StageTour_TypeList.txt"), names);

                var cands = new List<Type>();
                var deep = new HashSet<string>();
                foreach (var nm in _gpExact)
                    foreach (var t in all.Where(x => x.Name == nm)) { if (!cands.Contains(t)) cands.Add(t); deep.Add(nm); }
                foreach (var t in all)
                {
                    string low = t.Name.ToLowerInvariant();
                    if (cands.Count < 120 && !cands.Contains(t) && _gpKeys.Any(k => low.Contains(k))) cands.Add(t);
                }

                var classes = new List<KeyValuePair<string, IntPtr>>();
                var instances = new List<KeyValuePair<string, IntPtr>>();
                var rep = new System.Text.StringBuilder();
                rep.AppendLine(cands.Count + " classes matched (all " + all.Count + " game class names are in UserData\\StageTour_TypeList.txt):");
                foreach (var t in cands)
                {
                    IntPtr cp = ClassPtrOfType(t);
                    string label = t.Name;
                    var live = FindLive(t);
                    rep.AppendLine("  " + (t.Namespace ?? "") + "." + t.Name + "   class " + (cp == IntPtr.Zero ? "?" : "0x" + cp.ToInt64().ToString("X")) + "   live objects: " + live.Count);
                    classes.Add(new KeyValuePair<string, IntPtr>(label, cp));
                    int i = 0;
                    foreach (var o in live) instances.Add(new KeyValuePair<string, IntPtr>(label + " #" + (++i), PtrOf(o)));
                }
                string path = Path.Combine(_userData, "StageTour_GameplayProbe.txt");
                string msg = CheatProbe.RunGameplay(path, rep.ToString(), classes, instances, deep);
                Toast("Gameplay probe done. Send me UserData\\StageTour_GameplayProbe.txt");
                LoggerInstance.Msg(msg);
            }
            catch (Exception e)
            {
                Toast("Gameplay probe failed: " + e.Message);
                LoggerInstance.Warning("Gameplay probe failed: " + e);
            }
        }

        // ================= reflection helpers =================
        private static IEnumerable<Type> Safe(Assembly a)
        {
            try { return a.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
            catch { return new Type[0]; }
        }

        private Type FindType(string name)
        {
            if (_types == null)
            {
                _types = new List<Type>();
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    if (a.GetName().Name.StartsWith("Il2CppRebirth")) _types.AddRange(Safe(a));
            }
            return _types.FirstOrDefault(t => t.Name == name);
        }

        private static object Get(object o, string name)
        {
            if (o == null) return null;
            try
            {
                var t = o.GetType();
                var p = t.GetProperty(name, All);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(o);
                var f = t.GetField(name, All);
                if (f != null) return f.GetValue(o);
            }
            catch { }
            return null;
        }

        private static object Index(object o, int i)
        {
            try
            {
                var p = o.GetType().GetProperty("Item", new[] { typeof(int) });
                return p == null ? null : p.GetValue(o, new object[] { i });
            }
            catch { return null; }
        }

        private static int Count(object o)
        {
            var c = Get(o, "Count") ?? Get(o, "Length");
            try { return c == null ? 0 : Convert.ToInt32(c); } catch { return 0; }
        }

        private static List<object> Items(object o)
        {
            var res = new List<object>();
            if (o == null) return res;
            try
            {
                var m = o.GetType().GetMethod("GetEnumerator", Type.EmptyTypes);
                if (m != null)
                {
                    var en = m.Invoke(o, null);
                    var move = en.GetType().GetMethod("MoveNext");
                    var cur = en.GetType().GetProperty("Current");
                    while ((bool)move.Invoke(en, null)) res.Add(cur.GetValue(en));
                    return res;
                }
            }
            catch { }
            int n = Count(o);
            for (int i = 0; i < n; i++) res.Add(Index(o, i));
            return res;
        }

        private static object Call(object o, string name, params object[] args)
        {
            var m = o.GetType().GetMethods(All).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == args.Length);
            if (m == null) throw new MissingMethodException(o.GetType().Name + "." + name);
            return m.Invoke(o, args);
        }

        private static IntPtr PtrOf(object o)
        {
            var p = Get(o, "Pointer");
            return p is IntPtr ip ? ip : IntPtr.Zero;
        }

        private object GlobalVar(string name)
        {
            var gv = FindType("GlobalVariables");
            if (gv == null) return null;
            var p = gv.GetProperty(name, All);
            if (p == null) return null;
            try { return p.GetValue(null); } catch { return null; }
        }

        private object GetTour() { return GlobalVar("Tour"); }

        // ================= library index =================
        private void TrackLibrary()
        {
            object mgr = GlobalVar("Songs");
            object cache = Get(mgr, "Cache");
            if (cache == null) { _firstSeen = -1; return; }
            if (_firstSeen < 0) _firstSeen = _clock.Elapsed.TotalSeconds;
            if (_clock.Elapsed.TotalSeconds - _firstSeen < 10.0) return;   // give the custom songs mod time to finish

            object list = Get(cache, "_songList");
            int visible = Count(list);
            IntPtr cp = PtrOf(cache);
            if (!_indexStarted || visible != _lastVisibleCount || cp != _lastCachePtr)
            {
                if (_indexStarted && _pending != null) return;      // still building the previous one
                StartIndex(cache, list);
                _lastVisibleCount = visible;
                _lastCachePtr = cp;
            }
        }

        private void StartIndex(object cache, object list)
        {
            _indexStarted = true;
            Lib.IndexDone = false;
            Lib.Songs.Clear();
            _resolved = false;
            _visibleIds = new HashSet<string>(StringComparer.Ordinal);
            if (!_sourceScanStarted) { _sourceScanStarted = true; Lib.StartSourceScan(SongFolders()); }
            int n = Count(list);
            for (int i = 0; i < n; i++)
            {
                string id = Get(Index(list, i), "Id") as string;
                if (id != null) _visibleIds.Add(id);
            }
            try { Lib.PartFlags = Library.ReadSongCacheParts(Path.Combine(_userData, "StageTourCustomSongs.cache")); }
            catch { Lib.PartFlags = new Dictionary<string, byte>(StringComparer.Ordinal); }
            _pending = Items(Get(Get(cache, "SongsByID"), "Values"));
            if (_pending.Count == 0) _pending = Items(list);
            _pendIdx = 0;
            LoggerInstance.Msg("Indexing " + _pending.Count + " songs (" + _visibleIds.Count + " visible)...");
        }

        // ---- which parts a song has: the game's own SongEntry[Instrument] (a missing part throws, which means "no") ----
        private Type _instType;
        private PropertyInfo _instIndexer;
        private bool _instInit;
        private readonly Dictionary<string, object> _instVals = new Dictionary<string, object>();

        private bool _partErrLogged;

        // Primary route: the song's own difficulty info. A part the song does not have is simply null there
        // (that is how the custom songs mod fills it in). Falls back to the game's SongEntry[Instrument] lookup.
        private bool HasPart(object entry, string instrument)
        {
            if (_diffBad) return HasPartIndexer(entry, instrument);
            string prop = null;
            switch (instrument)
            {
                case "FiveFretGuitar": prop = "LeadGuitar"; break;
                case "FiveFretRhythm": prop = "RhythmGuitar"; break;
                case "FourLaneDrums": prop = "Drums"; break;
                case "ProDrums": prop = "ProDrums"; break;
                case "FourLanePad": prop = "FourLanePad"; break;
                case "FiveLanePad": prop = "FiveLanePad"; break;
                case "Vocals": prop = "Vocals"; break;
            }
            try
            {
                var d = Get(entry, "Difficulties");
                if (d != null && prop != null)
                {
                    var pi = d.GetType().GetProperty(prop, All);
                    if (pi != null)
                    {
                        _partsViaDifficulty = true;
                        object v = pi.GetValue(d);
                        if (v == null) return false;
                        if (prop == "Vocals") return Convert.ToBoolean(Get(v, "HasValue"));
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                _diffBad = true;      // do not keep throwing for every song
                if (!_partErrLogged) { _partErrLogged = true; LoggerInstance.Warning("Part lookup (difficulties) failed: " + ex.GetType().Name + ": " + ex.Message); }
            }
            return HasPartIndexer(entry, instrument);
        }

        private bool _partsViaDifficulty;
        private bool _diffBad;

        private bool HasPartIndexer(object entry, string instrument)
        {
            try
            {
                if (!_instInit)
                {
                    _instInit = true;
                    FindType("GlobalVariables");
                    _instType = _types.FirstOrDefault(t => t.FullName == "Il2CppRebirthCommon.Info.Instrument");
                    if (_instType != null) _instIndexer = entry.GetType().GetProperty("Item", new[] { _instType });
                    if (_instIndexer == null) LoggerInstance.Warning("Could not find the song part lookup; the parts rule will be off.");
                }
                if (_instIndexer == null) return false;
                object val;
                if (!_instVals.TryGetValue(instrument, out val)) { val = Enum.Parse(_instType, instrument); _instVals[instrument] = val; }
                object has = _instIndexer.GetValue(entry, new object[] { val });
                return has != null && Convert.ToBoolean(Get(has, "HasValue"));
            }
            catch (Exception ex)
            {
                if (!_partErrLogged) { _partErrLogged = true; LoggerInstance.Warning("Part lookup (indexer) failed: " + ex.GetType().Name + ": " + ex.Message); }
                return false;
            }
        }

        private void StepIndex()
        {
            if (_pending == null) return;
            int end = Math.Min(_pending.Count, _pendIdx + 250);
            for (; _pendIdx < end; _pendIdx++)
            {
                try
                {
                    var e = _pending[_pendIdx];
                    string id = Get(e, "Id") as string;
                    if (id == null) continue;
                    var song = Get(e, "Song");
                    if (!_visibleIds.Contains(id)) continue;      // hidden songs are not part of the pickable library
                    var s = new SongLite { Id = id, Visible = true };
                    s.Title = Get(Get(song, "Name"), "Original") as string ?? id;

                    var arts = new List<string>();
                    var artArr = Get(song, "Artist");
                    for (int j = 0; j < Count(artArr); j++)
                    {
                        string a = Get(Index(artArr, j), "Original") as string;
                        if (!string.IsNullOrEmpty(a)) arts.Add(a);
                    }
                    s.Artists = arts.ToArray();

                    var gens = new List<string>();
                    var genArr = Get(song, "Genre");
                    for (int j = 0; j < Count(genArr); j++)
                    {
                        string g = Index(genArr, j) as string;
                        if (!string.IsNullOrEmpty(g)) gens.Add(g);
                    }
                    s.Genres = gens.ToArray();

                    try { s.Year = Convert.ToInt32(Get(song, "Year") ?? 0); } catch { }
                    try { s.Band = Convert.ToSingle(Get(Get(e, "Difficulties"), "Band") ?? 0f); } catch { }
                    byte flags;
                    if (!s.Official && Lib.PartFlags.TryGetValue(id, out flags))
                    {
                        // custom song: its parts come from the custom songs mod's scan cache
                        s.Lead = (flags & 1) != 0; s.Rhythm = (flags & 2) != 0; s.Drums = (flags & 4) != 0;
                        s.Keys = false; s.Vocals = false; s.PartsKnown = true;
                    }
                    else
                    {
                        s.Lead = HasPart(e, "FiveFretGuitar");
                        s.Rhythm = HasPart(e, "FiveFretRhythm");
                        s.Drums = HasPart(e, "FourLaneDrums") || HasPart(e, "ProDrums");
                        s.Keys = HasPart(e, "FourLanePad") || HasPart(e, "FiveLanePad");
                        s.Vocals = HasPart(e, "Vocals");
                        s.PartsKnown = s.Official;
                    }
                    Lib.Songs.Add(s);
                }
                catch { }
            }
            if (_pendIdx >= _pending.Count)
            {
                _pending = null;
                int nLead = Lib.Songs.Count(x => x.Lead);
                int known = Lib.Songs.Count(x => x.PartsKnown && !x.Official);
                int customTotal = Lib.Songs.Count(x => !x.Official);
                Lib.PartsReliable = known > 0 || ((_partsViaDifficulty || _instIndexer != null) && (Lib.Songs.Count < 5 || nLead > 0 || Lib.Songs.Any(x => x.Rhythm)));
                int noGB = Lib.Songs.Count(x => x.PartsKnown && !x.Lead && !x.Rhythm);
                LoggerInstance.Msg("Parts (custom songs): read from the custom songs cache for " + known + " of " + customTotal + " custom songs; "
                    + noGB + " have no guitar or bass part (drums only) and are kept out of the Tour.");
                if (customTotal > 0 && known < customTotal) { _partsRefreshAt = _clock.Elapsed.TotalSeconds + 20.0; _partsRefreshPending = true; }
                LoggerInstance.Msg("Parts: lead guitar " + nLead + ", bass/rhythm " + Lib.Songs.Count(x => x.Rhythm) + ", drums " + Lib.Songs.Count(x => x.Drums)
                    + ", keys " + Lib.Songs.Count(x => x.Keys) + ", vocals " + Lib.Songs.Count(x => x.Vocals) + " of " + Lib.Songs.Count + " songs"
                    + (Lib.PartsReliable ? "." : ". The parts could not be read, so the parts rule is OFF."));
                Lib.BuildCounts();
                Lib.IndexDone = true;
                _sourcesApplied = false;
                _rowCache.Clear(); _rowKey.Clear();
                LoggerInstance.Msg("Index ready: " + Lib.Songs.Count + " songs, " + Lib.ArtistCounts.Count + " artists, "
                    + Lib.GenreCounts.Count + " genres, " + Lib.YearCounts.Count + " years.");
                Recount();
                if (_tourActive) _pendingApply = true;
            }
        }

        // ================= filter bookkeeping =================
        // The songs of all chosen setlists together (they ADD to the pool, like the tab picks). null = no setlist chosen.
        private HashSet<string> SetlistIds(out bool notReady) { return SetlistIdsFor(S, out notReady); }

        private HashSet<string> SetlistIdsFor(Settings cfg, out bool notReady)
        {
            notReady = false;
            bool need = cfg.Setlists.Count > 0 || cfg.Combos.Any(c => c.Contains("setlist="));
            if (need && (!Lib.HashesDone || !_resolved)) { notReady = true; return null; }
            if (cfg.Setlists.Count == 0) return null;
            var union = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sl in Lib.Setlists)
                if (cfg.Setlists.Contains(sl.Name)) union.UnionWith(sl.Ids);
            return union;
        }

        private void Recount()
        {
            bool notReady;
            var ids = SetlistIds(out notReady);
            _total = Lib.Songs.Count;
            _matchCount = 0;
            _passingIds = new HashSet<string>(StringComparer.Ordinal);
            if (notReady) { _matchCount = -1; return; }
            foreach (var s in Lib.Songs)
                if (Lib.Passes(s, S, ids)) { _matchCount++; _passingIds.Add(s.Id); }
        }

        private void Changed()
        {
            Recount();
            _pendingApplyAfterClose = true;
        }
        private bool _pendingApplyAfterClose;

        private void Toast(string msg)
        {
            _toast = msg;
            _toastUntil = _clock.Elapsed.TotalSeconds + 8.0;
            LoggerInstance.Msg(msg);
        }

        // ================= applying the filter to the Tour =================
        private bool TryApply(object tour)
        {
            if (!Lib.IndexDone) return false;
            if (S.Sources.Count > 0 && !_sourcesApplied) return false;      // wait until the sources are known
            object removed = Get(tour, "RemovedSongIds");
            if (removed == null) return false;

            bool notReady;
            var setIds = SetlistIds(out notReady);
            if (notReady)
            {
                if (!_setlistWaitToastShown) { Toast("BackStage Pass: waiting for the setlist to be matched to your songs..."); _setlistWaitToastShown = true; }
                return false;
            }
            _setlistWaitToastShown = false;

            // 1) take back whatever we removed last time
            foreach (var id in _ourAdded) { try { Call(removed, "Remove", id); } catch { } }
            _ourAdded.Clear();
            _excludedAll.Clear();

            Recount();
            if (!S.AnyActive)
            {
                _lastRemovedCount = Count(removed);
                return true;
            }

            var passing = Lib.Songs.Where(s => _passingIds.Contains(s.Id)).ToList();
            var excluded = Lib.Songs.Where(s => !_passingIds.Contains(s.Id)).ToList();

            // 2) fallback: too few matching songs -> pad with other songs so the Tour can still be played
            if (passing.Count < S.MinPool && excluded.Count > 0)
            {
                int need = Math.Min(S.MinPool - passing.Count, excluded.Count);
                var rnd = new System.Random();
                var extra = excluded.Where(x => Lib.PartsOk(x)).OrderBy(x => rnd.Next()).Take(need).ToList();
                need = extra.Count;
                foreach (var x in extra) { passing.Add(x); _passingIds.Add(x.Id); }
                excluded = excluded.Where(x => !_passingIds.Contains(x.Id)).ToList();
                Toast("Only " + (passing.Count - need) + " song(s) match your filter, so " + need + " other song(s) were added to keep the Tour playable.");
            }

            // 3) remove every non-matching song from the Tour's pool
            int added = 0;
            foreach (var s in excluded)
            {
                _excludedAll.Add(s.Id);
                try
                {
                    bool has = (bool)Call(removed, "Contains", s.Id);
                    if (!has) { Call(removed, "Add", s.Id); _ourAdded.Add(s.Id); added++; }
                }
                catch (Exception e) { LoggerInstance.Warning("Could not remove " + s.Id + ": " + e.Message); break; }
            }
            _lastRemovedCount = Count(removed);
            SaveState();
            LoggerInstance.Msg("Filter applied: " + passing.Count + " songs stay in the Tour pool, " + added + " removed.");
            try
            {
                int bad = Items(Get(tour, "OfferedSongsId")).Count(o => _excludedAll.Contains(Convert.ToString(o) ?? ""));
                if (bad > 0) Toast("The Tour's first offer was picked before the filter applied; from the next pick on it follows your filter.");
            }
            catch { }
            if (_toastUntil < _clock.Elapsed.TotalSeconds)
                Toast("BackStage Pass applied: " + passing.Count + " songs in the pool.");
            return true;
        }

        // runs once a second while a Tour is active
        private void Maintain(object tour)
        {
            object removed = Get(tour, "RemovedSongIds");
            if (removed == null) return;
            int rc = Count(removed);
            if (rc == _lastRemovedCount) return;      // nothing changed since last time (e.g. no song finished)
            _lastRemovedCount = rc;

            if (S.Repeat)
            {
                // repeat ON: put back every song the game removed, except the ones our filter excluded
                var ids = Items(removed).Select(o => o as string).Where(x => x != null && !_excludedAll.Contains(x)).ToList();
                foreach (var id in ids) { try { Call(removed, "Remove", id); } catch { } }
                _lastRemovedCount = Count(removed);
                return;
            }

            // repeat OFF: if the pool is about to run dry, recycle the matching songs
            if (S.AnyActive && Lib.IndexDone)
            {
                int choice = 3;
                try { choice = Math.Max(1, Convert.ToInt32(Get(Get(tour, "Stats"), "SongChoiceCount") ?? 3)); } catch { }
                int avail = 0;
                foreach (var id in _passingIds)
                {
                    try { if (!(bool)Call(removed, "Contains", id)) avail++; } catch { }
                    if (avail >= choice) break;
                }
                if (avail < choice)
                {
                    foreach (var id in _passingIds) { try { Call(removed, "Remove", id); } catch { } }
                    _lastRemovedCount = Count(removed);
                    Toast("Song pool ran low - your matching songs were recycled so the Tour can continue.");
                }
            }
        }

        // ================= Tour menu detection =================
        private bool _inTourMenu, _menuLookupBroken, _sourcesApplied, _sourceScanStarted;

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            LoggerInstance.Msg("Scene loaded: " + sceneName);
        }

        // The Tour main menu (Continue Tour / Start New Tour / Progression / Band Setup / Exit Tour Mode) is the game's
        // OverviewMenu. The panel and its button exist only while it is on screen (and the in-Tour lounge is not).
        private void UpdateMenuState()
        {
            bool state;
            if (S.ShowEverywhere) state = true;
            else if (!_menuLookupBroken)
            {
                try { state = BehaviourActive("Il2CppRebirthClient.Campaign.OverviewMenu.OverviewMenu") && !BehaviourActive("Il2CppRebirthClient.Campaign.LoungeMenu.LoungeMenu"); }
                catch (Exception e)
                {
                    _menuLookupBroken = true;
                    LoggerInstance.Warning("Could not look for the Tour menu (" + e.GetType().Name + ": " + e.Message + "). Falling back to: shown whenever a Tour save is loaded.");
                    state = TourSaveLoaded();
                }
            }
            else state = TourSaveLoaded();

            if (state == _inTourMenu) return;
            _inTourMenu = state;
            LoggerInstance.Msg("Tour menu " + (state ? "opened: BackStage Pass available." : "closed: BackStage Pass hidden."));
            if (!state && _open) TogglePanel();
        }

        private bool TourSaveLoaded() { return Get(GlobalVar("Campaign"), "CampaignSave") != null; }

        private bool BehaviourActive(string fullTypeName)
        {
            FindType("GlobalVariables");      // makes sure the type list is built
            var t = _types.FirstOrDefault(x => x.FullName == fullTypeName);
            if (t == null) throw new InvalidOperationException("game type not found: " + fullTypeName);
            var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(t));
            if (arr == null) return false;
            foreach (var o in arr)
            {
                var b = o.TryCast<Behaviour>();
                if (b != null && b.isActiveAndEnabled) return true;
            }
            return false;
        }

        private void ApplySourcesNow()
        {
            _sourcesApplied = true;
            int matched = Lib.ApplySources();
            Lib.BuildCounts();
            _rowCache.Clear(); _rowKey.Clear();
            Recount();
            int custom = Lib.Songs.Count(s => s.Id.StartsWith("custom_", StringComparison.Ordinal));
            LoggerInstance.Msg("Sources ready: " + Lib.SourceCounts.Count + " sources; read from song.ini for " + matched + " of " + custom + " custom songs.");
            if (custom > 0 && matched == 0) LoggerInstance.Warning("No custom song was matched to its folder, so the Sources list will be incomplete.");
            if (_tourActive) _pendingApply = true;
        }

        // ================= IMGUI =================
        // Only GUI.Box / GUI.Label / GUI.Button are used: the other IMGUI calls (scroll views, text fields,
        // toggles, sliders) are stripped from this game and throw "Method unstripping failed".
        private readonly int[] _first = new int[12];
        private int _typingTab = -1;
        private int _comboFirstL, _comboFirstR, _comboFirstC, _setFirst;
        private readonly Dictionary<int, List<string>> _labelCache = new Dictionary<int, List<string>>();
        private readonly HashSet<string> _errSeen = new HashSet<string>();
        private int _tickN;

        public override void OnGUI()
        {
            try
            {
                var e = Event.current;
                if (e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.F9 && (_inTourMenu || _open)) { TogglePanel(); e.Use(); }
                if (e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.F10) { RunCheatProbe(); e.Use(); }
                if (e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.F11) { RunGameplayProbe(); e.Use(); }
                if (e != null && e.type == EventType.KeyDown && (e.keyCode == KeyCode.F3 || e.keyCode == KeyCode.F4 || e.keyCode == KeyCode.F5 || e.keyCode == KeyCode.F6 || e.keyCode == KeyCode.F7)) { CheatKey(e.keyCode); e.Use(); }
                if (_open && _typingTab >= 0 && e != null && e.type == EventType.KeyDown)
                {
                    if (e.keyCode == KeyCode.Backspace)
                    {
                        string t = _search[_typingTab] ?? "";
                        if (t.Length > 0) _search[_typingTab] = t.Substring(0, t.Length - 1);
                        e.Use();
                    }
                    else if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.Escape) { _typingTab = -1; e.Use(); }
                    else if (e.character >= ' ' && e.character != (char)127) { _search[_typingTab] = (_search[_typingTab] ?? "") + e.character; e.Use(); }
                }

                float s = S.UiScale;
                var old = GUI.matrix;
                GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
                float sw = Screen.width / s, sh = Screen.height / s;

                if (_toastUntil > _clock.Elapsed.TotalSeconds)
                {
                    var tr = new Rect(sw / 2f - 380f, sh - 70f, 760f, 34f);
                    for (int i = 0; i < 4; i++) GUI.Box(tr, "");
                    GUI.Label(new Rect(tr.x + 8f, tr.y + 6f, tr.width - 16f, tr.height), _toast);
                }

                if (!_open)
                {
                    if (_inTourMenu && S.ShowButton && GUI.Button(new Rect(10f, 10f, 190f, 28f), "BackStage Pass (F9)")) TogglePanel();
                }
                else
                {
                    try { Cursor.visible = true; Cursor.lockState = CursorLockMode.None; } catch { }
                    DrawPanel(sw, sh);
                }
                GUI.matrix = old;
            }
            catch (Exception ex)
            {
                string k = ex.GetType().Name + ex.Message;
                if (_errSeen.Count < 5 && _errSeen.Add(k)) LoggerInstance.Error("OnGUI: " + ex);
            }
        }

        private void TogglePanel()
        {
            _open = !_open;
            _typingTab = -1;
            if (_open)
            {
                try { _prevCursorVisible = Cursor.visible; _prevLock = Cursor.lockState; } catch { }
                if (!_setlistScanDone) ScanSetlists();
            }
            else
            {
                try { Cursor.visible = _prevCursorVisible; Cursor.lockState = _prevLock; } catch { }
                SaveSettings();
                if (_pendingApplyAfterClose) { _pendingApply = true; _pendingApplyAfterClose = false; }
            }
        }

        private List<string> SongFolders()
        {
            var list = new List<string>();
            try
            {
                string ini = Path.Combine(_userData, "StageTourCustomSongs.ini");
                if (File.Exists(ini))
                    foreach (var raw in File.ReadAllLines(ini))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith(";") || line.StartsWith("#")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        if (line.Substring(0, eq).Trim().Equals("SongFolder", StringComparison.OrdinalIgnoreCase))
                        {
                            string v = line.Substring(eq + 1).Trim();
                            if (v.Length > 0) list.Add(v);
                        }
                    }
            }
            catch { }
            return list;
        }

        private void ScanSetlists()
        {
            _setlistScanDone = true;
            string own = Path.Combine(_userData, "Setlists");
            Directory.CreateDirectory(own);
            var roots = new List<string> { own };
            roots.AddRange(S.SetlistFolders);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            roots.Add(Path.Combine(docs, "Clone Hero", "Setlists"));
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Clone Hero", "Setlists"));
            Lib.FindSetlists(roots);
            Lib.StartHashing(SongFolders());
        }

        private void DrawPanel(float sw, float sh)
        {
            if (!_resolved && Lib.HashesDone && Lib.IndexDone) { Lib.ResolveSetlists(); _resolved = true; Recount(); }

            float W = Math.Min(960f, sw - 30f), H = Math.Min(640f, sh - 30f);
            var win = new Rect((sw - W) / 2f, (sh - H) / 2f, W, H);
            for (int i = 0; i < 12; i++) GUI.Box(win, "");      // stacked boxes = solid, easy-to-read background
            GUI.Label(new Rect(win.x + 12f, win.y + 6f, W - 24f, 26f),
                "BackStage Pass   (F9 closes)   " + (_tourActive ? "[Tour active]" : "[no Tour yet - your picks apply when a Tour starts]"));

            string[] tabs = { "Artists", "Genres", "Years", "Decades", "Sources", "Combos", "Parts", "Difficulty", "Options", "Setlists", "Loadouts" };
            float tw = (W - 20f) / tabs.Length;
            for (int i = 0; i < tabs.Length; i++)
                if (GUI.Button(new Rect(win.x + 10f + i * tw, win.y + 36f, tw - 4f, 28f), _tab == i ? ">> " + tabs[i] + " <<" : tabs[i])) { _tab = i; _typingTab = -1; }

            var content = new Rect(win.x + 10f, win.y + 72f, W - 20f, H - 72f - 74f);
            if (!Lib.IndexDone) GUI.Label(content, "Reading your song library... (a few seconds after the game starts)");
            else if (Lib.Songs.Count == 0) GUI.Label(content, "No songs found yet. Wait a moment and reopen this panel.");
            else
            {
                switch (_tab)
                {
                    case 0: DrawChecklist(content, 0, Lib.ArtistCounts, S.Artists); break;
                    case 1: DrawChecklist(content, 1, Lib.GenreCounts, S.Genres); break;
                    case 2: DrawChecklist(content, 2, Lib.YearCounts, S.Years); break;
                    case 3: DrawChecklist(content, 3, Lib.DecadeCounts, S.Decades); break;
                    case 4:
                        if (!Lib.SourcesDone || Lib.SourceCounts.Count == 0) GUI.Label(content, "Reading each song's source from your song folders... (a few seconds after the game starts)");
                        else DrawChecklist(content, 4, Lib.SourceCounts, S.Sources);
                        break;
                    case 5: DrawCombos(content); break;
                    case 6: DrawParts(content); break;
                    case 7: DrawDifficulty(content); break;
                    case 8: DrawOptions(content); break;
                    case 9: DrawSetlists(content); break;
                    case 10: DrawLoadouts(content); break;
                }
            }

            float fy = win.y + H - 68f;
            string match = _matchCount < 0 ? "waiting for setlist..." : _matchCount + " of " + _total;
            string picks = "Picks: " + S.Artists.Count + " artist, " + S.Genres.Count + " genre, " + S.Years.Count + " year, " + S.Decades.Count + " decade, " + S.Sources.Count + " source, " + S.Combos.Count + " combo"
                + (S.Setlists.Count > 0 ? ", " + S.Setlists.Count + " setlist" : "") + (Lib.PartsReliable && (S.AllowLead || S.AllowBass) ? ", needs " + (S.AllowLead ? "guitar" : "") + (S.AllowLead && S.AllowBass ? " or " : "") + (S.AllowBass ? "bass" : "") : "") + (S.BandActive ? ", difficulty " + S.BandMin.ToString("0.0") + "-" + S.BandMax.ToString("0.0") : "")
                + "   |   Repeat songs: " + (S.Repeat ? "ON" : "OFF");
            GUI.Label(new Rect(win.x + 10f, fy, W - 20f, 22f), "Songs matching your filter: " + match + "      " + picks);
            float bx = win.x + 10f, by = fy + 26f;
            if (GUI.Button(new Rect(bx, by, 150f, 30f), "Apply to Tour"))
            { SaveSettings(); _pendingApply = true; _pendingApplyAfterClose = false; Toast(_tourActive ? "Applying filter..." : "Saved. It applies when a Tour starts."); }
            if (GUI.Button(new Rect(bx + 160f, by, 150f, 30f), "Clear all picks")) { S.ClearFilters(); _rowCache.Clear(); _rowKey.Clear(); Changed(); }
            if (GUI.Button(new Rect(bx + 320f, by, 240f, 30f), "Restore all songs (this Tour)")) RestoreAll();
            if (GUI.Button(new Rect(bx + 570f, by, 110f, 30f), "Close")) TogglePanel();
        }

        private void RestoreAll()
        {
            object tour = GetTour();
            object removed = Get(tour, "RemovedSongIds");
            if (removed == null) { Toast("No active Tour."); return; }
            try { Call(removed, "Clear"); } catch (Exception e) { LoggerInstance.Warning("Clear failed: " + e.Message); }
            _excludedAll.Clear(); _ourAdded.Clear(); SaveState();
            _lastRemovedCount = Count(removed);
            S.ClearFilters(); Recount();
            Toast("All songs restored to this Tour's pool and filters cleared.");
        }

        // mode: 0 = checkbox, 1 = radio, 2 = remove-row
        private void DrawRows(Rect area, List<string> labels, Func<int, bool> isOn, Action<int> click, ref int first, int cols, int mode)
        {
            const float rowH = 26f;
            int perCol = Math.Max(1, (int)(area.height / rowH));
            int page = perCol * cols;
            int maxFirst = Math.Max(0, labels.Count - page);
            var ev = Event.current;
            if (ev != null && ev.type == EventType.ScrollWheel && area.Contains(ev.mousePosition))
            { first += ev.delta.y > 0f ? 3 : -3; ev.Use(); }
            if (first > maxFirst) first = maxFirst;
            if (first < 0) first = 0;

            float colW = (area.width - 66f) / cols;
            for (int k = 0; k < page; k++)
            {
                int i = first + k;
                if (i >= labels.Count) break;
                int col = k / perCol, row = k % perCol;
                var r = new Rect(area.x + col * colW, area.y + row * rowH, colW - 4f, rowH - 2f);
                bool on = isOn(i);
                string pre = mode == 0 ? (on ? "[X]  " : "[   ]  ") : mode == 1 ? (on ? "(o)  " : "(   )  ") : mode == 2 ? "[remove]  " : "";
                if (GUI.Button(r, pre + labels[i])) click(i);
            }
            float sx = area.x + area.width - 60f;
            if (GUI.Button(new Rect(sx, area.y, 60f, 30f), "Up")) first = Math.Max(0, first - page);
            if (GUI.Button(new Rect(sx, area.y + 34f, 60f, 30f), "Down")) first = Math.Min(maxFirst, first + page);
            GUI.Label(new Rect(sx, area.y + 70f, 62f, 50f),
                labels.Count == 0 ? "0" : (first + 1) + "-" + Math.Min(labels.Count, first + page) + "\nof " + labels.Count);
        }

        private void DrawChecklist(Rect area, int tab, List<KeyValuePair<string, int>> src, HashSet<string> selected)
        {
            string q = _search[tab] ?? "";
            bool typing = _typingTab == tab;
            if (GUI.Button(new Rect(area.x, area.y, 330f, 26f), "Search: " + q + (typing ? "|" : "     (click, then type)"))) _typingTab = typing ? -1 : tab;
            if (GUI.Button(new Rect(area.x + 336f, area.y, 70f, 26f), "Clear")) { _search[tab] = ""; q = ""; }
            if (GUI.Button(new Rect(area.x + 412f, area.y, 150f, 26f), _sortByCount ? "Sort: by count" : "Sort: A-Z")) _sortByCount = !_sortByCount;
            if (GUI.Button(new Rect(area.x + 568f, area.y, 120f, 26f), "Clear picks")) { selected.Clear(); Changed(); }
            GUI.Label(new Rect(area.x + 696f, area.y + 2f, Math.Max(60f, area.width - 696f), 26f), selected.Count + " picked");

            string key = q + "|" + _sortByCount + "|" + src.Count;
            List<KeyValuePair<string, int>> rows;
            List<string> labels;
            if (!_rowCache.TryGetValue(tab, out rows) || !_rowKey.ContainsKey(tab) || _rowKey[tab] != key || !_labelCache.TryGetValue(tab, out labels))
            {
                rows = src.Where(k => q.Length == 0 || k.Key.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (_sortByCount) rows = rows.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase).ToList();
                labels = rows.Select(k => (tab == 0 ? Library.ArtistLabel(k.Key) : k.Key) + "   (" + k.Value + ")").ToList();
                _rowCache[tab] = rows; _labelCache[tab] = labels; _rowKey[tab] = key;
            }
            var rws = rows;
            DrawRows(new Rect(area.x, area.y + 32f, area.width, area.height - 32f), labels,
                i => selected.Contains(rws[i].Key),
                i => { string k = rws[i].Key; if (!selected.Remove(k)) selected.Add(k); Changed(); },
                ref _first[tab], 2, 0);
        }

        // ---- combos: mix any of decade/year, genre, artist, source and setlist ----
        private readonly string[] _draft = { "", "", "", "", "" };
        private readonly string[] _catNames = { "Decade/Year", "Genre", "Artist", "Source", "Setlist" };
        private int _comboCat;
        private string _comboKey = "", _comboPrevSearch = "";
        private List<string> _comboItems = new List<string> { "(any)" };
        private List<string> _comboLabels = new List<string> { "(any)" };

        private List<string> ComboItems()
        {
            string q = _search[10] ?? "";
            string key = _comboCat + "|" + q + "|" + Lib.ArtistCounts.Count + "|" + Lib.SourceCounts.Count + "|" + Lib.Setlists.Count + "|" + Lib.GenreCounts.Count;
            if (key == _comboKey) return _comboItems;
            IEnumerable<string> src;
            switch (_comboCat)
            {
                case 0: src = Lib.DecadeCounts.Select(k => k.Key).Concat(Lib.YearCounts.Select(k => k.Key)); break;
                case 1: src = Lib.GenreCounts.Select(k => k.Key); break;
                case 2: src = Lib.ArtistCounts.Select(k => k.Key); break;
                case 3: src = Lib.SourceCounts.Select(k => k.Key); break;
                default: src = Lib.Setlists.Select(x => x.Name); break;
            }
            var items = new List<string> { "(any)" };
            items.AddRange(src.Where(x => q.Length == 0 || x.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            _comboKey = key; _comboItems = items;
            _comboLabels = _comboCat == 2 ? items.Select(x => Library.ArtistLabel(x)).ToList() : items;
            return items;
        }

        private void DrawCombos(Rect area)
        {
            GUI.Label(new Rect(area.x, area.y, area.width, 44f),
                "Mix any of: decade/year, genre, artist, source, setlist. Pick a value in each category you want (leave the rest on (any)), then ADD. "
                + "A song passes if it matches EVERY part of ANY combo (or any of your tab picks).");

            float bw = (area.width - 4f * 6f) / 5f;
            for (int i = 0; i < 5; i++)
            {
                string name = _catNames[i] + (_draft[i].Length > 0 ? " *" : "");
                if (GUI.Button(new Rect(area.x + i * (bw + 6f), area.y + 46f, bw, 28f), _comboCat == i ? ">> " + name + " <<" : name))
                { _comboCat = i; _comboFirstL = 0; _search[10] = ""; _typingTab = -1; }
            }

            string q = _search[10] ?? "";
            if (q != _comboPrevSearch) { _comboPrevSearch = q; _comboFirstL = 0; }
            bool typing = _typingTab == 10;
            if (GUI.Button(new Rect(area.x, area.y + 80f, 330f, 26f), "Search: " + q + (typing ? "|" : "     (click, then type)"))) _typingTab = typing ? -1 : 10;
            if (GUI.Button(new Rect(area.x + 336f, area.y + 80f, 70f, 26f), "Clear")) _search[10] = "";
            if (GUI.Button(new Rect(area.x + 412f, area.y + 80f, 180f, 26f), "ADD this combo"))
            {
                string c = Library.BuildCombo(_draft[0], _draft[1], _draft[2], _draft[3], _draft[4]);
                if (c.Length > 0 && !S.Combos.Contains(c)) { S.Combos.Add(c); Changed(); }
            }
            if (GUI.Button(new Rect(area.x + 598f, area.y + 80f, 150f, 26f), "Clear draft")) { for (int i = 0; i < 5; i++) _draft[i] = ""; }

            string draft = Library.ComboText(Library.BuildCombo(_draft[0], _draft[1], _draft[2], _draft[3], _draft[4]));
            GUI.Label(new Rect(area.x, area.y + 110f, area.width, 24f), "Draft:  " + (draft == "(empty)" ? "(nothing picked yet)" : draft));

            float top = area.y + 138f, h = area.height - 138f;
            float lw = area.width * 0.55f;
            var items = ComboItems();
            int cat = _comboCat;
            DrawRows(new Rect(area.x, top, lw, h), _comboLabels,
                i => i == 0 ? _draft[cat].Length == 0 : items[i] == _draft[cat],
                i => { _draft[cat] = i == 0 ? "" : items[i]; },
                ref _comboFirstL, 1, 1);

            GUI.Label(new Rect(area.x + lw + 10f, top, area.width - lw - 10f, 24f), "Your combos (click to remove):");
            var labels = S.Combos.Select(c => Library.ComboText(c)).ToList();
            DrawRows(new Rect(area.x + lw + 10f, top + 26f, area.width - lw - 10f, h - 26f), labels, i => true, i => { S.Combos.RemoveAt(i); Changed(); }, ref _comboFirstC, 1, 2);
        }

        // ---- parts: keep drums-only / keys-only songs (and anything missing a needed part) out of the Tour ----
        private int _partsFirst;
        private string _partsKey = "", _partsSummary = "";
        private List<string> _partsList = new List<string>();

        private void PartsChanged()
        {
            Lib.BuildCounts();
            _rowCache.Clear(); _rowKey.Clear(); _partsKey = "";
            Changed();
        }

        private void DrawParts(Rect area)
        {
            GUI.Label(new Rect(area.x, area.y, area.width, 44f),
                "A song goes in the Tour pool if it has ANY allowed part: guitar and bass, guitar only, or bass only. Songs with none of them "
                + "(drums only, keys only, drums + keys) are kept OUT. The lists elsewhere count only songs that are usable.");
            if (!Lib.PartsReliable)
            {
                GUI.Label(new Rect(area.x, area.y + 50f, area.width, 60f), "The mod could not read which parts the songs have, so this rule is switched off. Check MelonLoader\\Latest.log (a line starting \"Parts:\").");
                return;
            }
            if (GUI.Button(new Rect(area.x, area.y + 48f, 360f, 28f), "Allow songs with lead guitar:  " + (S.AllowLead ? "ON" : "OFF"))) { S.AllowLead = !S.AllowLead; PartsChanged(); }
            if (GUI.Button(new Rect(area.x + 370f, area.y + 48f, 360f, 28f), "Allow songs with bass / rhythm:  " + (S.AllowBass ? "ON" : "OFF"))) { S.AllowBass = !S.AllowBass; PartsChanged(); }

            string key = S.AllowLead + "|" + S.AllowBass + "|" + Lib.Songs.Count;
            if (key != _partsKey)
            {
                _partsKey = key;
                int n = Lib.Songs.Count, lead = 0, bass = 0, drums = 0, keys = 0, voc = 0, both = 0, gOnly = 0, bOnly = 0, none = 0, dOnly = 0, kOnly = 0, dk = 0;
                var list = new List<string>();
                foreach (var sg in Lib.Songs)
                {
                    if (sg.Lead) lead++;
                    if (sg.Rhythm) bass++;
                    if (sg.Drums) drums++;
                    if (sg.Keys) keys++;
                    if (sg.Vocals) voc++;
                    if (sg.Lead && sg.Rhythm) both++; else if (sg.Lead) gOnly++; else if (sg.Rhythm) bOnly++;
                    else { none++; if (sg.Drums && sg.Keys) dk++; else if (sg.Drums) dOnly++; else if (sg.Keys) kOnly++; }
                    if (Lib.PartsOk(sg)) continue;
                    string why = sg.Lead || sg.Rhythm ? "only has " + (sg.Lead ? "guitar" : "bass") + ", which is switched off"
                        : sg.Drums && sg.Keys ? "drums + keys only" : sg.Drums ? "drums only" : sg.Keys ? "keys only" : "no guitar or bass";
                    list.Add((sg.Artists.Length > 0 ? sg.Artists[0] + " - " : "") + sg.Title + "   [" + why + "]");
                }
                list.Sort(StringComparer.OrdinalIgnoreCase);
                _partsList = list;
                _partsSummary = "Of " + n + " songs:  lead guitar " + lead + ", bass/rhythm " + bass + ", drums " + drums + ", keys " + keys + ", vocals " + voc + ".\n"
                    + "Guitar + bass " + both + ", guitar only " + gOnly + ", bass only " + bOnly + ".  Neither: " + none + " (drums only " + dOnly + ", keys only " + kOnly + ", drums + keys " + dk + ", other " + (none - dOnly - kOnly - dk) + ").\n"
                    + "Kept out of the Tour pool by your settings: " + list.Count + " (listed below).";
                _partsFirst = 0;
            }
            GUI.Label(new Rect(area.x, area.y + 84f, area.width, 66f), _partsSummary);
            DrawRows(new Rect(area.x, area.y + 154f, area.width, area.height - 154f), _partsList, i => true, i => { }, ref _partsFirst, 1, 3);
        }

        private bool Step(float x, float y, string label, ref float v, float step, float lo, float hi, string fmt)
        {
            GUI.Label(new Rect(x, y + 3f, 330f, 26f), label + "   " + v.ToString(fmt));
            float old = v;
            if (GUI.Button(new Rect(x + 340f, y, 44f, 26f), "-")) v = Math.Max(lo, v - step);
            if (GUI.Button(new Rect(x + 390f, y, 44f, 26f), "+")) v = Math.Min(hi, v + step);
            v = (float)Math.Round(v * 100f) / 100f;
            return Math.Abs(v - old) > 0.001f;
        }

        private void DrawDifficulty(Rect area)
        {
            GUI.Label(new Rect(area.x, area.y, area.width, 50f),
                "Overall song difficulty (the game's \"Band\" rating, about 0-25). Only songs inside the range are offered.\n"
                + "Songs without a rating count as 0, so raise the minimum to hide them.");
            float mn = S.BandMin, mx = S.BandMax;
            if (Step(area.x, area.y + 70f, "Minimum", ref mn, 0.5f, 0f, 25f, "0.0")) { S.BandMin = Math.Min(mn, S.BandMax); Changed(); }
            if (Step(area.x, area.y + 110f, "Maximum", ref mx, 0.5f, 0f, 25f, "0.0")) { S.BandMax = Math.Max(mx, S.BandMin); Changed(); }
            if (GUI.Button(new Rect(area.x, area.y + 160f, 200f, 28f), "Reset difficulty")) { S.BandMin = 0f; S.BandMax = 25f; Changed(); }
        }

        private void DrawOptions(Rect area)
        {
            if (GUI.Button(new Rect(area.x, area.y, 560f, 28f), "Repeat songs:  " + (S.Repeat ? "ON" : "OFF") + "    (click to switch)"))
            { S.Repeat = !S.Repeat; _lastRemovedCount = -1; Changed(); }
            GUI.Label(new Rect(area.x + 10f, area.y + 32f, area.width - 20f, 40f),
                "ON = songs you already played can come back. OFF = the game's normal behavior (offered songs leave the pool; if the pool runs dry, your matching songs are recycled).");

            float mp = S.MinPool;
            if (Step(area.x, area.y + 90f, "Minimum pool size (fallback)", ref mp, 1f, 3f, 30f, "0")) { S.MinPool = (int)mp; Changed(); }
            GUI.Label(new Rect(area.x + 10f, area.y + 120f, area.width - 20f, 40f),
                "If fewer songs than this match your filter, other songs are added so the Tour can still be played.");

            float sc = S.UiScale;
            if (Step(area.x, area.y + 170f, "Panel size (UI scale)", ref sc, 0.1f, 0.8f, 2.5f, "0.0")) S.UiScale = sc;

            if (GUI.Button(new Rect(area.x, area.y + 214f, 560f, 28f), "Show the small \"BackStage Pass (F9)\" button:  " + (S.ShowButton ? "ON" : "OFF")))
                S.ShowButton = !S.ShowButton;

            GUI.Label(new Rect(area.x, area.y + 256f, area.width, 70f),
                "Settings are saved to UserData\\StageTourTourFilter.ini. The filter lives in the Tour's save, so to get the full song pool back use\n"
                + "\"Restore all songs (this Tour)\" or start a new Tour.");
        }

        // ---- loadouts: save everything you picked under a name, load it again with one click ----
        private List<Loadout> _loadouts = new List<Loadout>();
        private string _loadoutsPath = "";
        private string _loadSel = "";          // the loadout last clicked (the Overwrite / Delete buttons act on it)
        private string _activeLoadout = "";    // the loadout last loaded
        private string _confirmDelete = "";
        private int _loadFirst;
        private readonly Dictionary<string, string> _loadCountKey = new Dictionary<string, string>();
        private readonly Dictionary<string, int> _loadCount = new Dictionary<string, int>();

        private void SaveLoadouts()
        {
            try { LoadoutStore.Save(_loadoutsPath, _loadouts); }
            catch (Exception e) { LoggerInstance.Warning("Could not save loadouts: " + e.Message); Toast("Could not save the loadout file: " + e.Message); }
            _loadCountKey.Clear(); _loadCount.Clear();
        }

        private Loadout FindLoadout(string name)
        {
            return _loadouts.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }

        private void SaveCurrentAs(string rawName)
        {
            string name = LoadoutStore.CleanName(rawName);
            if (name.Length == 0) { Toast("Type a name for the loadout first (click the Name box, then type)."); return; }
            var lo = FindLoadout(name);
            bool updated = lo != null;
            if (lo == null) { lo = new Loadout { Name = name }; _loadouts.Add(lo); }
            lo.Lines = S.FilterLines();
            _loadouts = _loadouts.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            _loadSel = lo.Name; _activeLoadout = lo.Name; _confirmDelete = "";
            SaveLoadouts();
            Toast((updated ? "Loadout updated: " : "Loadout saved: ") + lo.Name);
        }

        private void LoadLoadout(Loadout lo)
        {
            S.CopyFiltersFrom(Settings.FromFilterLines(lo.Lines));
            _rowCache.Clear(); _rowKey.Clear(); _labelCache.Clear();
            _loadSel = lo.Name; _activeLoadout = lo.Name; _confirmDelete = "";
            Recount();
            SaveSettings();
            _pendingApply = true; _pendingApplyAfterClose = false;
            Toast("Loadout loaded: " + lo.Name + (_tourActive ? "  (applying to your Tour...)" : "  (it applies when a Tour starts)"));
        }

        private string LoadoutCountText(Loadout lo)
        {
            if (!Lib.IndexDone) return "?";
            string key = Lib.Songs.Count + "|" + _resolved + "|" + Lib.HashesDone + "|" + string.Join("\n", lo.Lines.ToArray());
            string old;
            if (_loadCountKey.TryGetValue(lo.Name, out old) && old == key) return _loadCount[lo.Name] < 0 ? "?" : _loadCount[lo.Name].ToString();
            var t = Settings.FromFilterLines(lo.Lines);
            bool notReady;
            var ids = SetlistIdsFor(t, out notReady);
            int n = -1;
            if (!notReady)
            {
                n = 0;
                foreach (var s in Lib.Songs) if (Lib.Passes(s, t, ids)) n++;
            }
            _loadCountKey[lo.Name] = key; _loadCount[lo.Name] = n;
            return n < 0 ? "?" : n.ToString();
        }

        private static string Brief(IEnumerable<string> items, Func<string, string> f)
        {
            var all = items.Select(f).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            if (all.Count == 0) return "";
            string s = string.Join(", ", all.Take(5).ToArray());
            if (all.Count > 5) s += "  ... +" + (all.Count - 5) + " more";
            return s;
        }

        private string LoadoutSummary(Loadout lo)
        {
            var t = Settings.FromFilterLines(lo.Lines);
            var sb = new System.Text.StringBuilder();
            sb.Append(lo.Name + "   (" + LoadoutCountText(lo) + " songs match)\n\n");
            if (t.Artists.Count > 0) sb.Append("Artists (" + t.Artists.Count + "): " + Brief(t.Artists, Library.ArtistLabel) + "\n");
            if (t.Genres.Count > 0) sb.Append("Genres (" + t.Genres.Count + "): " + Brief(t.Genres, x => x) + "\n");
            if (t.Years.Count > 0) sb.Append("Years (" + t.Years.Count + "): " + Brief(t.Years, x => x) + "\n");
            if (t.Decades.Count > 0) sb.Append("Decades (" + t.Decades.Count + "): " + Brief(t.Decades, x => x) + "\n");
            if (t.Sources.Count > 0) sb.Append("Sources (" + t.Sources.Count + "): " + Brief(t.Sources, x => x) + "\n");
            if (t.Setlists.Count > 0) sb.Append("Setlists (" + t.Setlists.Count + "): " + Brief(t.Setlists, x => x) + "\n");
            if (t.Combos.Count > 0) sb.Append("Combos (" + t.Combos.Count + "): " + Brief(t.Combos, Library.ComboText) + "\n");
            if (t.AllowLead || t.AllowBass) sb.Append("Needs: " + (t.AllowLead ? "guitar" : "") + (t.AllowLead && t.AllowBass ? " or " : "") + (t.AllowBass ? "bass" : "") + "\n");
            if (t.BandActive) sb.Append("Difficulty: " + t.BandMin.ToString("0.0") + " - " + t.BandMax.ToString("0.0") + "\n");
            sb.Append("Repeat songs: " + (t.Repeat ? "ON" : "OFF") + "    Fallback pool: " + t.MinPool + "\n");
            if (t.Artists.Count + t.Genres.Count + t.Years.Count + t.Decades.Count + t.Sources.Count + t.Setlists.Count + t.Combos.Count == 0)
                sb.Append("\n(No picks: every song that passes the parts and difficulty rules is in the pool.)");
            return sb.ToString();
        }

        private void DrawLoadouts(Rect area)
        {
            GUI.Label(new Rect(area.x, area.y, area.width, 44f),
                "A loadout remembers everything you picked: artists, genres, years, decades, sources, combos, setlists, parts, difficulty and the options. "
                + "Name it and save it. Click a loadout in the list to load it and apply it straight away.");

            string q = _search[11] ?? "";
            bool typing = _typingTab == 11;
            if (GUI.Button(new Rect(area.x, area.y + 48f, 360f, 28f), "Name: " + q + (typing ? "|" : (q.Length == 0 ? "     (click, then type a name)" : ""))))
                _typingTab = typing ? -1 : 11;
            if (GUI.Button(new Rect(area.x + 366f, area.y + 48f, 70f, 28f), "Clear")) _search[11] = "";
            if (GUI.Button(new Rect(area.x + 442f, area.y + 48f, 290f, 28f), "Save my current picks as this loadout"))
            { SaveCurrentAs(q); _typingTab = -1; }

            float half = (area.width - 10f) / 2f;
            float top = area.y + 84f, listH = area.height - 84f - 38f;
            var labels = _loadouts.Select(l => l.Name + "   (" + LoadoutCountText(l) + " songs)").ToList();
            if (labels.Count == 0)
                GUI.Label(new Rect(area.x, top, half, 80f), "No loadouts yet.\nPick what you want on the other tabs, type a name above and press Save.");
            DrawRows(new Rect(area.x, top, half, listH), labels,
                i => _loadouts[i].Name.Equals(_activeLoadout, StringComparison.OrdinalIgnoreCase),
                i => LoadLoadout(_loadouts[i]),
                ref _loadFirst, 1, 1);

            var pane = new Rect(area.x + half + 10f, top, half, listH);
            GUI.Box(pane, "");
            var sel = FindLoadout(_loadSel);
            GUI.Label(new Rect(pane.x + 6f, pane.y + 4f, pane.width - 12f, pane.height - 8f),
                sel == null ? "Click a loadout to load it. Its contents show here." : LoadoutSummary(sel));

            float by = area.y + area.height - 32f;
            if (GUI.Button(new Rect(area.x, by, 330f, 30f), "Overwrite the selected loadout with my current picks"))
            {
                if (sel == null) Toast("Click a loadout in the list first.");
                else SaveCurrentAs(sel.Name);
            }
            bool confirm = sel != null && _confirmDelete.Equals(sel.Name, StringComparison.OrdinalIgnoreCase);
            if (GUI.Button(new Rect(area.x + 340f, by, 250f, 30f), confirm ? "Click again to really delete" : "Delete the selected loadout"))
            {
                if (sel == null) Toast("Click a loadout in the list first.");
                else if (!confirm) _confirmDelete = sel.Name;
                else
                {
                    _loadouts.Remove(sel); _confirmDelete = "";
                    if (_activeLoadout.Equals(sel.Name, StringComparison.OrdinalIgnoreCase)) _activeLoadout = "";
                    _loadSel = ""; SaveLoadouts(); Toast("Loadout deleted: " + sel.Name);
                }
            }
            GUI.Label(new Rect(area.x + 600f, by + 4f, area.width - 600f, 26f), "Saved in UserData\\StageTourTourFilter.loadouts.txt");
        }

        private string _setFocus = "";

        private void DrawSetlists(Rect area)
        {
            GUI.Label(new Rect(area.x, area.y, area.width, 44f),
                "Clone Hero setlists. Copy .setlist files into  UserData\\Setlists  (or set SetlistFolder in the ini). Tick as many as you like: their songs ADD to the pool "
                + "(together with your tab picks and combos). Only songs from your custom song folders can be in a setlist.");
            string status = Lib.HashesDone ? "Song matching: done" : (Lib.HashesRunning ? "Matching songs... " + Lib.HashedFiles + " chart files read" : "Song matching: not started");
            GUI.Label(new Rect(area.x, area.y + 46f, 420f, 24f), status);
            if (GUI.Button(new Rect(area.x + 430f, area.y + 44f, 150f, 26f), "Rescan setlists")) { _setlistScanDone = false; _resolved = false; ScanSetlists(); }
            if (GUI.Button(new Rect(area.x + 586f, area.y + 44f, 150f, 26f), "Clear picks")) { S.Setlists.Clear(); Changed(); }

            float half = (area.width - 10f) / 2f;
            var labels = new List<string>();
            foreach (var sl in Lib.Setlists)
                labels.Add(sl.Name + (_resolved ? "   (" + sl.Found + " of " + sl.Hashes.Count + " songs found)" : "   (" + sl.Hashes.Count + " songs)"));
            if (labels.Count == 0) GUI.Label(new Rect(area.x, area.y + 80f, half, 60f), "No .setlist files found yet. Put them in UserData\\Setlists, then press Rescan setlists.");
            DrawRows(new Rect(area.x, area.y + 78f, half, area.height - 80f), labels,
                i => S.Setlists.Contains(Lib.Setlists[i].Name),
                i => { string n = Lib.Setlists[i].Name; if (!S.Setlists.Remove(n)) S.Setlists.Add(n); _setFocus = n; Changed(); },
                ref _setFirst, 1, 0);

            var pane = new Rect(area.x + half + 10f, area.y + 78f, half, area.height - 80f);
            var sel = Lib.Setlists.FirstOrDefault(x => x.Name.Equals(_setFocus, StringComparison.OrdinalIgnoreCase));
            var sb = new System.Text.StringBuilder();
            if (sel == null) sb.Append("Click a setlist on the left to tick it and see its songs here.");
            else if (!_resolved) sb.Append("Waiting for song matching to finish...");
            else
            {
                sb.Append(sel.Name + ": " + sel.Found + " of " + sel.Hashes.Count + " songs found in your library:\n");
                foreach (var s in Lib.Songs.Where(x => sel.Ids.Contains(x.Id)).Take(16))
                    sb.Append("  - " + (s.Artists.Length > 0 ? s.Artists[0] + " - " : "") + s.Title + "\n");
                if (sel.Found < sel.Hashes.Count) sb.Append("\nSongs not found are skipped (their chart file may have changed, or they are not in your custom song folders).");
            }
            GUI.Box(pane, "");
            GUI.Label(new Rect(pane.x + 6f, pane.y + 4f, pane.width - 12f, pane.height - 8f), sb.ToString());
        }
    }
}
