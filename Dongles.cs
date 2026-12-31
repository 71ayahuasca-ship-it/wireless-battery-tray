// Battery readers for 2.4 GHz receivers (and USB-cable mode) of mice, keyboards and headsets.
// Every request here only asks for a status; nothing changes a device's settings.
// Devices are matched by USB vendor/product id first, so unknown hardware is never probed.
// Protocol sources are listed in README.md (Credits).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace DeviceBattery
{
    // ------------------------------------------------------------- HID access
    // Buffers always start with the report id (0 when the device has none).
    interface IHidPort : IDisposable
    {
        bool Write(params byte[] report);
        byte[] Read(int timeoutMs);               // null on timeout
        bool SetFeature(byte[] report);
        bool GetFeature(byte[] report);           // report[0] = id on entry
    }

    class HidColl
    {
        public string Path = "", Product = "", Group = "";
        public int Vid, Pid, Iface = -1, Page, Usage, In, Out, Feat;
        public Func<bool, IHidPort> Opener = null;       // set by the tests; argument: feature reports only
        public IHidPort Open(bool featureOnly) { return Opener != null ? Opener(featureOnly) : HidPort.Open(this, featureOnly); }
    }

    class HidPort : IHidPort
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string n, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);
        [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int n);
        [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int n);

        public static StringBuilder Trace;        // filled only while writing a device report
        static void Log(string what, byte[] b) { if (Trace != null) Trace.AppendLine("    " + what + " " + BitConverter.ToString(b, 0, Math.Min(b.Length, 24)).Replace('-', ' ')); }

        readonly SafeFileHandle h; readonly FileStream fs; readonly int inLen, outLen;
        IAsyncResult pending; byte[] buf;

        HidPort(SafeFileHandle handle, FileStream stream, HidColl c) { h = handle; fs = stream; inLen = c.In; outLen = c.Out; }

        public static IHidPort Open(HidColl c, bool featureOnly)
        {
            // mice and keyboards are opened by Windows itself; feature reports still work with no read/write access
            if (Trace != null) Trace.AppendLine(string.Format("  {0:X4}:{1:X4} mi{2} page {3:X4} usage {4:X}", c.Vid, c.Pid, c.Iface, c.Page, c.Usage));
            var h = CreateFileW(c.Path, featureOnly ? 0 : 0xC0000000, 3, IntPtr.Zero, 3, featureOnly ? 0u : 0x40000000u, IntPtr.Zero);
            if (h.IsInvalid) { if (Trace != null) Trace.AppendLine("    could not be opened"); h.Dispose(); return null; }
            try { return new HidPort(h, featureOnly ? null : new FileStream(h, FileAccess.ReadWrite, 1, true), c); }
            catch { h.Dispose(); return null; }
        }

        public bool Write(params byte[] report)
        {
            if (fs == null || outLen == 0 || report.Length > outLen) return false;
            var b = new byte[outLen]; Array.Copy(report, b, report.Length);
            Log("sent", b);
            try { fs.Write(b, 0, b.Length); return true; } catch (Exception e) { if (Trace != null) Trace.AppendLine("    write failed: " + e.GetType().Name); return false; }
        }

        public byte[] Read(int timeoutMs)
        {
            if (fs == null || inLen == 0) return null;
            try
            {
                if (pending == null) { buf = new byte[inLen]; pending = fs.BeginRead(buf, 0, inLen, null, null); }
                if (!pending.AsyncWaitHandle.WaitOne(Math.Max(0, timeoutMs))) return null;      // stays pending for the next call
                var ar = pending; pending = null;
                int n = fs.EndRead(ar);
                var r = new byte[n]; Array.Copy(buf, r, n);
                Log("got ", r);
                return r;
            }
            catch { pending = null; return null; }
        }

        public bool SetFeature(byte[] report) { bool ok = HidD_SetFeature(h, report, report.Length); Log(ok ? "set " : "set failed", report); return ok; }
        public bool GetFeature(byte[] report) { bool ok = HidD_GetFeature(h, report, report.Length); Log(ok ? "got " : "get failed", report); return ok; }
        public void Dispose() { try { if (fs != null) fs.Dispose(); } catch { } h.Dispose(); }
    }

    static class HidList
    {
        [StructLayout(LayoutKind.Sequential)]
        struct CAPS { public ushort Usage, UsagePage, In, Out, Feat; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] r; }
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ref CAPS c);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder s, int len);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string n, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);

        static readonly Dictionary<string, HidColl> cache = new Dictionary<string, HidColl>();

        // USB collections of the given vendors; each one is examined once and then remembered
        public static List<HidColl> Scan(ICollection<int> vendors)
        {
            var res = new List<HidColl>();
            var paths = G733Reader.Paths(p => { int v, d, i; return Ids(p, out v, out d, out i) && vendors.Contains(v); });
            foreach (var path in paths)
            {
                HidColl c;
                if (!cache.TryGetValue(path, out c)) { c = Examine(path); if (c == null) continue; cache[path] = c; }
                res.Add(c);
            }
            foreach (var gone in cache.Keys.Where(k => !paths.Contains(k)).ToList()) cache.Remove(gone);
            return res;
        }

        public static bool Ids(string path, out int vid, out int pid, out int iface)
        {
            vid = pid = 0; iface = -1;
            var m = Regex.Match(path, @"vid_([0-9a-f]{4})&pid_([0-9a-f]{4})(?:&mi_([0-9a-f]{2}))?", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            vid = Convert.ToInt32(m.Groups[1].Value, 16); pid = Convert.ToInt32(m.Groups[2].Value, 16);
            if (m.Groups[3].Success) iface = Convert.ToInt32(m.Groups[3].Value, 16);
            return true;
        }

        // collections of one USB interface share everything but the "colNN" part and the last instance number
        public static string GroupOf(string path)
        {
            var p = path.ToLowerInvariant().Split('#');
            if (p.Length < 3) return path;
            return Regex.Replace(p[1], @"&col[0-9a-f]+", "") + "#" + Regex.Replace(p[2], @"&[0-9a-f]+$", "");
        }

        static HidColl Examine(string path)
        {
            using (var h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                IntPtr pp;
                if (h.IsInvalid || !HidD_GetPreparsedData(h, out pp)) return null;
                var k = new CAPS(); HidP_GetCaps(pp, ref k); HidD_FreePreparsedData(pp);
                var name = new StringBuilder(128); HidD_GetProductString(h, name, 256);
                var c = new HidColl { Path = path, Product = name.ToString().Trim(), Group = GroupOf(path), Page = k.UsagePage, Usage = k.Usage, In = k.In, Out = k.Out, Feat = k.Feat };
                Ids(path, out c.Vid, out c.Pid, out c.Iface);
                return c;
            }
        }
    }

    // --------------------------------------------------------- all receivers
    static class Dongles
    {
        static readonly int[] Vendors = { 0x046D, 0x1532, 0x1038, 0x1B1C, 0x03F0, 0x3554, 0x373B, 0x3710, 0x258A, 0x3770 };
        static readonly Dictionary<string, KeyValuePair<DateTime, DeviceState>> last = new Dictionary<string, KeyValuePair<DateTime, DeviceState>>();

        public static List<DeviceState> Read() { return Read(HidList.Scan(Vendors)); }

        // everything needed to see why a receiver does or does not work; no serial numbers or addresses
        public static string Report()
        {
            var sb = new StringBuilder("USB receivers and devices of known brands:\r\n");
            foreach (var c in HidList.Scan(Vendors))
                sb.AppendLine(string.Format("  {0:X4}:{1:X4} mi{2} page {3:X4} usage {4:X} in {5} out {6} feature {7}  {8}", c.Vid, c.Pid, c.Iface, c.Page, c.Usage, c.In, c.Out, c.Feat, c.Product));
            sb.AppendLine("\r\nConversation with them:");
            HidPort.Trace = sb;
            List<DeviceState> l; try { l = Read(); } finally { HidPort.Trace = null; }
            sb.AppendLine("\r\nReadings:");
            foreach (var d in l) sb.AppendLine("  " + d.Name + "  " + d.Percent + "%" + (d.Charging ? " charging" : "") + (d.Connected ? "" : " (not connected)") + "  " + d.Note);
            return sb.ToString();
        }

        public static List<DeviceState> Read(List<HidColl> all)
        {
            var found = new List<DeviceState>();
            foreach (var reader in new Func<List<HidColl>, IEnumerable<DeviceState>>[] { Logitech.Read, Razer.Read, SteelSeries.Read, HyperX.Read, Corsair.Read, Compx.Read, Glorious.Read })
                try { found.AddRange(reader(all)); } catch { }

            // a mouse charging on its cable shows up twice (cable + receiver): keep the one that answered
            var res = new List<DeviceState>();
            foreach (var g in found.GroupBy(d => d.Key)) res.Add(g.OrderByDescending(d => d.Percent >= 0).ThenByDescending(d => d.Charging).First());
            foreach (var d in res) Remember(d, DateTime.Now);
            return res;
        }

        // A mouse with both radios uses one at a time: while it is on Bluetooth, its receiver row is left out.
        public static List<DeviceState> NotOnBluetooth(List<DeviceState> dongles, List<DeviceState> others)
        {
            var bt = others.Where(o => o.Connected && o.Key.StartsWith("bt:")).Select(o => Model(o.Name)).Where(n => n.Length >= 4).ToList();
            return dongles.Where(d => !bt.Any(n => n == Model(d.Name))).ToList();
        }
        static string Model(string name)
        {
            return Regex.Replace(name.ToLowerInvariant(), @"logitech|logi\b|razer|steelseries|hyperx|wireless|mouse|keyboard|[^a-z0-9]", "");
        }

        // a sleeping mouse does not answer, so its last reading is shown for a while
        public static void Remember(DeviceState d, DateTime now)
        {
            if (d.Percent >= 0) { last[d.Key] = new KeyValuePair<DateTime, DeviceState>(now, d); return; }
            KeyValuePair<DateTime, DeviceState> old;
            if (d.Glyph == Glyphs.Headphones) return;                // headsets say when they are off
            if (d.Charging || !last.TryGetValue(d.Key, out old) || (now - old.Key).TotalMinutes > 30) return;
            d.Connected = true; d.Percent = old.Value.Percent; d.Approx = old.Value.Approx;
            d.Note = "Asleep — read at " + old.Key.ToString("h:mm tt");
        }

        public static DeviceState Make(string key, string name, string glyph)
        {
            return new DeviceState { Key = key, Name = name, Glyph = glyph, Connected = true, Note = "2.4 GHz receiver" };
        }
        public static DeviceState Silent(DeviceState s)
        {
            s.Connected = false; s.Percent = -1; s.Charging = false; s.Note = "Asleep, off or out of range";
            return s;
        }
        // drop the report id when the device has none, so offsets match the protocol notes
        public static byte[] Strip(byte[] r) { return r != null && r.Length > 1 && r[0] == 0 ? r.Skip(1).ToArray() : r; }

        // sends a request and returns the first reply that "ok" accepts (report id stripped)
        public static byte[] Ask(IHidPort p, byte[] request, int timeoutMs, Func<byte[], bool> ok)
        {
            for (int i = 0; i < 32 && p.Read(0) != null; i++) { }        // drop reports that arrived earlier
            if (!p.Write(request)) return null;
            var end = DateTime.Now.AddMilliseconds(timeoutMs);
            for (int left = timeoutMs; left > 0; left = (int)(end - DateTime.Now).TotalMilliseconds)
            {
                var r = Strip(p.Read(left));
                if (r == null) return null;
                if (ok(r)) return r;
            }
            return null;
        }
        public static int Scale(int v, int lo, int hi) { return Math.Max(0, Math.Min(100, (int)Math.Round((v - lo) * 100.0 / (hi - lo)))); }
        public static bool Pct(int v) { return v >= 0 && v <= 100; }
    }

    // -------------------------------------------------------------- Logitech
    // HID++ over Unifying, Bolt, Nano and Lightspeed receivers, plus devices on their cable and USB headset
    // dongles. The device names itself and lists its own features, so new models need no table entry.
    static class Logitech
    {
        static readonly HashSet<int> Receivers = new HashSet<int> {
            0xC52B, 0xC532, 0xC548,                                                             // Unifying, Bolt
            0xC518, 0xC51A, 0xC521, 0xC525, 0xC526, 0xC52E, 0xC52F, 0xC531, 0xC534, 0xC535, 0xC537,   // Nano
            0xC539, 0xC53A, 0xC53D, 0xC53F, 0xC541, 0xC543, 0xC545, 0xC547, 0xC54D };           // Lightspeed
        static readonly HashSet<int> G733 = new HashSet<int> { 0x0AB5, 0x0AFE, 0x0AFF, 0x0B1F, 0x0B3A };        // has its own reader

        const byte SW = 0x0B;
        const int NoReply = -1;

        class Info { public string Name, Glyph; public int Feature, Index; public bool Old, NoBattery; }
        static readonly Dictionary<string, Info> known = new Dictionary<string, Info>();

        public static IEnumerable<DeviceState> Read(List<HidColl> all)
        {
            var res = new List<DeviceState>();
            var groups = all.Where(c => c.Vid == 0x046D && c.Page >= 0xFF00 && !G733.Contains(c.Pid)).GroupBy(c => c.Group).ToList();
            foreach (var gone in known.Keys.Where(k => !groups.Any(g => k.StartsWith(g.Key + "|"))).ToList()) known.Remove(gone);
            foreach (var g in groups)
            {
                var lc = g.FirstOrDefault(c => c.Out == 20 && c.In >= 20);
                var sc = g.FirstOrDefault(c => c.Out == 7 && c.In >= 7);
                bool receiver = Receivers.Contains(g.First().Pid);
                if (lc == null && !(receiver && sc != null)) continue;
                Info direct;
                if (!receiver && known.TryGetValue(g.Key + "|255", out direct) && direct.NoBattery) continue;   // wired-only device

                using (var lp = lc == null ? null : lc.Open(false))
                using (var sp = sc == null ? null : sc.Open(false))
                {
                    if (lp == null && sp == null) continue;
                    var link = new Link { Long = lp, Short = sp };
                    if (!receiver) { Add(res, link, g.Key, 0xFF); continue; }
                    int silent = 0;
                    for (int slot = 1; slot <= (g.First().Pid == 0xC53A ? 7 : 6) && silent < 3; slot++)
                        if (Add(res, link, g.Key, slot)) silent = 0; else if (link.Error == NoReply) silent++;
                }
            }
            return res;
        }

        // returns true when the slot answered
        static bool Add(List<DeviceState> res, Link link, string group, int slot)
        {
            string key = group + "|" + slot;
            Info info; known.TryGetValue(key, out info);
            if (info != null && info.NoBattery) return true;

            var ping = link.Ask(slot, 0, 1, 0, 0, 0xAA);
            bool old = ping == null && link.Error == 1;              // "invalid sub id": HID++ 1.0 device
            if (ping == null && !old)
            {
                if (info != null) res.Add(Dongles.Silent(State(info)));
                return false;
            }
            if (info == null)
            {
                info = Identify(link, slot, old);
                if (info == null) return true;                       // fell asleep half-way: try again next time
                known[key] = info;
                if (info.NoBattery) return true;
            }
            var st = State(info);
            if (slot == 0xFF) st.Note = "USB";
            if (!(info.Old ? OldBattery(link, slot, st) : Battery(link, slot, info, st))) Dongles.Silent(st);
            res.Add(st);
            return true;
        }

        static DeviceState State(Info i) { return Dongles.Make("logi:" + i.Name, i.Name, i.Glyph); }

        static Info Identify(Link link, int slot, bool old)
        {
            var info = new Info { Old = old, Glyph = Glyphs.Mouse };
            if (old)
            {
                info.Name = OldName(link, slot) ?? "Logitech wireless device";
                if (Regex.IsMatch(info.Name, @"^K\d|keyboard|MK\d", RegexOptions.IgnoreCase)) info.Glyph = Glyphs.Keyboard;
                return info;
            }
            foreach (int f in new[] { 0x1004, 0x1000, 0x1001, 0x1F20 })
            {
                int ix = link.Feature(slot, f);
                if (ix < 0) return null;
                if (ix > 0) { info.Feature = f; info.Index = ix; break; }
            }
            if (info.Feature == 0) { info.NoBattery = true; return info; }

            int nameIx = link.Feature(slot, 0x0005);
            if (nameIx < 0) return null;
            if (nameIx > 0)
            {
                var r = link.Ask(slot, nameIx, 0);
                if (r == null) return null;
                int len = Math.Min((int)r[4], 60); var sb = new StringBuilder();
                while (sb.Length < len)
                {
                    var part = link.Ask(slot, nameIx, 1, (byte)sb.Length);
                    if (part == null) return null;
                    sb.Append(Encoding.UTF8.GetString(part, 4, Math.Min(len - sb.Length, part.Length - 4)));
                }
                info.Name = sb.ToString().Trim('\0', ' ');
                var t = link.Ask(slot, nameIx, 2);
                if (t != null) info.Glyph = t[4] == 0 || t[4] == 2 ? Glyphs.Keyboard : t[4] == 8 ? Glyphs.Headphones : t[4] >= 3 && t[4] <= 5 ? Glyphs.Mouse : Glyphs.Generic;
            }
            if (string.IsNullOrEmpty(info.Name)) info.Name = "wireless device";
            if (info.Name.IndexOf("logi", StringComparison.OrdinalIgnoreCase) < 0) info.Name = "Logitech " + info.Name;
            return info;
        }

        static bool Battery(Link link, int slot, Info i, DeviceState st)
        {
            var r = link.Ask(slot, i.Index, i.Feature == 0x1004 ? 1 : 0);
            if (r == null) return false;
            int mv = (r[4] << 8) | r[5];
            if (i.Feature == 0x1004)
            {
                st.Percent = r[4]; st.Charging = r[6] == 1 || r[6] == 2;
                if (r[4] == 0) { st.Approx = true; st.Percent = (r[5] & 8) != 0 ? 90 : (r[5] & 4) != 0 ? 50 : (r[5] & 2) != 0 ? 20 : 5; }    // device only knows full/good/low/critical
            }
            else if (i.Feature == 0x1000)
            {
                st.Charging = r[6] == 1 || r[6] == 2 || r[6] == 4;
                st.Percent = r[6] == 3 ? 100 : r[4] > 0 ? r[4] : -1;          // 0 = unknown while charging
            }
            else
            {
                if (mv < 2500 || mv > 5000) return false;
                st.Approx = true; st.Note += "  ·  " + mv + " mV";
                if (i.Feature == 0x1001)
                {
                    st.Charging = (r[6] & 0x80) != 0 && (r[6] & 7) == 0;
                    st.Percent = (r[6] & 0x80) != 0 && (r[6] & 7) == 1 ? 100 : FromVolts(mv, MouseVolts);
                }
                else { st.Charging = r[6] == 3; st.Percent = r[6] == 7 ? 100 : FromVolts(mv, HeadsetVolts); }
            }
            if (st.Percent > 100) st.Percent = 100;
            return st.Percent >= 0 || st.Charging;
        }

        // millivolts at 100, 95, 90 ... 5, 1 percent
        static readonly int[] MouseVolts = { 4186, 4113, 4067, 4027, 3989, 3955, 3922, 3890, 3859, 3833, 3811, 3793, 3778, 3764, 3751, 3734, 3717, 3697, 3671, 3646, 3537 };
        static readonly int[] HeadsetVolts = { 4030, 3994, 3937, 3868, 3820, 3785, 3757, 3733, 3712, 3692, 3674, 3657, 3640, 3624, 3608, 3592, 3576, 3560, 3543, 3525, 3399 };
        public static int FromVolts(int mv, int[] t)
        {
            if (mv >= t[0]) return 100;
            for (int i = 1; i < t.Length; i++)
                if (mv >= t[i])
                {
                    int hi = 100 - (i - 1) * 5, lo = i == t.Length - 1 ? 1 : 100 - i * 5;
                    return (int)Math.Round(lo + (hi - lo) * (double)(mv - t[i]) / (t[i - 1] - t[i]));
                }
            return 0;
        }

        static bool OldBattery(Link link, int slot, DeviceState st)
        {
            var r = link.Register(slot, 0x81, 0x0D, 0);
            if (r != null && r[4] > 0 && r[4] <= 100) { st.Percent = r[4]; st.Charging = (r[6] >> 6) == 1; return true; }
            r = link.Register(slot, 0x81, 0x07, 0);
            if (r == null || r[4] == 0 || r[4] > 7) return false;
            st.Percent = new[] { 5, 5, 20, 20, 50, 50, 90 }[r[4] - 1]; st.Approx = true;
            st.Charging = r[5] == 0x21 || r[5] == 0x24 || r[5] == 0x25;
            return true;
        }

        static string OldName(Link link, int slot)
        {
            var r = link.Register(0xFF, 0x83, 0xB5, (byte)(0x40 + slot - 1));      // the receiver remembers the name
            if (r == null || r.Length < 8 || r[5] == 0 || r[5] > 14) return null;
            string n = Encoding.ASCII.GetString(r, 6, r[5]).Trim('\0', ' ');
            return n.Length < 2 || n.Any(ch => ch < 32 || ch > 126) ? null : "Logitech " + n;
        }

        // one receiver: long and short reports arrive on two separate HID collections
        class Link
        {
            public IHidPort Long, Short;
            public int Error;

            public int Feature(int slot, int id) { var r = Ask(slot, 0, 0, (byte)(id >> 8), (byte)id); return r == null ? -1 : r[4]; }

            public byte[] Ask(int slot, int feature, int fn, params byte[] args)
            {
                byte b3 = (byte)((fn << 4) | SW);
                byte[] msg = Long != null ? new byte[20] : new byte[7];
                msg[0] = (byte)(Long != null ? 0x11 : 0x10); msg[1] = (byte)slot; msg[2] = (byte)feature; msg[3] = b3;
                Array.Copy(args, 0, msg, 4, args.Length);
                return Exchange(Long ?? Short, msg);
            }
            public byte[] Register(int slot, byte sub, byte reg, byte arg)
            {
                if (Short == null) { Error = NoReply; return null; }
                return Exchange(Short, new byte[] { 0x10, (byte)slot, sub, reg, arg, 0, 0 });
            }

            byte[] Exchange(IHidPort port, byte[] msg)
            {
                Error = NoReply;
                if (!port.Write(msg)) return null;
                var end = DateTime.Now.AddMilliseconds(600);
                while (DateTime.Now < end)
                    foreach (var p in new[] { Long, Short })
                    {
                        var r = p == null ? null : p.Read(8);
                        if (r == null || r.Length < 7 || r[1] != msg[1]) continue;
                        if ((r[2] == 0x8F || r[2] == 0xFF) && r[3] == msg[2] && r[4] == msg[3]) { Error = r[2] == 0xFF ? 0x100 + r[5] : r[5]; return null; }
                        if (r[2] == msg[2] && r[3] == msg[3]) { Error = 0; return r; }
                    }
                return null;
            }
        }
    }

    // ----------------------------------------------------------------- Razer
    // 90-byte feature report; class 07, command 80 = battery (0-255), command 84 = charging.
    static class Razer
    {
        class Model { public byte Tid; public int Wait; public string Name; public bool Keyboard; }
        static readonly Dictionary<int, Model> Models = Build();
        static readonly Dictionary<string, string> good = new Dictionary<string, string>();       // which collection answers

        // product ids : transaction id : wait in ms : name  (first id = wireless, others = on the cable)
        static Dictionary<int, Model> Build()
        {
            var map = new Dictionary<int, Model>();
            foreach (var line in (
                "5A,59:3F:35:Lancehead Wireless|72,73:3F:35:Mamba Wireless|7D,7C:3F:65:DeathAdder V2 Pro|" +
                "90,8F:1F:35:Naga Pro|88,86:1F:35:Basilisk Ultimate|6F,70:1F:35:Lancehead Wireless (2018)|62:1F:400:Atheris|94,95:1F:400:Orochi V2|E0:1F:400:Orochi V2 (2026)|" +
                "77,80:1F:35:Pro Click|9A:1F:35:Pro Click Mini|9C:1F:35:DeathAdder V2 X HyperSpeed|A6,A5:1F:35:Viper V2 Pro|9F,9E:1F:65:Viper Mini SE|DB,DA:1F:35:Cobra HyperSpeed|" +
                "B0,AF:1F:35:Cobra Pro|B7,B6,C3,C2:1F:35:DeathAdder V3 Pro|C5,C4:1F:35:DeathAdder V3 HyperSpeed|B3:1F:65:HyperPolling receiver mouse|AB,AA:1F:35:Basilisk V3 Pro|" +
                "CD,CC,D7,D6:1F:35:Basilisk V3 Pro 35K|A8,A7:1F:35:Naga V2 Pro|B4:1F:35:Naga V2 HyperSpeed|B8:1F:65:Viper V3 HyperSpeed|B9:1F:35:Basilisk V3 X HyperSpeed|" +
                "D4,D3:1F:35:Basilisk Mobile|BF,BE:1F:35:DeathAdder V4 Pro|E6,E5:1F:65:Viper V4 Pro|C1,C0:1F:65:Viper V3 Pro|DF,DE:1F:65:Viper V3 Pro SE|" +
                "C8,C7:1F:35:Pro Click V2 Vertical|D1,D0:1F:35:Pro Click V2|1F:FF:35:Naga Epic|25,24:FF:35:Mamba 2012|32:FF:35:Ouroboros|3E,3F:FF:35:Naga Epic Chroma|45,44:FF:35:Mamba Chroma|" +
                "7B,7A:FF:65:Viper Ultimate|83:FF:35:Basilisk X HyperSpeed").Split('|')) Add(map, line, false);
            foreach (var line in (
                "25C:9F:10:BlackWidow V3 Pro|271:9F:10:BlackWidow V3 Mini HyperSpeed|2BA:9F:10:BlackWidow V4 Mini HyperSpeed|290:9F:10:DeathStalker V2 Pro|296:9F:10:DeathStalker V2 Pro TKL|" +
                "2D5:9F:10:BlackWidow V4 TKL HyperSpeed|2D2:9F:10:BlackWidow V4 Low-Profile TKL|25A:3F:10:BlackWidow V3 Pro|258:1F:10:BlackWidow V3 Mini HyperSpeed|2B9:1F:10:BlackWidow V4 Mini HyperSpeed|" +
                "292:1F:10:DeathStalker V2 Pro|298:1F:10:DeathStalker V2 Pro TKL|2D7:1F:10:BlackWidow V4 TKL HyperSpeed|2D4:1F:10:BlackWidow V4 Low-Profile TKL|2CD:1F:10:Joro").Split('|')) Add(map, line, true);
            return map;
        }
        static void Add(Dictionary<int, Model> map, string line, bool kb)
        {
            var p = line.Split(':');
            foreach (var id in p[0].Split(','))
                map[Convert.ToInt32(id, 16)] = new Model { Tid = Convert.ToByte(p[1], 16), Wait = int.Parse(p[2]), Name = "Razer " + p[3], Keyboard = kb };
        }

        public static IEnumerable<DeviceState> Read(List<HidColl> all)
        {
            foreach (var g in all.Where(c => c.Vid == 0x1532 && c.Feat == 91 && Models.ContainsKey(c.Pid)).GroupBy(c => c.Pid))
            {
                var m = Models[g.Key];
                var st = Dongles.Make("razer:" + m.Name, m.Name, m.Keyboard ? Glyphs.Keyboard : Glyphs.Mouse);
                string best; good.TryGetValue("" + g.Key, out best);
                bool ok = false;
                foreach (var c in g.OrderByDescending(x => x.Path == best).ThenBy(x => x.Iface))
                {
                    using (var p = c.Open(true))
                    {
                        if (p == null) continue;
                        int chg, lvl = Ask(p, m, 0x80);
                        if (lvl == -2) { good["" + g.Key] = c.Path; break; }      // receiver answered: mouse asleep
                        if (lvl < 0) continue;
                        good["" + g.Key] = c.Path;
                        chg = Ask(p, m, 0x84);
                        st.Charging = chg == 1;
                        if (lvl > 0) st.Percent = (int)Math.Round(lvl * 100 / 255.0);
                        ok = lvl > 0 || st.Charging;
                        break;
                    }
                }
                yield return ok ? st : Dongles.Silent(st);
            }
        }

        // value 0-255, -1 = no valid answer, -2 = the wireless device did not respond to its receiver
        static int Ask(IHidPort p, Model m, byte cmd)
        {
            var req = new byte[91];                    // [0] = report id, the 90-byte report follows
            req[2] = m.Tid; req[6] = 2; req[7] = 0x07; req[8] = cmd;
            byte crc = 0; for (int i = 3; i < 89; i++) crc ^= req[i];
            req[89] = crc;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!p.SetFeature(req)) return -1;
                for (int poll = 0; poll < 3; poll++)
                {
                    Thread.Sleep(m.Wait);
                    var r = new byte[91];
                    if (!p.GetFeature(r)) return -1;
                    if (r[7] != 0x07 || r[8] != cmd || r[1] == 0x01 || r[1] == 0) continue;      // busy, or another program's answer
                    if (r[1] == 0x02) return r[10];
                    if (r[1] == 0x04) return -2;
                    return -1;
                }
            }
            return -1;
        }
    }

    // ----------------------------------------------------------- SteelSeries
    static class SteelSeries
    {
        static readonly Dictionary<int, string> Aerox = new Dictionary<int, string> {       // wireless ids; the same mouse on its cable is listed below
            { 0x1838, "Aerox 3 Wireless" }, { 0x1878, "Aerox 3 Wireless" }, { 0x1852, "Aerox 5 Wireless" }, { 0x185C, "Aerox 5 Wireless" }, { 0x1860, "Aerox 5 Wireless" },
            { 0x1858, "Aerox 9 Wireless" }, { 0x1874, "Aerox 9 Wireless" }, { 0x1840, "Prime Wireless" }, { 0x1848, "Prime Mini Wireless" } };
        static readonly Dictionary<int, string> AeroxCable = new Dictionary<int, string> {
            { 0x183A, "Aerox 3 Wireless" }, { 0x187A, "Aerox 3 Wireless" }, { 0x1854, "Aerox 5 Wireless" }, { 0x185E, "Aerox 5 Wireless" }, { 0x1862, "Aerox 5 Wireless" },
            { 0x185A, "Aerox 9 Wireless" }, { 0x1876, "Aerox 9 Wireless" }, { 0x1842, "Prime Wireless" }, { 0x184A, "Prime Mini Wireless" } };
        static readonly Dictionary<int, string> Rival = new Dictionary<int, string> {
            { 0x1830, "Rival 3 Wireless" }, { 0x1872, "Rival 3 Wireless Gen 2" }, { 0x1726, "Rival 650 Wireless" }, { 0x172B, "Rival 650 Wireless" } };

        static readonly int[] Arctis7 = { 0x1260, 0x12AD, 0x1252, 0x1280 }, Arctis1 = { 0x12B3, 0x12B6, 0x12D7, 0x12D5 }, Arctis9 = { 0x12C2 }, Nova5 = { 0x2232, 0x2253 }, NovaPro = { 0x12E0, 0x12E5 },
            Nova7 = { 0x2202, 0x2206, 0x223A, 0x227A, 0x22A4, 0x22A1, 0x227E, 0x2258, 0x229E, 0x22AD, 0x22A9, 0x22A5 };
        static readonly HashSet<int> Nova7Steps = new HashSet<int> { 0x2202, 0x2206, 0x223A, 0x227A, 0x22A4 };

        public static IEnumerable<DeviceState> Read(List<HidColl> all)
        {
            foreach (var g in all.Where(c => c.Vid == 0x1038 && c.Out > 0).GroupBy(c => c.Pid))
            {
                int pid = g.Key; string n;
                DeviceState st = null; HidColl c = null; byte[] req = null; Func<byte[], DeviceState, bool> parse = null;

                if (Aerox.TryGetValue(pid, out n) || AeroxCable.TryGetValue(pid, out n))
                {
                    c = On(g, 3, 0); req = new byte[] { 0, (byte)(Aerox.ContainsKey(pid) ? 0xD2 : 0x92) };
                    parse = (r, s) =>
                    {
                        int v = r.Length < 2 ? 0 : r[1] & 0x7F;
                        if (v < 1 || v > 21) return false;
                        s.Percent = (v - 1) * 5; s.Charging = (r[1] & 0x80) != 0; return true;
                    };
                }
                else if (Rival.TryGetValue(pid, out n))
                {
                    c = On(g, pid == 0x1726 || pid == 0x172B ? 0 : 3, 0); req = new byte[] { 0, 0xAA, 0x01 };
                    parse = (r, s) =>
                    {
                        if (r.Length < 3 || r[0] < 1 || r[0] > 100) return false;
                        s.Percent = r[0]; s.Charging = r[2] != 0; return true;
                    };
                }
                if (n != null) st = Dongles.Make("ss:" + n, "SteelSeries " + n, Glyphs.Mouse);
                else if (Arctis7.Contains(pid))
                {
                    st = Headset("Arctis 7"); c = On(g, 5, 0xFF43); req = new byte[] { 0x06, 0x18 };
                    parse = (r, s) => { if (r.Length < 3 || r[0] != 0x06 || r[1] != 0x18 || r[2] < 1 || r[2] > 100) return false; s.Percent = r[2]; return true; };
                }
                else if (Arctis1.Contains(pid))
                {
                    st = Headset("Arctis 1 Wireless"); c = On(g, 3, 0xFF43); req = new byte[] { 0x06, 0x12 };
                    parse = (r, s) => { if (r.Length < 4 || r[0] != 0x06 || r[1] != 0x12 || r[2] == 1 || r[3] > 100) return false; s.Percent = r[3]; return true; };
                }
                else if (Arctis9.Contains(pid))
                {
                    st = Headset("Arctis 9"); c = On(g, 0, 0); req = new byte[] { 0, 0x20 };
                    parse = (r, s) => { if (r.Length < 5 || r[4] == 0xFF || r[3] < 0x50) return false; s.Percent = Dongles.Scale(r[3], 0x64, 0x9A); s.Charging = r[4] == 1; return true; };
                }
                else if (Nova7.Contains(pid))
                {
                    st = Headset("Arctis Nova 7"); c = On(g, 3, 0xFFC0); req = new byte[] { 0, 0xB0 };
                    parse = (r, s) =>
                    {
                        if (r.Length < 4 || r[0] != 0xB0 || r[3] == 0) return false;
                        s.Charging = r[3] == 1 || r[3] == 2;
                        if (Nova7Steps.Contains(pid)) { s.Percent = Dongles.Scale(r[2], 0, 4); s.Approx = true; } else s.Percent = Math.Min(100, (int)r[2]);
                        return true;
                    };
                }
                else if (Nova5.Contains(pid))
                {
                    st = Headset("Arctis Nova 5"); c = On(g, 3, 0xFFC0); req = new byte[] { 0, 0xB0 };
                    parse = (r, s) => { if (r.Length < 16 || r[0] != 0xB0 || r[1] == 2 || r[3] > 100) return false; s.Percent = r[3]; s.Charging = r[4] == 1; return true; };
                }
                else if (NovaPro.Contains(pid))
                {
                    st = Headset("Arctis Nova Pro Wireless"); c = On(g, 4, 0); req = new byte[] { 0x06, 0xB0 };
                    parse = (r, s) => { if (r.Length < 16 || r[0] != 0x06 || r[1] != 0xB0 || r[15] == 1 || r[6] > 8) return false; s.Percent = Dongles.Scale(r[6], 0, 8); s.Approx = true; s.Charging = r[15] == 2; return true; };
                }
                if (st == null || c == null) continue;

                bool echo = req[0] == 0 && (req[1] == 0xD2 || req[1] == 0x92);      // these replies repeat the command; skip other reports
                bool ok;
                using (var p = c.Open(false))
                    ok = p != null && Dongles.Ask(p, req, 500, r =>
                    {
                        return (!echo || r[0] == req[1]) && parse(r, st);
                    }) != null;
                yield return ok ? st : Dongles.Silent(st);
            }
        }
        static DeviceState Headset(string n) { return Dongles.Make("ss:" + n, "SteelSeries " + n, Glyphs.Headphones); }
        static HidColl On(IEnumerable<HidColl> g, int iface, int page)
        {
            return g.Where(c => (c.Iface == iface || c.Iface < 0) && (page == 0 || c.Page == page)).OrderByDescending(c => c.Page >= 0xFF00).FirstOrDefault();
        }
    }

    // ---------------------------------------------------------------- HyperX
    static class HyperX
    {
        public static IEnumerable<DeviceState> Read(List<HidColl> all)
        {
            foreach (var c in all.Where(x => x.Vid == 0x03F0 && x.Out > 0 && x.Page >= 0xFF00))
            {
                DeviceState st = null; Func<IHidPort, DeviceState, bool> read = null;
                if ((c.Pid == 0x0F98 || c.Pid == 0x0D97 || c.Pid == 0x0AB5) && c.Iface == 2)
                { st = Mouse(c.Pid == 0x0AB5 ? "Pulsefire Haste 2 Core" : "Pulsefire Haste 2"); bool bare = c.Out == 64; read = (p, s) => Haste2(p, s, bare); }
                else if ((c.Pid == 0x028E || c.Pid == 0x048E) && c.Iface == 2)
                {
                    st = Mouse("Pulsefire Haste Wireless");
                    read = (p, s) =>
                    {
                        var r = Dongles.Ask(p, new byte[] { 0, 0x51 }, 800, x => x.Length > 5 && x[0] == 0x51);
                        if (r == null || r[4] < 1 || r[4] > 100) return false;
                        s.Percent = r[4]; s.Charging = r[5] == 1; return true;
                    };
                }
                else if ((c.Pid == 0x0696 || c.Pid == 0x018B) && c.Page == 0xFF90)
                {
                    st = Dongles.Make("hyperx:Cloud II Wireless", "HyperX Cloud II Wireless", Glyphs.Headphones);
                    read = (p, s) =>
                    {
                        var r = Dongles.Ask(p, new byte[] { 0x06, 0xFF, 0xBB, 0x02 }, 800, x => x.Length > 7 && x[0] == 0x06 && x[2] == 0xBB && x[3] == 0x02);
                        if (r == null || r[7] < 1 || r[7] > 100) return false;
                        s.Percent = r[7];
                        var q = Dongles.Ask(p, new byte[] { 0x06, 0xFF, 0xBB, 0x03 }, 500, x => x.Length > 4 && x[0] == 0x06 && x[2] == 0xBB && x[3] == 0x03);
                        s.Charging = q != null && q[4] == 1; return true;
                    };
                }
                else if (c.Pid == 0x098D)
                {
                    st = Dongles.Make("hyperx:Cloud Alpha Wireless", "HyperX Cloud Alpha Wireless", Glyphs.Headphones);
                    read = (p, s) =>
                    {
                        Func<byte, byte[]> ask = k => Dongles.Ask(p, new byte[] { 0x21, 0xBB, k }, 500, x => x.Length > 3 && x[0] == 0x21 && x[1] == 0xBB && x[2] == k);
                        var r = ask(0x0B);
                        if (r == null || r[3] < 1 || r[3] > 100) return false;
                        s.Percent = r[3]; var q = ask(0x0C); s.Charging = q != null && q[3] == 1; return true;
                    };
                }
                if (st == null) continue;
                using (var p = c.Open(false)) yield return p != null && read(p, st) ? st : Dongles.Silent(st);
            }
        }
        static DeviceState Mouse(string n) { return Dongles.Make("hyperx:" + n, "HyperX " + n, Glyphs.Mouse); }

        // "bare": the command byte doubles as the report id, otherwise a zero id goes first
        static bool Haste2(IHidPort p, DeviceState s, bool bare)
        {
            Func<byte, byte, byte[]> msg = (a, b) => bare ? new[] { a, b } : new byte[] { 0, a, b };
            var link = Dongles.Ask(p, msg(0x52, 0x01), 600, r => r.Length > 2 && r[0] == 0x53 && r[1] == 0x01);
            if (link != null && link[2] == 0) return false;
            for (int i = 0; i < 2; i++)
            {
                var r = Dongles.Ask(p, msg(0x50, 0x02), 600, x => x.Length > 3 && x[0] == 0x51 && x[1] == 0x02);
                if (r == null || r[2] > 100) continue;
                s.Percent = r[2]; s.Charging = r[3] == 1; return true;
            }
            return false;
        }
    }

    // --------------------------------------------------------------- Corsair
    static class Corsair
    {
        static readonly HashSet<int> Void = new HashSet<int> { 0x0A0C, 0x0A2B, 0x1B23, 0x1B25, 0x1B27, 0x0A14, 0x0A16, 0x0A1A, 0x0A51, 0x0A55, 0x0A75 };
        public static IEnumerable<DeviceState> Read(List<HidColl> all)
        {
            foreach (var c in all.Where(x => x.Vid == 0x1B1C && Void.Contains(x.Pid) && x.Page == 0xFFC5 && x.Out > 0))
            {
                var st = Dongles.Make("corsair:void", "Corsair Void Wireless", Glyphs.Headphones);
                byte[] r = null;
                using (var p = c.Open(false)) if (p != null) r = Dongles.Ask(p, new byte[] { 0xC9, 0x64 }, 800, x => x.Length >= 5 && x[0] == 0x64);
                if (r == null || r[3] != 177 || r[4] == 0) { yield return Dongles.Silent(st); continue; }
                st.Charging = r[4] == 5;
                if (r[4] == 4) st.Percent = 100;
                else if (st.Charging) st.Note = "Charging (level is not reported while charging)";
                else st.Percent = Math.Min(100, r[2] & 0x7F);       // top bit = microphone up
                yield return st;
            }
        }
    }

    // ------------------------------------- Compx: VXE, ATK, Kysona, Pulsar ...
    // 17-byte report 08; last byte = 0x55 minus the sum of the others. Command 03 = online, 04 = battery.
    static class Compx
    {
        public static IEnumerable<DeviceState> Read(List<HidColl> all)
        {
            var colls = all.Where(c => c.In == 17 && c.Out == 17 && c.Page >= 0xFF00 && c.Pid != 0xFA09 && c.Pid != 0xFB40      // those two are keyboards with another protocol
                && (c.Vid == 0x3554 || c.Vid == 0x373B || c.Vid == 0x3710 || c.Vid == 0x3770));
            foreach (var g in colls.GroupBy(c => c.Vid << 16 | c.Pid))
            {
                DeviceState st = null;
                foreach (var c in g.OrderByDescending(x => x.Page == 0xFF02))
                {
                    byte[] on, bat = null;
                    using (var p = c.Open(false))
                    {
                        if (p == null) continue;
                        on = Ask(p, 0x03);
                        if (on == null || on[6] != 0) bat = Ask(p, 0x04);
                    }
                    if (on == null && bat == null) continue;                 // not this protocol
                    string n = Regex.Replace(c.Product, @"(\s+(1K|2K|4K|8K|Wireless|2\.4G|USB|Dongle|Receiver))+$", "", RegexOptions.IgnoreCase).Trim();
                    if (n.Length < 3) n = (c.Vid == 0x373B ? "ATK" : c.Vid == 0x3710 ? "Pulsar" : c.Vid == 0x3770 ? "Hitscan" : "Wireless") + " mouse";
                    st = Dongles.Make("compx:" + c.Vid.ToString("X4") + c.Pid.ToString("X4"), n, Glyphs.Mouse);
                    if (bat != null && bat[6] <= 100)
                    {
                        st.Percent = bat[6]; st.Charging = bat[7] != 0;
                        int mv = bat[8] << 8 | bat[9]; if (mv > 2500 && mv < 5000) st.Note = mv + " mV";
                    }
                    else Dongles.Silent(st);
                    break;
                }
                if (st != null) yield return st;
            }
        }
        public static byte Sum(byte[] b) { int s = 0; for (int i = 0; i < 16; i++) s += b[i]; return (byte)(0x55 - s); }
        static byte[] Ask(IHidPort p, byte cmd)
        {
            var m = new byte[17]; m[0] = 0x08; m[1] = cmd; m[16] = Sum(m);
            return Dongles.Ask(p, m, 500, r => r.Length == 17 && r[0] == 0x08 && r[1] == cmd && r[16] == Sum(r));
        }
    }

    // -------------------------------------------------------------- Glorious
    // 64-byte feature report; reply [1] = A1 awake, A4 asleep; [7] = charging; [8] = percent
    static class Glorious
    {
        static readonly Dictionary<int, string> Names = new Dictionary<int, string> {
            { 0x2022, "Model O Wireless" }, { 0x2011, "Model O Wireless" }, { 0x2023, "Model D Wireless" }, { 0x2012, "Model D Wireless" }, { 0x2024, "Model O- Wireless" }, { 0x2013, "Model O- Wireless" },
            { 0x2025, "Model D- Wireless" }, { 0x2014, "Model D- Wireless" }, { 0x2033, "Model O 2 Wireless" }, { 0x2034, "Model D 2 PRO" }, { 0x2036, "Model D 2 PRO" }, { 0x201A, "Model D 2 PRO" } };

        public static IEnumerable<DeviceState> Read(List<HidColl> all)
        {
            foreach (var g in all.Where(c => c.Feat == 65 && c.Vid == 0x258A && Names.ContainsKey(c.Pid)).GroupBy(c => c.Pid))
            {
                string n = Names[g.Key];
                var st = Dongles.Make("glorious:" + n, "Glorious " + n, Glyphs.Mouse);
                bool ok = false;
                foreach (var c in g)
                {
                    using (var p = c.Open(true))
                    {
                        if (p == null) continue;
                        var r = new byte[65];
                        for (int i = 0; i < 2; i++)
                        {
                            var w = new byte[65]; w[3] = 2; w[4] = 2; w[6] = 0x83;
                            if (!p.SetFeature(w)) break;
                            Thread.Sleep(60);
                            r = new byte[65];
                            if (!p.GetFeature(r) || r[6] != 0x83 || r[1] != 0xA0) break;       // A0 = waking up, ask once more
                            Thread.Sleep(400);
                        }
                        if (r[6] != 0x83) continue;
                        if (r[1] == 0xA1 && r[8] <= 100) { st.Percent = Math.Max(1, (int)r[8]); st.Charging = r[7] == 1; ok = true; }
                        break;
                    }
                }
                yield return ok ? st : Dongles.Silent(st);
            }
        }
    }
}
