using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace StageTourTourFilter
{
    // Read-only helper for fixing a Cheat Engine table. It looks at the game's own memory (this process only), writes
    // what it finds to a text file and changes nothing: it follows the pointer chains of an old table step by step,
    // lists the fields (with their offsets) of the live Tour / Campaign objects, and finds where GameAssembly.dll
    // keeps the pointers to those classes, so a table for THIS build of the game can be rebuilt.
    internal static class CheatProbe
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MBI
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public ushort PartitionId;
            public IntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        [DllImport("kernel32.dll")]
        private static extern UIntPtr VirtualQuery(IntPtr lpAddress, out MBI lpBuffer, UIntPtr dwLength);

        private const string GA = "GameAssembly.dll";
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_class_get_name(IntPtr klass);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_class_get_namespace(IntPtr klass);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_class_get_fields(IntPtr klass, ref IntPtr iter);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_class_get_parent(IntPtr klass);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_field_get_name(IntPtr field);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_field_get_offset(IntPtr field);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern int il2cpp_field_get_flags(IntPtr field);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_field_get_type(IntPtr field);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_type_get_name(IntPtr type);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_domain_get();
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_domain_get_assemblies(IntPtr domain, ref UIntPtr size);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_assembly_get_image(IntPtr assembly);
        [DllImport(GA, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr il2cpp_class_from_name(IntPtr image, [MarshalAs(UnmanagedType.LPStr)] string ns, [MarshalAs(UnmanagedType.LPStr)] string name);

        // ---------- safe memory access (never touches an address that is not readable) ----------
        private static bool Readable(IntPtr addr, int len)
        {
            long a = addr.ToInt64();
            if (a < 0x10000) return false;
            MBI m;
            if (VirtualQuery(addr, out m, (UIntPtr)(uint)Marshal.SizeOf(typeof(MBI))) == UIntPtr.Zero) return false;
            if (m.State != 0x1000) return false;                 // MEM_COMMIT
            if ((m.Protect & 0x101) != 0) return false;          // PAGE_NOACCESS / PAGE_GUARD
            if ((m.Protect & 0xCE) == 0) return false;           // not readable
            long end = m.BaseAddress.ToInt64() + m.RegionSize.ToInt64();
            return a + len <= end;
        }

        private static bool ReadPtr(IntPtr addr, out IntPtr value)
        {
            value = IntPtr.Zero;
            if (!Readable(addr, 8)) return false;
            value = Marshal.ReadIntPtr(addr);
            return true;
        }

        private static string Str(IntPtr p)
        {
            try { return p == IntPtr.Zero || !Readable(p, 2) ? "" : Marshal.PtrToStringAnsi(p) ?? ""; }
            catch { return ""; }
        }

        private static bool LooksLikeClass(IntPtr k, out string name, out string ns)
        {
            name = ""; ns = "";
            IntPtr namePtr, nsPtr;
            if (!Readable(k, 0x28)) return false;
            if (!ReadPtr(new IntPtr(k.ToInt64() + 0x10), out namePtr) || namePtr == IntPtr.Zero || !Readable(namePtr, 2)) return false;
            byte b = Marshal.ReadByte(namePtr);
            if (!((b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || b == '_' || b == '<')) return false;
            name = Str(namePtr);
            if (ReadPtr(new IntPtr(k.ToInt64() + 0x18), out nsPtr)) ns = Str(nsPtr);
            return name.Length > 0 && name.Length < 200;
        }

        private static bool LooksLikeObject(IntPtr p, out IntPtr klass, out string name, out string ns)
        {
            klass = IntPtr.Zero; name = ""; ns = "";
            if (!Readable(p, 0x10)) return false;
            if (!ReadPtr(p, out klass) || klass == IntPtr.Zero) return false;
            return LooksLikeClass(klass, out name, out ns);
        }

        private static string Hex(IntPtr p) { return "0x" + p.ToInt64().ToString("X"); }
        private static IntPtr Add(IntPtr p, long off) { return new IntPtr(p.ToInt64() + off); }

        // ---------- class layout dump ----------
        private static bool Skip(string ns, string name)
        {
            return ns.StartsWith("System") || ns.StartsWith("UnityEngine") || ns.StartsWith("TMPro") || ns.StartsWith("Unity")
                || ns.StartsWith("Il2Cpp") || ns.StartsWith("Cpp2IL") || name == "String";
        }

        private static string FieldValue(string typeName, IntPtr addr, out IntPtr asPtr)
        {
            asPtr = IntPtr.Zero;
            if (!Readable(addr, 8)) return "(unreadable)";
            switch (typeName)
            {
                case "System.Int32": return Marshal.ReadInt32(addr).ToString();
                case "System.UInt32": return ((uint)Marshal.ReadInt32(addr)).ToString();
                case "System.Int64": return Marshal.ReadInt64(addr).ToString();
                case "System.UInt64": return ((ulong)Marshal.ReadInt64(addr)).ToString();
                case "System.Int16": return Marshal.ReadInt16(addr).ToString();
                case "System.Byte": return Marshal.ReadByte(addr).ToString();
                case "System.Boolean": return Marshal.ReadByte(addr) != 0 ? "true" : "false";
                case "System.Single": return BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(addr)), 0).ToString("0.###");
                case "System.Double": return BitConverter.Int64BitsToDouble(Marshal.ReadInt64(addr)).ToString("0.###");
            }
            asPtr = Marshal.ReadIntPtr(addr);
            return "";
        }

        private static void DumpClass(StringBuilder sb, IntPtr klass, IntPtr instance, bool statics, int depth, string indent, HashSet<long> seen)
        {
            IntPtr baseAddr = instance;
            if (statics)
            {
                IntPtr sf;
                if (!ReadPtr(Add(klass, 0xB8), out sf) || sf == IntPtr.Zero) { sb.AppendLine(indent + "(no static fields)"); return; }
                baseAddr = sf;
                sb.AppendLine(indent + "static fields at " + Hex(sf));
            }
            int shown = 0;
            for (IntPtr k = klass; k != IntPtr.Zero && shown < 160; k = SafeParent(k))
            {
                string kn, kns;
                if (!LooksLikeClass(k, out kn, out kns)) break;
                if (k != klass) sb.AppendLine(indent + "-- inherited from " + (kns.Length > 0 ? kns + "." : "") + kn);
                IntPtr iter = IntPtr.Zero, f;
                while ((f = il2cpp_class_get_fields(k, ref iter)) != IntPtr.Zero && shown < 160)
                {
                    int flags = il2cpp_field_get_flags(f);
                    bool isStatic = (flags & 0x10) != 0;
                    if ((flags & 0x40) != 0) continue;                     // const: no storage
                    if (isStatic != statics) continue;
                    long off = il2cpp_field_get_offset(f).ToInt64();
                    string fname = Str(il2cpp_field_get_name(f));
                    string tname = Str(il2cpp_type_get_name(il2cpp_field_get_type(f)));
                    IntPtr addr = Add(baseAddr, off);
                    IntPtr asPtr;
                    string val = FieldValue(tname, addr, out asPtr);
                    shown++;
                    if (val.Length > 0) { sb.AppendLine(indent + "+0x" + off.ToString("X") + "  " + tname + "  " + fname + " = " + val); continue; }

                    // a reference (or an inline struct we do not read)
                    IntPtr ok; string on, ons;
                    if (asPtr != IntPtr.Zero && LooksLikeObject(asPtr, out ok, out on, out ons))
                    {
                        sb.AppendLine(indent + "+0x" + off.ToString("X") + "  " + tname + "  " + fname + " -> " + Hex(asPtr) + "  [" + (ons.Length > 0 ? ons + "." : "") + on + "]");
                        if (depth > 0 && !Skip(ons, on) && seen.Add(asPtr.ToInt64()))
                            DumpClass(sb, ok, asPtr, false, depth - 1, indent + "      ", seen);
                    }
                    else sb.AppendLine(indent + "+0x" + off.ToString("X") + "  " + tname + "  " + fname + (asPtr == IntPtr.Zero ? " = null/struct" : " = " + Hex(asPtr)));
                }
            }
        }

        private static IntPtr SafeParent(IntPtr k)
        {
            try { return il2cpp_class_get_parent(k); } catch { return IntPtr.Zero; }
        }

        // ---------- following an old Cheat Engine pointer chain ----------
        // CE semantics: p = [GameAssembly+RVA]; for each offset except the last: p = [p + offset]; the value lives at p + lastOffset.
        private static void WalkChain(StringBuilder sb, string label, IntPtr slotAddr, long[] offs)
        {
            sb.AppendLine("Chain: " + label);
            IntPtr p;
            if (!ReadPtr(slotAddr, out p)) { sb.AppendLine("  base slot " + Hex(slotAddr) + " is not readable"); return; }
            sb.AppendLine("  [base] = " + Hex(p) + Describe(p));
            for (int i = 0; i < offs.Length - 1; i++)
            {
                IntPtr next;
                IntPtr at = Add(p, offs[i]);
                if (p == IntPtr.Zero || !ReadPtr(at, out next)) { sb.AppendLine("  step " + (i + 1) + ": [" + Hex(p) + " + 0x" + offs[i].ToString("X") + "] cannot be read -> chain is broken here"); return; }
                p = next;
                sb.AppendLine("  step " + (i + 1) + ": [+0x" + offs[i].ToString("X") + "] = " + Hex(p) + Describe(p));
                if (p == IntPtr.Zero) { sb.AppendLine("  null -> chain is broken here (this object does not exist right now)"); return; }
            }
            IntPtr fin = Add(p, offs[offs.Length - 1]);
            if (Readable(fin, 4)) sb.AppendLine("  final: " + Hex(fin) + " (+0x" + offs[offs.Length - 1].ToString("X") + ") as Int32 = " + Marshal.ReadInt32(fin));
            else sb.AppendLine("  final address " + Hex(fin) + " cannot be read");
        }

        private static string Describe(IntPtr p)
        {
            IntPtr k; string n, ns;
            if (LooksLikeObject(p, out k, out n, out ns)) return "   [object of class " + (ns.Length > 0 ? ns + "." : "") + n + "]";
            if (LooksLikeClass(p, out n, out ns)) return "   [CLASS " + (ns.Length > 0 ? ns + "." : "") + n + "]";
            return "";
        }

        // ---------- where does GameAssembly.dll keep the pointers to these classes? ----------
        private static void FindSlots(StringBuilder sb, ProcessModule mod, Dictionary<string, IntPtr> targets)
        {
            long start = mod.BaseAddress.ToInt64(), end = start + mod.ModuleMemorySize;
            var hits = new Dictionary<string, List<long>>();
            foreach (var kv in targets) hits[kv.Key] = new List<long>();
            var buf = new byte[1 << 20];
            long addr = start;
            while (addr < end)
            {
                MBI m;
                if (VirtualQuery(new IntPtr(addr), out m, (UIntPtr)(uint)Marshal.SizeOf(typeof(MBI))) == UIntPtr.Zero) break;
                long rs = m.RegionSize.ToInt64(), rb = m.BaseAddress.ToInt64();
                bool ok = m.State == 0x1000 && (m.Protect & 0x101) == 0 && (m.Protect & 0x0E) != 0 && (m.Protect & 0xF0) == 0;      // readable data, not code
                if (ok)
                {
                    long pos = Math.Max(rb, start), stop = Math.Min(rb + rs, end);
                    while (pos < stop)
                    {
                        int n = (int)Math.Min(buf.Length, stop - pos);
                        n &= ~7;
                        if (n <= 0) break;
                        try { Marshal.Copy(new IntPtr(pos), buf, 0, n); } catch { break; }
                        for (int i = 0; i + 8 <= n; i += 8)
                        {
                            long v = BitConverter.ToInt64(buf, i);
                            if (v < 0x10000) continue;
                            foreach (var kv in targets)
                                if (v == kv.Value.ToInt64() && hits[kv.Key].Count < 10) hits[kv.Key].Add(pos + i - start);
                        }
                        pos += n;
                    }
                }
                addr = rb + rs;
                if (rs <= 0) break;
            }
            foreach (var kv in hits)
            {
                sb.Append("  " + kv.Key + " class pointer " + Hex(targets[kv.Key]) + " is stored at GameAssembly.dll+");
                if (kv.Value.Count == 0) sb.AppendLine("(not found)");
                else sb.AppendLine(string.Join("  or  +", kv.Value.ConvertAll(x => x.ToString("X8")).ToArray()));
            }
        }

        public static IntPtr ClassFromName(string ns, string name)
        {
            try
            {
                IntPtr dom = il2cpp_domain_get();
                UIntPtr size = UIntPtr.Zero;
                IntPtr arr = il2cpp_domain_get_assemblies(dom, ref size);
                int n = (int)size.ToUInt64();
                for (int i = 0; i < n; i++)
                {
                    IntPtr asm = Marshal.ReadIntPtr(arr, i * IntPtr.Size);
                    IntPtr img = il2cpp_assembly_get_image(asm);
                    IntPtr k = il2cpp_class_from_name(img, ns, name);
                    if (k != IntPtr.Zero) return k;
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        public static string Run(string outPath, Dictionary<string, IntPtr> classes, Dictionary<string, IntPtr> objects)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Stage Tour cheat probe  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("(read-only; nothing in the game was changed)");
            sb.AppendLine();
            try
            {
                ProcessModule ga = null;
                foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
                    if (m.ModuleName.Equals("GameAssembly.dll", StringComparison.OrdinalIgnoreCase)) { ga = m; break; }
                if (ga == null) { sb.AppendLine("GameAssembly.dll not found in this process."); File.WriteAllText(outPath, sb.ToString()); return "Cheat probe: GameAssembly.dll not found."; }
                var fi = new FileInfo(ga.FileName);
                sb.AppendLine("GameAssembly.dll base " + Hex(ga.BaseAddress) + ", size " + ga.ModuleMemorySize + " bytes");
                sb.AppendLine("File: " + ga.FileName);
                sb.AppendLine("File size " + fi.Length + ", last written " + fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine();

                // 1) the old table
                sb.AppendLine("=== 1. The old table's pointer chains ===");
                IntPtr slot = Add(ga.BaseAddress, 0x07B7F820);
                IntPtr sv;
                if (ReadPtr(slot, out sv)) sb.AppendLine("GameAssembly.dll+07B7F820 holds " + Hex(sv) + Describe(sv));
                else sb.AppendLine("GameAssembly.dll+07B7F820 is not readable");
                WalkChain(sb, "Tour Mode Stars   (offsets B8,40,40,10,18,6C)", slot, new long[] { 0xB8, 0x40, 0x40, 0x10, 0x18, 0x6C });
                WalkChain(sb, "Green Charm       (offsets B8,40,40,10,18,78,24)", slot, new long[] { 0xB8, 0x40, 0x40, 0x10, 0x18, 0x78, 0x24 });
                WalkChain(sb, "Orange Charm      (offsets B8,40,40,10,18,78,34)", slot, new long[] { 0xB8, 0x40, 0x40, 0x10, 0x18, 0x78, 0x34 });
                sb.AppendLine();

                // 2) live objects
                sb.AppendLine("=== 2. Live objects (what the game has in memory right now) ===");
                var targets = new Dictionary<string, IntPtr>();
                foreach (var kv in classes) if (kv.Value != IntPtr.Zero) targets[kv.Key] = kv.Value;
                foreach (var kv in objects)
                {
                    sb.AppendLine("--- " + kv.Key + " object at " + Hex(kv.Value) + " ---");
                    IntPtr k; string n, ns;
                    if (kv.Value != IntPtr.Zero && LooksLikeObject(kv.Value, out k, out n, out ns))
                    {
                        sb.AppendLine("class " + (ns.Length > 0 ? ns + "." : "") + n + " at " + Hex(k));
                        targets[kv.Key + "(object class)"] = k;
                        var seen = new HashSet<long>(); seen.Add(kv.Value.ToInt64());
                        DumpClass(sb, k, kv.Value, false, 3, "  ", seen);
                    }
                    else sb.AppendLine("(not available right now: start or continue a Tour first, then press F10 again)");
                    sb.AppendLine();
                }

                // 3) static fields of the class that holds the globals
                sb.AppendLine("=== 3. Static fields ===");
                foreach (var kv in targets)
                {
                    if (kv.Key.EndsWith("(object class)")) continue;
                    sb.AppendLine("--- " + kv.Key + " class at " + Hex(kv.Value) + " ---");
                    var seen = new HashSet<long>();
                    DumpClass(sb, kv.Value, IntPtr.Zero, true, 2, "  ", seen);
                    sb.AppendLine();
                }

                // 4) where GameAssembly.dll stores those class pointers
                sb.AppendLine("=== 4. Pointer slots inside GameAssembly.dll (for a new table's base address) ===");
                FindSlots(sb, ga, targets);
            }
            catch (Exception e) { sb.AppendLine("PROBE ERROR: " + e.GetType().Name + ": " + e.Message); }
            File.WriteAllText(outPath, sb.ToString());
            return "Cheat probe written to " + outPath;
        }


        // ---------- field access by NAME (offsets are looked up in the running game, so a game update cannot break them) ----------
        private static readonly Dictionary<string, long> _offCache = new Dictionary<string, long>();

        internal static bool ObjClass(IntPtr obj, out IntPtr klass)
        {
            klass = IntPtr.Zero;
            return obj != IntPtr.Zero && Readable(obj, 0x10) && ReadPtr(obj, out klass) && klass != IntPtr.Zero;
        }

        internal static string ObjClassName(IntPtr obj)
        {
            IntPtr k; string n, ns;
            if (!ObjClass(obj, out k) || !LooksLikeClass(k, out n, out ns)) return "";
            return n;
        }

        internal static long FieldOff(IntPtr klass, string name)
        {
            string key = klass.ToInt64().ToString("X") + ":" + name;
            long cached;
            if (_offCache.TryGetValue(key, out cached)) return cached;
            long found = -1;
            for (IntPtr k = klass; k != IntPtr.Zero && found < 0; k = SafeParent(k))
            {
                string kn, kns;
                if (!LooksLikeClass(k, out kn, out kns)) break;
                IntPtr iter = IntPtr.Zero, f;
                while ((f = il2cpp_class_get_fields(k, ref iter)) != IntPtr.Zero)
                {
                    int flags = il2cpp_field_get_flags(f);
                    if ((flags & 0x10) != 0 || (flags & 0x40) != 0) continue;
                    if (Str(il2cpp_field_get_name(f)) == name) { found = il2cpp_field_get_offset(f).ToInt64(); break; }
                }
            }
            _offCache[key] = found;
            return found;
        }

        private static bool FieldAddr(IntPtr obj, string name, int size, out IntPtr addr)
        {
            addr = IntPtr.Zero;
            IntPtr k;
            if (!ObjClass(obj, out k)) return false;
            long o = FieldOff(k, name);
            if (o < 0) return false;
            addr = Add(obj, o);
            return Readable(addr, size);
        }

        internal static bool ObjField(IntPtr obj, string name, out IntPtr val)
        {
            val = IntPtr.Zero;
            IntPtr a;
            if (!FieldAddr(obj, name, 8, out a)) return false;
            return ReadPtr(a, out val) && val != IntPtr.Zero;
        }

        internal static bool ReadSized(IntPtr obj, string name, int size, out long v)
        {
            v = 0;
            IntPtr a;
            if (!FieldAddr(obj, name, size, out a)) return false;
            if (size == 1) v = Marshal.ReadByte(a);
            else if (size == 2) v = (ushort)Marshal.ReadInt16(a);
            else if (size == 4) v = (uint)Marshal.ReadInt32(a);
            else v = Marshal.ReadInt64(a);
            return true;
        }

        internal static bool WriteSized(IntPtr obj, string name, int size, long v)
        {
            IntPtr a;
            if (!FieldAddr(obj, name, size, out a)) return false;
            try
            {
                if (size == 1) Marshal.WriteByte(a, (byte)v);
                else if (size == 2) Marshal.WriteInt16(a, (short)v);
                else if (size == 4) Marshal.WriteInt32(a, (int)v);
                else Marshal.WriteInt64(a, v);
                return true;
            }
            catch { return false; }
        }

        // ---------- gameplay probe (F11): live objects of the song session, crowd energy and Octane meter ----------
        private static void FindSlotsFast(StringBuilder sb, ProcessModule mod, Dictionary<long, string> targets)
        {
            long start = mod.BaseAddress.ToInt64(), end = start + mod.ModuleMemorySize;
            var hits = new Dictionary<string, List<long>>();
            foreach (var n in targets.Values) hits[n] = new List<long>();
            var buf = new byte[1 << 20];
            long addr = start;
            while (addr < end)
            {
                MBI m;
                if (VirtualQuery(new IntPtr(addr), out m, (UIntPtr)(uint)Marshal.SizeOf(typeof(MBI))) == UIntPtr.Zero) break;
                long rs = m.RegionSize.ToInt64(), rb = m.BaseAddress.ToInt64();
                bool ok = m.State == 0x1000 && (m.Protect & 0x101) == 0 && (m.Protect & 0x0E) != 0 && (m.Protect & 0xF0) == 0;
                if (ok)
                {
                    long pos = Math.Max(rb, start), stop = Math.Min(rb + rs, end);
                    while (pos < stop)
                    {
                        int n = (int)Math.Min(buf.Length, stop - pos);
                        n &= ~7;
                        if (n <= 0) break;
                        try { Marshal.Copy(new IntPtr(pos), buf, 0, n); } catch { break; }
                        for (int i = 0; i + 8 <= n; i += 8)
                        {
                            long v = BitConverter.ToInt64(buf, i);
                            if (v < 0x10000) continue;
                            string name;
                            if (targets.TryGetValue(v, out name) && hits[name].Count < 6) hits[name].Add(pos + i - start);
                        }
                        pos += n;
                    }
                }
                addr = rb + rs;
                if (rs <= 0) break;
            }
            foreach (var kv in hits)
            {
                if (kv.Value.Count == 0) continue;
                sb.AppendLine("  " + kv.Key + " class pointer is stored at GameAssembly.dll+" + string.Join("  or  +", kv.Value.ConvertAll(x => x.ToString("X8")).ToArray()));
            }
        }

        public static string RunGameplay(string outPath, string typeReport, List<KeyValuePair<string, IntPtr>> classes, List<KeyValuePair<string, IntPtr>> instances, HashSet<string> deep)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Stage Tour gameplay probe  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("(read-only; nothing in the game was changed)");
            sb.AppendLine();
            try
            {
                ProcessModule ga = null;
                foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
                    if (m.ModuleName.Equals("GameAssembly.dll", StringComparison.OrdinalIgnoreCase)) { ga = m; break; }
                if (ga != null) sb.AppendLine("GameAssembly.dll base " + Hex(ga.BaseAddress) + ", last written " + new FileInfo(ga.FileName).LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine();
                sb.AppendLine("=== 1. Candidate classes found by name ===");
                sb.AppendLine(typeReport);
                sb.AppendLine();

                sb.AppendLine("=== 2. Live objects right now (" + instances.Count + ") ===");
                var targets = new Dictionary<long, string>();
                foreach (var kv in classes) if (kv.Value != IntPtr.Zero && !targets.ContainsKey(kv.Value.ToInt64())) targets[kv.Value.ToInt64()] = kv.Key;
                foreach (var kv in instances)
                {
                    sb.AppendLine("--- " + kv.Key + " object at " + Hex(kv.Value) + " ---");
                    IntPtr k; string n, ns;
                    if (kv.Value != IntPtr.Zero && LooksLikeObject(kv.Value, out k, out n, out ns))
                    {
                        sb.AppendLine("class " + (ns.Length > 0 ? ns + "." : "") + n + " at " + Hex(k));
                        var seen = new HashSet<long>(); seen.Add(kv.Value.ToInt64());
                        string bl = kv.Key; int hi = bl.IndexOf(" #"); if (hi > 0) bl = bl.Substring(0, hi);
                        DumpClass(sb, k, kv.Value, false, (deep != null && deep.Contains(bl)) ? 4 : 2, "  ", seen);
                    }
                    else sb.AppendLine("(not readable)");
                    sb.AppendLine();
                }

                sb.AppendLine("=== 3. Static fields of the candidate classes ===");
                foreach (var kv in classes)
                {
                    if (kv.Value == IntPtr.Zero) continue;
                    IntPtr sf;
                    if (!ReadPtr(Add(kv.Value, 0xB8), out sf) || sf == IntPtr.Zero) continue;
                    var seen = new HashSet<long>();
                    var tmp = new StringBuilder();
                    DumpClass(tmp, kv.Value, IntPtr.Zero, true, 1, "  ", seen);
                    if (tmp.ToString().Contains("+0x"))
                    {
                        sb.AppendLine("--- " + kv.Key + " class at " + Hex(kv.Value) + " ---");
                        sb.Append(tmp.ToString());
                        sb.AppendLine();
                    }
                }

                sb.AppendLine("=== 4. Where GameAssembly.dll keeps the class pointers ===");
                if (ga != null) FindSlotsFast(sb, ga, targets);
            }
            catch (Exception e) { sb.AppendLine("PROBE ERROR: " + e.GetType().Name + ": " + e.Message); }
            File.WriteAllText(outPath, sb.ToString());
            return "Gameplay probe written to " + outPath;
        }
    }
}
