using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ambaan
{
    /// <summary>Wi-Fi heat check: walk around, measure each room, see the best and worst spots.</summary>
    public static class HeatCheckWindow
    {
        static Window open;
        static Engine E => Engine.I;

        public static void Open()
        {
            if (open != null) { open.Activate(); return; }
            StackPanel body;
            var w = Ui.Dialog("Wi-Fi heat check", 560, out body);
            open = w;
            var spots = HeatCheck.Load();

            var live = Ui.Text("", 22, null, true);
            var liveSub = Ui.Text("", 12, "#A3ADBD");
            var liveBox = new StackPanel(); liveBox.Children.Add(Ui.Label("Signal here, live")); liveBox.Children.Add(live); liveBox.Children.Add(liveSub);
            body.Children.Add(Ui.Card(liveBox));
            var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            bool busyLive = false;
            tick.Tick += async (s, e) =>
            {
                if (busyLive) return; busyLive = true;
                try
                {
                    var c = await Task.Run(() => WlanApi.Current());
                    if (!c.Connected) { live.Text = "Not on Wi-Fi"; live.Foreground = Ui.B("#FF7B7B"); liveSub.Text = "Connect to your Wi-Fi to measure."; }
                    else
                    {
                        double sg = c.Signal ?? 0;
                        live.Text = sg + "%  ·  " + HeatCheck.Verdict(sg); live.Foreground = Ui.B(HeatCheck.Color(sg));
                        liveSub.Text = (c.Rssi != null ? c.Rssi + " dBm  ·  " : "") + c.Band + " ch " + c.Channel + (c.Rx > 0 ? "  ·  link " + c.Rx.ToString("0") + " Mbps" : "");
                    }
                }
                catch { }
                busyLive = false;
            };
            tick.Start();
            w.Closed += (s, e) => { tick.Stop(); open = null; };

            var steps = Ui.Text("Take this laptop to a room, type its name, press Measure (about 10 seconds). Repeat in every room you use.", 12, "#A3ADBD", false, true);
            steps.Margin = new Thickness(0, 10, 0, 6); body.Children.Add(steps);
            var name = Ui.Input("");
            var withSpeed = Ui.Check("Include a speed test (5 MB, adds ~5 s)", false);
            var status = Ui.Text("", 12, "#F5C26B", false, true);
            var list = new StackPanel();
            var summary = Ui.Text("", 12.5, null, false, true);

            Action draw = null;
            draw = () =>
            {
                list.Children.Clear();
                spots = spots.OrderByDescending(x => x.Signal).ToList();
                if (spots.Count == 0) list.Children.Add(Ui.Text("No rooms measured yet.", 12, "#A3ADBD"));
                foreach (var sp in spots)
                {
                    var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.Children.Add(Ui.Text(sp.Name, 12.5, null, true));
                    var bar = new Border { Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Width = Math.Max(4, 1.6 * sp.Signal), Background = Ui.B(HeatCheck.Color(sp.Signal)) };
                    Grid.SetColumn(bar, 1); g.Children.Add(bar);
                    var info = Ui.Text(sp.Signal.ToString("0") + "% " + HeatCheck.Verdict(sp.Signal) + (sp.RouterMs != null ? " · " + sp.RouterMs + " ms" : "") + (sp.Mbps != null ? " · " + sp.Mbps.Value.ToString("0.#") + " Mbps" : ""), 11.5, "#A3ADBD");
                    info.ToolTip = sp.Band + " ch " + sp.Channel + " · " + sp.Rssi.ToString("0") + " dBm · " + sp.When.ToString("dd MMM HH:mm");
                    Grid.SetColumn(info, 2); g.Children.Add(info);
                    var del = new Button { Content = "", Style = Ui.Res<Style>("IconBtn"), ToolTip = "Remove" };
                    var me = sp; del.Click += (s, e) => { spots.Remove(me); HeatCheck.Save(spots); draw(); };
                    Grid.SetColumn(del, 3); g.Children.Add(del);
                    list.Children.Add(g);
                }
                if (spots.Count >= 2)
                {
                    var best = spots.First(); var worst = spots.Last();
                    string tip = worst.Signal < 40
                        ? "Weak spot: " + worst.Name + ". Move the router towards the middle of the house, raise it off the floor, keep it away from metal and the fridge, or add a mesh point / extender halfway between " + best.Name + " and " + worst.Name + "."
                        : worst.Signal < 55 ? "Everything works, but " + worst.Name + " is only fair. Pointing the router's antennas up and moving it a little closer can help."
                        : "Good coverage everywhere you measured.";
                    if (spots.Any(x => x.Band == "2.4 GHz") && spots.Any(x => x.Band == "5 GHz")) tip += " Note: some rooms used 2.4 GHz (longer reach, slower) and some 5 GHz (faster, shorter reach).";
                    summary.Text = "Best: " + best.Name + " (" + best.Signal.ToString("0") + "%).  Weakest: " + worst.Name + " (" + worst.Signal.ToString("0") + "%).\n" + tip;
                }
                else summary.Text = "";
            };

            Button measure = null;
            measure = Ui.Btn("Measure here", "#D01A73B8", async () =>
            {
                string room = name.Text.Trim();
                if (room == "") { status.Text = "Type the room name first (for example Bedroom)."; return; }
                measure.IsEnabled = false;
                try
                {
                    var samples = new List<WifiState>();
                    for (int i = 0; i < 12; i++)
                    {
                        status.Text = "Measuring signal in " + room + "... " + (12 - i);
                        var c = await Task.Run(() => WlanApi.Current());
                        if (c.Connected && c.Signal != null) samples.Add(c);
                        await Task.Delay(500);
                    }
                    if (samples.Count == 0) { status.Text = "Not connected to Wi-Fi here."; return; }
                    status.Text = "Checking the router...";
                    var pings = new List<int>();
                    string gw = E.Primary?.Gateway?.ToString();
                    for (int i = 0; i < 5; i++) { var p = await NetUtil.PingMs(gw, 800) ?? await NetUtil.TcpMs(gw, 80, 800); if (p != null) pings.Add(p.Value); }
                    double? mbps = null;
                    if (withSpeed.IsChecked == true)
                    {
                        status.Text = "Speed test...";
                        var bind = E.Primary != null && E.Primary.IsWifi ? E.Primary.Local : null;
                        var r = await Task.Run(() => SpeedTest.Download(bind, 5_000_000, 15));
                        if (r.Ok) mbps = r.Mbps;
                    }
                    var last = samples.Last();
                    var spot = new Spot
                    {
                        Name = room, When = DateTime.Now, Signal = samples.Average(x => x.Signal.Value), Rssi = samples.Where(x => x.Rssi != null).Select(x => (double)x.Rssi.Value).DefaultIfEmpty(0).Average(),
                        RouterMs = pings.Count > 0 ? (int)pings.Average() : (int?)null, Mbps = mbps, Band = last.Band, Channel = last.Channel, Ssid = last.Ssid
                    };
                    spots.RemoveAll(x => x.Name.Equals(room, StringComparison.OrdinalIgnoreCase));
                    spots.Add(spot);
                    HeatCheck.Save(spots);
                    status.Text = room + ": " + spot.Signal.ToString("0") + "% (" + HeatCheck.Verdict(spot.Signal) + "). Now go to the next room.";
                    name.Text = "";
                    draw();
                }
                catch (Exception ex) { Log.Error("heat check", ex); status.Text = "Measuring failed: " + ex.Message; }
                finally { measure.IsEnabled = true; }
            });
            var row = Ui.Row(name, measure, 0); measure.Margin = new Thickness(8, 0, 0, 0); measure.Width = 140;
            body.Children.Add(row);
            body.Children.Add(withSpeed);
            body.Children.Add(status);
            var results = new StackPanel(); results.Children.Add(Ui.Label("Rooms")); results.Children.Add(list);
            body.Children.Add(Ui.Card(results, 10));
            summary.Margin = new Thickness(2, 8, 0, 0); body.Children.Add(summary);
            body.Children.Add(Ui.Buttons(Ui.Btn("Clear all", "#1FFFFFFF", () => { if (Ui.Confirm("Clear all", "Remove every measured room?", "Clear")) { spots.Clear(); HeatCheck.Save(spots); draw(); } }),
                                         Ui.Btn("Close", "#1FFFFFFF", () => w.Close())));
            name.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) measure.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); };
            draw();
            Ui.Scrollable(body);
            w.Show();
        }
    }

    public static partial class HistoryWindow
    {
        /// <summary>Data per app (needs admin: Windows network events).</summary>
        static UIElement AppsTab()
        {
            var sp = new StackPanel();
            var c = E.Cfg;
            if (!AppTraffic.Running)
            {
                var card = new StackPanel();
                card.Children.Add(Ui.Text("See which apps use your data", 15, null, true));
                card.Children.Add(Ui.Text("Phoenicx WiFi Guard reads Windows' own network events to count every app's download and upload, live and per day. " +
                    "Windows only allows this with administrator rights, so turning it on asks for permission once. From then on it starts with admin rights at sign-in (no prompts), like DNS Guard.", 12.5, "#A3ADBD", false, true));
                if (AppTraffic.Error != "") card.Children.Add(Ui.Text(AppTraffic.Error, 12, "#FF7B7B", false, true));
                var msg = Ui.Text("", 12, "#F5C26B", false, true);
                card.Children.Add(msg);
                card.Children.Add(Ui.Buttons(Ui.Btn(c.AppTraffic ? "Start it now" : "Turn on", "#D01A73B8", () =>
                {
                    c.AppTraffic = true; c.Save();
                    if (DnsGuard.IsAdmin)
                    {
                        Task.Run(() => AutoStart.Sync(c));
                        if (AppTraffic.Start()) { msg.Text = "Counting started. Data appears here within a few seconds."; }
                        else msg.Text = AppTraffic.Error;
                    }
                    else if (DnsGuard.RunElevated("--elevated-start", false)) App.Quit();
                    else { c.AppTraffic = false; c.Save(); msg.Text = "Administrator permission was not given, so it stays off."; }
                })));
                sp.Children.Add(Ui.Card(card));
                if (AppTraffic.Totals(30).Count == 0) return sp;
            }

            int days = 1;
            var list = new StackPanel();
            var head = Ui.Text("", 12, "#A3ADBD");
            Action draw = () =>
            {
                list.Children.Clear();
                var totals = AppTraffic.Totals(days);
                var rate = AppTraffic.Rate;
                double max = Math.Max(1, totals.Select(t => t.Value[0] + t.Value[1]).DefaultIfEmpty(1).Max());
                double all = totals.Sum(t => t.Value[0] + t.Value[1]);
                head.Text = (days == 1 ? "Today" : "Last " + days + " days") + ": " + NetUtil.Size(all) + " by " + totals.Count + " apps" + (AppTraffic.Running ? "  ·  live" : "  ·  paused");
                if (totals.Count == 0) list.Children.Add(Ui.Text("Nothing counted yet.", 12, "#A3ADBD"));
                foreach (var t in totals.Take(25))
                {
                    var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                    g.Children.Add(Ui.Text(t.Key, 12.5, null, true));
                    double tot = t.Value[0] + t.Value[1];
                    var barBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    barBox.Children.Add(new Border { Height = 7, CornerRadius = new CornerRadius(3, 0, 0, 3), Width = Math.Max(2, 150 * t.Value[0] / max), Background = Ui.B("#4CC2FF") });
                    barBox.Children.Add(new Border { Height = 7, CornerRadius = new CornerRadius(0, 3, 3, 0), Width = Math.Max(0, 150 * t.Value[1] / max), Background = Ui.B("#A5B4FC") });
                    Grid.SetColumn(barBox, 1); g.Children.Add(barBox);
                    double[] r;
                    double bps = rate.TryGetValue(t.Key, out r) ? r[0] + r[1] : 0;
                    string now = bps > 500 ? "  ·  " + (bps >= 125000 ? (bps * 8 / 1e6).ToString("0.0") + " Mbps now" : (bps / 1000).ToString("0") + " KB/s now") : "";
                    var v = Ui.Text(NetUtil.Size(tot) + now, 11.5, now != "" ? "#5FD39A" : "#A3ADBD");
                    v.ToolTip = "Downloaded " + NetUtil.Size(t.Value[0]) + " · uploaded " + NetUtil.Size(t.Value[1]);
                    Grid.SetColumn(v, 2); g.Children.Add(v);
                    list.Children.Add(g);
                }
            };
            var range = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4) };
            foreach (var x in new[] { Tuple.Create("Today", 1), Tuple.Create("7 days", 7), Tuple.Create("30 days", 30) })
            {
                var b = new Button { Content = x.Item1, Style = Ui.Res<Style>("LinkBtn"), Margin = new Thickness(0, 0, 6, 0) };
                int d = x.Item2; b.Click += (s, e) => { days = d; draw(); };
                range.Children.Add(b);
            }
            sp.Children.Add(range);
            sp.Children.Add(head);
            sp.Children.Add(Ui.Card(new ScrollViewer { Content = list, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 6));
            var note = Ui.Text("Blue: downloaded · Purple: uploaded. Counts this PC only, while the app runs. \"Windows services\" covers updates, Store and sync.", 11, "#A3ADBD", false, true);
            note.Margin = new Thickness(2, 6, 0, 0); sp.Children.Add(note);
            var t2 = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            t2.Tick += (s, e) => { if (!sp.IsVisible) { if (PresentationSource.FromVisual(sp) == null) t2.Stop(); return; } draw(); };
            t2.Start();
            draw();
            return sp;
        }
    }

    public static partial class Dialogs
    {
        /// <summary>Make your own alert character from a GIF and voice clips.</summary>
        public static void AddCharacter(Action changed = null)
        {
            StackPanel body;
            var w = Ui.Dialog("Your own character", 520, out body);
            body.Children.Add(Ui.Text("Pick an animated GIF (transparent background looks best) and up to four voice clips. MP3, WAV or M4A. With WAV files the mouth moves exactly with the words.", 12, "#A3ADBD", false, true));
            var name = Ui.Input("");
            body.Children.Add(Ui.Label("Name")); ((TextBlock)body.Children[body.Children.Count - 1]).Margin = new Thickness(0, 12, 0, 4);
            body.Children.Add(name);
            var files = new Dictionary<string, string>();
            string gif = null;
            Action<string, string, string, Action<string>> picker = (label, filter, key, set) =>
            {
                var t = Ui.Text("not chosen", 11.5, "#A3ADBD");
                var b = Ui.Btn("Choose...", "#1FFFFFFF", () =>
                {
                    var dlg = new Microsoft.Win32.OpenFileDialog { Filter = filter };
                    if (dlg.ShowDialog(w) == true) { set(dlg.FileName); t.Text = System.IO.Path.GetFileName(dlg.FileName); t.Foreground = Ui.B("#5FD39A"); }
                }, 100);
                b.Height = 28;
                var left = new StackPanel(); left.Children.Add(Ui.Text(label, 12.5, null, true)); left.Children.Add(t);
                body.Children.Add(Ui.Row(left, b, 8));
            };
            picker("Picture (GIF)", "GIF images|*.gif", "gif", f => gif = f);
            string sounds = "Sounds|*.mp3;*.wav;*.m4a";
            picker("New device voice", sounds, "new-device", f => files["new-device"] = f);
            picker("Slow Wi-Fi voice", sounds, "slow-wifi", f => files["slow-wifi"] = f);
            picker("Good speed voice", sounds, "fast-wifi", f => files["fast-wifi"] = f);
            picker("Unknown device is back (optional)", sounds, "rejoin", f => files["rejoin"] = f);
            var msg = Ui.Text("", 12, "#FF7B7B", false, true); msg.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(msg);
            body.Children.Add(Ui.Buttons(
                Ui.Btn("Save and use it", "#D01A73B8", () =>
                {
                    if (name.Text.Trim() == "") { msg.Text = "Give your character a name."; return; }
                    if (gif == null) { msg.Text = "Choose a GIF picture."; return; }
                    try
                    {
                        string n = Characters.Add(name.Text, gif, files);
                        E.Cfg.Character = n; E.Cfg.Save();
                        changed?.Invoke();
                        w.Close();
                        AlertWindow.Pop("New", E.Book.Devices.Select(d => d.Mac).FirstOrDefault() ?? "AA-BB-CC-DD-EE-FF", true, n);
                    }
                    catch (Exception ex) { msg.Text = ex.Message; }
                }),
                Ui.Btn("Cancel", "#1FFFFFFF", () => w.Close())));

            var customs = Characters.All().Where(x => !Characters.BuiltIn(x)).ToList();
            if (customs.Count > 0)
            {
                var h = Ui.Label("Your characters"); h.Margin = new Thickness(0, 16, 0, 4); body.Children.Add(h);
                foreach (var cname in customs)
                {
                    var cn = cname;
                    var rm = Ui.Btn("Remove", "#80B5444B", () =>
                    {
                        if (!Ui.Confirm("Remove character", "Remove " + cn + "?", "Remove")) return;
                        Characters.Remove(cn);
                        if (E.Cfg.Character == cn) { E.Cfg.Character = "Ambaan"; E.Cfg.Save(); }
                        changed?.Invoke();
                        w.Close();
                    }, 90);
                    rm.Height = 28;
                    body.Children.Add(Ui.Row(Ui.Text(cn, 12.5, null, true), rm, 4));
                }
            }
            var folder = new Button { Content = "Open the characters folder", Style = Ui.Res<Style>("LinkBtn"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
            folder.Click += (s, e) => { System.IO.Directory.CreateDirectory(Characters.Dir); Ui.Open(Characters.Dir); };
            body.Children.Add(folder);
            w.ShowDialog();
        }
    }
}
