// Device Battery tray app — popup, tray icon, Bluetooth devices, AirPods, G733, Legion (other receivers: Dongles.cs)
// Build: build.bat  (uses the .NET Framework compiler that ships with Windows)
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Devices.Bluetooth.Advertisement;

[assembly: AssemblyTitle("Device Battery")]
[assembly: AssemblyProduct("Device Battery")]
[assembly: AssemblyDescription("Battery levels of your wireless devices in the taskbar")]
[assembly: AssemblyVersion("1.2.2.0")]
[assembly: AssemblyFileVersion("1.2.2.0")]

namespace DeviceBattery
{
    // ---------------------------------------------------------------- model
    class DeviceState
    {
        public string Name;
        public string Glyph;
        public bool Connected;
        public int Percent = -1;          // -1 = unknown
        public bool Charging;
        public bool Approx;               // value estimated from voltage
        public string Note = "";
        public int Left = -1, Right = -1, Case = -1;   // AirPods
        public bool LeftChg, RightChg, CaseChg;
        public bool HasPods;
        public string Key = "";
        public bool DefaultOn = true;
    }

    // ------------------------------------------------- Windows device props
    static class DevProps
    {
        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public uint pid; }

        [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Locate_DevNodeW(out uint devInst, string id, uint flags);
        [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, out uint type, byte[] buf, ref uint size, uint flags);
        [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_ID_List_SizeW(out uint len, string filter, uint flags);
        [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_ID_ListW(string filter, char[] buf, uint len, uint flags);

        const uint CM_GETIDLIST_FILTER_ENUMERATOR = 1;
        const uint CM_LOCATE_DEVNODE_PHANTOM = 1;

        static DEVPROPKEY Key(string g, uint pid) { var k = new DEVPROPKEY(); k.fmtid = new Guid(g); k.pid = pid; return k; }
        static readonly DEVPROPKEY Battery = Key("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        static readonly DEVPROPKEY IsConnected = Key("83DA6326-97A6-4088-9453-A1923F573B29", 15);
        static readonly DEVPROPKEY FriendlyName = Key("a45c254e-df1c-4efd-8020-67d146a850e0", 14);

        public static List<string> Ids(string enumerator)
        {
            var res = new List<string>();
            uint len;
            if (CM_Get_Device_ID_List_SizeW(out len, enumerator, CM_GETIDLIST_FILTER_ENUMERATOR) != 0 || len == 0) return res;
            var buf = new char[len];
            if (CM_Get_Device_ID_ListW(enumerator, buf, len, CM_GETIDLIST_FILTER_ENUMERATOR) != 0) return res;
            foreach (var s in new string(buf).Split('\0')) if (s.Length > 0) res.Add(s);
            return res;
        }

        static byte[] Get(string id, DEVPROPKEY key)
        {
            uint dev;
            if (CM_Locate_DevNodeW(out dev, id, CM_LOCATE_DEVNODE_PHANTOM) != 0) return null;
            uint type, size = 0;
            CM_Get_DevNode_PropertyW(dev, ref key, out type, null, ref size, 0);
            if (size == 0) return null;
            var buf = new byte[size];
            if (CM_Get_DevNode_PropertyW(dev, ref key, out type, buf, ref size, 0) != 0) return null;
            return buf;
        }

        public static string Name(string id)
        {
            var b = Get(id, FriendlyName);
            return b == null ? "" : Encoding.Unicode.GetString(b).TrimEnd('\0');
        }
        static readonly DEVPROPKEY DevClass = Key("a45c254e-df1c-4efd-8020-67d146a850e0", 9);
        public static string Class(string id) { var b = Get(id, DevClass); return b == null ? "" : Encoding.Unicode.GetString(b).TrimEnd('\0'); }
        public static int BatteryOf(string id) { var b = Get(id, Battery); return b == null || b.Length < 1 ? -1 : b[0]; }
        public static bool Connected(string id) { var b = Get(id, IsConnected); return b != null && b.Length > 0 && b[0] != 0; }
        public static bool Present(string id) { uint d; return CM_Locate_DevNodeW(out d, id, 0) == 0; }
    }

    // ------------------------------------------------------- Bluetooth devices
    static class Glyphs
    {
        public const string Mouse = "", Keyboard = "", Pad = "", Headphones = "",
            Speaker = "", Phone = "", Generic = "";
    }

    class BtDevice
    {
        public string Key, Mac, Name, Glyph;
        public List<string> Ids = new List<string>();
        public int AppleModel = -1;   // AirPods / Beats: battery comes from Bluetooth broadcasts
        public bool IsPhone;
        public bool SonyPad;      // DualSense: battery read from its own HID reports
        public bool UeSpeaker;    // Ultimate Ears BOOM / MEGABOOM: battery is in its Bluetooth broadcasts
    }

    static class BtDevices
    {
        // every paired Bluetooth device (classic + LE), merged by MAC address
        public static List<BtDevice> List()
        {
            var map = new Dictionary<string, BtDevice>();
            var all = DevProps.Ids("BTHENUM").Concat(DevProps.Ids("BTHLE")).ToList();
            foreach (var id in all)
            {
                var m = Regex.Match(id, @"^BTH(?:ENUM|LE)\\DEV_([0-9A-F]{12})\\", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string mac = m.Groups[1].Value.ToUpperInvariant();
                BtDevice d;
                if (!map.TryGetValue(mac, out d)) { d = new BtDevice { Mac = mac, Key = "bt:" + mac }; map[mac] = d; }
                d.Ids.Add(id);
                if (string.IsNullOrEmpty(d.Name)) d.Name = DevProps.Name(id);
            }
            var hid = DevProps.Ids("HID");
            foreach (var d in map.Values)
            {
                if (string.IsNullOrEmpty(d.Name)) d.Name = d.Mac;
                string n = d.Name.ToLowerInvariant();
                d.IsPhone = Regex.IsMatch(n, "iphone|ipad|phone|galaxy|pixel|redmi|oneplus|vivo|oppo|realme|macbook");
                var am = all.Select(i => Regex.Match(i, @"VID&0001004C_PID&([0-9A-F]{4})\\.*" + d.Mac, RegexOptions.IgnoreCase)).FirstOrDefault(x => x.Success);
                if (am != null && Regex.IsMatch(n, "pod|beats")) d.AppleModel = Convert.ToInt32(am.Groups[1].Value, 16);
                d.SonyPad = all.Any(i => i.IndexOf("VID&0002054C", StringComparison.OrdinalIgnoreCase) >= 0 && i.IndexOf(d.Mac, StringComparison.OrdinalIgnoreCase) >= 0);
                d.UeSpeaker = UeSpeakers.Is(d.Name, d.Mac);
                string cls = string.Join(",", hid.Where(h => h.IndexOf(d.Mac, StringComparison.OrdinalIgnoreCase) >= 0).Select(h => DevProps.Class(h)));
                if (d.UeSpeaker) d.Glyph = Glyphs.Speaker;
                else if (cls.Contains("Mouse") || Regex.IsMatch(n, @"mouse|\bm\d{3}|\bmx ")) d.Glyph = Glyphs.Mouse;
                else if (cls.Contains("Keyboard") || Regex.IsMatch(n, "keyboard|keys")) d.Glyph = Glyphs.Keyboard;
                else if (Regex.IsMatch(n, "dualsense|dualshock|controller|xbox|gamepad|joy")) d.Glyph = Glyphs.Pad;
                else if (d.IsPhone) d.Glyph = Glyphs.Phone;
                else if (Regex.IsMatch(n, "pod|bud|anc|head|wh-|wf-|crusher|ear|beats|airdopes|quantum|tune")) d.Glyph = Glyphs.Headphones;
                else if (Regex.IsMatch(n, "speaker|stone|jbl|flip|charge|boom|soundlink|sound")) d.Glyph = Glyphs.Speaker;
                else d.Glyph = Glyphs.Generic;
            }
            return map.Values.OrderBy(d => d.Name).ToList();
        }

        public static DeviceState Read(BtDevice d)
        {
            var st = new DeviceState { Key = d.Key, Name = d.Name, Glyph = d.Glyph, DefaultOn = !d.IsPhone };
            foreach (var id in d.Ids)
                if (DevProps.Connected(id))
                {
                    st.Connected = true;
                    int b = DevProps.BatteryOf(id);
                    if (b >= 0) st.Percent = Math.Max(st.Percent, b);
                }
            if (st.Connected && st.Percent < 0) st.Note = "This device does not report its battery to Windows";
            else if (st.Connected && (d.Glyph == Glyphs.Mouse || d.Glyph == Glyphs.Keyboard)) st.Note = "Bluetooth";     // these can also be on a receiver
            return st;
        }

    }

    // ------------------------------------------ Ultimate Ears BOOM / MEGABOOM
    // Broadcast with company id 0x0003: [2] = battery %, [4] = power state, [12..17] = speaker address.
    static class UeSpeakers
    {
        static BluetoothLEAdvertisementWatcher watcher;
        static readonly Dictionary<string, KeyValuePair<DateTime, int>> seen = new Dictionary<string, KeyValuePair<DateTime, int>>();
        public static bool JustStarted;

        public static bool Is(string name, string mac)
        {
            return mac.StartsWith("C0288D", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(name, @"\b(mega|wonder|hyper|epic)?boom\b|ultimate ears", RegexOptions.IgnoreCase);
        }

        // listens only while such a speaker is connected
        public static void Listen(bool on)
        {
            if (on == (watcher != null)) return;
            try
            {
                if (!on) { var w = watcher; watcher = null; w.Received -= OnAdv; w.Stop(); return; }
                var n = new BluetoothLEAdvertisementWatcher();
                n.ScanningMode = BluetoothLEScanningMode.Passive;
                var mf = new BluetoothLEManufacturerData(); mf.CompanyId = 0x0003;
                n.AdvertisementFilter.Advertisement.ManufacturerData.Add(mf);
                n.Received += OnAdv;
                n.Start();
                watcher = n; JustStarted = true;
            }
            catch { watcher = null; }
        }

        static void OnAdv(BluetoothLEAdvertisementWatcher w, BluetoothLEAdvertisementReceivedEventArgs a)
        {
            try
            {
                foreach (var md in a.Advertisement.ManufacturerData)
                {
                    if (md.CompanyId != 0x0003) continue;
                    var rd = Windows.Storage.Streams.DataReader.FromBuffer(md.Data); byte[] p = new byte[rd.UnconsumedBufferLength]; rd.ReadBytes(p);
                    Feed(p);
                }
            }
            catch { }
        }

        public static string Heard = "";          // for the device report; the addresses in the packet are left out
        public static void Feed(byte[] p)
        {
            if (Heard.Length < 600) Heard += "  " + p.Length + " bytes: " + BitConverter.ToString(p, 0, Math.Min(6, p.Length)).Replace('-', ' ') + "\r\n";
            if (p.Length < 18 || p[2] > 100) return;
            string mac = string.Concat(p.Skip(12).Take(6).Select(b => b.ToString("X2")));
            lock (seen) seen[mac] = new KeyValuePair<DateTime, int>(DateTime.Now, p[2]);
        }

        public static int Battery(string mac)
        {
            KeyValuePair<DateTime, int> v;
            lock (seen) return seen.TryGetValue(mac, out v) && (DateTime.Now - v.Key).TotalMinutes < 30 ? v.Value : -1;
        }
    }

    // ----------------------------------------------------------------- AirPods
    class AirPodsReader
    {
        BluetoothLEAdvertisementWatcher watcher;
        readonly object gate = new object();
        int model = -1;                 // e.g. 0x2027 (from the paired device's PID)
        string btId;
        DateTime lastSeen = DateTime.MinValue;
        short lastRssi = -127;
        int left = -1, right = -1, cse = -1; bool lc, rc, cc;
        public string Name = "AirPods";

        public AirPodsReader(string id, int mdl, string name) { btId = id; model = mdl; Name = name; }

        public void Start()
        {
            try
            {
                watcher = new BluetoothLEAdvertisementWatcher();
                watcher.ScanningMode = BluetoothLEScanningMode.Passive;
                var mf = new BluetoothLEManufacturerData(); mf.CompanyId = 0x004C;                 // Apple only
                watcher.AdvertisementFilter.Advertisement.ManufacturerData.Add(mf);
                watcher.SignalStrengthFilter.InRangeThresholdInDBm = -70;
                watcher.Received += OnAdv;
                watcher.Start();
            }
            catch (Exception) { watcher = null; }
        }

        public bool JustStarted;
        public void Stop()
        {
            try { if (watcher != null) { watcher.Received -= OnAdv; watcher.Stop(); } } catch { }
            watcher = null;
        }

        void OnAdv(BluetoothLEAdvertisementWatcher w, BluetoothLEAdvertisementReceivedEventArgs a)
        {
            try
            {
                if (a.RawSignalStrengthInDBm < -70) return;          // too far — probably someone else's
                foreach (var md in a.Advertisement.ManufacturerData)
                {
                    if (md.CompanyId != 0x004C) continue;
                    var rd = Windows.Storage.Streams.DataReader.FromBuffer(md.Data); byte[] p = new byte[rd.UnconsumedBufferLength]; rd.ReadBytes(p);
                    if (p.Length < 9 || p[0] != 0x07) continue;          // Apple "proximity pairing" message
                    int mdl = p[3] | (p[4] << 8);
                    if (model > 0 && mdl != model) continue;
                    bool flip = (p[5] & 0x20) == 0;
                    int hi = p[6] >> 4, lo = p[6] & 0xF, chg = p[7] >> 4;
                    lock (gate)
                    {
                        // prefer the strongest recent signal
                        if ((DateTime.Now - lastSeen).TotalSeconds < 5 && a.RawSignalStrengthInDBm < lastRssi - 6) return;
                        left = Pct(flip ? hi : lo);
                        right = Pct(flip ? lo : hi);
                        cse = Pct(p[7] & 0xF);
                        lc = (chg & (flip ? 0x2 : 0x1)) != 0;
                        rc = (chg & (flip ? 0x1 : 0x2)) != 0;
                        cc = (chg & 0x4) != 0;
                        lastSeen = DateTime.Now; lastRssi = a.RawSignalStrengthInDBm;
                    }
                }
            }
            catch { }
        }

        static int Pct(int v) { return v == 10 ? 100 : (v >= 0 && v <= 9 ? v * 10 + 5 : -1); }

        public DeviceState Read()
        {

            var st = new DeviceState { Name = Name, Glyph = "", HasPods = true };
            st.Connected = btId != null && DevProps.Connected(btId);
            if (st.Connected && watcher == null) { Start(); JustStarted = true; }      // scan only while the AirPods are connected
            else if (!st.Connected && watcher != null) Stop();
            lock (gate)
            {
                bool fresh = (DateTime.Now - lastSeen).TotalSeconds < 120;
                if (fresh)
                {
                    st.Left = left; st.Right = right; st.Case = cse;
                    st.LeftChg = lc; st.RightChg = rc; st.CaseChg = cc;
                    var buds = new[] { left, right }.Where(x => x >= 0).ToList();
                    st.Percent = buds.Count > 0 ? buds.Min() : -1;
                    st.Charging = lc || rc;
                }
                if (st.Connected && watcher == null) st.Note = "Bluetooth scan could not start";
                else if (!st.Connected && !fresh) st.Note = "Not connected";
                else if (!fresh) st.Note = "Open the case or put them in your ears";
                else if (!st.Connected) st.Note = "Nearby, but not connected to this PC";
                else st.Note = "";
            }
            if (st.Percent >= 0) st.Approx = true;   // AirPods report in 10% steps
            return st;
        }
    }

    // ------------------------------------------------------------ Logitech G733
    static class G733Reader
    {
        // --- SetupAPI / HID
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid g; public int flags; public IntPtr r; }
        [StructLayout(LayoutKind.Sequential)]
        struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort Version; }
        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort a, b, c, d, e, f, g, h, i, j;
        }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(Microsoft.Win32.SafeHandles.SafeFileHandle h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(Microsoft.Win32.SafeHandles.SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ref HIDP_CAPS c);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(Microsoft.Win32.SafeHandles.SafeFileHandle h, StringBuilder s, int len);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr e, IntPtr w, int flags);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr s, ref SP_DEVICE_INTERFACE_DATA d, IntPtr buf, int size, out int req, IntPtr di);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string n, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);


        static readonly ushort[] HeadsetPids = { 0x0AB5, 0x0AFE, 0x0AFF, 0x0B1F, 0x0B3A };   // G733 receivers seen so far
        static readonly Dictionary<string, int> featCache = new Dictionary<string, int>();

        public static List<string> Paths(Func<string, bool> keep)
        {
            var res = new List<string>();
            Guid g; HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
            if (set == new IntPtr(-1)) return res;
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new SP_DEVICE_INTERFACE_DATA(); d.cbSize = Marshal.SizeOf(d);
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                    int req; SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                    IntPtr buf = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetailW(set, ref d, buf, req, out req, IntPtr.Zero))
                        {
                            string p = Marshal.PtrToStringUni(buf + 4);
                            if (keep(p)) res.Add(p);
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return res;
        }

        public static bool Known()
        {
            return DevProps.Ids("USB").Any(i => Regex.IsMatch(i, @"^USB\\VID_046D&PID_(0AB5|0AFE|0AFF|0B1F|0B3A)\\", RegexOptions.IgnoreCase));
        }

        public static DeviceState Read()
        {
            var st = new DeviceState { Key = "g733", Name = "Logitech G733", Glyph = "" };
            bool dongle = false;
            try
            {
                foreach (var path in Paths(p => p.IndexOf("vid_046d", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    using (var h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000 /*OVERLAPPED*/, IntPtr.Zero))
                    {
                        if (h.IsInvalid) continue;
                        var at = new HIDD_ATTRIBUTES(); at.Size = Marshal.SizeOf(at);
                        if (!HidD_GetAttributes(h, ref at)) continue;
                        var sb = new StringBuilder(128); HidD_GetProductString(h, sb, 256);
                        bool isG733 = HeadsetPids.Contains(at.ProductID) || sb.ToString().IndexOf("G733", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!isG733) continue;
                        dongle = true;
                        IntPtr pp; if (!HidD_GetPreparsedData(h, out pp)) continue;
                        var caps = new HIDP_CAPS(); HidP_GetCaps(pp, ref caps); HidD_FreePreparsedData(pp);
                        if (caps.UsagePage < 0xFF00 || caps.OutputReportByteLength != 20) continue;   // HID++ long report collection
                        if (QueryHidpp(h, path, caps.InputReportByteLength, at.ProductID, st)) return st;
                    }
                }
            }
            catch (Exception) { }

            // fall back to what G HUB last saved
            int ghub; DateTime when; bool fromGhub = GHub(out ghub, out when);
            if (dongle)
            {
                st.Connected = true;
                if (fromGhub && (DateTime.Now - when).TotalMinutes < 2) { st.Percent = ghub; st.Note = "from G HUB"; }
                else st.Note = "Headset is off or out of range";
            }
            else st.Note = "Receiver not plugged in";
            return st;
        }

        static bool QueryHidpp(Microsoft.Win32.SafeHandles.SafeFileHandle h, string path, int inLen, int pid, DeviceState st)
        {
            using (var fs = new FileStream(h, FileAccess.ReadWrite, 64, true))
            {
                // 0x1004 unified battery (%), 0x1000 battery status (%), 0x1F20 ADC (millivolts)
                foreach (int feat in new[] { 0x1004, 0x1000, 0x1F20 })
                {
                    string ck = path + feat;
                    int idx;
                    if (!featCache.TryGetValue(ck, out idx))
                    {
                        var r = Send(fs, inLen, 0x00, 0x0, new byte[] { (byte)(feat >> 8), (byte)feat });
                        if (r == null) return false;                // headset off / not answering
                        idx = r[4];
                        featCache[ck] = idx;
                    }
                    if (idx == 0) continue;
                    byte[] resp = Send(fs, inLen, (byte)idx, feat == 0x1004 ? 0x1 : 0x0, new byte[0]);
                    if (resp == null) continue;
                    st.Connected = true;
                    if (feat == 0x1004) { st.Percent = resp[4]; st.Charging = resp[6] == 1 || resp[6] == 2; st.Note = ""; }
                    else if (feat == 0x1000) { st.Percent = resp[4]; st.Charging = resp[6] >= 1 && resp[6] <= 3; st.Note = ""; }
                    else
                    {
                        int mv = (resp[4] << 8) | resp[5];
                        bool chg = (resp[6] & 0x02) != 0;      // 1 = on battery, 3 = charging
                        int g = -1; DateTime when;
                        if (chg && (!GHub(out g, out when) || (DateTime.Now - when).TotalHours > 12)) g = -1;
                        FromAdc(st, mv, chg, pid, g);
                    }
                    if (st.Percent > 100) st.Percent = 100;
                    return true;
                }
            }
            return false;
        }

        static byte[] Send(FileStream fs, int inLen, byte featIdx, int func, byte[] args)
        {
            const byte SW = 0x0B;
            var msg = new byte[20];
            msg[0] = 0x11; msg[1] = 0xFF; msg[2] = featIdx; msg[3] = (byte)((func << 4) | SW);
            Array.Copy(args, 0, msg, 4, Math.Min(args.Length, 16));
            fs.Write(msg, 0, 20);
            var deadline = DateTime.Now.AddMilliseconds(900);
            var buf = new byte[Math.Max(inLen, 20)];
            while (DateTime.Now < deadline)
            {
                var ar = fs.BeginRead(buf, 0, buf.Length, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(deadline - DateTime.Now)) { return null; }   // pending read is cancelled when the handle closes
                int n = fs.EndRead(ar);
                if (n < 7 || buf[0] != 0x11 || buf[1] != 0xFF) continue;
                if (buf[2] == 0xFF && buf[3] == featIdx) return null;                    // HID++ error
                if (buf[2] == featIdx && (buf[3] & 0x0F) == SW) return (byte[])buf.Clone();
            }
            return null;
        }

        // millivolts at 100, 95, 90 ... 5, 1 percent, on battery. The two G733 versions have different cells;
        // the 0AFE table is within 1% of what G HUB shows, 0AB5 is not checked on hardware.
        static readonly int[] Volts0AFE = { 3871, 3850, 3836, 3825, 3814, 3805, 3797, 3790, 3783, 3777, 3768, 3755, 3745, 3736, 3725, 3709, 3688, 3683, 3678, 3626, 3506 };
        static readonly int[] Volts0AB5 = { 4175, 4127, 4086, 4054, 4001, 3968, 3944, 3914, 3875, 3840, 3818, 3800, 3783, 3771, 3759, 3744, 3725, 3695, 3675, 3630, 3428 };
        static int lastOnBattery = -1;

        // While charging the voltage is nearly the same at every level, so it cannot give a percentage (G HUB tries
        // and jumps from 73% to 100% within minutes). Show the last level on battery: ours, else the one G HUB saved.
        public static void FromAdc(DeviceState st, int mv, bool charging, int pid, int ghub)
        {
            st.Charging = charging; st.Note = mv + " mV";
            if (!charging) { st.Percent = lastOnBattery = Logitech.FromVolts(mv, pid == 0x0AB5 ? Volts0AB5 : Volts0AFE); st.Approx = true; }
            else
            {
                if (lastOnBattery < 0) lastOnBattery = ghub;
                st.Percent = lastOnBattery; st.Approx = lastOnBattery >= 0;
                st.Note = lastOnBattery >= 0 ? "Charging  ·  level before charging" : "Charging  ·  level shows after unplugging";
            }
        }

        // G HUB keeps "battery/g733/percentage" in its settings.db; new values sit in settings.db-wal until G HUB merges them
        static DateTime ghRead; static int ghPct = -1; static DateTime ghWhen;
        public static bool GHub(out int pct, out DateTime when)
        {
            if ((DateTime.Now - ghRead).TotalSeconds > 20)
            {
                ghRead = DateTime.Now; ghPct = -1; ghWhen = DateTime.MinValue;
                string db = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LGHUB", "settings.db");
                foreach (var file in new[] { db, db + "-wal" })
                    try
                    {
                        if (!File.Exists(file)) continue;
                        using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) Newest(f, ref ghPct, ref ghWhen);
                    }
                    catch { }
            }
            pct = ghPct; when = ghWhen;
            return pct >= 0;
        }

        // newest on-battery G733 entry in the file, read in small blocks because the log can be several MB
        public static void Newest(Stream f, ref int pct, ref DateTime when)
        {
            const int Overlap = 1024;
            var buf = new byte[65536]; int kept = 0, n;
            while ((n = f.Read(buf, kept, buf.Length - kept)) > 0)
            {
                int len = kept + n;
                string t = Encoding.ASCII.GetString(buf, 0, len);
                if (t.IndexOf("battery/g733/percentage", StringComparison.Ordinal) >= 0)
                    foreach (Match m in Regex.Matches(t, "\"battery/g733/percentage\"\\s*:\\s*\\{[^}]*?\"percentage\"\\s*:\\s*(\\d{1,3})\\b[^}]*?\"time\"\\s*:\\s*\"([^\"]+)\""))
                    {
                        DateTime w;
                        if (m.Value.IndexOf("\"isCharging\": true", StringComparison.Ordinal) >= 0) continue;
                        if (!DateTime.TryParse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out w)) continue;
                        w = w.ToLocalTime();
                        if (w > when) { when = w; pct = Math.Min(100, int.Parse(m.Groups[1].Value)); }
                    }
                kept = Math.Min(Overlap, len);
                Buffer.BlockCopy(buf, len - kept, buf, 0, kept);
            }
        }
    }

    // ------------------------------------------- Lenovo Legion 2.4 GHz receiver
    // Config interface (MI_02, 64-byte reports). Replies, without the report id:
    //   0x0E: [2] = mouse is linked to this receiver
    //   0x0B: [2..3] = millivolts (little-endian), [4] = battery %
    static class LegionReceiver
    {
        static readonly Dictionary<string, string> Models = new Dictionary<string, string>
        {
            { "6135", "Legion M600s Mouse" },
            { "60e5", "Legion M600 Mouse" },
        };

        static string Pid(string path)
        {
            var m = Regex.Match(path, @"vid_17ef&pid_([0-9a-f]{4})&mi_02", RegexOptions.IgnoreCase);
            return m.Success && Models.ContainsKey(m.Groups[1].Value.ToLowerInvariant()) ? m.Groups[1].Value.ToLowerInvariant() : null;
        }

        public static List<DeviceState> Read()
        {
            var res = new List<DeviceState>();
            foreach (var path in G733Reader.Paths(p => Pid(p) != null))
            {
                IHidPort port = null;
                try { port = HidPort.Open(new HidColl { Path = path, In = 65, Out = 65 }, false); res.Add(Read(port, Pid(path))); }
                catch { }
                finally { if (port != null) port.Dispose(); }
            }
            return res;
        }

        public static DeviceState Read(IHidPort port, string pid)
        {
            var st = Dongles.Make("legion:" + pid, Models[pid], Glyphs.Mouse);
            // without this check a mouse that moved to Bluetooth would still look connected here
            var link = port == null ? null : Dongles.Ask(port, new byte[] { 0, 0x0E }, 500, r => r.Length > 2 && r[0] == 0x0E);
            if (port == null || (link != null && link[2] == 0)) return Dongles.Silent(st);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var r = Dongles.Ask(port, new byte[] { 0, 0x0B }, 800, x => x.Length > 4 && x[0] == 0x0B);
                int mv = r == null ? 0 : r[2] | (r[3] << 8);
                if (mv == 0) continue;                   // mouse asleep
                st.Percent = Math.Min(100, (int)r[4]);
                st.Note += "  ·  " + mv + " mV";
                return st;
            }
            return Dongles.Silent(st);
        }
    }
    // --------------------------------------------------------------- DualSense
    static class DualSenseReader
    {
        [DllImport("hid.dll")] static extern bool HidD_GetFeature(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte[] buf, int len);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string n, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);

        [StructLayout(LayoutKind.Sequential)]
        struct CAPS { public ushort Usage, UsagePage, In, Out, Feat; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] r; }
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(Microsoft.Win32.SafeHandles.SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ref CAPS c);
        static int FeatureLen(Microsoft.Win32.SafeHandles.SafeFileHandle h)
        {
            IntPtr pp; if (!HidD_GetPreparsedData(h, out pp)) return 64;
            var c = new CAPS(); HidP_GetCaps(pp, ref c); HidD_FreePreparsedData(pp);
            return c.Feat > 0 ? c.Feat : 64;
        }

        static bool IsPad(string p)
        {
            p = p.ToLowerInvariant();
            return (p.Contains("054c&pid_0ce6") || p.Contains("054c_pid&0ce6") || p.Contains("054c&pid_0df2") || p.Contains("054c_pid&0df2"));
        }

        public static bool UsbPresent()
        {
            return DevProps.Ids("USB").Any(i => Regex.IsMatch(i, @"^USB\\VID_054C&PID_(0CE6|0DF2)\\", RegexOptions.IgnoreCase) && DevProps.Present(i));
        }

        // battery % or -1. bluetooth=false reads the USB-connected pad.
        public static int Read(bool bluetooth, out bool charging)
        {
            charging = false;
            foreach (var path in G733Reader.Paths(IsPad))
            {
                bool bt = path.IndexOf("0002054c", StringComparison.OrdinalIgnoreCase) >= 0;
                if (bt != bluetooth) continue;
                var h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
                if (h.IsInvalid) { h.Dispose(); h = CreateFileW(path, 0x80000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero); }
                using (h)
                {
                    if (h.IsInvalid) continue;
                    using (var fs = new FileStream(h, FileAccess.Read, 1, true))
                    {
                        var buf = new byte[128];
                        bool asked = false;
                        for (int k = 0; k < 6; k++)
                        {
                            var ar = fs.BeginRead(buf, 0, buf.Length, null, null);
                            if (!ar.AsyncWaitHandle.WaitOne(800)) break;
                            int n = fs.EndRead(ar);
                            int idx = -1;
                            if (!bt && buf[0] == 0x01 && n >= 64) idx = 53;          // USB report
                            else if (bt && buf[0] == 0x31 && n >= 55) idx = 54;      // Bluetooth full report
                            else if (bt && buf[0] == 0x01 && !asked)
                            {
                                // Bluetooth "simple" mode has no battery; reading feature 0x05 switches to full reports
                                asked = true;
                                int fl = FeatureLen(h);
                                var f = new byte[Math.Max(fl, 64)]; f[0] = 0x05;
                                HidD_GetFeature(h, f, f.Length);
                                continue;
                            }
                            if (idx < 0) continue;
                            int lvl = buf[idx] & 0x0F, stt = buf[idx] >> 4;
                            charging = stt == 1;
                            if (stt == 2) return 100;
                            return Math.Min(100, lvl * 10 + 5);
                        }
                    }
                }
            }
            return -1;
        }
    }

    // ------------------------------------------------------------------- popup
    class Popup : Form
    {
        public List<DeviceState> Data = new List<DeviceState>();
        public DateTime Updated;
        readonly Font fName = new Font("Segoe UI Semibold", 10f);
        readonly Font fSmall = new Font("Segoe UI", 8.5f);
        readonly Font fPct = new Font("Segoe UI Semibold", 13f);
        readonly Font fGlyph = new Font(FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets", 15f);

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);

        public Popup()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; BackColor = Color.FromArgb(32, 32, 32);
            DoubleBuffered = true; Width = 330; Height = 100;
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/; return cp; }
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2; try { DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
            int dark = 1; try { DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
        }

        float sc = 0; float S { get { if (sc == 0) using (var g = CreateGraphics()) sc = g.DpiX / 96f; return sc; } }
        int RowH(DeviceState d) { return (int)((d.HasPods && d.Left + d.Right + d.Case > -3 ? 70 : 58) * S); }

        public void Layout2()
        {
            int h = (int)(38 * S);
            foreach (var d in Data) h += RowH(d);
            if (Data.Count == 0) h += (int)(52 * S);
            Height = h + (int)(8 * S); Width = (int)(360 * S);
            Invalidate();
        }

        static Color Level(int p) { return p < 0 ? Color.FromArgb(110, 110, 110) : p <= 15 ? Color.FromArgb(232, 72, 72) : p <= 30 ? Color.FromArgb(240, 170, 50) : Color.FromArgb(90, 200, 120); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            float s = S, pad = 16 * s;
            using (var dim = new SolidBrush(Color.FromArgb(160, 160, 160)))
            using (var white = new SolidBrush(Color.FromArgb(240, 240, 240)))
            {
                g.DrawString("Wireless devices", fSmall, dim, pad, 12 * s);
                string up = Updated == DateTime.MinValue ? "" : Updated.ToString("h:mm tt");
                var us = g.MeasureString(up, fSmall);
                g.DrawString(up, fSmall, dim, Width - pad - us.Width, 12 * s);
                float y = 36 * s;
                if (Data.Count == 0)
                {
                    using (var line = new Pen(Color.FromArgb(50, 50, 50))) g.DrawLine(line, pad, y, Width - pad, y);
                    g.DrawString("No selected device is connected", fName, white, pad, y + 8 * s);
                    g.DrawString("Right-click the icon → Choose devices", fSmall, dim, pad, y + 30 * s);
                }
                foreach (var d in Data)
                {
                    float rh = RowH(d);
                    using (var line = new Pen(Color.FromArgb(50, 50, 50))) g.DrawLine(line, pad, y, Width - pad, y);
                    var col = d.Connected ? Level(d.Percent) : Color.FromArgb(110, 110, 110);
                    using (var gb = new SolidBrush(d.Connected ? Color.FromArgb(220, 220, 220) : Color.FromArgb(120, 120, 120)))
                        g.DrawString(d.Glyph, fGlyph, gb, pad - 2 * s, y + 12 * s);
                    float x = pad + 34 * s;
                    g.DrawString(Trim(g, d.Name, fName, 225 * s), fName, d.Connected ? white : dim, x, y + 8 * s);

                    string pct = d.Percent >= 0 ? (d.Approx ? "~" : "") + d.Percent + "%" : "—";
                    var ps = g.MeasureString(pct, fPct);
                    using (var pb = new SolidBrush(d.Percent >= 0 ? col : Color.FromArgb(120, 120, 120)))
                        g.DrawString(pct, fPct, pb, Width - pad - ps.Width, y + 6 * s);
                    if (d.Charging)
                        g.DrawString("⚡", fName, white, Width - pad - ps.Width - 18 * s, y + 9 * s);

                    // bar
                    float bx = x, by = y + 32 * s, bw = Width - pad - x, bh = 5 * s;
                    using (var back = new SolidBrush(Color.FromArgb(55, 55, 55))) FillRound(g, back, bx, by, bw, bh);
                    if (d.Percent >= 0) using (var fb = new SolidBrush(col)) FillRound(g, fb, bx, by, Math.Max(bh, bw * d.Percent / 100f), bh);

                    float ny = y + 40 * s;
                    if (d.HasPods && d.Left + d.Right + d.Case > -3)
                    {
                        string pods = "L " + P(d.Left, d.LeftChg) + "     R " + P(d.Right, d.RightChg) + "     Case " + P(d.Case, d.CaseChg);
                        g.DrawString(pods, fSmall, white, x, ny); ny += 18 * s;
                    }
                    if (d.Note.Length > 0) g.DrawString(Trim(g, d.Note, fSmall, Width - pad - x), fSmall, dim, x, ny);
                    y += rh;
                }
            }
            using (var border = new Pen(Color.FromArgb(60, 60, 60))) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }

        static string P(int v, bool c) { return v < 0 ? "—" : v + "%" + (c ? " ⚡" : ""); }
        static string Trim(Graphics g, string t, Font f, float w)
        {
            if (g.MeasureString(t, f).Width <= w) return t;
            while (t.Length > 1 && g.MeasureString(t + "…", f).Width > w) t = t.Substring(0, t.Length - 1);
            return t + "…";
        }
        static void FillRound(Graphics g, Brush b, float x, float y, float w, float h)
        {
            using (var p = new GraphicsPath())
            {
                float r = h;
                p.AddArc(x, y, r, h, 90, 180); p.AddArc(x + w - r, y, r, h, 270, 180); p.CloseFigure();
                g.FillPath(b, p);
            }
        }
    }

    // ------------------------------------------------------- low-battery alert
    // own small window, so it shows even when Windows hides tray balloons
    class AlertWindow : Form
    {
        readonly string title; readonly string[] lines;
        readonly System.Windows.Forms.Timer life = new System.Windows.Forms.Timer { Interval = 10000 };
        readonly float s;
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int sz);

        public AlertWindow(string title, string body)
        {
            this.title = title; lines = body.Split('\n');
            Text = "Battery alert";
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; BackColor = Color.FromArgb(32, 32, 32); DoubleBuffered = true;
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            Size = new Size((int)(300 * s), (int)((48 + 20 * lines.Length) * s));
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - (int)(12 * s), wa.Bottom - Height - (int)(12 * s));
            Click += (a, b) => Close();
            life.Tick += (a, b) => Close();
            life.Start();
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80 | 0x8; return cp; }   // no-activate, tool window, topmost
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2; try { DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
            int dark = 1; try { DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var red = new SolidBrush(Color.FromArgb(232, 72, 72))) g.FillRectangle(red, 0, 0, 4 * s, Height);
            using (var ft = new Font("Segoe UI Semibold", 10.5f))
            using (var fb = new Font("Segoe UI", 9.5f))
            using (var white = new SolidBrush(Color.FromArgb(240, 240, 240)))
            using (var dim = new SolidBrush(Color.FromArgb(185, 185, 185)))
            {
                g.DrawString("⚠  " + title, ft, white, 16 * s, 12 * s);
                g.DrawString("×", ft, dim, Width - 24 * s, 10 * s);
                float y = 38 * s;
                foreach (var l in lines) { g.DrawString(l, fb, dim, 18 * s, y); y += 20 * s; }
            }
            using (var border = new Pen(Color.FromArgb(60, 60, 60))) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }
        protected override void OnFormClosed(FormClosedEventArgs e) { life.Dispose(); base.OnFormClosed(e); }
    }

    // ------------------------------------------------------------------- tray
    class TrayApp : ApplicationContext
    {
        readonly NotifyIcon icon = new NotifyIcon();
        readonly Popup popup = new Popup();
        readonly Dictionary<string, AirPodsReader> pods = new Dictionary<string, AirPodsReader>();
        readonly ToolStripMenuItem devMenu = new ToolStripMenuItem("Choose devices");
        readonly System.Windows.Forms.Timer hideTimer = new System.Windows.Forms.Timer { Interval = 120 };
        readonly System.Windows.Forms.Timer pollTimer = new System.Windows.Forms.Timer { Interval = 60000 };
        readonly SynchronizationContext ui;
        List<DeviceState> data = new List<DeviceState>();
        int busy;
        Point lastMove; DateTime lastMoveAt; bool pinned;
        IntPtr lastHicon = IntPtr.Zero;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string AppName = "DeviceBattery";

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        [StructLayout(LayoutKind.Sequential)] struct NOTIFYICONIDENTIFIER { public int cbSize; public IntPtr hWnd; public uint uID; public Guid guidItem; }
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER id, out RECT r);

        public TrayApp()
        {
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            popup.CreateControl(); var _h = popup.Handle;

            var menu = new ContextMenuStrip();
            menu.Items.Add(devMenu);
            devMenu.DropDownItems.Add("…");
            devMenu.DropDownOpening += (s, e) => BuildDeviceMenu();
            devMenu.DropDown.Closing += (s, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true; };
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Refresh", null, (s, e) => Refresh());
            menu.Items.Add("Save device report", null, (s, e) => SaveReport());
            var startup = new ToolStripMenuItem("Start with Windows") { Checked = IsStartup() };
            startup.Click += (s, e) => { SetStartup(!startup.Checked); startup.Checked = IsStartup(); };
            menu.Items.Add(startup);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => ExitThread());
            icon.ContextMenuStrip = menu;

            icon.MouseMove += (s, e) => { lastMove = Cursor.Position; lastMoveAt = DateTime.Now; ShowPopup(); };
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) { pinned = !popup.Visible || !pinned; if (pinned) { ShowPopup(); Refresh(); } else popup.Hide(); } };
            hideTimer.Tick += (s, e) => CheckHide();
            pollTimer.Tick += (s, e) => Refresh();

            FirstRunSetup();
            SetIcon(-1, false);
            icon.Text = "Device battery";
            icon.Visible = true;

            pollTimer.Start();
            Refresh();
            // AirPods advertisements need a few seconds to arrive
            var t = new System.Windows.Forms.Timer { Interval = 6000 };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); Refresh(); };
            t.Start();
            PromoteIconLater();
        }

        void Refresh()
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var list = Collect(pods);
                bool again = UeSpeakers.JustStarted; UeSpeakers.JustStarted = false;
                lock (pods) foreach (var r in pods.Values) if (r.JustStarted) { r.JustStarted = false; again = true; }
                ui.Post(__ =>
                {
                    data = list; Apply(); Interlocked.Exchange(ref busy, 0);
                    if (again) Later(6000, Refresh);     // AirPods broadcasts need a few seconds after the scan starts
                    TrimMemory();
                }, null);
            });
        }

        // a separate process writes the report, then Notepad shows it
        void SaveReport()
        {
            string file = Path.Combine(Path.GetTempPath(), "device-battery-report.txt");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    using (var p = System.Diagnostics.Process.Start(Exe, "--report \"" + file + "\"")) p.WaitForExit(60000);
                    if (File.Exists(file)) System.Diagnostics.Process.Start("notepad.exe", "\"" + file + "\"");
                }
                catch { }
            });
        }

        // reads every known device once (also used by --snapshot)
        public static List<DeviceState> Collect(Dictionary<string, AirPodsReader> pods)
        {
                var list = new List<DeviceState>();
                bool ueOn = false;
                try
                {
                    foreach (var d in BtDevices.List())
                    {
                        try
                        {
                            DeviceState s;
                            if (d.AppleModel > 0) s = PodsFor(pods, d).Read();
                            else
                            {
                                s = BtDevices.Read(d);
                                if (d.UeSpeaker && s.Connected)
                                {
                                    ueOn = true;
                                    int ub = UeSpeakers.Battery(d.Mac);
                                    if (ub >= 0) { s.Percent = ub; s.Note = ""; }
                                    else if (s.Percent < 0) s.Note = "Waiting for the speaker's battery broadcast";
                                }
                                if (d.SonyPad && s.Connected)
                                {
                                    bool c; int p = DualSenseReader.Read(true, out c);
                                    s.Percent = p; s.Charging = c; s.Approx = p >= 0;
                                    s.Note = p >= 0 ? "" : "No battery reading yet — press the PS button";
                                }
                            }
                            s.Key = d.Key; s.DefaultOn = !d.IsPhone;
                            list.Add(s);
                        }
                        catch { }
                    }
                }
                catch { }
                try { UeSpeakers.Listen(ueOn); } catch { }
                try { if (G733Reader.Known()) list.Add(G733Reader.Read()); } catch { }
                var dongles = new List<DeviceState>();
                try { dongles.AddRange(Dongles.Read()); } catch { }
                try { foreach (var l in LegionReceiver.Read()) { Dongles.Remember(l, DateTime.Now); dongles.Add(l); } } catch { }
                list.AddRange(Dongles.NotOnBluetooth(dongles, list));
                try
                {
                    if (DualSenseReader.UsbPresent())
                    {
                        bool c; int p = DualSenseReader.Read(false, out c);
                        list.Add(new DeviceState { Key = "ds:usb", Name = "DualSense (USB)", Glyph = Glyphs.Pad, Connected = true, Percent = p, Charging = c, Approx = p >= 0 });
                    }
                }
                catch { }
                return list;
        }

        static AirPodsReader PodsFor(Dictionary<string, AirPodsReader> pods, BtDevice d)
        {
            lock (pods)
            {
                AirPodsReader r;
                if (!pods.TryGetValue(d.Key, out r))
                {
                    r = new AirPodsReader((d.Ids.FirstOrDefault(i => i.StartsWith("BTHENUM\\DEV_", StringComparison.OrdinalIgnoreCase)) ?? d.Ids[0]), d.AppleModel, d.Name);
                    pods[d.Key] = r;
                }
                return r;
            }
        }

        // ---- which devices the user wants to see
        const string ChoiceKey = @"Software\DeviceBattery\Devices";
        static Dictionary<string, bool> choices;
        public static bool IsOn(DeviceState d)
        {
            if (choices == null)
            {
                choices = new Dictionary<string, bool>();
                using (var k = Registry.CurrentUser.OpenSubKey(ChoiceKey))
                    if (k != null) foreach (var n in k.GetValueNames()) choices[n] = (k.GetValue(n) as int? ?? 1) != 0;
            }
            bool v;
            return choices.TryGetValue(d.Key, out v) ? v : d.DefaultOn;
        }
        static void SetOn(string key, bool on)
        {
            choices[key] = on;
            using (var k = Registry.CurrentUser.CreateSubKey(ChoiceKey)) k.SetValue(key, on ? 1 : 0, RegistryValueKind.DWord);
        }

        // ---- keep RAM low: hand unused pages back to Windows after each refresh
        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr p, IntPtr min, IntPtr max);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        static void TrimMemory()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }

        static void Later(int ms, Action a)
        {
            var t = new System.Windows.Forms.Timer { Interval = ms };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); a(); };
            t.Start();
        }

        void BuildDeviceMenu()
        {
            devMenu.DropDownItems.Clear();
            if (data.Count == 0) { devMenu.DropDownItems.Add(new ToolStripMenuItem("(loading…)") { Enabled = false }); return; }
            foreach (var d in data.OrderByDescending(x => x.Connected).ThenBy(x => x.Name))
            {
                string state = d.Connected ? (d.Percent >= 0 ? d.Percent + "%" : "connected") : "not connected";
                var it = new ToolStripMenuItem(d.Name + "   ·   " + state) { Checked = IsOn(d), CheckOnClick = true, Tag = d.Key };
                it.CheckedChanged += (s, e) => { var mi = (ToolStripMenuItem)s; SetOn((string)mi.Tag, mi.Checked); Apply(); };
                devMenu.DropDownItems.Add(it);
            }
        }

        List<DeviceState> Visible() { return data.Where(d => d.Connected && IsOn(d)).OrderBy(d => d.Name).ToList(); }

        void Apply()
        {
            var visible = Visible();
            var known = visible.Where(d => d.Percent >= 0).ToList();
            LowBatteryAlert(known);
            int min = known.Count > 0 ? known.Min(d => d.Percent) : -1;
            SetIcon(min, known.Any(d => d.Percent == min && d.Charging));
            var sb = new StringBuilder();
            foreach (var d in visible)
            {
                string n = d.Name.Length > 12 ? d.Name.Substring(0, 12) : d.Name;
                sb.Append(n).Append(": ").Append(d.Percent >= 0 ? d.Percent + "%" : "?").Append('\n');
            }
            string tip = visible.Count == 0 ? "No device connected" : sb.ToString().TrimEnd();
            icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            popup.Data = visible; popup.Updated = DateTime.Now; popup.Layout2();
            if (popup.Visible) PlacePopup();
        }

        // ---- small alert once a device reaches 10%; it re-arms after charging or above 25%
        readonly HashSet<string> alerted = new HashSet<string>();
        AlertWindow alertWin;
        void LowBatteryAlert(List<DeviceState> devices)
        {
            var low = new List<DeviceState>();
            foreach (var d in devices)
            {
                if (d.Charging || d.Percent > 25) { alerted.Remove(d.Key); continue; }
                if (d.Percent <= 10 && alerted.Add(d.Key)) low.Add(d);
            }
            if (low.Count == 0) return;
            string msg = string.Join("\n", low.Select(d => d.Name + " — " + (d.Approx ? "~" : "") + d.Percent + "%")) + "\nPlease charge soon";
            if (alertWin != null && !alertWin.IsDisposed) alertWin.Close();
            alertWin = new AlertWindow(low.Count == 1 ? "Low battery" : "Low battery (" + low.Count + " devices)", msg);
            alertWin.Show();
            System.Media.SystemSounds.Asterisk.Play();
        }

        int iconPct = -2; bool iconChg;
        void SetIcon(int pct, bool charging)
        {
            if (pct == iconPct && charging == iconChg) return;
            iconPct = pct; iconChg = charging;
            int sz = 32;
            using (var bmp = new Bitmap(sz, sz))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                Color c = pct < 0 ? Color.FromArgb(200, 200, 200) : pct <= 15 ? Color.FromArgb(240, 80, 80) : pct <= 30 ? Color.FromArgb(245, 180, 60) : Color.White;
                // battery outline
                using (var pen = new Pen(c, 2.4f)) g.DrawRectangle(pen, 2, 6, 25, 20);
                using (var b = new SolidBrush(c)) g.FillRectangle(b, 28, 12, 3, 8);
                string txt = pct < 0 ? "?" : pct >= 100 ? "F" : pct.ToString();
                using (var f = new Font("Segoe UI", txt.Length > 1 ? 12.5f : 14f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var b = new SolidBrush(charging ? Color.FromArgb(120, 220, 255) : c))
                {
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(txt, f, b, new RectangleF(2, 6, 26, 21), sf);
                }
                IntPtr h = bmp.GetHicon();
                icon.Icon = Icon.FromHandle(h);
                if (lastHicon != IntPtr.Zero) DestroyIcon(lastHicon);
                lastHicon = h;
            }
        }

        void ShowPopup()
        {
            if (!popup.Visible)
            {
                popup.Data = Visible(); popup.Layout2();
                PlacePopup();
                popup.Show();
                Refresh();
            }
            hideTimer.Start();
        }

        void PlacePopup()
        {
            var anchor = IconRect();
            Point c = anchor.HasValue ? new Point(anchor.Value.X + anchor.Value.Width / 2, anchor.Value.Y) : Cursor.Position;
            var wa = Screen.FromPoint(c).WorkingArea;
            int x = Math.Max(wa.Left + 8, Math.Min(c.X - popup.Width / 2, wa.Right - popup.Width - 8));
            int y = wa.Bottom - popup.Height - 10;
            if (c.Y < wa.Top + 40) y = wa.Top + 10;      // taskbar at the top
            popup.Location = new Point(x, y);
        }

        Rectangle? IconRect()
        {
            try
            {
                var f = typeof(NotifyIcon).GetField("window", BindingFlags.NonPublic | BindingFlags.Instance);
                var idf = typeof(NotifyIcon).GetField("id", BindingFlags.NonPublic | BindingFlags.Instance);
                var w = (NativeWindow)f.GetValue(icon);
                var id = new NOTIFYICONIDENTIFIER { hWnd = w.Handle, uID = (uint)(int)idf.GetValue(icon) };
                id.cbSize = Marshal.SizeOf(id);
                RECT r;
                if (Shell_NotifyIconGetRect(ref id, out r) == 0) return new Rectangle(r.L, r.T, r.R - r.L, r.B - r.T);
            }
            catch { }
            return null;
        }

        void CheckHide()
        {
            if (!popup.Visible) { hideTimer.Stop(); return; }
            if (pinned) return;
            var p = Cursor.Position;
            if (popup.Bounds.Contains(p)) return;
            var r = IconRect();
            if (r.HasValue) { var rr = r.Value; rr.Inflate(6, 6); if (rr.Contains(p)) return; }
            if (Math.Abs(p.X - lastMove.X) < 16 && Math.Abs(p.Y - lastMove.Y) < 16) return;   // still resting on the icon
            if ((DateTime.Now - lastMoveAt).TotalMilliseconds < 400) return;                 // time to move up into the popup
            popup.Hide(); hideTimer.Stop(); TrimMemory();
        }

        // ---- start with Windows, and pin the icon next to the clock (first run only)
        static string Exe { get { return Application.ExecutablePath; } }
        static bool IsStartup()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(AppName) != null;
        }
        static void SetStartup(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (on) k.SetValue(AppName, "\"" + Exe + "\""); else k.DeleteValue(AppName, false);
        }
        static void FirstRunSetup()
        {
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\DeviceBattery"))
            {
                if (k.GetValue("Setup") == null) { SetStartup(true); k.SetValue("Setup", 1); }
                else if (IsStartup()) SetStartup(true);   // keep path current if the exe was moved
            }
        }

        void PromoteIconLater()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\DeviceBattery"))
                if (k != null && k.GetValue("Promoted") != null) return;
            int tries = 0;
            var t = new System.Windows.Forms.Timer { Interval = 3000 };
            t.Tick += (s, e) =>
            {
                if (TryPromote() || ++tries > 20) { t.Stop(); t.Dispose(); }
            };
            t.Start();
        }

        static bool TryPromote()
        {
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
                {
                    if (root == null) return false;
                    foreach (var name in root.GetSubKeyNames())
                        using (var k = root.OpenSubKey(name, true))
                        {
                            var p = k == null ? null : k.GetValue("ExecutablePath") as string;
                            if (p == null || !string.Equals(Path.GetFullPath(Environment.ExpandEnvironmentVariables(p)), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase)) continue;
                            k.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                            using (var a = Registry.CurrentUser.CreateSubKey(@"Software\DeviceBattery")) a.SetValue("Promoted", 1);
                            return true;
                        }
                }
            }
            catch { }
            return false;
        }

        protected override void ExitThreadCore()
        {
            lock (pods) foreach (var r in pods.Values) r.Stop();
            icon.Visible = false; icon.Dispose();
            popup.Close();
            base.ExitThreadCore();
        }
    }

    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr v);

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--dump") { Dump(); return; }
            if (args.Length > 1 && args[0] == "--report") { Report(args[1]); return; }
            if (args.Length > 0 && args[0] == "--preview") { Preview(); return; }
            if (args.Length > 0 && args[0] == "--snapshot") { Snapshot(); return; }
            if (args.Length > 0 && args[0] == "--alerttest")      // shows a sample alert on screen for 10 s
            {
                try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
                var w = new AlertWindow("Low battery", "Test alert — everything is fine\nPlease charge soon");
                w.FormClosed += (s, e) => Application.ExitThread();
                w.Show(); System.Media.SystemSounds.Asterisk.Play();
                Application.Run();
                return;
            }
            if (args.Length > 0 && args[0] == "--alertpreview")
            {
                try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
                var w = new AlertWindow("Low battery (2 devices)", "Legion M600s Mouse — 5%\nLogitech G733 — ~4%\nPlease charge soon");
                w.CreateControl();
                using (var bmp = new Bitmap(w.Width, w.Height)) { w.DrawToBitmap(bmp, new Rectangle(0, 0, w.Width, w.Height)); bmp.Save(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "alert.png")); }
                return;
            }
            bool created;
            using (var m = new Mutex(true, "Local\\DeviceBatteryTray", out created))
            {
                if (!created) return;
                try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp());
            }
        }

        // layout check with sample values:  DeviceBattery.exe --preview  -> preview.png
        static void Preview()
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
            var p = new Popup();
            p.Data = new List<DeviceState> {
                new DeviceState { Name = "Legion M600s Mouse", Glyph = "", Connected = true, Percent = 5, Note = "Bluetooth" },
                new DeviceState { Name = "AirPods Pro", Glyph = "", Connected = true, HasPods = true, Percent = 75, Approx = true, Left = 75, Right = 85, Case = 45, CaseChg = true },
                new DeviceState { Name = "Logitech G733", Glyph = "", Connected = true, Percent = 28, Charging = true, Note = "from G HUB" } };
            p.Updated = DateTime.Now; p.CreateControl(); p.Layout2();
            using (var bmp = new Bitmap(p.Width, p.Height)) { p.DrawToBitmap(bmp, new Rectangle(0, 0, p.Width, p.Height)); bmp.Save(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "preview.png")); }
        }

        // the real popup with live readings:  DeviceBattery.exe --snapshot  -> snapshot.png
        static void Snapshot()
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
            var pods = new Dictionary<string, AirPodsReader>();
            TrayApp.Collect(pods);
            List<DeviceState> now = null;
            for (int i = 0; i < 10; i++)          // give AirPods broadcasts up to ~20 s
            {
                Thread.Sleep(2000);
                now = TrayApp.Collect(pods);
                if (!now.Any(d => d.HasPods && d.Connected && (d.Percent < 0 || d.Case < 0))) break;
            }
            var p = new Popup();
            p.Data = now.Where(d => d.Connected && TrayApp.IsOn(d)).OrderBy(d => d.Name).ToList();
            foreach (var r in pods.Values) r.Stop();
            p.Updated = DateTime.Now; p.CreateControl(); p.Layout2();
            using (var bmp = new Bitmap(p.Width, p.Height)) { p.DrawToBitmap(bmp, new Rectangle(0, 0, p.Width, p.Height)); bmp.Save(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "snapshot.png")); }
        }

        // what "Save device report" writes
        static void Report(string file)
        {
            try { File.Delete(file); } catch { }
            var sb = new StringBuilder("Device Battery " + Assembly.GetExecutingAssembly().GetName().Version + "  ·  " + Environment.OSVersion.Version + "  ·  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\r\n\r\n");
            try { sb.Append(Dongles.Report()); } catch (Exception e) { sb.AppendLine("receivers failed: " + e.Message); }
            try
            {
                UeSpeakers.Listen(true); Thread.Sleep(12000);
                sb.AppendLine("\r\nBluetooth devices:");
                foreach (var b in BtDevices.List())
                {
                    var d = BtDevices.Read(b);
                    sb.AppendLine("  " + b.Name + "  connected=" + d.Connected + "  battery=" + d.Percent + (b.UeSpeaker ? "  UE broadcast=" + UeSpeakers.Battery(b.Mac) : ""));
                }
                UeSpeakers.Listen(false);
                sb.AppendLine("\r\nUE speaker broadcasts heard:\r\n" + (UeSpeakers.Heard.Length > 0 ? UeSpeakers.Heard : "  none"));
            }
            catch (Exception e) { sb.AppendLine("Bluetooth failed: " + e.Message); }
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
        }

        // console check:  DeviceBattery.exe --dump
        static void Dump()
        {
            var sb = new StringBuilder();
            Action<DeviceState, BtDevice> w = (d, b) => sb.AppendLine(string.Format("{0,-28} connected={1,-5} pct={2,4} chg={3,-5} L={4} R={5} C={6} default={7,-5} glyph={8:X4} apple={9:X}  {10}",
                d.Name, d.Connected, d.Percent, d.Charging, d.Left, d.Right, d.Case, b == null || !b.IsPhone, b == null ? 0 : (int)b.Glyph[0], b == null ? 0 : b.AppleModel, d.Note));
            foreach (var d in Dongles.Read()) w(d, null);
            foreach (var d in LegionReceiver.Read()) w(d, null);
            var list = BtDevices.List();
            var readers = new Dictionary<BtDevice, AirPodsReader>();
            foreach (var b in list.Where(x => x.AppleModel > 0)) { var r = new AirPodsReader(b.Ids[0], b.AppleModel, b.Name); r.Start(); readers[b] = r; }
            if (G733Reader.Known()) w(G733Reader.Read(), null); else sb.AppendLine("G733: receiver never plugged in");
            Thread.Sleep(8000);
            foreach (var b in list) w(readers.ContainsKey(b) ? readers[b].Read() : BtDevices.Read(b), b);
            foreach (var b in list.Where(x => x.SonyPad)) { bool c; int p = DualSenseReader.Read(true, out c); sb.AppendLine("DualSense BT battery: " + p + " charging=" + c); }
            if (DualSenseReader.UsbPresent()) { bool c; int p = DualSenseReader.Read(false, out c); sb.AppendLine("DualSense USB battery: " + p + " charging=" + c); }
            foreach (var r in readers.Values) r.Stop();
            int g; DateTime t; if (G733Reader.GHub(out g, out t)) sb.AppendLine("G HUB cache: " + g + "% at " + t);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "dump.txt"), sb.ToString());
        }
    }
}

