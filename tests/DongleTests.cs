// Runs the receiver code against simulated devices that answer with the documented bytes.
// This checks our parsing and error handling; it is not a substitute for real hardware.
// tests\run.bat
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DeviceBattery
{
    class FakePort : IHidPort
    {
        public Func<byte[], IEnumerable<byte[]>> Answer;          // output report -> input reports
        public Func<byte[], byte[]> Feature;                      // feature request -> feature reply
        readonly Queue<byte[]> q = new Queue<byte[]>(); byte[] feat;
        public static int Writes;
        public bool Write(params byte[] r) { Writes++; if (Answer != null) foreach (var a in Answer(r) ?? new byte[0][]) q.Enqueue(a); return true; }
        public byte[] Read(int ms) { if (q.Count > 0) return q.Dequeue(); System.Threading.Thread.Sleep(Math.Min(ms, 5)); return null; }
        public bool SetFeature(byte[] r) { feat = Feature(r); return true; }
        public bool GetFeature(byte[] r) { if (feat == null) return false; Array.Copy(feat, r, Math.Min(feat.Length, r.Length)); return true; }
        public void Dispose() { }
    }

    static class Tests
    {
        static readonly StringBuilder log = new StringBuilder(); static int failed;
        static void Check(string what, bool ok, string got = "") { if (!ok) failed++; log.AppendLine((ok ? "ok    " : "FAIL  ") + what + (ok ? "" : "   got: " + got)); }

        static HidColl Coll(int vid, int pid, int iface, int page, int usage, int inl, int outl, int feat, FakePort p, string product = "")
        { return new HidColl { Path = "fake" + vid + pid + iface + page + usage, Group = "g" + vid + pid + iface, Vid = vid, Pid = pid, Iface = iface, Page = page, Usage = usage, In = inl, Out = outl, Feat = feat, Product = product, Opener = f => p }; }
        static byte[] B(int len, params int[] v) { var b = new byte[len]; for (int i = 0; i < v.Length; i++) b[i] = (byte)v[i]; return b; }
        static string Show(IEnumerable<DeviceState> l) { return string.Join("; ", l.Select(d => d.Name + " " + d.Percent + (d.Charging ? " chg" : "") + (d.Connected ? "" : " off") + " [" + d.Note + "]")); }
        static void Expect(string what, int pct, bool chg, string name, params HidColl[] c)
        {
            var l = Dongles.Read(c.ToList());
            Check(what, l.Count == 1 && l[0].Percent == pct && l[0].Charging == chg && l[0].Connected && l[0].Name == name, Show(l));
        }
        static void ExpectOff(string what, params HidColl[] c) { var l = Dongles.Read(c.ToList()); Check(what, l.All(d => !d.Connected && d.Percent < 0), Show(l)); }

        // a Lightspeed receiver: slot 1 = HID++ 2.0 mouse, other slots answer "unknown device" on the short collection
        static HidColl[] Receiver(int pid, string name, int feature, byte[] battery, Func<bool> awake)
        {
            var sp = new FakePort(); var lp = new FakePort();
            var fwd = new Queue<byte[]>();
            lp.Answer = m =>
            {
                if (m[1] != 1) { sp.Answer = x => new[] { x }; sp.Write(0x10, m[1], 0x8F, m[2], m[3], 0x08, 0); return null; }
                if (!awake()) return null;
                var r = new byte[20]; Array.Copy(m, r, 4);
                int fn = m[3] >> 4;
                if (m[2] == 0 && fn == 1) { r[4] = 4; r[5] = 2; r[6] = m[6]; }
                else if (m[2] == 0) { int f = m[4] << 8 | m[5]; r[4] = (byte)(f == feature ? 6 : f == 5 ? 3 : 0); }
                else if (m[2] == 3 && fn == 0) r[4] = (byte)name.Length;
                else if (m[2] == 3 && fn == 1) { var s = Encoding.ASCII.GetBytes(name.Substring(m[4])); Array.Copy(s, 0, r, 4, Math.Min(16, s.Length)); }
                else if (m[2] == 3 && fn == 2) r[4] = 3;
                else if (m[2] == 6 && fn == (feature == 0x1004 ? 1 : 0)) Array.Copy(battery, 0, r, 4, battery.Length);
                else return null;
                return new[] { B(20, 0x11, 1, 9, 0, 1), r };          // an unrelated event first
            };
            return new[] { Coll(0x046D, pid, 2, 0xFF00, 1, 7, 7, 0, sp), Coll(0x046D, pid, 2, 0xFF00, 2, 20, 20, 0, lp) };
        }

        static HidColl RazerMouse(int pid, int tid, int level, int chg, int status)
        {
            var p = new FakePort(); p.Feature = q =>
            {
                byte crc = 0; for (int i = 3; i < 89; i++) crc ^= q[i];
                if (q[89] != crc || q[2] != tid || q[6] != 2) return B(91, 0, 5);
                var r = (byte[])q.Clone(); r[1] = (byte)status; r[10] = (byte)(q[8] == 0x80 ? level : chg); return r;
            };
            return Coll(0x1532, pid, 0, 1, 2, 8, 0, 91, p);
        }
        static HidColl Simple(int vid, int pid, int iface, int page, int len, int[] expect, params int[] reply)
        {
            var p = new FakePort(); p.Answer = m => expect.Select((v, i) => m[i] == v).All(x => x) ? new[] { B(len, 0x44, 1), B(len, reply) } : null;
            return Coll(vid, pid, iface, page, 1, len, len, 0, p);
        }

        static void Main()
        {
            bool on = true; Func<bool> yes = () => true;
            var sl = Receiver(0xC547, "PRO X SUPERLIGHT 2", 0x1004, new byte[] { 73, 4, 0, 0 }, () => on);
            Expect("Logitech Superlight 2, unified battery", 73, false, "Logitech PRO X SUPERLIGHT 2", sl);
            on = false; { var l = Dongles.Read(sl.ToList()); Check("Superlight asleep keeps the last reading", l.Count == 1 && l[0].Percent == 73 && l[0].Connected && l[0].Note.StartsWith("Asleep"), Show(l)); }
            Expect("Logitech Superlight, voltage battery", 50, false, "Logitech PRO X SUPERLIGHT", Receiver(0xC539, "PRO X SUPERLIGHT", 0x1001, new byte[] { 3811 >> 8, 3811 & 255, 0 }, yes));
            Expect("Logitech voltage battery, charging", 90, true, "Logitech G903", Receiver(0xC53F, "G903", 0x1001, new byte[] { 4067 >> 8, 4067 & 255, 0x80 }, yes));
            Expect("Logitech keyboard, battery status", 40, false, "Logitech K800", Receiver(0xC52B, "K800", 0x1000, new byte[] { 40, 30, 0 }, yes));
            ExpectOff("Logitech receiver with an empty first slot", Receiver(0xC548, "x", 0x1004, new byte[4], () => false));
            {
                var wired = Receiver(0xC08B, "G502", 0x9999, new byte[3], yes).ToList();
                wired[1].Opener = f => { var q = new FakePort(); q.Answer = m => { FakePort.Writes++; var r = new byte[20]; Array.Copy(m, r, 4); return new[] { r }; }; return q; };
                Dongles.Read(wired); FakePort.Writes = 0; var l = Dongles.Read(wired);
                Check("wired Logitech mouse is skipped and not asked again", l.Count == 0 && FakePort.Writes == 0, Show(l) + " writes " + FakePort.Writes);
            }
            {   // HID++ 1.0 mouse on a Unifying receiver
                var p = new FakePort(); p.Answer = m =>
                    m[1] == 0xFF ? (m[4] == 0x41 ? new[] { B(20, 0x11, 0xFF, 0x83, 0xB5, 0x41, 4, 'M', '5', '1', '0') } : null)
                    : m[1] != 2 ? new[] { B(7, 0x10, m[1], 0x8F, m[2], m[3], 8) }
                    : m[2] == 0x81 && m[3] == 0x0D ? new[] { B(7, 0x10, 2, 0x81, 0x0D, 60, 0, 0x30) }
                    : new[] { B(7, 0x10, 2, 0x8F, m[2], m[3], 1) };
                Expect("Logitech HID++ 1.0 mouse", 60, false, "Logitech M510", Coll(0x046D, 0xC532, 2, 0xFF00, 1, 20, 7, 0, p));
            }
            Expect("Razer Viper V3 Pro", 80, false, "Razer Viper V3 Pro", RazerMouse(0xC1, 0x1F, 204, 0, 2));
            Expect("Razer Viper Ultimate on its cable", 100, true, "Razer Viper Ultimate", RazerMouse(0x7A, 0xFF, 255, 1, 2));
            Expect("Razer BlackWidow V3 Pro keyboard", 50, false, "Razer BlackWidow V3 Pro", RazerMouse(0x25C, 0x9F, 128, 0, 2));
            ExpectOff("Razer mouse switched off", RazerMouse(0xB7, 0x1F, 0, 0, 4));
            ExpectOff("Razer model that is not in the table", RazerMouse(0x84, 0x3F, 200, 0, 2));
            Expect("SteelSeries Aerox 3 Wireless", 70, false, "SteelSeries Aerox 3 Wireless", Simple(0x1038, 0x1838, 3, 0xFFC0, 65, new[] { 0, 0xD2 }, 0, 0xD2, 15));
            Expect("SteelSeries Prime Wireless charging", 100, true, "SteelSeries Prime Wireless", Simple(0x1038, 0x1842, 3, 0xFFC0, 65, new[] { 0, 0x92 }, 0, 0x92, 0x80 | 21));
            Expect("SteelSeries Rival 3 Wireless", 64, false, "SteelSeries Rival 3 Wireless", Coll(0x1038, 0x1830, 3, 0xFFC0, 1, 65, 65, 0, new FakePort { Answer = m => m[1] == 0xAA && m[2] == 1 ? new[] { B(65, 0, 64, 0, 0) } : null }));
            Expect("SteelSeries Arctis 7", 88, false, "SteelSeries Arctis 7", Simple(0x1038, 0x12AD, 5, 0xFF43, 31, new[] { 6, 0x18 }, 6, 0x18, 88));
            Expect("SteelSeries Arctis Nova 7", 75, true, "SteelSeries Arctis Nova 7", Simple(0x1038, 0x2202, 3, 0xFFC0, 65, new[] { 0, 0xB0 }, 0, 0xB0, 0, 3, 1));
            Expect("HyperX Pulsefire Haste 2 (64-byte reports)", 55, false, "HyperX Pulsefire Haste 2", Coll(0x03F0, 0x0F98, 2, 0xFF00, 1, 64, 64, 64, new FakePort { Answer = m => m[0] == 0x52 ? new[] { B(64, 0x53, 1, 1) } : m[0] == 0x50 ? new[] { B(64, 0xFF), B(64, 0x51, 2, 55, 0) } : null }));
            Expect("HyperX Pulsefire Haste", 90, true, "HyperX Pulsefire Haste Wireless", Simple(0x03F0, 0x028E, 2, 0xFF00, 65, new[] { 0, 0x51 }, 0, 0x51, 0, 0, 0, 90, 1));
            Expect("HyperX Cloud Alpha Wireless", 42, false, "HyperX Cloud Alpha Wireless", Simple(0x03F0, 0x098D, 3, 0xFF00, 31, new[] { 0x21, 0xBB, 0x0B }, 0x21, 0xBB, 0x0B, 42));
            Expect("Corsair Void with the microphone up", 66, false, "Corsair Void Wireless", Simple(0x1B1C, 0x0A14, 3, 0xFFC5, 64, new[] { 0xC9, 0x64 }, 0x64, 0, 0x80 | 66, 177, 1));
            ExpectOff("Corsair Void switched off", Simple(0x1B1C, 0x0A16, 3, 0xFFC5, 64, new[] { 0xC9, 0x64 }, 0x64, 0, 0, 51, 0));
            {
                Func<int, int, FakePort> vxe = (pct, bad) => new FakePort { Answer = m => { if (m[16] != Compx.Sum(m)) return null; var r = B(17, 8, m[1], 0, 0, 0, 2, m[1] == 3 ? 1 : pct, 0, 3900 >> 8, 3900 & 255); r[16] = (byte)(Compx.Sum(r) + bad); return new[] { r }; } };
                Expect("VXE / ATK mouse", 85, false, "VXE NordicMouse", Coll(0x3554, 0xF58A, 1, 0xFF02, 2, 17, 17, 0, vxe(85, 0), "VXE NordicMouse 1K Dongle"));
                var l = Dongles.Read(new List<HidColl> { Coll(0x3554, 0xF111, 1, 0xFF02, 2, 17, 17, 0, vxe(85, 1)) }); Check("Compx reply with a wrong checksum is ignored", l.Count == 0, Show(l));
            }
            Expect("Glorious Model O Wireless", 47, false, "Glorious Model O Wireless", Coll(0x258A, 0x2022, 1, 0xFFFF, 0, 0, 0, 65, new FakePort { Feature = m => B(65, 0, 0xA1, 0, 0, 2, 0, 0x83, 0, 47) }));
            {
                UeSpeakers.Feed(new byte[] { 1, 0x10, 0x64, 0, 0x40, 2, 0, 0, 0, 0, 0, 0, 0xC0, 0x28, 0x8D, 0, 0x11, 0x22, 0x28 });
                Check("UE speaker broadcast", UeSpeakers.Battery("C0288D001122") == 100, "" + UeSpeakers.Battery("C0288D001122"));
                Check("another speaker's broadcast is not used", UeSpeakers.Battery("C0288D001123") == -1);
                Check("UE speaker names", UeSpeakers.Is("MEGABOOM 3", "0") && UeSpeakers.Is("Avi's BOOM 3", "0") && !UeSpeakers.Is("Stone 1200", "0") && !UeSpeakers.Is("Boombox", "0"));
            }
            {
                var now = DateTime.Now; var a = Dongles.Make("t", "t", ""); a.Percent = 30; Dongles.Remember(a, now.AddMinutes(-31));
                var b = Dongles.Silent(Dongles.Make("t", "t", "")); Dongles.Remember(b, now); Check("last reading expires after 30 minutes", b.Percent == -1 && !b.Connected);
            }

            {   // Legion: linked, then moved to Bluetooth while the receiver keeps its old reading
                bool linked = true;
                Func<FakePort> rx = () => new FakePort { Answer = m => m[1] == 0x0E ? new[] { B(65, 0, 0x0E, 1, linked ? 1 : 0) } : m[1] == 0x0B ? new[] { B(65, 0, 0x0B, 1, 3995 & 255, 3995 >> 8, 80) } : null };
                var a = LegionReceiver.Read(rx(), "6135"); Check("Legion on its receiver", a.Connected && a.Percent == 80 && a.Note.Contains("3995") && a.Note.Contains("receiver"), Show(new[] { a }));
                linked = false; var b = LegionReceiver.Read(rx(), "6135"); Check("Legion not linked to its receiver", !b.Connected && b.Percent < 0, Show(new[] { b }));
                var bt = new DeviceState { Key = "bt:1", Name = "Legion M600s Mouse", Connected = true, Percent = 79 };
                Check("on Bluetooth: only the Bluetooth row", Dongles.NotOnBluetooth(new List<DeviceState> { a }, new List<DeviceState> { bt }).Count == 0);
                bt.Connected = false; Check("Bluetooth off: the receiver row stays", Dongles.NotOnBluetooth(new List<DeviceState> { a }, new List<DeviceState> { bt }).Count == 1);
                var other = new DeviceState { Key = "bt:2", Name = "LOGI M240", Connected = true }; Check("another Bluetooth mouse hides nothing", Dongles.NotOnBluetooth(new List<DeviceState> { a }, new List<DeviceState> { other }).Count == 1);
            }

            {   // G733: pairs G HUB logged for a 0AFE headset on battery
                int worst = 0;
                foreach (var x in new[] { new[] { 3768, 51 }, new[] { 3771, 52 }, new[] { 3775, 54 }, new[] { 3781, 59 }, new[] { 3790, 66 }, new[] { 3798, 71 }, new[] { 3800, 73 }, new[] { 3811, 78 } })
                { var s = new DeviceState(); G733Reader.FromAdc(s, x[0], false, 0x0AFE, -1); worst = Math.Max(worst, Math.Abs(s.Percent - x[1])); }
                Check("G733 within 1% of G HUB", worst <= 1, "worst " + worst);
                var a = new DeviceState(); G733Reader.FromAdc(a, 3800, false, 0x0AFE, -1);
                var c = new DeviceState(); G733Reader.FromAdc(c, 3990, true, 0x0AFE, -1); Check("G733 charging keeps the level from before", c.Charging && c.Percent == a.Percent, Show(new[] { c }));
                c = new DeviceState(); G733Reader.FromAdc(c, 3999, true, 0x0AFE, 12); Check("G733 charging: own reading wins over G HUB's", c.Percent == a.Percent, Show(new[] { c }));
                Func<string, string, bool, string> e = (pct, min, chg) => "\"battery/g733/percentage\": {\n " + (chg ? "\"isCharging\": true,\n " : "") + "\"millivolts\": 3788,\n \"percentage\": " + pct + ",\n \"time\": \"2027-01-01T06:" + min + ":00Z\"\n}";
                string log = new string('x', 65500) + e("73", "15", false) + new string('y', 90000) + e("60", "05", false) + e("99.99", "18", true);
                int p = -1; DateTime w = DateTime.MinValue; G733Reader.Newest(new System.IO.MemoryStream(System.Text.Encoding.ASCII.GetBytes(log)), ref p, ref w);
                Check("G HUB log: newest on-battery entry, also across blocks", p == 73, "got " + p);
            }

            // real hardware: every Logitech device that is plugged in must answer or be skipped without an error
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var real = HidList.Scan(new[] { 0x046D, 0x1532, 0x1038, 0x1B1C, 0x03F0, 0x3554, 0x373B, 0x3710, 0x258A, 0x3770 });
            foreach (var c in real) log.AppendLine(string.Format("real  {0:X4}:{1:X4} mi{2} page {3:X4} usage {4:X} in {5} out {6} feat {7}  {8}", c.Vid, c.Pid, c.Iface, c.Page, c.Usage, c.In, c.Out, c.Feat, c.Product));
            log.AppendLine("real  readings: " + Show(Dongles.Read(real)) + "  (" + sw.ElapsedMilliseconds + " ms)");
            foreach (var c in real.Where(x => x.Vid == 0x046D && x.Out == 20 && x.Page >= 0xFF00))
                using (var p = c.Open(false))
                {
                    var r = p == null ? null : Dongles.Ask(p, new byte[] { 0x11, 0xFF, 0, 0x1B, 0, 0, 0xAA }, 800, x => x[0] == 0x11 && x[3] == 0x1B);
                    log.AppendLine("real  HID++ ping " + c.Pid.ToString("X4") + ": " + (r == null ? "no reply" : "version " + r[4] + "." + r[5]));
                }
            log.AppendLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tests.txt"), log.ToString());
        }
    }
}
