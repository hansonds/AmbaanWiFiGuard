using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace Ambaan
{
    /// <summary>Public IP (as the internet sees you), from Cloudflare's trace page.</summary>
    public static class PublicIp
    {
        static string File => Path.Combine(Paths.Data, "PublicIp.csv");

        public static Dictionary<string, string> Trace()
        {
            var d = new Dictionary<string, string>();
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("https://1.1.1.1/cdn-cgi/trace");
                req.Timeout = 8000; req.ReadWriteTimeout = 8000; req.UserAgent = "PhoenicxWiFiGuard/" + Paths.Version;
                using (var resp = req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream()))
                    foreach (var line in r.ReadToEnd().Split('\n'))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) d[line.Substring(0, i)] = line.Substring(i + 1).Trim();
                    }
            }
            catch { }
            return d;
        }

        public static void Record(string ip, string loc)
        {
            Csv.Append(File, new[] { "Timestamp", "IP", "Location" }, DateTime.Now.ToString("s"), ip, loc);
        }

        public static List<Dictionary<string, string>> History(int n = 20)
        {
            var r = Csv.Read(File, n); r.Reverse(); return r;
        }
    }

    public class Spot
    {
        public string Name;
        public DateTime When;
        public double Signal, Rssi;
        public int? RouterMs;
        public double? Mbps;
        public string Band = "", Ssid = "";
        public int Channel;
    }

    /// <summary>Wi-Fi heat check: signal measured spot by spot (room by room).</summary>
    public static class HeatCheck
    {
        static string File => Path.Combine(Paths.Data, "WifiSpots.json");

        public static List<Spot> Load()
        {
            var list = new List<Spot>();
            foreach (var kv in Json.LoadObject(File))
            {
                var m = kv.Value as Dictionary<string, object>;
                if (m == null) continue;
                try
                {
                    var s = new Spot
                    {
                        Name = kv.Key, Signal = Json.Num(m, "Signal", 0), Rssi = Json.Num(m, "Rssi", 0),
                        Band = Json.Str(m, "Band", ""), Ssid = Json.Str(m, "Ssid", ""), Channel = (int)Json.Num(m, "Channel", 0),
                        When = DateTime.Parse(Json.Str(m, "When", DateTime.Now.ToString("s")), CultureInfo.InvariantCulture)
                    };
                    double r = Json.Num(m, "RouterMs", -1); if (r >= 0) s.RouterMs = (int)r;
                    double v = Json.Num(m, "Mbps", -1); if (v >= 0) s.Mbps = v;
                    list.Add(s);
                }
                catch { }
            }
            return list.OrderByDescending(s => s.Signal).ToList();
        }

        public static void Save(List<Spot> spots)
        {
            Json.Save(File, spots.ToDictionary(s => s.Name, s => (object)new Dictionary<string, object>
            {
                ["Signal"] = Math.Round(s.Signal), ["Rssi"] = Math.Round(s.Rssi), ["Band"] = s.Band, ["Ssid"] = s.Ssid, ["Channel"] = s.Channel,
                ["When"] = s.When.ToString("s"), ["RouterMs"] = s.RouterMs ?? -1, ["Mbps"] = s.Mbps ?? -1
            }));
        }

        public static string Verdict(double signal) { return signal >= 75 ? "Great" : signal >= 55 ? "Good" : signal >= 40 ? "Fair" : "Weak"; }
        public static string Color(double signal) { return signal >= 75 ? "#5FD39A" : signal >= 55 ? "#4CC2FF" : signal >= 40 ? "#F5C26B" : "#FF7B7B"; }
    }

    /// <summary>Alert characters: Ambaan and Dhamu are built in; others live in the data folder's "characters" folder.</summary>
    public static class Characters
    {
        public static string Dir => Path.Combine(Paths.Root, "characters");
        public static readonly string[] Clips = { "new-device", "slow-wifi", "fast-wifi", "rejoin" };

        public static List<string> All()
        {
            var r = new List<string> { "Ambaan", "Dhamu" };
            try
            {
                if (Directory.Exists(Dir))
                    foreach (var d in Directory.GetDirectories(Dir).OrderBy(x => x))
                    {
                        string n = Path.GetFileName(d);
                        if (System.IO.File.Exists(Path.Combine(d, "character.gif")) && !r.Contains(n)) r.Add(n);
                    }
            }
            catch { }
            return r;
        }

        public static bool BuiltIn(string name) { return name == "Ambaan" || name == "Dhamu"; }

        /// <summary>File for a custom character, or null.</summary>
        public static string Find(string character, string file)
        {
            var f = Path.Combine(Dir, character, file);
            return System.IO.File.Exists(f) ? f : null;
        }

        static string Safe(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name.Trim();
        }

        /// <summary>Make a character from your files. sounds: clip name -> file (mp3/wav/m4a), any may be missing.</summary>
        public static string Add(string name, string gif, Dictionary<string, string> sounds)
        {
            name = Safe(name);
            if (name == "" || BuiltIn(name)) throw new ArgumentException("Pick another name.");
            string d = Path.Combine(Dir, name);
            Directory.CreateDirectory(d);
            System.IO.File.Copy(gif, Path.Combine(d, "character.gif"), true);
            foreach (var kv in sounds)
            {
                if (string.IsNullOrEmpty(kv.Value) || !System.IO.File.Exists(kv.Value)) continue;
                foreach (var old in Directory.GetFiles(d, kv.Key + ".*")) if (!old.EndsWith(".gif")) System.IO.File.Delete(old);
                string ext = Path.GetExtension(kv.Value).ToLowerInvariant();
                string dest = Path.Combine(d, kv.Key + ext);
                System.IO.File.Copy(kv.Value, dest, true);
                if (ext == ".wav") { var env = WavEnvelope(dest); if (env != null) Json.Save(Path.ChangeExtension(dest, ".env.json"), env.Select(x => (object)x).ToArray()); }
            }
            return name;
        }

        public static void Remove(string name)
        {
            if (BuiltIn(name)) return;
            try { Directory.Delete(Path.Combine(Dir, Safe(name)), true); } catch (Exception ex) { Log.Error("remove character", ex); }
        }

        /// <summary>Loudness every 40 ms for 16-bit PCM WAV files, so the mouth moves with the words (mp3 uses a gentle wobble instead).</summary>
        public static double[] WavEnvelope(string path)
        {
            try
            {
                var b = System.IO.File.ReadAllBytes(path);
                if (b.Length < 44 || Encoding.ASCII.GetString(b, 0, 4) != "RIFF" || Encoding.ASCII.GetString(b, 8, 4) != "WAVE") return null;
                int pos = 12, channels = 1, rate = 8000, bits = 16, dataStart = -1, dataLen = 0;
                while (pos + 8 <= b.Length)
                {
                    string id = Encoding.ASCII.GetString(b, pos, 4); int len = BitConverter.ToInt32(b, pos + 4);
                    if (id == "fmt ") { channels = BitConverter.ToInt16(b, pos + 10); rate = BitConverter.ToInt32(b, pos + 12); bits = BitConverter.ToInt16(b, pos + 22); }
                    else if (id == "data") { dataStart = pos + 8; dataLen = Math.Min(len, b.Length - dataStart); break; }
                    pos += 8 + len + (len & 1);
                }
                if (dataStart < 0 || bits != 16 || channels < 1) return null;
                int frame = channels * 2, win = Math.Max(1, rate * 40 / 1000);
                int frames = dataLen / frame;
                var env = new List<double>();
                for (int i = 0; i < frames; i += win)
                {
                    double sum = 0; int c = 0;
                    for (int j = i; j < Math.Min(frames, i + win); j++) { double v = BitConverter.ToInt16(b, dataStart + j * frame); sum += v * v; c++; }
                    env.Add(Math.Sqrt(sum / Math.Max(1, c)));
                }
                double max = Math.Max(1, env.DefaultIfEmpty(1).Max());
                var outp = new double[env.Count]; double prev = 0;
                for (int i = 0; i < env.Count; i++) { double x = Math.Min(1, env[i] / (max * 0.8)); prev = Math.Max(x, prev * 0.6); outp[i] = Math.Round(prev, 3); }
                return outp;
            }
            catch { return null; }
        }
    }

    /// <summary>One-page weekly report: speed by hour of day (shows the slow hours of your provider), uptime, outages, data, devices.</summary>
    public static class WeeklyReport
    {
        static string H(object x) { return WebUtility.HtmlEncode(Convert.ToString(x, CultureInfo.InvariantCulture) ?? ""); }

        public static string Build(Engine e)
        {
            var now = DateTime.Now; var from = now.AddDays(-7);
            var pts = SpeedHistory.Load(7);
            var good = pts.Where(p => p.Down != null).ToList();
            double slow = e.Cfg.SlowMbps;
            var byHour = Enumerable.Range(0, 24).Select(h =>
            {
                var hp = good.Where(p => p.Time.Hour == h).ToList();
                return new { Hour = h, Count = hp.Count, Avg = hp.Count > 0 ? hp.Average(p => p.Down.Value) : (double?)null };
            }).ToList();
            double maxAvg = Math.Max(1, byHour.Where(x => x.Avg != null).Select(x => x.Avg.Value).DefaultIfEmpty(1).Max());
            var worst = byHour.Where(x => x.Avg != null && x.Count >= 1).OrderBy(x => x.Avg).Take(3).ToList();
            var best = byHour.Where(x => x.Avg != null && x.Count >= 1).OrderByDescending(x => x.Avg).Take(3).ToList();
            var outages = e.Outages.Recent(500).Where(o => o.Start >= from).ToList();
            var alerts = Csv.Read(Path.Combine(Paths.Data, "Alerts.csv"), 3000).Where(r =>
            {
                DateTime t; return r.ContainsKey("Timestamp") && DateTime.TryParse(r["Timestamp"], CultureInfo.InvariantCulture, DateTimeStyles.None, out t) && t >= from;
            }).ToList();
            int newDevices = alerts.Count(a => a["Event"] == "New device detected");
            double data = 0; for (int i = 0; i < 7; i++) { var d = e.Usage.Day(DateTime.Today.AddDays(-i)); data += d[0] + d[1]; }
            var apps = AppTraffic.Totals(7).Take(8).ToList();

            var sb = new StringBuilder();
            sb.Append("<!doctype html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>Phoenicx weekly Wi-Fi report</title><style>");
            sb.Append("body{margin:0;background:#0f141c;color:#eef2f7;font:14px/1.5 'Segoe UI',Arial,sans-serif}main{max-width:980px;margin:auto;padding:28px}");
            sb.Append("h1{font-size:22px;margin:0}h2{font-size:15px;margin:0 0 12px}.sub{color:#9aa6b6;font-size:12px}.grid{display:grid;grid-template-columns:repeat(4,1fr);gap:12px;margin:18px 0}");
            sb.Append(".card{background:rgba(255,255,255,.05);border:1px solid rgba(255,255,255,.09);border-radius:14px;padding:16px;margin-bottom:14px}.k{color:#9aa6b6;font-size:11px;text-transform:uppercase;letter-spacing:.6px}.v{font-size:24px;font-weight:600}");
            sb.Append(".bars{display:flex;align-items:flex-end;gap:4px;height:170px;padding-top:10px}.bar{flex:1;background:#4cc2ff;border-radius:4px 4px 0 0;min-height:2px;position:relative}.bar.slow{background:#ff7b7b}.bar.none{background:rgba(255,255,255,.08)}");
            sb.Append(".hours{display:flex;gap:4px;font-size:10px;color:#9aa6b6}.hours span{flex:1;text-align:center}table{width:100%;border-collapse:collapse;font-size:13px}td,th{padding:7px 8px;border-bottom:1px solid rgba(255,255,255,.07);text-align:left}th{color:#9aa6b6;font-weight:600;font-size:11px;text-transform:uppercase}");
            sb.Append("@media(max-width:700px){.grid{grid-template-columns:1fr 1fr}}</style></head><body><main>");
            sb.Append("<h1>Weekly Wi-Fi report</h1><div class='sub'>" + H(from.ToString("dd MMM yyyy")) + " to " + H(now.ToString("dd MMM yyyy HH:mm")) + " · Phoenicx WiFi Guard · phoenicx.org</div>");
            Func<double?, string> pct = v => v != null ? v.Value.ToString("0.0") + "%" : "-";
            sb.Append("<div class='grid'>");
            sb.Append("<div class='card'><div class='k'>Average speed</div><div class='v'>" + (good.Count > 0 ? good.Average(p => p.Down.Value).ToString("0.0") + " Mbps" : "-") + "</div><div class='sub'>" + pts.Count + " tests</div></div>");
            sb.Append("<div class='card'><div class='k'>Tests below " + slow.ToString("0") + " Mbps</div><div class='v'>" + (pts.Count > 0 ? (100.0 * pts.Count(p => p.Down == null || p.Down < slow) / pts.Count).ToString("0") + "%" : "-") + "</div><div class='sub'>including no-internet tests</div></div>");
            sb.Append("<div class='card'><div class='k'>Uptime (7 days)</div><div class='v'>" + pct(e.Outages.Uptime(7)) + "</div><div class='sub'>" + outages.Count + " outages · " + NetUtil.Minutes(outages.Sum(o => o.Minutes)) + " down</div></div>");
            sb.Append("<div class='card'><div class='k'>Data used (this PC)</div><div class='v'>" + NetUtil.Size(data) + "</div><div class='sub'>" + newDevices + " new devices seen</div></div>");
            sb.Append("</div>");

            sb.Append("<div class='card'><h2>Download speed by hour of day</h2><div class='bars'>");
            foreach (var x in byHour)
            {
                string cls = x.Avg == null ? "bar none" : x.Avg < slow ? "bar slow" : "bar";
                double hgt = x.Avg != null ? Math.Max(2, 160 * x.Avg.Value / maxAvg) : 2;
                sb.Append("<div class='" + cls + "' style='height:" + hgt.ToString("0", CultureInfo.InvariantCulture) + "px' title='" + x.Hour.ToString("00") + ":00 - " + (x.Avg != null ? x.Avg.Value.ToString("0.0") + " Mbps, " + x.Count + " tests" : "no tests") + "'></div>");
            }
            sb.Append("</div><div class='hours'>");
            for (int h = 0; h < 24; h++) sb.Append("<span>" + (h % 3 == 0 ? h.ToString("00") : "") + "</span>");
            sb.Append("</div><p class='sub'>Red = average below your slow limit. Hover a bar for details. Turn on night tests (Settings) to fill the empty hours.</p>");
            if (worst.Count > 0) sb.Append("<p><b>Slowest hours:</b> " + string.Join(", ", worst.Select(w => w.Hour.ToString("00") + ":00 (" + w.Avg.Value.ToString("0.0") + " Mbps)")) + "<br><b>Fastest hours:</b> " + string.Join(", ", best.Select(w => w.Hour.ToString("00") + ":00 (" + w.Avg.Value.ToString("0.0") + " Mbps)")) + "</p>");
            sb.Append("</div>");

            sb.Append("<div class='card'><h2>Internet outages</h2>");
            if (outages.Count == 0) sb.Append("<p class='sub'>None this week.</p>");
            else
            {
                sb.Append("<table><tr><th>Started</th><th>Lasted</th><th>Cause</th></tr>");
                foreach (var o in outages.Take(40)) sb.Append("<tr><td>" + H(o.Start.ToString("ddd dd MMM HH:mm")) + "</td><td>" + H(NetUtil.Minutes(o.Minutes)) + "</td><td>" + H(o.Cause) + "</td></tr>");
                sb.Append("</table>");
            }
            sb.Append("</div>");

            if (apps.Count > 0)
            {
                sb.Append("<div class='card'><h2>Apps that used the most data (this PC)</h2><table><tr><th>App</th><th>Downloaded</th><th>Uploaded</th></tr>");
                foreach (var a in apps) sb.Append("<tr><td>" + H(a.Key) + "</td><td>" + H(NetUtil.Size(a.Value[0])) + "</td><td>" + H(NetUtil.Size(a.Value[1])) + "</td></tr>");
                sb.Append("</table></div>");
            }

            var events = alerts.Where(a => a["Event"] != "Speed test").Reverse<Dictionary<string, string>>().Take(40).ToList();
            sb.Append("<div class='card'><h2>Events</h2>");
            if (events.Count == 0) sb.Append("<p class='sub'>Nothing to report.</p>");
            else
            {
                sb.Append("<table><tr><th>When</th><th>Event</th><th>Detail</th></tr>");
                foreach (var a in events) sb.Append("<tr><td>" + H(a["Timestamp"].Replace("T", " ")) + "</td><td>" + H(a["Event"]) + "</td><td>" + H(a.ContainsKey("Detail") ? a["Detail"] : "") + "</td></tr>");
                sb.Append("</table>");
            }
            sb.Append("</div><p class='sub'>Show this page to your internet provider when you complain about slow hours: it lists real measurements with times.</p></main></body></html>");

            string path = Path.Combine(Paths.Reports, "WeeklyReport-" + now.ToString("yyyy-MM-dd") + ".html");
            System.IO.File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            return path;
        }
    }
}
