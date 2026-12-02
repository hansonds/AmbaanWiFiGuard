using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ambaan
{
    /// <summary>Data used per app on this PC. Listens to Windows' own network events (ETW, Microsoft-Windows-Kernel-Network):
    /// every TCP/UDP send and receive carries the process id and the size. Needs administrator rights (64-bit Windows).</summary>
    public static class AppTraffic
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint StartTrace(out ulong handle, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint ControlTrace(ulong handle, string name, IntPtr props, uint code);
        [DllImport("advapi32.dll")] static extern uint EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr param);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenTraceW", ExactSpelling = true)] static extern ulong OpenTrace(IntPtr logfile);
        [DllImport("advapi32.dll")] static extern uint ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] static extern uint CloseTrace(ulong handle);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void RecordCallback(IntPtr rec);

        const string Session = "PhoenicxAppTraffic";
        static Guid KernelNetwork = new Guid("7DD42A49-5329-4832-8DFD-43D979153A88");
        static RecordCallback callback;   // kept alive: Windows calls it from native code
        static ulong session, trace;
        static IntPtr props, logfile, namePtr;
        static Thread thread;
        static readonly object L = new object();
        static Dictionary<int, long[]> pending = new Dictionary<int, long[]>();
        public static bool Running;
        static long events;
        public static string Error = "";

        // per app: today's totals and the live rate
        static readonly Dictionary<string, Dictionary<string, double[]>> days = new Dictionary<string, Dictionary<string, double[]>>();
        public static Dictionary<string, double[]> Rate = new Dictionary<string, double[]>();   // app -> [down B/s, up B/s]
        static readonly Dictionary<int, string> names = new Dictionary<int, string>();
        static DateTime lastFlush = DateTime.Now, lastSave = DateTime.Now;
        static string File => Path.Combine(Paths.Data, "AppUsage.json");
        static bool loaded;

        const int PropsSize = 120;   // EVENT_TRACE_PROPERTIES on 64-bit

        static IntPtr NewProps()
        {
            int total = PropsSize + 1024;
            var p = Marshal.AllocHGlobal(total);
            for (int i = 0; i < total; i++) Marshal.WriteByte(p, i, 0);
            Marshal.WriteInt32(p, 0, total);            // Wnode.BufferSize
            Marshal.WriteInt32(p, 40, 1);               // Wnode.ClientContext = QPC clock
            Marshal.WriteInt32(p, 44, 0x00020000);      // Wnode.Flags = WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(p, 48, 64);              // BufferSize (KB)
            Marshal.WriteInt32(p, 64, 0x100);           // LogFileMode = real time
            Marshal.WriteInt32(p, 68, 1);               // FlushTimer (s)
            Marshal.WriteInt32(p, 116, PropsSize);      // LoggerNameOffset
            return p;
        }

        public static bool Start()
        {
            lock (L)
            {
                if (Running) return true;
                Error = "";
                if (IntPtr.Size != 8) { Error = "Needs 64-bit Windows."; return false; }
                if (!DnsGuard.IsAdmin) { Error = "Needs administrator rights."; return false; }
                Load();
                try
                {
                    props = NewProps();
                    uint rc = StartTrace(out session, Session, props);
                    if (rc == 183)   // left over from a crash: stop it and start again
                    {
                        var p2 = NewProps(); ControlTrace(0, Session, p2, 1); Marshal.FreeHGlobal(p2);
                        Marshal.FreeHGlobal(props); props = NewProps();
                        rc = StartTrace(out session, Session, props);
                    }
                    if (rc != 0) { Error = "Windows refused the network trace (code " + rc + ")."; return false; }
                    rc = EnableTraceEx2(session, ref KernelNetwork, 1, 4, 0x30, 0, 0, IntPtr.Zero);   // IPv4 + IPv6 keywords
                    if (rc != 0) { Error = "Could not enable network events (code " + rc + ")."; Stop(); return false; }

                    callback = OnEvent;
                    logfile = Marshal.AllocHGlobal(448);   // EVENT_TRACE_LOGFILEW on 64-bit
                    for (int i = 0; i < 448; i++) Marshal.WriteByte(logfile, i, 0);
                    namePtr = Marshal.StringToHGlobalUni(Session);
                    Marshal.WriteIntPtr(logfile, 8, namePtr);                                    // LoggerName
                    Marshal.WriteInt32(logfile, 28, 0x100 | 0x10000000);                         // real time + event record
                    Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(callback));   // EventRecordCallback
                    trace = OpenTrace(logfile);
                    if (trace == ulong.MaxValue) { Error = "Could not open the network trace."; Stop(); return false; }

                    thread = new Thread(() =>
                    {
                        try
                        {
                            uint prc = ProcessTrace(new[] { trace }, 1, IntPtr.Zero, IntPtr.Zero);
                            Log.Write("per-app data stopped: ProcessTrace returned " + prc + " after " + events + " events");
                            if (prc != 0) Error = "Windows stopped the network trace (code " + prc + ").";
                        }
                        catch (Exception ex) { Log.Error("app traffic", ex); }
                        Running = false;
                    }) { IsBackground = true, Name = "app-traffic" };
                    thread.Start();
                    Running = true;
                    Log.Write("per-app data started");
                    return true;
                }
                catch (Exception ex) { Error = ex.Message; Log.Error("app traffic start", ex); return false; }
            }
        }

        public static void Stop()
        {
            lock (L)
            {
                try
                {
                    if (session != 0 && props != IntPtr.Zero) ControlTrace(session, Session, props, 1);
                    if (trace != 0 && trace != ulong.MaxValue) CloseTrace(trace);
                }
                catch { }
                session = 0; trace = 0; Running = false;
                Save();
            }
        }

        // Kernel-Network event ids: TCP send/recv v4 10/11, v6 26/27; UDP send/recv v4 42/43, v6 58/59. Payload starts: PID, size.
        static void OnEvent(IntPtr rec)
        {
            try
            {
                events++;
                int id = (ushort)Marshal.ReadInt16(rec, 40);
                bool recv;
                if (id == 11 || id == 27 || id == 43 || id == 59) recv = true;
                else if (id == 10 || id == 26 || id == 42 || id == 58) recv = false;
                else return;
                int len = (ushort)Marshal.ReadInt16(rec, 86);
                if (len < 8) return;
                IntPtr data = Marshal.ReadIntPtr(rec, 96);
                int pid = Marshal.ReadInt32(data, 0);
                int size = Marshal.ReadInt32(data, 4);
                if (size <= 0) return;
                lock (pending)
                {
                    long[] v;
                    if (!pending.TryGetValue(pid, out v)) { v = new long[2]; pending[pid] = v; }
                    v[recv ? 0 : 1] += size;
                }
            }
            catch { }
        }

        static string NameOf(int pid)
        {
            string n;
            if (names.TryGetValue(pid, out n)) return n;
            if (pid == 0 || pid == 4) n = "Windows (system)";
            else
            {
                try
                {
                    using (var p = Process.GetProcessById(pid))
                    {
                        n = p.ProcessName;
                        try { var d = p.MainModule?.FileVersionInfo?.FileDescription; if (!string.IsNullOrWhiteSpace(d)) n = d.Trim(); } catch { }
                    }
                }
                catch { n = "Closed app (" + pid + ")"; }
                if (n.Equals("svchost", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Host Process for Windows Services")) n = "Windows services";
            }
            if (names.Count > 2000) names.Clear();
            names[pid] = n;
            return n;
        }

        /// <summary>Called every few seconds on the UI thread: turns process ids into app names and adds to today's totals.</summary>
        public static void Flush()
        {
            Dictionary<int, long[]> batch;
            lock (pending) { batch = pending; pending = new Dictionary<int, long[]>(); }
            double sec = Math.Max(0.5, (DateTime.Now - lastFlush).TotalSeconds); lastFlush = DateTime.Now;
            var rate = new Dictionary<string, double[]>();
            var today = Day(DateTime.Today);
            foreach (var kv in batch)
            {
                string n = NameOf(kv.Key);
                double[] t;
                if (!today.TryGetValue(n, out t)) { t = new double[2]; today[n] = t; }
                t[0] += kv.Value[0]; t[1] += kv.Value[1];
                double[] r;
                if (!rate.TryGetValue(n, out r)) { r = new double[2]; rate[n] = r; }
                r[0] += kv.Value[0] / sec; r[1] += kv.Value[1] / sec;
            }
            Rate = rate;
            if ((DateTime.Now - lastSave).TotalMinutes >= 2) Save();
        }

        static Dictionary<string, double[]> Day(DateTime d)
        {
            string k = d.ToString("yyyy-MM-dd");
            Dictionary<string, double[]> m;
            if (!days.TryGetValue(k, out m)) { m = new Dictionary<string, double[]>(); days[k] = m; }
            return m;
        }

        /// <summary>Totals per app over the last N days (1 = today).</summary>
        public static List<KeyValuePair<string, double[]>> Totals(int lastDays)
        {
            if (!loaded) Load();
            var sum = new Dictionary<string, double[]>();
            for (int i = 0; i < lastDays; i++)
            {
                Dictionary<string, double[]> m;
                if (!days.TryGetValue(DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd"), out m)) continue;
                foreach (var kv in m)
                {
                    double[] t;
                    if (!sum.TryGetValue(kv.Key, out t)) { t = new double[2]; sum[kv.Key] = t; }
                    t[0] += kv.Value[0]; t[1] += kv.Value[1];
                }
            }
            return sum.OrderByDescending(x => x.Value[0] + x.Value[1]).ToList();
        }

        static void Load()
        {
            if (loaded) return;
            loaded = true;
            foreach (var kv in Json.LoadObject(File))
            {
                var m = kv.Value as Dictionary<string, object>;
                if (m == null) continue;
                var day = new Dictionary<string, double[]>();
                foreach (var a in m) { var v = Json.Nums(a.Value); if (v != null && v.Length == 2) day[a.Key] = v; }
                days[kv.Key] = day;
            }
        }

        public static void Save()
        {
            try
            {
                if (!loaded) return;
                lastSave = DateTime.Now;
                var cut = DateTime.Today.AddDays(-35).ToString("yyyy-MM-dd");
                foreach (var k in days.Keys.Where(k => string.CompareOrdinal(k, cut) < 0).ToList()) days.Remove(k);
                Json.Save(File, days.ToDictionary(d => d.Key, d => (object)d.Value.ToDictionary(a => a.Key, a => (object)new object[] { Math.Round(a.Value[0]), Math.Round(a.Value[1]) })));
            }
            catch (Exception ex) { Log.Error("app usage save", ex); }
        }
    }
}
