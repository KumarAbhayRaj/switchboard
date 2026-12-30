// Switchboard: one-click screen modes, keeps every screen at full resolution and max refresh,
// sound device and volume switching, runs System_Cleaner.bat and winget updates.
// Build with build.bat (uses the C# compiler that ships with Windows, C# 5).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Switchboard
{
    static class Native
    {
        public const uint QDC_ALL_PATHS = 0x1;
        public const uint QDC_ONLY_ACTIVE_PATHS = 0x2;
        public const uint SDC_TOPOLOGY_SUPPLIED = 0x10;
        public const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x20;
        public const uint SDC_APPLY = 0x80;
        public const uint SDC_SAVE_TO_DATABASE = 0x200;
        public const uint SDC_ALLOW_CHANGES = 0x400;
        public const uint SDC_ALLOW_PATH_ORDER_CHANGES = 0x2000;
        public const uint PATH_ACTIVE = 0x1;
        public const uint MODE_IDX_INVALID = 0xffffffff;
        public const uint MODE_TYPE_SOURCE = 1;

        public const int ENUM_CURRENT_SETTINGS = -1;
        public const int DM_PELSWIDTH = 0x80000;
        public const int DM_PELSHEIGHT = 0x100000;
        public const int DM_DISPLAYFREQUENCY = 0x400000;
        public const int CDS_UPDATEREGISTRY = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        public struct LUID { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RATIONAL { public uint Num; public uint Den; }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_SOURCE_INFO { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_TARGET_INFO
        {
            public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology;
            public uint rotation; public uint scaling; public RATIONAL refreshRate; public uint scanLineOrdering;
            public int targetAvailable; public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_INFO { public PATH_SOURCE_INFO sourceInfo; public PATH_TARGET_INFO targetInfo; public uint flags; }

        // DISPLAYCONFIG_MODE_INFO is a union; only the source-mode position is used here.
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        public struct MODE_INFO
        {
            [FieldOffset(0)] public uint infoType;
            [FieldOffset(4)] public uint id;
            [FieldOffset(8)] public LUID adapterId;
            [FieldOffset(16)] public uint srcWidth;
            [FieldOffset(20)] public uint srcHeight;
            [FieldOffset(24)] public uint srcPixelFormat;
            [FieldOffset(28)] public int srcX;
            [FieldOffset(32)] public int srcY;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct TARGET_NAME
        {
            public HEADER header; public uint flags; public uint outputTechnology;
            public ushort edidManufactureId; public ushort edidProductCodeId; public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string friendlyName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string devicePath;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SOURCE_NAME
        {
            public HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string gdiName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion; public short dmDriverVersion; public short dmSize; public short dmDriverExtra;
            public int dmFields; public int dmPositionX; public int dmPositionY; public int dmDisplayOrientation; public int dmDisplayFixedOutput;
            public short dmColor; public short dmDuplex; public short dmYResolution; public short dmTTOption; public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels; public int dmBitsPerPel; public int dmPelsWidth; public int dmPelsHeight;
            public int dmDisplayFlags; public int dmDisplayFrequency; public int dmICMMethod; public int dmICMIntent;
            public int dmMediaType; public int dmDitherType; public int dmReserved1; public int dmReserved2;
            public int dmPanningWidth; public int dmPanningHeight;
        }

        [DllImport("user32.dll")]
        public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
        [DllImport("user32.dll")]
        public static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PATH_INFO[] paths, ref uint numModes, [Out] MODE_INFO[] modes, IntPtr topologyId);
        [DllImport("user32.dll")]
        public static extern int SetDisplayConfig(uint numPaths, [In] PATH_INFO[] paths, uint numModes, [In] MODE_INFO[] modes, uint flags);
        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(ref TARGET_NAME request);
        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(ref SOURCE_NAME request);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int ChangeDisplaySettingsEx(string deviceName, ref DEVMODE devMode, IntPtr hwnd, int flags, IntPtr lParam);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    }

    class Monitor
    {
        public string Id;       // stable id, see Displays.TargetIds
        public string Name;     // the name shown in Switchboard (the user can rename it)
        public string Friendly; // the name the screen reports, like "MAG321UP OLED"
        public bool Laptop;     // the laptop's own panel
        public bool Active;
        public string GdiName;
    }

    class Config
    {
        public Native.PATH_INFO[] Paths;
        public Native.MODE_INFO[] Modes;
    }

    static class Displays
    {
        static void Check(int err, string what)
        {
            if (err != 0) throw new Win32Exception(err, "Could not " + what + " (Windows error " + err + ").");
        }

        public static Config Query(uint flags)
        {
            uint numPaths, numModes;
            Check(Native.GetDisplayConfigBufferSizes(flags, out numPaths, out numModes), "read the screen setup");
            var paths = new Native.PATH_INFO[numPaths];
            var modes = new Native.MODE_INFO[numModes];
            Check(Native.QueryDisplayConfig(flags, ref numPaths, paths, ref numModes, modes, IntPtr.Zero), "read the screen setup");
            Array.Resize(ref paths, (int)numPaths);
            Array.Resize(ref modes, (int)numModes);
            var c = new Config();
            c.Paths = paths;
            c.Modes = modes;
            return c;
        }

        static Native.TARGET_NAME TargetName(Native.PATH_TARGET_INFO target)
        {
            var t = new Native.TARGET_NAME();
            t.header.type = 2;
            t.header.size = (uint)Marshal.SizeOf(typeof(Native.TARGET_NAME));
            t.header.adapterId = target.adapterId;
            t.header.id = target.id;
            Native.DisplayConfigGetDeviceInfo(ref t);
            return t;
        }

        static string GdiName(Native.PATH_SOURCE_INFO source)
        {
            var s = new Native.SOURCE_NAME();
            s.header.type = 1;
            s.header.size = (uint)Marshal.SizeOf(typeof(Native.SOURCE_NAME));
            s.header.adapterId = source.adapterId;
            s.header.id = source.id;
            return Native.DisplayConfigGetDeviceInfo(ref s) == 0 ? s.gdiName : null;
        }

        // Internal, embedded DisplayPort, embedded UDI or LVDS = the laptop's own panel.
        static bool IsLaptopPanel(uint tech) { return tech == 0x80000000 || tech == 11 || tech == 13 || tech == 2; }

        static string Key(Native.LUID a, uint id)
        {
            return a.High + ":" + a.Low + ":" + id;
        }

        static string TargetKey(Native.PATH_INFO p) { return Key(p.targetInfo.adapterId, p.targetInfo.id); }

        // A stable id for every connected screen, from the maker and model code the screen itself reports (EDID),
        // so it stays the same on another port or after a restart. Identical screens get "#2", "#3" in port order.
        // Always built from all paths, so a screen keeps its id whether it is on or off.
        static Dictionary<string, string> TargetIds(Config all, Dictionary<string, Native.TARGET_NAME> names)
        {
            var baseIds = new Dictionary<string, string>();
            foreach (var p in all.Paths)
            {
                if (p.targetInfo.targetAvailable == 0) continue;
                string tk = TargetKey(p);
                if (baseIds.ContainsKey(tk)) continue;
                var t = TargetName(p.targetInfo);
                names[tk] = t;
                baseIds[tk] = t.edidManufactureId != 0 || t.edidProductCodeId != 0
                    ? "edid:" + t.edidManufactureId.ToString("X4") + "-" + t.edidProductCodeId.ToString("X4")
                    : !string.IsNullOrEmpty(t.devicePath) ? "path:" + t.devicePath.ToLowerInvariant() : "target:" + tk;
            }
            var ids = new Dictionary<string, string>();
            foreach (var group in baseIds.GroupBy(kv => kv.Value))
            {
                int n = 0;
                foreach (var kv in group.OrderBy(kv => names[kv.Key].devicePath ?? "", StringComparer.OrdinalIgnoreCase))
                    ids[kv.Key] = n++ == 0 ? kv.Value : kv.Value + "#" + n;
            }
            return ids;
        }

        public static List<Monitor> List()
        {
            var all = Query(Native.QDC_ALL_PATHS);
            var names = new Dictionary<string, Native.TARGET_NAME>();
            var ids = TargetIds(all, names);
            var byTarget = new Dictionary<string, Monitor>();
            var list = new List<Monitor>();
            foreach (var p in all.Paths)
            {
                if (p.targetInfo.targetAvailable == 0) continue;
                string tk = TargetKey(p);
                Monitor m;
                if (!byTarget.TryGetValue(tk, out m))
                {
                    var t = names[tk];
                    m = new Monitor();
                    m.Id = ids[tk];
                    m.Friendly = (t.friendlyName ?? "").Trim();
                    m.Laptop = IsLaptopPanel(t.outputTechnology);
                    byTarget[tk] = m;
                    list.Add(m);
                }
                if ((p.flags & Native.PATH_ACTIVE) != 0)
                {
                    m.Active = true;
                    m.GdiName = GdiName(p.sourceInfo);
                }
            }
            ScreenStore.Remember(list); // fills in the names
            return list;
        }

        public static void Restore(Config c)
        {
            Check(Native.SetDisplayConfig((uint)c.Paths.Length, c.Paths, (uint)c.Modes.Length, c.Modes,
                Native.SDC_APPLY | Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_SAVE_TO_DATABASE | Native.SDC_ALLOW_CHANGES),
                "go back to the old screen setup");
        }

        // Turns on exactly the wanted screens, puts each at full resolution and max Hz, then makes `primary` the main screen.
        public static void Apply(string[] wanted, string primary)
        {
            var all = Query(Native.QDC_ALL_PATHS);
            var ids = TargetIds(all, new Dictionary<string, Native.TARGET_NAME>());
            var pathIds = all.Paths.Select(p => p.targetInfo.targetAvailable == 0 ? null : ids[TargetKey(p)]).ToArray();
            var chosen = new List<Native.PATH_INFO>();
            var usedSources = new HashSet<string>();
            foreach (string k in wanted)
            {
                int best = -1;
                for (int i = 0; i < all.Paths.Length; i++)
                {
                    if (pathIds[i] != k) continue;
                    if (usedSources.Contains(Key(all.Paths[i].sourceInfo.adapterId, all.Paths[i].sourceInfo.id))) continue;
                    bool active = (all.Paths[i].flags & Native.PATH_ACTIVE) != 0;
                    if (best < 0 || (active && (all.Paths[best].flags & Native.PATH_ACTIVE) == 0)) best = i;
                }
                if (best < 0) throw new InvalidOperationException(ScreenStore.Name(k) + " is not connected, or is switched off.");
                var path = all.Paths[best];
                path.flags = Native.PATH_ACTIVE;
                path.sourceInfo.modeInfoIdx = Native.MODE_IDX_INVALID;
                path.targetInfo.modeInfoIdx = Native.MODE_IDX_INVALID;
                chosen.Add(path);
                usedSources.Add(Key(path.sourceInfo.adapterId, path.sourceInfo.id));
            }

            var arr = chosen.ToArray();
            // First try the layout Windows remembers for this combination, else let Windows pick one.
            int err = Native.SetDisplayConfig((uint)arr.Length, arr, 0, null,
                Native.SDC_APPLY | Native.SDC_TOPOLOGY_SUPPLIED | Native.SDC_ALLOW_PATH_ORDER_CHANGES);
            if (err != 0)
                err = Native.SetDisplayConfig((uint)arr.Length, arr, 0, null,
                    Native.SDC_APPLY | Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_ALLOW_CHANGES | Native.SDC_SAVE_TO_DATABASE);
            Check(err, "switch the screens");

            FixScreens();
            SetPrimary(primary);
        }

        static void SetPrimary(string id)
        {
            var ids = TargetIds(Query(Native.QDC_ALL_PATHS), new Dictionary<string, Native.TARGET_NAME>());
            var cur = Query(Native.QDC_ONLY_ACTIVE_PATHS);
            int modeIdx = -1;
            foreach (var p in cur.Paths)
            {
                string pid;
                if (ids.TryGetValue(TargetKey(p), out pid) && pid == id) { modeIdx = (int)p.sourceInfo.modeInfoIdx; break; }
            }
            if (modeIdx < 0 || modeIdx >= cur.Modes.Length) return;
            int dx = cur.Modes[modeIdx].srcX, dy = cur.Modes[modeIdx].srcY;
            if (dx == 0 && dy == 0) return;
            for (int i = 0; i < cur.Modes.Length; i++)
            {
                if (cur.Modes[i].infoType != Native.MODE_TYPE_SOURCE) continue;
                cur.Modes[i].srcX -= dx;
                cur.Modes[i].srcY -= dy;
            }
            Check(Native.SetDisplayConfig((uint)cur.Paths.Length, cur.Paths, (uint)cur.Modes.Length, cur.Modes,
                Native.SDC_APPLY | Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_SAVE_TO_DATABASE | Native.SDC_ALLOW_CHANGES),
                "set the main screen");
        }

        static Native.DEVMODE NewDevMode()
        {
            var d = new Native.DEVMODE();
            d.dmSize = (short)Marshal.SizeOf(typeof(Native.DEVMODE));
            return d;
        }

        // The screen's full resolution (largest it offers) at the highest refresh rate offered for it,
        // or at most maxHz when the user set a limit (0 = no limit). If nothing fits the limit, the limit is ignored.
        // Keeps the screen's current direction: a rotated (portrait) screen only gets portrait modes.
        static bool BestMode(string gdi, out Native.DEVMODE bestMode, int maxHz = 0)
        {
            if (maxHz > 0 && BestModeUnder(gdi, maxHz, out bestMode)) return true;
            return BestModeUnder(gdi, 0, out bestMode);
        }

        // Refresh rates the screen offers at its full resolution, highest first. Empty if the screen is off.
        public static List<int> RefreshRates(string gdi)
        {
            Native.DEVMODE best;
            var list = new List<int>();
            if (gdi == null || !BestModeUnder(gdi, 0, out best)) return list;
            for (int i = 0; ; i++)
            {
                var m = NewDevMode();
                if (!Native.EnumDisplaySettings(gdi, i, ref m)) break;
                if (m.dmPelsWidth == best.dmPelsWidth && m.dmPelsHeight == best.dmPelsHeight && m.dmDisplayFrequency > 1 && !list.Contains(m.dmDisplayFrequency))
                    list.Add(m.dmDisplayFrequency);
            }
            list.Sort();
            list.Reverse();
            return list;
        }

        static bool BestModeUnder(string gdi, int maxHz, out Native.DEVMODE bestMode)
        {
            bestMode = NewDevMode();
            var cur = NewDevMode();
            Native.EnumDisplaySettings(gdi, Native.ENUM_CURRENT_SETTINGS, ref cur);
            bool portrait = cur.dmPelsHeight > cur.dmPelsWidth;
            bool found = false;
            for (int i = 0; ; i++)
            {
                var m = NewDevMode();
                if (!Native.EnumDisplaySettings(gdi, i, ref m)) break;
                if ((m.dmPelsHeight > m.dmPelsWidth) != portrait) continue;
                if (maxHz > 0 && m.dmDisplayFrequency > maxHz) continue;
                long area = (long)m.dmPelsWidth * m.dmPelsHeight;
                long bestArea = (long)bestMode.dmPelsWidth * bestMode.dmPelsHeight;
                if (!found || area > bestArea || (area == bestArea && m.dmDisplayFrequency > bestMode.dmDisplayFrequency))
                {
                    bestMode = m;
                    found = true;
                }
            }
            return found;
        }

        // When each screen was last changed. A screen is changed at most once per 30 seconds, so the app
        // can never fight Windows in a loop while a cable reconnects.
        static readonly Dictionary<string, DateTime> lastFix = new Dictionary<string, DateTime>();

        // Where a screen sits on the desktop, in real pixels.
        public static Rectangle Bounds(string gdi)
        {
            var cur = NewDevMode();
            if (!Native.EnumDisplaySettings(gdi, Native.ENUM_CURRENT_SETTINGS, ref cur)) return Rectangle.Empty;
            return new Rectangle(cur.dmPositionX, cur.dmPositionY, cur.dmPelsWidth, cur.dmPelsHeight);
        }

        // Puts every screen that is on back to full resolution at max Hz if it drifted. Returns one line per screen.
        public static string FixScreens()
        {
            var lines = new List<string>();
            foreach (var m in List().Where(s => s.Active && s.GdiName != null))
            {
                DateTime last;
                bool cooling = lastFix.TryGetValue(m.GdiName, out last) && (DateTime.Now - last).TotalSeconds < 30;
                string label = m.Name;
                Native.DEVMODE best;
                var saved = ScreenStore.Get(m.Id);
                if (!BestMode(m.GdiName, out best, saved != null ? saved.MaxHz : 0)) { lines.Add(label + ": could not read its modes."); continue; }
                string mode = best.dmPelsWidth + " × " + best.dmPelsHeight + "  ·  " + best.dmDisplayFrequency + " Hz";

                var cur = NewDevMode();
                Native.EnumDisplaySettings(m.GdiName, Native.ENUM_CURRENT_SETTINGS, ref cur);
                if (cur.dmPelsWidth == best.dmPelsWidth && cur.dmPelsHeight == best.dmPelsHeight && cur.dmDisplayFrequency == best.dmDisplayFrequency)
                {
                    lines.Add(label + "   " + mode);
                    continue;
                }
                if (cooling)
                {
                    lines.Add(label + "   " + cur.dmPelsWidth + " × " + cur.dmPelsHeight + "  ·  " + cur.dmDisplayFrequency + " Hz  (will recheck)");
                    continue;
                }
                best.dmFields = Native.DM_PELSWIDTH | Native.DM_PELSHEIGHT | Native.DM_DISPLAYFREQUENCY;
                int r = Native.ChangeDisplaySettingsEx(m.GdiName, ref best, IntPtr.Zero, Native.CDS_UPDATEREGISTRY, IntPtr.Zero);
                lastFix[m.GdiName] = DateTime.Now;
                lines.Add(r == 0 ? label + "   " + mode + "  (fixed)" : label + ": could not set " + mode + " (Windows code " + r + ").");
            }
            return lines.Count == 0 ? "No screen is on." : string.Join("\n", lines);
        }

        // Read-only report, used by "Switchboard.exe --list <file>" for testing.
        public static string Report()
        {
            var sb = new StringBuilder();
            foreach (var m in List())
            {
                sb.Append(m.Name).Append(" | ").Append(m.Id).Append(" | ").Append(m.Friendly).Append(" | laptop=").Append(m.Laptop).Append(" | active=").Append(m.Active);
                if (m.Active && m.GdiName != null)
                {
                    var cur = NewDevMode();
                    Native.EnumDisplaySettings(m.GdiName, Native.ENUM_CURRENT_SETTINGS, ref cur);
                    Native.DEVMODE best;
                    sb.Append(" | ").Append(m.GdiName).Append(" | now ").Append(cur.dmPelsWidth).Append("x").Append(cur.dmPelsHeight)
                      .Append("@").Append(cur.dmDisplayFrequency).Append(" | best ").Append(BestMode(m.GdiName, out best) ? best.dmPelsWidth + "x" + best.dmPelsHeight + "@" + best.dmDisplayFrequency : "?");
                }
                sb.AppendLine();
            }
            foreach (int flow in new[] { Audio.Output, Audio.Input })
            {
                sb.AppendLine(flow == Audio.Output ? "Sound output:" : "Microphone:");
                foreach (var d in Audio.List(flow))
                    sb.Append("  ").Append(d.IsDefault ? "[default] " : "").Append(d.ShortName).Append("  <").Append(d.Name).AppendLine(">");
            }
            return sb.ToString();
        }
    }

    // Sound devices through Windows Core Audio. Setting the default uses IPolicyConfig, the same
    // (undocumented but long-stable) interface the Windows sound panel uses.
    static class Audio
    {
        public const int Output = 0, Input = 1; // EDataFlow: eRender, eCapture
        const int DEVICE_STATE_ACTIVE = 1;

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] class PolicyConfigClient { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        }

        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicyConfig
        {
            // Only SetDefaultEndpoint is called; the slots before it keep the vtable order.
            [PreserveSig] int GetMixFormat();
            [PreserveSig] int GetDeviceFormat();
            [PreserveSig] int ResetDeviceFormat();
            [PreserveSig] int SetDeviceFormat();
            [PreserveSig] int GetProcessingPeriod();
            [PreserveSig] int SetProcessingPeriod();
            [PreserveSig] int GetShareMode();
            [PreserveSig] int SetShareMode();
            [PreserveSig] int GetPropertyValue();
            [PreserveSig] int SetPropertyValue();
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROPERTYKEY { public Guid fmtid; public int pid; }

        [StructLayout(LayoutKind.Sequential)]
        struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

        public class Device
        {
            public string Id;
            public string Name;      // full Windows name, e.g. "GOVO Soundbar (Realtek(R) Audio)"
            public string ShortName; // part before the brackets, e.g. "GOVO Soundbar"
            public bool IsDefault;
        }

        static string FriendlyName(IMMDevice d)
        {
            IPropertyStore store;
            if (d.OpenPropertyStore(0, out store) != 0) return null;
            var key = new PROPERTYKEY();
            key.fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");
            key.pid = 14;
            PROPVARIANT v;
            if (store.GetValue(ref key, out v) != 0) return null;
            string name = v.vt == 31 ? Marshal.PtrToStringUni(v.p) : null; // VT_LPWSTR
            PropVariantClear(ref v);
            return name;
        }

        // Devices that are plugged in and enabled, default first marked. "Stereo Mix" is hidden: it is not a mic.
        public static List<Device> List(int flow)
        {
            var list = new List<Device>();
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            string defaultId = null;
            IMMDevice def;
            if (en.GetDefaultAudioEndpoint(flow, 0, out def) == 0) def.GetId(out defaultId);

            IMMDeviceCollection all;
            if (en.EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, out all) != 0) return list;
            uint count;
            all.GetCount(out count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice d;
                if (all.Item(i, out d) != 0) continue;
                var dev = new Device();
                d.GetId(out dev.Id);
                dev.Name = FriendlyName(d) ?? dev.Id;
                if (dev.Name.StartsWith("Stereo Mix", StringComparison.OrdinalIgnoreCase)) continue;
                int cut = dev.Name.IndexOf(" (", StringComparison.Ordinal);
                dev.ShortName = cut > 0 ? dev.Name.Substring(0, cut) : dev.Name;
                dev.IsDefault = dev.Id == defaultId;
                list.Add(dev);
            }
            return list;
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            // Slots kept in vtable order; only the master scalar and mute calls are used.
            [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
            [PreserveSig] int GetMasterVolumeLevel(out float db);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float db, ref Guid context);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float db);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        // Volume control of the current default sound output, or null if there is none.
        static IAudioEndpointVolume OutputVolume()
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice d;
            if (en.GetDefaultAudioEndpoint(Output, 0, out d) != 0) return null;
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            object o;
            if (d.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) return null; // 23 = CLSCTX_ALL
            return (IAudioEndpointVolume)o;
        }

        public static bool GetVolume(out float level, out bool muted)
        {
            level = 0; muted = false;
            var v = OutputVolume();
            if (v == null) return false;
            return v.GetMasterVolumeLevelScalar(out level) == 0 && v.GetMute(out muted) == 0;
        }

        public static void SetVolume(float level)
        {
            var v = OutputVolume();
            if (v == null) return;
            Guid none = Guid.Empty;
            v.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, level)), ref none);
        }

        public static void SetMute(bool mute)
        {
            var v = OutputVolume();
            if (v == null) return;
            Guid none = Guid.Empty;
            v.SetMute(mute, ref none);
        }

        // Makes the device the default for everything: music, games and calls.
        public static void SetDefault(string id)
        {
            var pc = (IPolicyConfig)new PolicyConfigClient();
            for (int role = 0; role < 3; role++)
            {
                int hr = pc.SetDefaultEndpoint(id, role);
                if (hr != 0) throw new Win32Exception(hr, "Could not switch the sound device (Windows error " + hr + ").");
            }
        }
    }

    // A screen-mode button: which screens it turns on and which one becomes the main screen.
    // The first screen in the list becomes the main screen.
    class ScreenMode
    {
        public string Text;
        public string[] Screens;
        public Row Row;

        public ScreenMode(string text, params string[] screens)
        {
            Text = text;
            Screens = screens;
        }

        public string Primary { get { return Screens[0]; } }
        public string Key { get { return string.Join(",", Screens); } }

        public bool Matches(HashSet<string> active)
        {
            return active.Count == Screens.Length && Screens.All(active.Contains);
        }
    }

    // Every screen Switchboard has seen, the name the user gave it, and the mode buttons the user hid.
    // Kept in %LOCALAPPDATA%\Switchboard\screens.txt, one tab-separated line each.
    static class ScreenStore
    {
        public class Screen { public string Id, Name, Friendly; public bool Laptop, Portrait; public int MaxHz; }

        static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Switchboard\screens.txt");
        static List<Screen> screens;
        static HashSet<string> hidden;

        static void Load()
        {
            if (screens != null) return;
            screens = new List<Screen>();
            hidden = new HashSet<string>();
            if (!File.Exists(FilePath)) return;
            foreach (var line in File.ReadAllLines(FilePath))
            {
                var f = line.Split('\t');
                if (f[0] == "screen" && f.Length >= 6 && f[2].Trim().Length > 0)
                {
                    int hz = 0;
                    if (f.Length >= 7) int.TryParse(f[6], out hz);
                    screens.Add(new Screen { Id = f[1], Name = f[2].Trim(), Laptop = f[3] == "1", Portrait = f[4] == "1", Friendly = f[5], MaxHz = hz });
                }
                else if (f[0] == "hide" && f.Length >= 2)
                    hidden.Add(f[1]);
            }
        }

        static void Save()
        {
            var lines = screens.Select(s => "screen\t" + s.Id + "\t" + s.Name + "\t" + (s.Laptop ? "1" : "0") + "\t" + (s.Portrait ? "1" : "0") + "\t" + s.Friendly + "\t" + s.MaxHz)
                               .Concat(hidden.Select(h => "hide\t" + h));
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllLines(FilePath, lines.ToArray());
        }

        public static List<Screen> Known { get { Load(); return screens; } }
        public static Screen Get(string id) { Load(); return screens.FirstOrDefault(s => s.Id == id); }
        public static string Name(string id) { var s = Get(id); return s != null ? s.Name : "A screen"; }

        static string Clean(string name) { return (name ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " ").Trim(); }

        // Adds screens seen for the first time, notes which way each one stands, and gives every monitor its name.
        public static void Remember(List<Monitor> list)
        {
            Load();
            bool changed = false;
            foreach (var m in list)
            {
                var s = Get(m.Id);
                if (s == null)
                {
                    string name = m.Laptop ? "Laptop" : Clean(m.Friendly).Length > 0 ? Clean(m.Friendly) : "Screen";
                    string unique = name;
                    for (int n = 2; screens.Any(x => x.Name.Equals(unique, StringComparison.OrdinalIgnoreCase)); n++) unique = name + " " + n;
                    s = new Screen { Id = m.Id, Name = unique, Laptop = m.Laptop, Friendly = Clean(m.Friendly) };
                    screens.Add(s);
                    changed = true;
                }
                if (m.Active && m.GdiName != null)
                {
                    var b = Displays.Bounds(m.GdiName);
                    if (b.Width > 0 && (b.Height > b.Width) != s.Portrait) { s.Portrait = b.Height > b.Width; changed = true; }
                }
                m.Name = s.Name;
            }
            if (changed) Save();
        }

        // Every useful button: each screen alone, then each pair, then all of them. In a pair a monitor comes before the laptop,
        // so the monitor is the main screen. With more than 4 screens only the single buttons are made.
        public static List<ScreenMode> AllModes()
        {
            Load();
            var order = screens.Where(s => !s.Laptop).Concat(screens.Where(s => s.Laptop)).ToList();
            var list = order.Select(s => new ScreenMode(s.Name + " only", s.Id)).ToList();
            if (order.Count <= 4)
                for (int i = 0; i < order.Count; i++)
                    for (int j = i + 1; j < order.Count; j++)
                        list.Add(new ScreenMode(order[i].Name + " + " + order[j].Name, order[i].Id, order[j].Id));
            // All screens at once, the first monitor as the main screen.
            if (order.Count >= 3)
                list.Add(new ScreenMode("Extend to all",
                                        order.Select(s => s.Id).ToArray()));
            return list;
        }

        public static List<ScreenMode> Modes() { return AllModes().Where(m => !hidden.Contains(m.Key)).ToList(); }
        public static bool IsHidden(string key) { Load(); return hidden.Contains(key); }

        // Saves new names (an empty name forgets that screen) and the hidden buttons.
        public static void Update(Dictionary<string, string> names, Dictionary<string, int> maxHz, IEnumerable<string> hide)
        {
            Load();
            foreach (var kv in maxHz)
            {
                var s = Get(kv.Key);
                if (s != null) s.MaxHz = Math.Max(0, kv.Value);
            }
            foreach (var kv in names)
            {
                var s = Get(kv.Key);
                if (s == null) continue;
                string n = Clean(kv.Value);
                if (n.Length == 0) screens.Remove(s); else s.Name = n;
            }
            hidden = new HashSet<string>(hide);
            Save();
        }
    }

    // Colours, fonts, icon glyphs and drawing helpers shared by every control.
    static class Ui
    {
        public const string AppName = "Switchboard";

        public static readonly Color Back = Color.FromArgb(16, 16, 16);
        public static readonly Color Panel = Color.FromArgb(24, 24, 24);
        public static readonly Color PanelEdge = Color.FromArgb(42, 42, 42);
        public static readonly Color Hover = Color.FromArgb(34, 34, 34);
        public static readonly Color Selected = Color.FromArgb(27, 46, 35);
        public static readonly Color Green = Color.FromArgb(74, 222, 128);
        public static readonly Color Text = Color.FromArgb(236, 236, 236);
        public static readonly Color Muted = Color.FromArgb(150, 150, 150);
        public static readonly Color Ring = Color.FromArgb(110, 110, 110);
        public static readonly Color Bezel = Color.FromArgb(8, 8, 8);
        public static readonly Color BezelEdge = Color.FromArgb(70, 70, 70);

        // Segoe Fluent Icons ships with Windows 11; Segoe MDL2 Assets (Windows 10) has the same codes.
        public static readonly string IconFamily = PickFont("Segoe Fluent Icons", "Segoe MDL2 Assets");
        public const string MonitorGlyph = "\uE7F4", LaptopGlyph = "\uE7F8", HeadphoneGlyph = "\uE7F6", MicGlyph = "\uE720",
            SpeakerGlyph = "\uE7F5", VolumeGlyph = "\uE767", MuteGlyph = "\uE74F", BroomGlyph = "\uEA99",
            DownloadGlyph = "\uE896", ChevronGlyph = "\uE76C", CheckGlyph = "\uE73E", GameGlyph = "\uE7FC", WifiGlyph = "\uE701";
        public const string PortraitGlyph = "portrait"; // drawn by hand: a standing screen

        // Everything is drawn this much bigger than Windows' normal size.
        public const float Zoom = 1.15f;

        public static readonly Font TextFont = new Font("Segoe UI", 10.5f * Zoom);
        public static readonly Font SmallFont = new Font("Segoe UI", 9.5f * Zoom);
        public static readonly Font TinyFont = new Font("Segoe UI Semibold", 6.5f * Zoom);
        public static readonly Font HeadFont = new Font("Segoe UI Semibold", 13f * Zoom);
        public static readonly Font ButtonFont = new Font("Segoe UI Semibold", 11.5f * Zoom);

        public static float Scale = Zoom;
        public static int S(float v) { return (int)Math.Round(v * Scale); }

        static string PickFont(params string[] names)
        {
            foreach (var n in names)
            {
                try { using (new FontFamily(n)) return n; } catch (ArgumentException) { }
            }
            return "Segoe UI Symbol";
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        // Draws one icon centred in box. px is the icon height in pixels.
        public static void DrawIcon(Graphics g, string glyph, RectangleF box, Color color, float px)
        {
            if (glyph == PortraitGlyph)
            {
                float h = px * 1.05f, w = h * 0.56f;
                float x = box.X + (box.Width - w) / 2, y = box.Y + (box.Height - h) / 2;
                using (var pen = new Pen(color, Math.Max(1.2f, px / 13f)))
                {
                    g.DrawRectangle(pen, x, y, w, h * 0.8f);
                    g.DrawLine(pen, x + w / 2, y + h * 0.8f, x + w / 2, y + h * 0.95f);
                    g.DrawLine(pen, x + w * 0.2f, y + h * 0.97f, x + w * 0.8f, y + h * 0.97f);
                }
                return;
            }
            using (var f = new Font(IconFamily, px, GraphicsUnit.Pixel))
            using (var b = new SolidBrush(color))
            using (var sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(glyph, f, b, box, sf);
            }
        }

        public static void DrawText(Graphics g, string text, Font font, Rectangle box, Color color, bool center)
        {
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                        (center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
            TextRenderer.DrawText(g, text, font, box, color, flags);
        }
    }

    // Base for the hand-drawn controls: flicker-free painting and hover tracking.
    class Painted : Control
    {
        protected bool Hovered;

        public Painted()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Panel;
            ForeColor = Ui.Text;
        }

        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnMouseEnter(EventArgs e) { Hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hovered = false; Invalidate(); base.OnMouseLeave(e); }
    }

    // A rounded panel with an icon and a title. Rows go inside it as child controls.
    class Section : Painted
    {
        public string Glyph;

        public Section(string title, string glyph)
        {
            Text = title;
            Glyph = glyph;
            BackColor = Ui.Back;
        }

        protected override void OnMouseEnter(EventArgs e) { } // panels do not light up

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Prepare(g);
            g.Clear(Ui.Back);
            using (var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.S(12)))
            using (var fill = new SolidBrush(Ui.Panel))
            using (var edge = new Pen(Ui.PanelEdge))
            {
                g.FillPath(fill, path);
                g.DrawPath(edge, path);
            }
            Ui.DrawIcon(g, Glyph, new RectangleF(Ui.S(16), Ui.S(14), Ui.S(28), Ui.S(30)), Ui.Text, Ui.S(22));
            Ui.DrawText(g, Text, Ui.HeadFont, new Rectangle(Ui.S(52), Ui.S(12), Width - Ui.S(64), Ui.S(34)), Ui.Text, false);
        }
    }

    // A clickable line: icon(s), name and a round tick on the right. The chosen one is green.
    class Row : Painted
    {
        public string[] Glyphs;
        public string Detail; // optional smaller second line
        bool selected;

        public bool Selected
        {
            get { return selected; }
            set { if (selected != value) { selected = value; Invalidate(); } }
        }

        public Row(string text, string[] glyphs)
        {
            Text = text;
            Glyphs = glyphs;
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Prepare(g);
            g.Clear(Ui.Panel);
            if (selected || Hovered)
            {
                using (var path = Ui.Round(new RectangleF(0, 0, Width - 1, Height - 1), Ui.S(8)))
                using (var fill = new SolidBrush(selected ? Ui.Selected : Ui.Hover))
                    g.FillPath(fill, path);
            }

            Color ink = selected ? Ui.Green : Ui.Text;
            // Three icons are drawn smaller so they fit the same space as one or two.
            bool three = Glyphs.Length >= 3;
            float slot = three ? Ui.S(17) : Ui.S(24), gap = three ? Ui.S(2) : Ui.S(3);
            float total = Glyphs.Length * slot + (Glyphs.Length - 1) * gap;
            float x = Ui.S(12) + (Ui.S(54) - total) / 2;
            foreach (var glyph in Glyphs)
            {
                Ui.DrawIcon(g, glyph, new RectangleF(x, 0, slot, Height), ink, three ? Ui.S(15) : Ui.S(19));
                x += slot + gap;
            }

            int textX = Glyphs.Length == 0 ? Ui.S(16) : Ui.S(76);
            int textW = Width - textX - Ui.S(46);
            if (Detail == null)
                Ui.DrawText(g, Text, Ui.TextFont, new Rectangle(textX, 0, textW, Height), Ui.Text, false);
            else
            {
                Ui.DrawText(g, Text, Ui.TextFont, new Rectangle(textX, Ui.S(4), textW, Height / 2), Ui.Text, false);
                Ui.DrawText(g, Detail, Ui.SmallFont, new Rectangle(textX, Height / 2, textW, Height / 2 - Ui.S(4)), Ui.Muted, false);
            }

            float d = Ui.S(20);
            var dot = new RectangleF(Width - Ui.S(14) - d, (Height - d) / 2f, d, d);
            if (selected)
            {
                using (var fill = new SolidBrush(Ui.Green)) g.FillEllipse(fill, dot);
                Ui.DrawIcon(g, Ui.CheckGlyph, dot, Ui.Back, Ui.S(11));
            }
            else
            {
                using (var pen = new Pen(Ui.Ring, Math.Max(1f, Ui.Scale * 1.4f))) g.DrawEllipse(pen, dot);
            }
        }
    }

    // A wide button: icon, name and an arrow. Hover tints it green, pressing darkens it.
    // Primary buttons (Start cleaning, Start game mode) are solid green.
    class ActionButton : Painted
    {
        readonly string glyph;
        bool pressed;
        public bool Primary;
        public bool Danger; // solid red, text only (used to end game mode)

        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }

        public ActionButton(string text, string glyph)
        {
            Text = text;
            this.glyph = glyph;
            BackColor = Ui.Back;
            Cursor = Cursors.Hand;
        }

        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Prepare(g);
            g.Clear(BackColor);
            Color fill, edge, ink;
            if (!Enabled)
            {
                fill = Color.FromArgb(34, 34, 34);
                edge = Color.FromArgb(52, 52, 52);
                ink = Ui.Muted;
            }
            else if (Danger)
            {
                fill = pressed ? Color.FromArgb(170, 40, 40) : Hovered ? Color.FromArgb(240, 90, 90) : Color.FromArgb(220, 60, 60);
                edge = fill;
                ink = Color.White;
            }
            else if (Primary)
            {
                fill = pressed ? Color.FromArgb(52, 180, 100) : Hovered ? Color.FromArgb(110, 235, 155) : Ui.Green;
                edge = fill;
                ink = Ui.Back;
            }
            else
            {
                fill = pressed ? Color.FromArgb(22, 38, 29) : Hovered ? Ui.Selected : Color.FromArgb(34, 34, 34);
                edge = Hovered || pressed ? Ui.Green : Color.FromArgb(62, 62, 62);
                ink = Hovered || pressed ? Ui.Green : Ui.Text;
            }
            using (var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.S(10)))
            using (var b = new SolidBrush(fill))
            using (var p = new Pen(edge, Math.Max(1f, Ui.Scale)))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            if (Primary || Danger)
            {
                Ui.DrawText(g, Text, Ui.ButtonFont, new Rectangle(Ui.S(12), 0, Width - Ui.S(24), Height), ink, true);
                return;
            }
            Ui.DrawIcon(g, glyph, new RectangleF(Ui.S(16), 0, Ui.S(30), Height), ink, Ui.S(22));
            Ui.DrawText(g, Text, Ui.ButtonFont, new Rectangle(Ui.S(58), 0, Width - Ui.S(100), Height), Enabled ? Ui.Text : Ui.Muted, false);
            Ui.DrawIcon(g, Ui.ChevronGlyph, new RectangleF(Width - Ui.S(40), 0, Ui.S(24), Height), Hovered && Enabled ? Ui.Green : Ui.Muted, Ui.S(13));
        }
    }

    // Volume slider for the current sound output. Click the speaker to mute.
    class VolumeSlider : Painted
    {
        float value;
        bool muted;
        public bool Dragging { get; private set; }
        public event EventHandler ValueChanged;
        public event EventHandler MuteClicked;

        public float Value { get { return value; } }
        public bool Muted { get { return muted; } }

        public void Show(float level, bool isMuted)
        {
            if (Dragging) return;
            if (Math.Abs(level - value) < 0.001f && isMuted == muted) return;
            value = level;
            muted = isMuted;
            Invalidate();
        }

        RectangleF Track
        {
            get { return new RectangleF(Ui.S(48), Height / 2f - Ui.S(2), Width - Ui.S(48) - Ui.S(64), Ui.S(4)); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Prepare(g);
            g.Clear(Ui.Panel);
            Color ink = Enabled ? Ui.Text : Ui.Muted;
            Ui.DrawIcon(g, muted ? Ui.MuteGlyph : Ui.VolumeGlyph, new RectangleF(Ui.S(6), 0, Ui.S(32), Height), ink, Ui.S(20));

            var t = Track;
            using (var path = Ui.Round(t, t.Height / 2))
            using (var rail = new SolidBrush(Color.FromArgb(58, 58, 58)))
                g.FillPath(rail, path);
            Color fillColor = muted || !Enabled ? Ui.Muted : Ui.Green;
            float w = t.Width * value;
            if (w > 1)
            {
                using (var path = Ui.Round(new RectangleF(t.X, t.Y, w, t.Height), t.Height / 2))
                using (var fill = new SolidBrush(fillColor))
                    g.FillPath(fill, path);
            }
            float d = Ui.S(16);
            using (var knob = new SolidBrush(fillColor))
                g.FillEllipse(knob, t.X + w - d / 2, Height / 2f - d / 2, d, d);

            string pct = Enabled ? (int)Math.Round(value * 100) + "%" : "-";
            Ui.DrawText(g, pct, Ui.TextFont, new Rectangle(Width - Ui.S(56), 0, Ui.S(56), Height), ink, true);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled || e.Button != MouseButtons.Left) return;
            if (e.X < Ui.S(42)) { if (MuteClicked != null) MuteClicked(this, EventArgs.Empty); return; }
            Dragging = true;
            Capture = true;
            SetFromX(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = e.X < Ui.S(42) || Dragging || Track.Contains(e.X, Height / 2f) ? Cursors.Hand : Cursors.Default;
            if (Dragging) SetFromX(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Dragging = false;
            Capture = false;
        }

        void SetFromX(int x)
        {
            var t = Track;
            float v = Math.Max(0f, Math.Min(1f, (x - t.X) / t.Width));
            if (Math.Abs(v - value) < 0.005f) return;
            value = v;
            Invalidate();
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }
    }

    // Small drawing of the screens that are on, placed like Windows has them, each showing its own wallpaper.
    class ScreenPreview : Painted
    {
        public class Item
        {
            public Rectangle Bounds;
            public bool Laptop;
            public string Label;
            public string WallpaperPath;
            public Image Thumb;
        }

        public List<Item> Items = new List<Item>();

        protected override void OnMouseEnter(EventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Prepare(g);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.Clear(Ui.Panel);
            if (Items.Count == 0) return;

            Rectangle all = Items[0].Bounds;
            foreach (var it in Items) all = Rectangle.Union(all, it.Bounds);
            float pad = Ui.S(6), standRoom = Ui.S(20);
            float scale = Math.Min((Width - 2 * pad) / all.Width, (Height - pad - standRoom) / all.Height);
            float ox = (Width - all.Width * scale) / 2f, oy = pad;
            float gapPx = Ui.S(10); // screens touch on the desktop; leave a small gap in the drawing

            foreach (var it in Items)
            {
                var r = new RectangleF(ox + (it.Bounds.X - all.X) * scale, oy + (it.Bounds.Y - all.Y) * scale,
                                       it.Bounds.Width * scale, it.Bounds.Height * scale);
                r.Inflate(-gapPx / 2, -gapPx / 2);
                float bezel = Ui.S(3), chin = Ui.S(9);
                var outer = new RectangleF(r.X - bezel, r.Y - bezel, r.Width + 2 * bezel, r.Height + bezel + chin);

                using (var b = new SolidBrush(Ui.Bezel)) g.FillRectangle(b, outer);
                using (var p = new Pen(Ui.BezelEdge)) g.DrawRectangle(p, outer.X, outer.Y, outer.Width, outer.Height);

                if (it.Thumb != null) DrawCover(g, it.Thumb, r);
                else using (var b = new SolidBrush(Color.FromArgb(36, 36, 36))) g.FillRectangle(b, r);

                using (var sf = new StringFormat())
                using (var b = new SolidBrush(Color.FromArgb(190, 190, 190)))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(it.Label, Ui.TinyFont, b, new RectangleF(outer.X, r.Bottom, outer.Width, chin), sf);
                }

                using (var stand = new SolidBrush(Color.FromArgb(52, 52, 52)))
                {
                    float top = outer.Bottom;
                    if (it.Laptop)
                    {
                        g.FillRectangle(stand, outer.X - Ui.S(8), top, outer.Width + Ui.S(16), Ui.S(5));
                    }
                    else
                    {
                        float cx = outer.X + outer.Width / 2, neck = Ui.S(6);
                        g.FillRectangle(stand, cx - neck / 2, top, neck, Ui.S(10));
                        float baseW = Math.Min(outer.Width * 0.45f, Ui.S(80));
                        g.FillRectangle(stand, cx - baseW / 2, top + Ui.S(10), baseW, Ui.S(4));
                    }
                }
            }
        }

        // Fills the box with the image, cropping the edges instead of stretching it.
        static void DrawCover(Graphics g, Image img, RectangleF box)
        {
            float ia = (float)img.Width / img.Height, ba = box.Width / box.Height;
            RectangleF src;
            if (ia > ba) { float w = img.Height * ba; src = new RectangleF((img.Width - w) / 2, 0, w, img.Height); }
            else { float h = img.Width / ba; src = new RectangleF(0, (img.Height - h) / 2, img.Width, h); }
            g.DrawImage(img, box, src, GraphicsUnit.Pixel);
        }
    }

    // Reads which wallpaper each screen shows, through the same interface Windows Settings uses.
    static class Wallpaper
    {
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")] class DesktopWallpaperClass { }

        [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDesktopWallpaper
        {
            [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string path);
            [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] out string path);
            [PreserveSig] int GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitorId);
            [PreserveSig] int GetMonitorDevicePathCount(out uint count);
            [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out RECT rect);
        }

        // Wallpaper file for the screen at these desktop bounds, or null if Windows does not say.
        public static string For(Rectangle bounds)
        {
            try
            {
                var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
                uint count;
                if (dw.GetMonitorDevicePathCount(out count) == 0)
                {
                    for (uint i = 0; i < count; i++)
                    {
                        string id, path;
                        RECT r;
                        if (dw.GetMonitorDevicePathAt(i, out id) != 0 || dw.GetMonitorRECT(id, out r) != 0) continue;
                        if (r.Left != bounds.Left || r.Top != bounds.Top) continue;
                        if (dw.GetWallpaper(id, out path) == 0 && !string.IsNullOrEmpty(path) && File.Exists(path)) return path;
                    }
                }
            }
            catch (COMException) { }
            catch (InvalidCastException) { }

            // Fallbacks: the single desktop wallpaper, then Windows' own cached copy of it.
            var reg = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", null) as string;
            if (!string.IsNullOrEmpty(reg) && File.Exists(reg)) return reg;
            string cached = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            return File.Exists(cached) ? cached : null;
        }

        // Small copy of the image for the preview. Reads the file without locking it.
        public static Image Thumbnail(string path, int width)
        {
            using (var ms = new MemoryStream(File.ReadAllBytes(path)))
            using (var img = Image.FromStream(ms))
            {
                int w = Math.Min(width, img.Width);
                int h = Math.Max(1, (int)Math.Round((double)img.Height * w / img.Width));
                var thumb = new Bitmap(w, h);
                using (var g = Graphics.FromImage(thumb))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(img, 0, 0, w, h);
                }
                return thumb;
            }
        }
    }

    // Thin green bar with the percentage next to it.
    class ProgressLine : Painted
    {
        int percent;
        public int Percent { get { return percent; } set { value = Math.Max(0, Math.Min(100, value)); if (value != percent) { percent = value; Invalidate(); } } }

        protected override void OnMouseEnter(EventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Prepare(g);
            g.Clear(Ui.Panel);
            var track = new RectangleF(0, Height / 2f - Ui.S(3), Width - Ui.S(56), Ui.S(6));
            using (var p = Ui.Round(track, track.Height / 2))
            using (var b = new SolidBrush(Color.FromArgb(58, 58, 58))) g.FillPath(b, p);
            float w = track.Width * percent / 100f;
            if (w > 1)
                using (var p = Ui.Round(new RectangleF(track.X, track.Y, w, track.Height), track.Height / 2))
                using (var b = new SolidBrush(Ui.Green)) g.FillPath(b, p);
            Ui.DrawText(g, percent + "%", Ui.TextFont, new Rectangle(Width - Ui.S(52), 0, Ui.S(52), Height), Ui.Text, true);
        }
    }

    // Clean PC inside the app: pick the 3 optional steps, then System_Cleaner.bat runs hidden as admin
    // and this window ticks each step off by reading the bat's output.
    // Shared look and behaviour of the small tool windows (Clean PC, Game mode, Ping check).
    class ToolDialog : Form
    {
        static readonly Dictionary<Type, ToolDialog> openOnes = new Dictionary<Type, ToolDialog>();

        protected static int S(float v) { return Ui.S(v); }

        protected ToolDialog(string title)
        {
            Text = title;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BackColor = Ui.Panel;
            ForeColor = Ui.Text;
            Font = Ui.TextFont;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
        }

        // Shows one window of this kind at a time, centred over the main window.
        public static void ShowSingle(Form owner, Func<ToolDialog> make)
        {
            var d = make();
            ToolDialog existing;
            if (openOnes.TryGetValue(d.GetType(), out existing) && !existing.IsDisposed) { d.Dispose(); existing.Activate(); return; }
            openOnes[d.GetType()] = d;
            d.StartPosition = FormStartPosition.Manual;
            d.Location = new Point(owner.Left + (owner.Width - d.Width) / 2, owner.Top + S(40));
            d.Show(owner);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        }

        protected Label AddNote(string text, int y, int height)
        {
            var l = new Label();
            l.Text = text;
            l.ForeColor = Ui.Muted;
            l.Font = Ui.SmallFont;
            l.SetBounds(S(20), y, S(380), height);
            Controls.Add(l);
            return l;
        }

        // A row that ticks on and off when clicked.
        protected Row AddToggle(string text, string tip, int y, bool on)
        {
            var r = new Row(text, new string[0]);
            r.Selected = on;
            r.SetBounds(S(10), y, S(400), S(40));
            r.Click += delegate { r.Selected = !r.Selected; };
            if (tip != null) new ToolTip().SetToolTip(r, tip);
            Controls.Add(r);
            return r;
        }

        protected ActionButton AddButton(string text, string glyph, int y, EventHandler onClick)
        {
            var b = new ActionButton(text, glyph);
            b.BackColor = Ui.Panel;
            b.SetBounds(S(14), y, S(392), S(52));
            b.Click += onClick;
            Controls.Add(b);
            return b;
        }
    }

    class CleanDialog : ToolDialog
    {
        // Keep in step with the [n/12] lines in System_Cleaner.bat.
        static readonly string[] StepNames =
        {
            "Temp folders", "Prefetch", "Recent files and Explorer history", "Windows Update download cache",
            "Crash dumps and error reports", "Thumbnail and internet cache", "Browser caches (closed browsers)",
            "Old installers in Downloads", "Recycle Bin and DNS cache", "Shader caches", "Windows update leftovers",
            "Graphics driver refresh"
        };

        readonly Row shader, dism, gpu;
        readonly ActionButton start, leftovers;
        readonly Label status = new Label();
        readonly ProgressLine progress = new ProgressLine();
        readonly List<Row> steps = new List<Row>();
        readonly Action<string> onDone;
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer();
        readonly string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Switchboard\clean.log");
        Process proc;

        // onDone gets a short result line when cleaning ends; the window then closes by itself.
        public CleanDialog(Action<string> onDone) : base("Clean PC")
        {
            this.onDone = onDone;
            AddNote("Always cleaned: temp files, caches, junk and history.\nExtras, tick the ones you want:", S(14), S(44));
            shader = AddToggle("Shader caches", "Frees space. The first match after may stutter for a minute.", S(64), false);
            dism = AddToggle("Windows update leftovers", "Removes old update files. Takes 5 to 15 minutes.", S(108), false);
            gpu = AddToggle("Refresh graphics driver", "Screens go black for a few seconds. Close games first.", S(152), false);
            start = AddButton("Start cleaning", Ui.BroomGlyph, S(206), delegate { Begin(); });
            start.Primary = true;
            leftovers = AddButton("Leftovers of uninstalled apps", Ui.BroomGlyph, S(268), delegate { ToolDialog.ShowSingle(Owner ?? this, () => new LeftoversDialog()); });

            status.ForeColor = Ui.Muted;
            status.Font = Ui.SmallFont;
            status.SetBounds(S(20), S(330), S(380), S(40));
            status.Text = "Windows will ask for permission once.";
            Controls.Add(status);

            ClientSize = new Size(S(420), S(376));
            poll.Interval = 300;
            poll.Tick += delegate { ReadProgress(); };
        }

        void Begin()
        {
            // Uses System_Cleaner.bat next to the exe if there is one (easy to edit), else the copy built into the exe.
            string bat = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "System_Cleaner.bat");
            if (!File.Exists(bat))
            {
                bat = Path.Combine(Path.GetDirectoryName(logPath), "System_Cleaner.bat");
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(bat));
                    using (var res = typeof(CleanDialog).Assembly.GetManifestResourceStream("System_Cleaner.bat"))
                    using (var file = File.Create(bat)) res.CopyTo(file);
                }
                catch (Exception ex)
                {
                    status.Text = "Could not prepare the cleaner: " + ex.Message;
                    return;
                }
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                File.WriteAllText(logPath, "");
            }
            catch (Exception ex) { status.Text = ex.Message; return; }

            string args = "/app " + (shader.Selected ? 1 : 0) + " " + (dism.Selected ? 1 : 0) + " " + (gpu.Selected ? 1 : 0);
            var psi = new ProcessStartInfo("cmd.exe", "/c \"\"" + bat + "\" " + args + " > \"" + logPath + "\" 2>&1\"");
            psi.Verb = "runas";
            psi.UseShellExecute = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
            try { proc = Process.Start(psi); }
            catch (Win32Exception ex)
            {
                status.Text = ex.NativeErrorCode == 1223 ? "Cancelled. Nothing was cleaned." : ex.Message;
                return;
            }
            ShowSteps();
            poll.Start();
        }

        // Swaps the choices for the list of 12 steps.
        void ShowSteps()
        {
            SuspendLayout();
            foreach (Control c in new Control[] { shader, dism, gpu, start, leftovers }) { Controls.Remove(c); c.Dispose(); }
            Controls[0].Text = "Cleaning your PC. This window closes by itself when it is done.";
            progress.SetBounds(S(20), S(56), S(380), S(28));
            Controls.Add(progress);
            int y = S(94);
            bool[] skipped = { false, false, false, false, false, false, false, false, false, !shader.Selected, !dism.Selected, !gpu.Selected };
            for (int i = 0; i < StepNames.Length; i++)
            {
                var r = new Row(StepNames[i] + (skipped[i] ? "  (skipped)" : ""), new string[0]);
                r.Cursor = Cursors.Default;
                r.SetBounds(S(10), y, S(400), S(32));
                Controls.Add(r);
                steps.Add(r);
                y += S(33);
            }
            status.Top = y + S(8);
            status.Text = "Starting...";
            ClientSize = new Size(S(420), y + S(52));
            ResumeLayout();
        }

        void ReadProgress()
        {
            string text;
            try
            {
                using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs)) text = sr.ReadToEnd();
            }
            catch { return; }

            int current = 0;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\[(\d+)/12\]"))
                current = int.Parse(m.Groups[1].Value);
            bool finished = proc == null || proc.HasExited;
            for (int i = 0; i < steps.Count; i++) steps[i].Selected = finished ? current > 0 : i + 1 < current;
            if (current > 0 && current <= steps.Count && !finished) status.Text = "Now: " + StepNames[current - 1] + "...";

            // Overall percent: finished steps, plus DISM's own percent while step 11 runs (it is the slow one).
            double part = 0;
            int at = text.LastIndexOf("[11/12]", StringComparison.Ordinal);
            if (current == 11 && at >= 0)
            {
                var dismPct = System.Text.RegularExpressions.Regex.Matches(text.Substring(at), @"(\d+(?:\.\d+)?)%");
                if (dismPct.Count > 0)
                    part = double.Parse(dismPct[dismPct.Count - 1].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) / 100.0;
            }
            progress.Percent = finished ? 100 : (int)((Math.Max(0, current - 1) + part) * 100 / steps.Count);
            if (!finished) return;

            poll.Stop();
            var freed = System.Text.RegularExpressions.Regex.Match(text, @"FREED_MB=(-?[\d.,]+)");
            var error = System.Text.RegularExpressions.Regex.Match(text, @"ERROR=(.+)");
            string result;
            if (error.Success) result = error.Groups[1].Value.Trim();
            else if (freed.Success)
            {
                double mb;
                double.TryParse(freed.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out mb);
                // Other apps write to C: during the run, so a small number means "not much junk", not "nothing done".
                result = mb >= 1024 ? (mb / 1024).ToString("0.0") + " GB freed"
                       : mb >= 50 ? mb.ToString("0") + " MB freed"
                       : "already clean";
            }
            else result = "stopped early";
            if (onDone != null) onDone(result);
            Close();
        }
    }

    // Game mode: closes chosen background apps before a game and opens them again after.
    static class GameMode
    {
        public class App
        {
            public string Key, Name;
            public bool OnByDefault;
            public bool Reopen; // opened again when game mode ends (only if game mode closed it)
            public string[] Processes;
            public App(string key, string name, bool onByDefault, bool reopen, params string[] processes)
            {
                Key = key; Name = name; OnByDefault = onByDefault; Reopen = reopen; Processes = processes;
            }
        }

        public static readonly App[] Apps =
        {
            // Only the sync apps and Samsung Magician come back after the game. The rest stay closed.
            new App("gdrive", "Google Drive sync", true, true, "GoogleDriveFS"),
            new App("onedrive", "OneDrive sync", true, true, "OneDrive"),
            new App("whatsapp", "WhatsApp", true, false, "WhatsApp", "WhatsApp.Root"),
            new App("phonelink", "Phone Link", true, false, "PhoneExperienceHost"),
            new App("figma", "Figma Agent", true, false, "figma_agent"),
            new App("ollama", "Ollama", true, false, "ollama", "ollama app"),
            new App("magician", "Samsung Magician", true, true, "SamsungMagician"),
            new App("edge", "Microsoft Edge", false, false, "msedge"),
            new App("discord", "Discord (voice chat)", false, false, "Discord"),
        };

        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Switchboard");
        static readonly string ChoiceFile = Path.Combine(Dir, "gamemode_apps.txt");
        static readonly string ClosedFile = Path.Combine(Dir, "gamemode_closed.txt");

        // Games the watcher waits for. Steam names: Dota 2 = dota2, GTA V Legacy = GTA5, GTA V Enhanced = GTA5_Enhanced.
        static readonly string[] Games = { "dota2", "GTA5", "GTA5_Enhanced" };

        public static bool IsOn
        {
            get
            {
                if (!File.Exists(ClosedFile)) return false;
                // The PC restarted since game mode began: the sync apps started again with Windows, so it is over.
                DateTime boot = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount & int.MaxValue);
                if (File.GetLastWriteTime(ClosedFile) < boot) { try { File.Delete(ClosedFile); } catch { } return false; }
                return true;
            }
        }

        static bool GameRunning() { return Games.Any(n => Process.GetProcessesByName(n).Length > 0); }

        // Runs as "Switchboard.exe --watch" with no window. Waits for a game to start, then ends game mode
        // one minute after the game closes. If no game starts within 3 hours, ends it anyway.
        public static void Watch()
        {
            bool created;
            using (new Mutex(true, @"Local\SwitchboardGameWatch", out created))
            {
                if (!created) return; // one watcher is enough
                DateTime started = DateTime.Now, lastSeen = DateTime.MinValue;
                while (IsOn)
                {
                    if (GameRunning()) lastSeen = DateTime.Now;
                    bool gameEnded = lastSeen != DateTime.MinValue && DateTime.Now - lastSeen > TimeSpan.FromMinutes(1);
                    bool neverStarted = lastSeen == DateTime.MinValue && DateTime.Now - started > TimeSpan.FromHours(3);
                    if (gameEnded || neverStarted) { Stop(); return; }
                    Thread.Sleep(5000);
                }
            }
        }

        static void StartWatcher()
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, "--watch");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);
            }
            catch { }
        }

        public static HashSet<string> Chosen()
        {
            if (File.Exists(ChoiceFile)) return new HashSet<string>(File.ReadAllLines(ChoiceFile).Where(l => l.Trim().Length > 0));
            return new HashSet<string>(Apps.Where(a => a.OnByDefault).Select(a => a.Key));
        }

        public static void SaveChosen(IEnumerable<string> keys)
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllLines(ChoiceFile, keys.ToArray());
        }

        static string PathOf(Process p)
        {
            try { return p.MainModule.FileName; } catch { return null; }
        }

        // Closes the apps. Remembers each program file so Stop can open it again. Returns how many apps were running.
        public static int Start(IEnumerable<App> apps)
        {
            var closedPaths = new List<string>();
            int count = 0;
            foreach (var app in apps)
            {
                var running = app.Processes.SelectMany(n => Process.GetProcessesByName(n)).ToList();
                if (running.Count == 0) continue;
                count++;
                // The main program of the app: the process whose file name matches the first name in the list.
                string main = running.Select(PathOf).FirstOrDefault(p => p != null &&
                    Path.GetFileNameWithoutExtension(p).Equals(app.Processes[0], StringComparison.OrdinalIgnoreCase));
                if (main != null && app.Reopen) closedPaths.Add(app.Key + "|" + main);
                foreach (var p in running) { try { p.CloseMainWindow(); } catch { } }
            }
            Thread.Sleep(2500);
            foreach (var app in apps)
                foreach (var p in app.Processes.SelectMany(n => Process.GetProcessesByName(n)))
                    try { p.Kill(); } catch { }
            Directory.CreateDirectory(Dir);
            File.WriteAllLines(ClosedFile, closedPaths.ToArray());
            StartWatcher();
            return count;
        }

        // Opens the closed apps again. Returns the names it could not open (Store apps like WhatsApp may refuse).
        public static List<string> Stop()
        {
            var failed = new List<string>();
            if (!File.Exists(ClosedFile)) return failed;
            string[] lines;
            try { lines = File.ReadAllLines(ClosedFile); File.Delete(ClosedFile); } catch { return failed; } // two callers at once: only one reopens
            foreach (var line in lines)
            {
                int bar = line.IndexOf('|');
                if (bar < 0) continue;
                string key = line.Substring(0, bar), path = line.Substring(bar + 1);
                var app = Apps.FirstOrDefault(a => a.Key == key);
                if (app == null || !app.Reopen) continue; // older lists may still name apps that should stay closed
                string args = key == "onedrive" ? "/background" : key == "gdrive" ? "--startup_mode" : "";
                try
                {
                    int wa = path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
                    if (wa >= 0)
                    {
                        // Store app (Phone Link, WhatsApp): open it by its app id, built from the package folder
                        // name "Name_Version_Arch__PublisherId" -> "Name_PublisherId!App".
                        string folder = path.Substring(wa + 13).Split('\\')[0];
                        var parts = folder.Split('_');
                        Process.Start("explorer.exe", "shell:AppsFolder\\" + parts[0] + "_" + parts[parts.Length - 1] + "!App");
                    }
                    else
                    {
                        var psi = new ProcessStartInfo(path, args);
                        psi.UseShellExecute = true;
                        psi.WorkingDirectory = Path.GetDirectoryName(path);
                        Process.Start(psi);
                    }
                }
                catch { failed.Add(app != null ? app.Name : key); }
            }
            return failed;
        }
    }

    class GameDialog : ToolDialog
    {
        readonly Dictionary<GameMode.App, Row> rows = new Dictionary<GameMode.App, Row>();
        readonly Label status;
        readonly Action onChange;

        public GameDialog(Action onChange) : base("Game mode")
        {
            this.onChange = onChange;
            bool on = GameMode.IsOn;
            AddNote(on ? "Game mode is on. End it to open your apps again."
                       : "Closes these apps while you play, so the game gets\nthe RAM, disk and internet. Tick the ones to close:", S(14), S(44));
            var chosen = GameMode.Chosen();
            int y = S(64);
            foreach (var app in GameMode.Apps)
            {
                var r = AddToggle(app.Name, null, y, chosen.Contains(app.Key));
                if (on) { r.Enabled = false; r.Cursor = Cursors.Default; }
                rows[app] = r;
                y += S(43);
            }
            var go = AddButton(on ? "End game mode" : "Start game mode", on ? Ui.CheckGlyph : Ui.GameGlyph, y + S(8), delegate { Toggle(); });
            if (on) go.Danger = true; else go.Primary = true;
            status = AddNote("Ends by itself 1 minute after Dota or GTA closes, even if Switchboard\nis closed. Steam, Dota and GTA are never touched.", y + S(68), S(40));
            ClientSize = new Size(S(420), y + S(114));
        }

        void Toggle()
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                if (GameMode.IsOn)
                {
                    var failed = GameMode.Stop();
                    if (failed.Count > 0)
                        MessageBox.Show(this, "Open these yourself: " + string.Join(", ", failed), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    var picked = rows.Where(kv => kv.Value.Selected).Select(kv => kv.Key).ToList();
                    GameMode.SaveChosen(picked.Select(a => a.Key));
                    status.Text = "Closing apps...";
                    status.Refresh();
                    GameMode.Start(picked);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
            if (onChange != null) onChange();
            Close();
        }
    }

    // Ping check: Wi-Fi to router, the internet, and the Valve relays Dota and Steam games use.
    static class NetCheck
    {
        public class Result
        {
            public double Average, Jitter;
            public int LossPercent;
            public bool Reached;
        }

        public static Result Measure(string host, int count)
        {
            var r = new Result();
            var times = new List<long>();
            using (var ping = new System.Net.NetworkInformation.Ping())
            {
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        var reply = ping.Send(host, 1000);
                        if (reply.Status == System.Net.NetworkInformation.IPStatus.Success) times.Add(reply.RoundtripTime);
                    }
                    catch { }
                    Thread.Sleep(150);
                }
            }
            r.Reached = times.Count > 0;
            r.LossPercent = (int)Math.Round(100.0 * (count - times.Count) / count);
            if (times.Count > 0) r.Average = times.Average();
            if (times.Count > 1)
            {
                double sum = 0;
                for (int i = 1; i < times.Count; i++) sum += Math.Abs(times[i] - times[i - 1]);
                r.Jitter = sum / (times.Count - 1);
            }
            return r;
        }

        public static string Router()
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                         .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
                         .OrderBy(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 ? 0 : 1))
            {
                foreach (var gw in ni.GetIPProperties().GatewayAddresses)
                    if (gw.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !gw.Address.ToString().StartsWith("0.")) return gw.Address.ToString();
            }
            return null;
        }

        // One relay address per Valve location, read from Steam's public relay list.
        public static Dictionary<string, string> ValveRelays(params string[] codes)
        {
            var found = new Dictionary<string, string>();
            try
            {
                System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072; // TLS 1.2
                string json;
                using (var wc = new System.Net.WebClient())
                    json = wc.DownloadString("https://api.steampowered.com/ISteamApps/GetSDRConfig/v1/?appid=570");
                foreach (var code in codes)
                {
                    int at = json.IndexOf("\"" + code + "\":", StringComparison.Ordinal);
                    if (at < 0) continue;
                    var m = System.Text.RegularExpressions.Regex.Match(json.Substring(at), "\"ipv4\"\\s*:\\s*\"([0-9.]+)\"");
                    if (m.Success) found[code] = m.Groups[1].Value;
                }
            }
            catch { }
            return found;
        }
    }

    class PingDialog : ToolDialog
    {
        class Target { public string Name, Host, Code; public int GoodMs; public Row Row; public NetCheck.Result Result; }

        readonly List<Target> targets = new List<Target>();
        readonly Label verdict;
        int pending;

        public PingDialog() : base("Ping check")
        {
            AddNote("Sends 25 pings to each place. Takes about 10 seconds.\nGreen tick = good for gaming.", S(14), S(44));
            targets.Add(new Target { Name = "Wi-Fi to router", GoodMs = 10 });
            targets.Add(new Target { Name = "Internet", Host = "1.1.1.1", GoodMs = 40 });
            targets.Add(new Target { Name = "Valve Mumbai", Code = "bom2", GoodMs = 70 });
            targets.Add(new Target { Name = "Valve Chennai", Code = "maa2", GoodMs = 70 });
            targets.Add(new Target { Name = "Valve Singapore", Code = "sgp", GoodMs = 90 });
            int y = S(64);
            foreach (var t in targets)
            {
                t.Row = new Row(t.Name + "   ...", new string[0]);
                t.Row.Cursor = Cursors.Default;
                t.Row.SetBounds(S(10), y, S(400), S(40));
                Controls.Add(t.Row);
                y += S(43);
            }
            verdict = AddNote("Checking...", y + S(8), S(64));
            ClientSize = new Size(S(420), y + S(80));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ThreadPool.QueueUserWorkItem(delegate { Run(); });
        }

        void Run()
        {
            targets[0].Host = NetCheck.Router();
            var relays = NetCheck.ValveRelays("bom2", "maa2", "sgp");
            foreach (var t in targets.Where(x => x.Code != null))
            {
                string ip;
                if (relays.TryGetValue(t.Code, out ip)) t.Host = ip;
            }
            pending = targets.Count;
            foreach (var target in targets)
            {
                var t = target;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    if (t.Host != null) t.Result = NetCheck.Measure(t.Host, 25);
                    Ui_(delegate { ShowResult(t); });
                });
            }
        }

        void Ui_(MethodInvoker a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        void ShowResult(Target t)
        {
            var r = t.Result;
            if (t.Host == null) t.Row.Text = t.Name + "   not found";
            else if (!r.Reached) t.Row.Text = t.Name + "   no reply";
            else
            {
                t.Row.Text = t.Name + "   " + Math.Round(r.Average) + " ms  ·  jitter " + Math.Round(r.Jitter) + "  ·  " + r.LossPercent + "% loss";
                t.Row.Selected = r.LossPercent == 0 && r.Average <= t.GoodMs && r.Jitter <= Math.Max(5, t.GoodMs / 5);
            }
            if (--pending == 0) verdict.Text = Verdict();
        }

        string Verdict()
        {
            var wifi = targets[0].Result;
            var net = targets[1].Result;
            if (wifi == null || !wifi.Reached) return "Could not reach your router.";
            if (wifi.LossPercent > 0 || wifi.Average > 10 || wifi.Jitter > 5)
                return "Your Wi-Fi is the weak link. Use the 5 GHz network, keep the laptop in line of sight of the router, or get a mesh/powerline adapter.";
            if (net != null && (net.LossPercent > 0 || net.Jitter > 10))
                return "Wi-Fi is fine. The drops come from your internet provider. Call them with these numbers.";
            return "All good. Wi-Fi and internet are clean. Pick the Valve location with the lowest ms in Dota's region settings.";
        }
    }

    // Advanced cleaning: finds folders and registry keys left behind by apps that are no longer installed.
    // The scan only reads. Removing runs as a separate step (elevated only when needed), sends folders to the
    // Recycle Bin and exports every registry key to a .reg backup file first.
    static class Leftovers
    {
        public enum Kind { Folder, Key, Startup }

        public class Item
        {
            public Kind Kind;
            public string Name, Location, Job;
            public long Bytes;
            public DateTime LastUsed;
            public bool NeedsAdmin;
        }

        const int UnusedDays = 30;

        // Names that are never offered, whatever the scan thinks (Windows, drivers, shared runtimes, this app, Claude).
        static readonly string[] Protected =
        {
            "microsoft", "windows", "windowsapps", "modifiablewindowsapps", "packages", "programs", "temp", "tmp", "intel", "nvidia",
            "amd", "ati", "realtek", "asus", "asustek", "atk", "dolby", "dts", "waves", "khronos", "classes", "clients", "policies",
            "registeredapplications", "wow6432node", "odbc", "appdatalow", "setup", "partner", "defaultuserenvironment", "oem",
            "commonfiles", "internetexplorer", "referenceassemblies", "msbuild", "dotnet", "packagecache", "ssh", "usoshared",
            "usoprivate", "softwaredistribution", "comms", "connecteddevicesplatform", "d3dscache", "crashdumps", "peerdistrepub",
            "placeholdertilelogofolder", "publishers", "virtualstore", "history", "applicationdata", "elevateddiagnostics",
            "squirreltemp", "switchboard", "claude", "anthropic", "anthropicclaude", "programfiles", "programfilesx86", "programdata",
            "users", "perflogs", "recovery", "recyclebin", "systemvolumeinformation", "drivers", "esd", "xboxgames", "configmsi",
            "documentsandsettings", "inetpub", "winreagent", "sysreset", "windowsbt", "windowsws", "esupport", "onedrivetemp", "ai",
            "desktop", "documents", "startmenu", "templates", "favorites", "regid199106commicrosoft", "google", "mozilla", "python",
            "pythoncore", "javasoft", "oracle", "wsl", "docker", "vulkan", "openal", "directx",
            // Windows features and shared system parts that have no uninstall entry.
            "hyperv", "voiceaccess", "openssh", "asio", "syncengines", "syncintegrationclients", "changetracker", "whesvc",
            "isolatedstorage", "deployment", "assembly", "common", "chromium", "netscape", "cache",
            // Developer tools and SDK caches: removing them breaks command-line tools and projects.
            "src", "flutter", "dart", "pub", "dartserver", "darttool", "npm", "npmcache", "nodejs", "node", "yarn", "pnpm", "bun",
            "pip", "pypa", "uv", "nuget", "kotlin", "gradle", "cargo", "rustup", "go", "nextswc", "tauri", "capacitor", "astro",
            "netlify", "comvercelcli", "vercel", "fastmcp", "rclone", "xdgdata", "fontconfig", "sentry", "awstoolkit", "hermes"
        };

        // Your own extra names to never touch: one per line in %LOCALAPPDATA%\Switchboard\protect.txt.
        static string[] extra;
        static IEnumerable<string> AllProtected()
        {
            if (extra == null)
            {
                string file = Path.Combine(LocalAppData, @"Switchboard\protect.txt");
                try { extra = File.Exists(file) ? File.ReadAllLines(file).Select(Norm).Where(n => n.Length > 0).ToArray() : new string[0]; }
                catch { extra = new string[0]; }
            }
            return Protected.Concat(extra);
        }

        static readonly string[] CommonWords =
        {
            "corporation", "software", "limited", "technologies", "technology", "systems", "games", "studio", "update", "tools",
            "driver", "drivers", "runtime", "edition", "version", "microsoft", "windows", "desktop", "client", "service", "services",
            "group", "company", "media", "digital", "online", "entertainment", "interactive", "foundation", "project", "team"
        };

        public static string Norm(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant()) if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
            return sb.ToString();
        }

        public static bool IsProtected(string name)
        {
            string n = Norm(name);
            if (n.Length == 0) return true;
            foreach (var p in AllProtected())
                if (n == p || (p.Length >= 5 && n.StartsWith(p))) return true;
            return false;
        }

        static string LocalAppData { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }

        // Folders whose direct children are checked. C:\ itself only counts children that contain programs.
        public static List<string> FolderRoots()
        {
            string sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            var roots = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                LocalAppData,
                Path.Combine(LocalAppData, "Programs"),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow"),
                sys
            };
            return roots.Where(r => !string.IsNullOrEmpty(r)).Select(r => r.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        static bool IsDriveRoot(string root) { return root.Length <= 2; }

        // Everything that shows an app is still installed or in use: names, publishers and file paths.
        class Evidence
        {
            public List<string> Names = new List<string>();
            public List<string> Words = new List<string>();
            public List<string> Paths = new List<string>();

            public void AddName(string s)
            {
                string n = Norm(s);
                if (n.Length >= 3) Names.Add(n);
                if (s == null) return;
                foreach (var w in System.Text.RegularExpressions.Regex.Split(s, @"[^A-Za-z0-9]+"))
                {
                    string nw = Norm(w);
                    if (nw.Length >= 4 && !CommonWords.Contains(nw) && !nw.All(char.IsDigit)) Words.Add(nw);
                }
            }

            public void AddPath(string s)
            {
                if (string.IsNullOrEmpty(s)) return;
                Paths.Add(Environment.ExpandEnvironmentVariables(s).Replace("\"", "").ToLowerInvariant());
            }

            public bool Covers(string name, string fullPath)
            {
                string n = Norm(name);
                if (fullPath != null)
                {
                    string p = fullPath.ToLowerInvariant().TrimEnd('\\') + "\\";
                    if (Paths.Any(x => x.Contains(p) || (x + "\\").StartsWith(p))) return true;
                }
                if (n.Length < 3) return true; // too short to judge safely
                foreach (var e in Names)
                {
                    if (n.Length >= 4 && e.Contains(n)) return true;
                    if (e.Length >= 4 && n.Contains(e)) return true;
                    if (e == n) return true;
                }
                foreach (var w in Words) if (n.Contains(w) || (n.Length >= 4 && w.Contains(n))) return true;
                return false;
            }
        }

        static Evidence Gather()
        {
            var ev = new Evidence();
            var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (var view in views)
                {
                    try
                    {
                        using (var b = RegistryKey.OpenBaseKey(hive, view))
                        using (var u = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                        {
                            if (u == null) continue;
                            foreach (var sub in u.GetSubKeyNames())
                                using (var k = u.OpenSubKey(sub))
                                {
                                    if (k == null) continue;
                                    ev.AddName(k.GetValue("DisplayName") as string);
                                    ev.AddName(k.GetValue("Publisher") as string);
                                    ev.AddPath(k.GetValue("InstallLocation") as string);
                                    ev.AddPath(k.GetValue("DisplayIcon") as string);
                                    ev.AddPath(k.GetValue("UninstallString") as string);
                                }
                        }
                    }
                    catch { }
                }
            // Store apps (WhatsApp and friends).
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
                    if (k != null) foreach (var n in k.GetSubKeyNames()) ev.AddName(n.Split('_')[0]);
            }
            catch { }
            // Services and drivers.
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                    foreach (var n in k.GetSubKeyNames())
                        using (var s = k.OpenSubKey(n)) if (s != null) ev.AddPath(s.GetValue("ImagePath") as string);
            }
            catch { }
            // Running programs.
            foreach (var p in Process.GetProcesses())
            {
                try { ev.AddPath(p.MainModule.FileName); } catch { }
            }
            // Startup entries that still point to a real file.
            foreach (var r in RunEntries()) if (r.Exists) ev.AddPath(r.Command);
            return ev;
        }

        class RunEntry { public RegistryHive Hive; public string Name, Command, ExePath; public bool Exists; }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        static List<RunEntry> RunEntries()
        {
            var list = new List<RunEntry>();
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                try
                {
                    using (var b = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                    using (var k = b.OpenSubKey(RunKey))
                    {
                        if (k == null) continue;
                        foreach (var name in k.GetValueNames())
                        {
                            var cmd = k.GetValue(name) as string;
                            if (string.IsNullOrEmpty(cmd)) continue;
                            var e = new RunEntry { Hive = hive, Name = name, Command = cmd };
                            string c = Environment.ExpandEnvironmentVariables(cmd).Trim();
                            if (c.StartsWith("\"")) { int q = c.IndexOf('"', 1); e.ExePath = q > 0 ? c.Substring(1, q - 1) : c.Trim('"'); }
                            else { int x = c.ToLowerInvariant().IndexOf(".exe", StringComparison.Ordinal); e.ExePath = x > 0 ? c.Substring(0, x + 4) : c.Split(' ')[0]; }
                            // Plain names like "rundll32.exe" live in System32.
                            e.Exists = !Path.IsPathRooted(e.ExePath) || File.Exists(e.ExePath) ||
                                       e.ExePath.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0;
                            list.Add(e);
                        }
                    }
                }
                catch { }
            }
            return list;
        }

        // Size and newest file date of a folder. Skips links so it never wanders outside the folder.
        static void Measure(string dir, out long bytes, out DateTime newest, out bool hasPrograms)
        {
            bytes = 0; hasPrograms = false;
            newest = Directory.GetLastWriteTime(dir);
            var stack = new Stack<string>();
            stack.Push(dir);
            int seen = 0;
            while (stack.Count > 0 && seen < 300000)
            {
                string d = stack.Pop();
                try
                {
                    foreach (var f in new DirectoryInfo(d).EnumerateFileSystemInfos())
                    {
                        seen++;
                        if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (f is DirectoryInfo) { stack.Push(f.FullName); continue; }
                        var fi = (FileInfo)f;
                        bytes += fi.Length;
                        if (fi.LastWriteTime > newest && fi.LastWriteTime < DateTime.Now.AddDays(1)) newest = fi.LastWriteTime;
                        string ext = fi.Extension.ToLowerInvariant();
                        if (ext == ".exe" || ext == ".dll") hasPrograms = true;
                    }
                }
                catch { }
            }
        }

        [DllImport("advapi32.dll")]
        static extern int RegQueryInfoKey(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, IntPtr cls, IntPtr clsLen, IntPtr reserved,
            IntPtr subKeys, IntPtr maxSubKeyLen, IntPtr maxClassLen, IntPtr values, IntPtr maxValueNameLen, IntPtr maxValueLen,
            IntPtr securityDescriptor, out long lastWrite);

        static DateTime KeyLastWrite(RegistryKey k)
        {
            long ft;
            try { if (RegQueryInfoKey(k.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out ft) == 0) return DateTime.FromFileTime(ft); }
            catch { }
            return DateTime.Now;
        }

        // The three places where apps keep their main registry key.
        static readonly string[][] KeyRoots =
        {
            new[] { "HKCU", "Software" },
            new[] { "HKLM", "SOFTWARE" },
            new[] { "HKLM", @"SOFTWARE\WOW6432Node" },
        };

        static RegistryKey OpenRoot(string hive, string path, bool write)
        {
            var b = RegistryKey.OpenBaseKey(hive == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);
            return b.OpenSubKey(path, write);
        }

        public static List<Item> Scan()
        {
            var ev = Gather();
            var items = new List<Item>();
            DateTime cutoff = DateTime.Now.AddDays(-UnusedDays);
            string sysRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\');
            string userRoot = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).ToLowerInvariant();

            foreach (var root in FolderRoots())
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); } catch { continue; }
                foreach (var dir in dirs)
                {
                    try
                    {
                        var info = new DirectoryInfo(dir);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (IsProtected(info.Name) || ev.Covers(info.Name, info.FullName)) continue;
                        if (FolderRoots().Any(r => r.Equals(info.FullName, StringComparison.OrdinalIgnoreCase))) continue;
                        long bytes; DateTime newest; bool programs;
                        Measure(dir, out bytes, out newest, out programs);
                        if (newest > cutoff) continue; // used in the last 30 days: still alive
                        bool driveRoot = IsDriveRoot(root);
                        if (driveRoot && !programs) continue; // a plain folder on C:\ is probably the user's own
                        items.Add(new Item
                        {
                            Kind = Kind.Folder, Name = info.Name, Location = info.FullName, Bytes = bytes, LastUsed = newest,
                            Job = "DIR\t" + info.FullName,
                            NeedsAdmin = !info.FullName.ToLowerInvariant().StartsWith(userRoot + "\\")
                        });
                    }
                    catch { }
                }
            }

            foreach (var kr in KeyRoots)
            {
                try
                {
                    using (var parent = OpenRoot(kr[0], kr[1], false))
                    {
                        if (parent == null) continue;
                        foreach (var name in parent.GetSubKeyNames())
                        {
                            if (IsProtected(name) || ev.Covers(name, null)) continue;
                            using (var k = parent.OpenSubKey(name))
                            {
                                if (k == null) continue;
                                DateTime lw = KeyLastWrite(k);
                                if (lw > cutoff) continue;
                                items.Add(new Item
                                {
                                    Kind = Kind.Key, Name = name, Location = kr[0] + "\\" + kr[1] + "\\" + name, LastUsed = lw,
                                    Job = "KEY\t" + kr[0] + "\t" + kr[1] + "\t" + name, NeedsAdmin = kr[0] == "HKLM"
                                });
                            }
                        }
                    }
                }
                catch { }
            }

            foreach (var r in RunEntries().Where(x => !x.Exists))
            {
                string hive = r.Hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM";
                items.Add(new Item
                {
                    Kind = Kind.Startup, Name = r.Name, Location = "Starts with Windows: " + r.ExePath + " (file is gone)",
                    LastUsed = DateTime.MinValue, Job = "RUN\t" + hive + "\t" + r.Name, NeedsAdmin = hive == "HKLM"
                });
            }

            return items.OrderBy(i => i.Kind == Kind.Folder ? 0 : i.Kind == Kind.Startup ? 1 : 2).ThenByDescending(i => i.Bytes).ThenBy(i => i.Name).ToList();
        }

        public static string BackupDir { get { return Path.Combine(LocalAppData, @"Switchboard\Registry backups"); } }

        // Runs a removal job written by the app: one line per item. Every line is checked again here, so a
        // changed or broken job file can never delete anything outside the scanned places.
        public static void RunJob(string jobFile, string resultFile)
        {
            var results = new List<string>();
            string backup = Path.Combine(BackupDir, DateTime.Now.ToString("yyyy-MM-dd HHmmss"));
            var roots = FolderRoots();
            bool runBackedUpCU = false, runBackedUpLM = false;
            foreach (var line in File.ReadAllLines(jobFile))
            {
                var f = line.Split('\t');
                try
                {
                    if (f[0] == "DIR" && f.Length == 2)
                    {
                        var info = new DirectoryInfo(f[1]);
                        string parent = info.Parent == null ? "" : info.Parent.FullName.TrimEnd('\\');
                        if (!roots.Any(r => r.Equals(parent, StringComparison.OrdinalIgnoreCase))) throw new Exception("not in a scanned place");
                        if (IsProtected(info.Name) || roots.Any(r => r.Equals(info.FullName.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) throw new Exception("protected");
                        if (!info.Exists) { results.Add("OK\t" + line); continue; }
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new Exception("is a link");
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(info.FullName,
                            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                        results.Add("OK\t" + line);
                    }
                    else if (f[0] == "KEY" && f.Length == 4)
                    {
                        if (!KeyRoots.Any(k => k[0] == f[1] && k[1] == f[2])) throw new Exception("not in a scanned place");
                        if (IsProtected(f[3]) || f[3].Contains("\\")) throw new Exception("protected");
                        Directory.CreateDirectory(backup);
                        Export(f[1] + "\\" + f[2] + "\\" + f[3], Path.Combine(backup, f[1] + " " + f[2].Replace("\\", " ") + " " + Safe(f[3]) + ".reg"));
                        using (var parent = OpenRoot(f[1], f[2], true)) parent.DeleteSubKeyTree(f[3], false);
                        results.Add("OK\t" + line);
                    }
                    else if (f[0] == "RUN" && f.Length == 3 && (f[1] == "HKCU" || f[1] == "HKLM"))
                    {
                        Directory.CreateDirectory(backup);
                        bool cu = f[1] == "HKCU";
                        if (cu ? !runBackedUpCU : !runBackedUpLM)
                        {
                            Export(f[1] + "\\" + RunKey, Path.Combine(backup, f[1] + " startup entries.reg"));
                            if (cu) runBackedUpCU = true; else runBackedUpLM = true;
                        }
                        using (var k = OpenRoot(f[1], RunKey, true)) k.DeleteValue(f[2], false);
                        using (var k = OpenRoot(f[1], ApprovedKey, true)) if (k != null) k.DeleteValue(f[2], false);
                        results.Add("OK\t" + line);
                    }
                    else throw new Exception("unknown line");
                }
                catch (Exception ex)
                {
                    results.Add("FAIL\t" + line + "\t" + ex.Message.Replace("\r", " ").Replace("\n", " "));
                }
            }
            File.WriteAllLines(resultFile, results.ToArray());
        }

        static string Safe(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }

        static void Export(string key, string file)
        {
            var psi = new ProcessStartInfo("reg.exe", "export \"" + key + "\" \"" + file + "\" /y /reg:64");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            using (var p = Process.Start(psi))
            {
                p.WaitForExit(30000);
                if (p.ExitCode != 0) throw new Exception("backup failed, nothing removed");
            }
        }
    }

    class LeftoversDialog : ToolDialog
    {
        readonly Panel list = new Panel();
        readonly Label summary;
        readonly ActionButton remove;
        readonly Dictionary<Row, Leftovers.Item> rows = new Dictionary<Row, Leftovers.Item>();

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string id);

        public LeftoversDialog() : base("Leftovers of uninstalled apps")
        {
            int w = S(600);
            var note = AddNote("Folders and registry keys of apps that are not installed any more, unused for 30+ days.\n" +
                               "Nothing is ticked. Folders go to the Recycle Bin, registry keys are backed up first.", S(14), S(46));
            note.Width = w - S(40);
            list.SetBounds(S(10), S(68), w - S(20), S(500));
            list.AutoScroll = true;
            list.BackColor = Ui.Panel;
            Controls.Add(list);
            summary = AddNote("Scanning your PC. This only reads, nothing is changed...", S(578), S(24));
            summary.Width = w - S(40);
            remove = AddButton("Move ticked items out", Ui.BroomGlyph, S(610), delegate { Remove(); });
            remove.Primary = true;
            remove.Width = w - S(28);
            remove.Enabled = false;
            var backups = AddButton("Open registry backups", Ui.DownloadGlyph, S(672), delegate { OpenBackups(); });
            backups.Width = w - S(28);
            ClientSize = new Size(w, S(738));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            SetWindowTheme(list.Handle, "DarkMode_Explorer", null);
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Leftovers.Item> found = null;
                string error = null;
                try { found = Leftovers.Scan(); } catch (Exception ex) { error = ex.Message; }
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(new MethodInvoker(delegate { if (error != null) summary.Text = error; else Fill(found); }));
            });
        }

        static string Fmt(long b)
        {
            if (b >= 1L << 30) return (b / (double)(1L << 30)).ToString("0.0") + " GB";
            if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString("0") + " MB";
            return Math.Max(1, b / 1024) + " KB";
        }

        static string Age(DateTime t)
        {
            if (t == DateTime.MinValue) return "";
            int days = (int)(DateTime.Now - t).TotalDays;
            return days >= 365 ? "unused " + days / 365 + "+ years" : days >= 60 ? "unused " + days / 30 + " months" : "unused " + days + " days";
        }

        void Fill(List<Leftovers.Item> items)
        {
            list.SuspendLayout();
            foreach (Control c in list.Controls.Cast<Control>().ToList()) c.Dispose();
            rows.Clear();
            int y = 0;
            var tips = new ToolTip();
            foreach (var it in items)
            {
                string kind = it.Kind == Leftovers.Kind.Folder ? "Folder  ·  " + Fmt(it.Bytes) : it.Kind == Leftovers.Kind.Key ? "Registry key" : "Dead startup entry";
                string age = Age(it.LastUsed);
                var r = new Row(it.Name, new string[0]);
                r.Detail = kind + (age.Length > 0 ? "  ·  " + age : "") + "  ·  " + it.Location;
                r.SetBounds(0, y, list.Width - S(22), S(56));
                r.Click += delegate { r.Selected = !r.Selected; UpdateSummary(); };
                tips.SetToolTip(r, it.Location);
                list.Controls.Add(r);
                rows[r] = it;
                y += S(59);
            }
            list.ResumeLayout();
            UpdateSummary();
            if (items.Count == 0) summary.Text = "Nothing found. Your PC is spotless.";
        }

        void UpdateSummary()
        {
            var picked = rows.Where(kv => kv.Key.Selected).Select(kv => kv.Value).ToList();
            summary.Text = rows.Count + " found, " + Fmt(rows.Values.Sum(i => i.Bytes)) + " in folders.  Ticked: " + picked.Count +
                           (picked.Count > 0 ? " (" + Fmt(picked.Sum(i => i.Bytes)) + ")" : "");
            remove.Enabled = picked.Count > 0;
            remove.Text = picked.Count > 0 ? "Move " + picked.Count + " ticked item" + (picked.Count == 1 ? "" : "s") + " out" : "Tick items to remove";
        }

        void Remove()
        {
            var picked = rows.Where(kv => kv.Key.Selected).ToList();
            if (picked.Count == 0) return;
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Switchboard");
            string job = Path.Combine(dir, "remove_job.txt"), result = Path.Combine(dir, "remove_result.txt");
            Directory.CreateDirectory(dir);
            File.WriteAllLines(job, picked.Select(kv => kv.Value.Job).ToArray());
            if (File.Exists(result)) File.Delete(result);

            var psi = new ProcessStartInfo(Application.ExecutablePath, "--remove \"" + job + "\" \"" + result + "\"");
            psi.UseShellExecute = true;
            if (picked.Any(kv => kv.Value.NeedsAdmin)) psi.Verb = "runas";
            Process p;
            try { p = Process.Start(psi); }
            catch (Win32Exception ex) { summary.Text = ex.NativeErrorCode == 1223 ? "Cancelled. Nothing was removed." : ex.Message; return; }
            remove.Enabled = false;
            summary.Text = "Removing...";
            ThreadPool.QueueUserWorkItem(delegate
            {
                p.WaitForExit();
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(new MethodInvoker(delegate { ShowResult(picked, result); }));
            });
        }

        void ShowResult(List<KeyValuePair<Row, Leftovers.Item>> picked, string resultFile)
        {
            var lines = File.Exists(resultFile) ? File.ReadAllLines(resultFile) : new string[0];
            int ok = 0;
            var failed = new List<string>();
            foreach (var kv in picked)
            {
                string line = lines.FirstOrDefault(l => l.Substring(l.IndexOf('\t') + 1).StartsWith(kv.Value.Job));
                if (line != null && line.StartsWith("OK\t")) { ok++; rows.Remove(kv.Key); list.Controls.Remove(kv.Key); kv.Key.Dispose(); }
                else failed.Add(kv.Value.Name);
            }
            int y = 0;
            foreach (Control c in list.Controls) { c.Top = y - list.VerticalScroll.Value; y += S(59); }
            UpdateSummary();
            summary.Text = "Removed " + ok + "." + (failed.Count > 0 ? " Could not remove (in use or blocked): " + string.Join(", ", failed) : "") +
                           "  Restore folders from the Recycle Bin until the next Clean PC.";
        }

        void OpenBackups()
        {
            Directory.CreateDirectory(Leftovers.BackupDir);
            Process.Start("explorer.exe", "\"" + Leftovers.BackupDir + "\"");
        }
    }

    // Right-click in Displays: rename the screens and choose which mode buttons to show.
    class ScreenSettingsDialog : ToolDialog
    {
        readonly Dictionary<string, TextBox> names = new Dictionary<string, TextBox>();
        readonly Dictionary<string, ComboBox> limits = new Dictionary<string, ComboBox>();
        readonly Dictionary<string, Row> buttons = new Dictionary<string, Row>();

        public ScreenSettingsDialog() : base("Screens")
        {
            int w = S(420), y = S(14);
            AddNote("Name and highest refresh rate for each screen.\nClear a name to forget that screen.", y, S(46));
            y += S(54);
            var connected = Displays.List();
            foreach (var s in ScreenStore.Known)
            {
                var from = new Label();
                from.Text = s.Laptop ? "Laptop panel" : (s.Friendly.Length > 0 ? s.Friendly : "Screen");
                from.ForeColor = Ui.Muted;
                from.Font = Ui.SmallFont;
                from.SetBounds(S(20), y + S(6), S(150), S(24));
                Controls.Add(from);
                var box = new TextBox();
                box.Text = s.Name;
                box.MaxLength = 40;
                box.BackColor = Ui.Hover;
                box.ForeColor = Ui.Text;
                box.BorderStyle = BorderStyle.FixedSingle;
                box.Font = Ui.TextFont;
                box.SetBounds(S(176), y, w - S(310), S(30));
                Controls.Add(box);
                names[s.Id] = box;

                // "Highest" = no limit. The list shows the rates the screen offers when it is on.
                var hz = new ComboBox();
                hz.DropDownStyle = ComboBoxStyle.DropDownList;
                hz.FlatStyle = FlatStyle.Flat;
                hz.BackColor = Ui.Hover;
                hz.ForeColor = Ui.Text;
                hz.Font = Ui.TextFont;
                hz.Items.Add("Highest");
                var on = connected.FirstOrDefault(m => m.Id == s.Id && m.Active);
                var rates = on != null ? Displays.RefreshRates(on.GdiName) : new List<int>();
                if (s.MaxHz > 0 && !rates.Contains(s.MaxHz)) rates.Add(s.MaxHz);
                foreach (int r in rates.OrderByDescending(r => r)) hz.Items.Add(r + " Hz");
                hz.SelectedItem = s.MaxHz > 0 ? (object)(s.MaxHz + " Hz") : "Highest";
                hz.SetBounds(w - S(126), y, S(106), S(30));
                Controls.Add(hz);
                limits[s.Id] = hz;
                y += S(40);
            }
            y += S(6);
            AddNote("Buttons to show:", y, S(24));
            y += S(28);
            foreach (var m in ScreenStore.AllModes())
            {
                buttons[m.Key] = AddToggle(m.Text, null, y, !ScreenStore.IsHidden(m.Key));
                y += S(43);
            }
            AddButton("Save", Ui.CheckGlyph, y + S(8), delegate
            {
                ScreenStore.Update(names.ToDictionary(kv => kv.Key, kv => kv.Value.Text),
                                   limits.ToDictionary(kv => kv.Key, kv =>
                                   {
                                       int v;
                                       return int.TryParse(((string)kv.Value.SelectedItem ?? "").Replace(" Hz", ""), out v) ? v : 0;
                                   }),
                                   buttons.Where(kv => !kv.Value.Selected).Select(kv => kv.Key));
                DialogResult = DialogResult.OK;
                Close();
            }).Primary = true;
            ClientSize = new Size(w, y + S(76));
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); ActiveControl = null; }
    }

    class MainForm : Form
    {
        List<ScreenMode> modes = new List<ScreenMode>();
        string modeSignature = "";

        readonly Section screens, sound, mic;
        readonly ScreenPreview preview = new ScreenPreview();
        readonly Label info = new Label();
        readonly VolumeSlider volume = new VolumeSlider();
        readonly ActionButton clean, update, game, ping;
        readonly ToolTip tips = new ToolTip();
        readonly List<Control> soundRows = new List<Control>();
        readonly Dictionary<string, Image> thumbs = new Dictionary<string, Image>();
        readonly System.Windows.Forms.Timer settle = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer soundWatch = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer volumeWatch = new System.Windows.Forms.Timer();
        string soundSignature = "";
        bool busy;

        static int S(float v) { return Ui.S(v); }

        public MainForm()
        {
            using (var g = CreateGraphics()) Ui.Scale = g.DpiX / 96f * Ui.Zoom;

            Text = Ui.AppName;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BackColor = Ui.Back;
            ForeColor = Ui.Text;
            Font = Ui.TextFont;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            screens = new Section("Displays", Ui.MonitorGlyph);
            sound = new Section("Sound output", Ui.VolumeGlyph);
            mic = new Section("Microphone", Ui.MicGlyph);
            clean = new ActionButton("Clean PC", Ui.BroomGlyph);
            update = new ActionButton("Update all apps (winget)", Ui.DownloadGlyph);
            clean.Click += delegate { ToolDialog.ShowSingle(this, () => new CleanDialog(delegate(string r) { clean.Text = "Clean PC  ·  " + r; })); };
            update.Click += delegate { RunWinget(); };
            game = new ActionButton("Game mode", Ui.GameGlyph);
            ping = new ActionButton("Ping check", Ui.WifiGlyph);
            game.Click += delegate
            {
                if (!GameMode.IsOn) { ToolDialog.ShowSingle(this, () => new GameDialog(ShowGameState)); return; }
                var failed = GameMode.Stop();
                ShowGameState();
                if (failed.Count > 0)
                    MessageBox.Show(this, "Open these yourself: " + string.Join(", ", failed), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            ping.Click += delegate { ToolDialog.ShowSingle(this, () => new PingDialog()); };
            ShowGameState();

            screens.Controls.Add(preview);
            info.BackColor = Ui.Panel;
            info.ForeColor = Ui.Muted;
            info.Font = Ui.SmallFont;
            info.Cursor = Cursors.Hand;
            info.Click += delegate { CheckScreens(); };
            tips.SetToolTip(info, "Click to recheck the screens");
            screens.Controls.Add(info);
            // Right-click anywhere in Displays to rename screens or hide buttons.
            foreach (Control c in new Control[] { screens, preview, info }) c.MouseUp += OnScreensRightClick;
            tips.SetToolTip(preview, "Right-click to rename screens or hide buttons");
            try { Displays.List(); } catch { }
            BuildModeRows();

            volume.ValueChanged += delegate { Audio.SetVolume(volume.Value); };
            volume.MuteClicked += delegate { Audio.SetMute(!volume.Muted); UpdateVolume(); };
            sound.Controls.Add(volume);

            Controls.AddRange(new Control[] { screens, sound, mic, clean, update, game, ping });
            RebuildSound();

            // Windows sometimes changes screen modes on its own (Win+P, sleep, cable). Recheck shortly after.
            settle.Interval = 2000;
            settle.Tick += delegate { settle.Stop(); if (!busy) CheckScreens(); };
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

            // Sound devices come and go (headset, Bluetooth). Redraw the lists when they change.
            soundWatch.Interval = 3000;
            soundWatch.Tick += delegate { if (!busy && SoundSignature() != soundSignature) RebuildSound(); if (game.Danger != GameMode.IsOn) ShowGameState(); };
            soundWatch.Start();

            // Keep the slider in step with the keyboard volume keys.
            volumeWatch.Interval = 1000;
            volumeWatch.Tick += delegate { UpdateVolume(); };
            volumeWatch.Start();
        }

        static string ScreenGlyph(string id)
        {
            var s = ScreenStore.Get(id);
            if (s != null && s.Laptop) return Ui.LaptopGlyph;
            if (s != null && s.Portrait) return Ui.PortraitGlyph;
            return Ui.MonitorGlyph;
        }

        static string ModeSignature()
        {
            return string.Join("|", ScreenStore.Modes().Select(m => m.Key + "=" + m.Text + "=" + string.Join("", m.Screens.Select(ScreenGlyph))));
        }

        // Makes one row per mode button. Runs again when a screen is new, renamed, or a button is hidden.
        void BuildModeRows()
        {
            foreach (var m in modes) if (m.Row != null) { screens.Controls.Remove(m.Row); m.Row.Dispose(); }
            modes = ScreenStore.Modes();
            modeSignature = ModeSignature();
            foreach (var m in modes)
            {
                var mode = m;
                mode.Row = new Row(mode.Text, mode.Screens.Select(ScreenGlyph).ToArray());
                mode.Row.Click += delegate(object s, EventArgs e)
                {
                    var me = e as MouseEventArgs;
                    if (me != null && me.Button == MouseButtons.Right) return;
                    SwitchTo(mode);
                };
                mode.Row.MouseUp += OnScreensRightClick;
                tips.SetToolTip(mode.Row, "Right-click to rename screens or hide buttons");
                screens.Controls.Add(mode.Row);
            }
        }

        void OnScreensRightClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || busy) return;
            using (var d = new ScreenSettingsDialog())
            {
                d.StartPosition = FormStartPosition.CenterParent;
                if (d.ShowDialog(this) == DialogResult.OK) CheckScreens();
            }
        }

        static string SoundGlyph(Audio.Device d, bool input)
        {
            string n = d.Name.ToLowerInvariant();
            if (n.Contains("headset") || n.Contains("headphone") || n.Contains("razor") || n.Contains("razer")) return Ui.HeadphoneGlyph;
            if (n.Contains("laptop")) return Ui.LaptopGlyph;
            if (input) return Ui.MicGlyph;
            if (n.Contains("display audio") || n.Contains("nvidia") || n.Contains("monitor")) return Ui.MonitorGlyph;
            foreach (var s in ScreenStore.Known)
            {
                string fr = (s.Friendly ?? "").ToLowerInvariant();
                if (fr.Length >= 3 && n.Contains(fr)) return Ui.MonitorGlyph;
            }
            return Ui.SpeakerGlyph;
        }

        static string SoundSignature()
        {
            var sb = new StringBuilder();
            foreach (int flow in new[] { Audio.Output, Audio.Input })
                foreach (var d in Audio.List(flow))
                    sb.Append(d.Id).Append(d.IsDefault ? "*" : "").Append('|');
            return sb.ToString();
        }

        // Recreates the sound and mic rows, then places everything.
        void RebuildSound()
        {
            SuspendLayout();
            foreach (var c in soundRows) { c.Parent.Controls.Remove(c); c.Dispose(); }
            soundRows.Clear();
            AddSoundRows(sound, Audio.Output, "Nothing plugged in for sound.");
            AddSoundRows(mic, Audio.Input, "No mic plugged in.");
            soundSignature = SoundSignature();
            LayoutAll();
            ResumeLayout();
            UpdateVolume();
        }

        void AddSoundRows(Section section, int flow, string emptyText)
        {
            List<Audio.Device> devices;
            try { devices = Audio.List(flow); }
            catch (Exception ex) { devices = new List<Audio.Device>(); emptyText = ex.Message; }
            if (devices.Count == 0)
            {
                var l = new Label();
                l.Text = emptyText;
                l.BackColor = Ui.Panel;
                l.ForeColor = Ui.Muted;
                l.Font = Ui.SmallFont;
                section.Controls.Add(l);
                soundRows.Add(l);
                return;
            }
            foreach (var d in devices)
            {
                var dev = d;
                var row = new Row(dev.ShortName, new[] { SoundGlyph(dev, flow == Audio.Input) });
                row.Selected = dev.IsDefault;
                row.Click += delegate { SetSound(dev); };
                tips.SetToolTip(row, dev.Name);
                section.Controls.Add(row);
                soundRows.Add(row);
            }
        }

        void LayoutAll()
        {
            int margin = S(16), gap = S(14), leftW = S(352), rightW = S(330), rowH = S(40), step = S(43);
            int rowW;

            // Displays: preview, screen lines, mode rows.
            preview.SetBounds(S(16), S(56), leftW - S(32), S(150));
            int lines = Math.Max(1, (info.Text ?? "").Split('\n').Length);
            int infoH = lines * S(20) + S(4);
            info.SetBounds(S(20), S(214), leftW - S(40), infoH);
            int y = S(214) + infoH + S(12);
            foreach (var m in modes) { m.Row.SetBounds(S(10), y, leftW - S(20), rowH); y += step; }
            if (modes.Count == 0) y += S(8);
            int leftH = y + S(8);

            // Sound output rows, then the slider.
            rowW = rightW - S(20);
            y = S(56);
            foreach (Control c in sound.Controls)
            {
                if (c == volume) continue;
                c.SetBounds(S(10), y, rowW, rowH);
                if (c is Label) c.Left = S(20);
                y += step;
            }
            volume.SetBounds(S(10), y + S(4), rowW, S(38));
            int soundH = y + S(54);

            y = S(56);
            foreach (Control c in mic.Controls)
            {
                c.SetBounds(S(10), y, rowW, rowH);
                if (c is Label) c.Left = S(20);
                y += step;
            }
            int micH = y + S(8);

            int colH = Math.Max(leftH, soundH + gap + micH);
            screens.SetBounds(margin, margin, leftW, colH);
            sound.SetBounds(margin + leftW + gap, margin, rightW, soundH);
            mic.SetBounds(margin + leftW + gap, margin + soundH + gap, rightW, colH - soundH - gap);

            int by = margin + colH + gap, bh = S(56);
            clean.SetBounds(margin, by, leftW, bh);
            update.SetBounds(margin + leftW + gap, by, rightW, bh);
            int by2 = by + bh + S(10);
            game.SetBounds(margin, by2, leftW, bh);
            ping.SetBounds(margin + leftW + gap, by2, rightW, bh);
            ClientSize = new Size(margin + leftW + gap + rightW + margin, by2 + bh + margin);
        }

        void ShowGameState()
        {
            bool on = GameMode.IsOn;
            game.Text = on ? "End game mode" : "Game mode";
            game.Danger = on;
            game.Invalidate();
        }

        void UpdateVolume()
        {
            float level;
            bool muted;
            bool ok = false;
            try { ok = Audio.GetVolume(out level, out muted); } catch { level = 0; muted = false; }
            volume.Enabled = ok;
            if (ok) volume.Show(level, muted);
            else volume.Invalidate();
        }

        void SetSound(Audio.Device dev)
        {
            try
            {
                Audio.SetDefault(dev.Id);
                RebuildSound();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            CheckScreens();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            base.OnFormClosed(e);
        }

        void OnDisplayChanged(object sender, EventArgs e)
        {
            if (busy) return;
            if (InvokeRequired) { BeginInvoke(new MethodInvoker(delegate { settle.Stop(); settle.Start(); })); return; }
            settle.Stop();
            settle.Start();
        }

        // Rechecks every screen, fixes it if needed, ticks the current screen mode and redraws the preview.
        void CheckScreens()
        {
            try
            {
                info.Text = Displays.FixScreens();
                var list = Displays.List();
                if (ModeSignature() != modeSignature) BuildModeRows();
                LayoutAll();
                var active = new HashSet<string>(list.Where(m => m.Active).Select(m => m.Id));
                foreach (var m in modes) m.Row.Selected = m.Matches(active);
                UpdatePreview(list);
            }
            catch (Exception ex)
            {
                info.Text = ex.Message;
            }
        }

        void UpdatePreview(List<Monitor> list)
        {
            preview.Items.Clear();
            foreach (var m in list.Where(s => s.Active && s.GdiName != null))
            {
                var item = new ScreenPreview.Item();
                item.Bounds = Displays.Bounds(m.GdiName);
                if (item.Bounds.Width == 0) continue;
                item.Laptop = m.Laptop;
                item.Label = m.Name;
                item.WallpaperPath = Wallpaper.For(item.Bounds);
                if (item.WallpaperPath != null) thumbs.TryGetValue(item.WallpaperPath, out item.Thumb);
                preview.Items.Add(item);
            }
            preview.Invalidate();
            LoadThumbs();
        }

        // Decodes wallpapers off the main thread so the window never waits for a 4K image.
        void LoadThumbs()
        {
            var missing = preview.Items.Where(i => i.Thumb == null && i.WallpaperPath != null).Select(i => i.WallpaperPath).Distinct().ToList();
            if (missing.Count == 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var done = new Dictionary<string, Image>();
                foreach (var path in missing)
                {
                    try { done[path] = Wallpaper.Thumbnail(path, 640); } catch { }
                }
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(new MethodInvoker(delegate
                {
                    foreach (var kv in done) thumbs[kv.Key] = kv.Value;
                    foreach (var it in preview.Items)
                        if (it.Thumb == null && it.WallpaperPath != null) thumbs.TryGetValue(it.WallpaperPath, out it.Thumb);
                    preview.Invalidate();
                }));
            });
        }

        void SwitchTo(ScreenMode mode)
        {
            if (busy) return;
            busy = true;
            Config before = null;
            try
            {
                before = Displays.Query(Native.QDC_ONLY_ACTIVE_PATHS);
                info.Text = "Switching to " + mode.Text + "...";
                info.Refresh();
                Displays.Apply(mode.Screens, mode.Primary);

                // Let Windows settle so the confirm box lands on the new main screen.
                Thread.Sleep(1200);
                Application.DoEvents();
                if (!KeepDialog.Ask(this, mode.Text))
                {
                    Displays.Restore(before);
                    info.Text = "Went back to the old setup.";
                }
            }
            catch (Exception ex)
            {
                if (before != null)
                {
                    try { Displays.Restore(before); } catch { }
                }
                MessageBox.Show(this, ex.Message, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                busy = false;
                MoveToMainScreen();
                CheckScreens();
            }
        }

        void MoveToMainScreen()
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            if (!area.Contains(Bounds))
                Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        }

        void RunWinget()
        {
            var psi = new ProcessStartInfo("powershell.exe", "-NoExit -NoProfile -Command \"winget upgrade --include-unknown --all\"");
            psi.Verb = "runas";
            Start(psi);
        }

        void Start(ProcessStartInfo psi)
        {
            psi.UseShellExecute = true;
            try { Process.Start(psi); }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) return; // UAC prompt cancelled
                MessageBox.Show(this, ex.Message, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    // "Keep this setup?" box that goes back by itself after 15 seconds, like Windows does.
    class KeepDialog : Form
    {
        int secondsLeft = 15;
        readonly Label info;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        KeepDialog(string modeText)
        {
            Func<int, int> S = v => Ui.S(v);
            Text = "Keep this setup?";
            Font = Ui.TextFont;
            BackColor = Ui.Back;
            ForeColor = Ui.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(S(320), S(124));

            info = new Label();
            info.SetBounds(S(16), S(14), S(288), S(46));
            Controls.Add(info);

            var keep = MakeButton("Keep", Ui.Green, Ui.Back);
            keep.SetBounds(S(16), S(72), S(138), S(36));
            keep.DialogResult = DialogResult.OK;
            Controls.Add(keep);

            var back = MakeButton("Go back", Ui.Panel, Ui.Text);
            back.SetBounds(S(166), S(72), S(138), S(36));
            back.DialogResult = DialogResult.Cancel;
            Controls.Add(back);

            AcceptButton = keep;
            CancelButton = back;
            UpdateText(modeText);
            timer.Interval = 1000;
            timer.Tick += delegate
            {
                secondsLeft--;
                if (secondsLeft <= 0) { timer.Stop(); DialogResult = DialogResult.Cancel; }
                else UpdateText(modeText);
            };
        }

        static Button MakeButton(string text, Color back, Color fore)
        {
            var b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = back;
            b.ForeColor = fore;
            b.FlatAppearance.BorderColor = Ui.PanelEdge;
            b.Cursor = Cursors.Hand;
            return b;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        }

        void UpdateText(string modeText)
        {
            info.Text = modeText + " is on.\nGoing back in " + secondsLeft + " seconds.";
        }

        public static bool Ask(Form owner, string modeText)
        {
            using (var d = new KeepDialog(modeText))
            {
                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                d.Location = new Point(area.Left + (area.Width - d.Width) / 2, area.Top + (area.Height - d.Height) / 2);
                d.timer.Start();
                return d.ShowDialog(owner) == DialogResult.OK;
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Native.SetProcessDPIAware();
            if (args.Length == 1 && args[0] == "--watch")
            {
                GameMode.Watch();
                return;
            }
            if (args.Length == 3 && args[0] == "--remove")
            {
                Leftovers.RunJob(args[1], args[2]);
                return;
            }
            if (args.Length == 2 && args[0] == "--list")
            {
                File.WriteAllText(args[1], Displays.Report());
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
