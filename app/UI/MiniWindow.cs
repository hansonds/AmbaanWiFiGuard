using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Ambaan
{
    /// <summary>Mini mode: a small glass pill with signal, live speed and ping. Double-click it for the full widget.</summary>
    public class MiniWindow : Window
    {
        Engine E => Engine.I;
        readonly Ellipse dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock sig = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock down = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.B("#4CC2FF"), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock up = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.B("#A5B4FC"), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock ping = new TextBlock { FontSize = 12, Foreground = Ui.B("#A3ADBD"), VerticalAlignment = VerticalAlignment.Center };
        readonly Border shell;
        public bool Shown;

        public MiniWindow()
        {
            Title = "Phoenicx WiFi Guard mini"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; ShowActivated = false; SizeToContent = SizeToContent.WidthAndHeight;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); Foreground = Ui.B("#F2F5F9"); UseLayoutRounding = true; Opacity = 0;
            Icon = Ui.AppIcon;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(dot);
            var lg = new Image { Source = Ui.Logo, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) }; RenderOptions.SetBitmapScalingMode(lg, BitmapScalingMode.HighQuality); row.Children.Add(lg);
            row.Children.Add(sig);
            row.Children.Add(Sep());
            row.Children.Add(new TextBlock { Text = "↓", FontSize = 13, Foreground = Ui.B("#4CC2FF"), Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(down);
            row.Children.Add(new TextBlock { Text = "↑", FontSize = 13, Foreground = Ui.B("#A5B4FC"), Margin = new Thickness(10, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(up);
            row.Children.Add(new TextBlock { Text = " Mbps", FontSize = 11, Foreground = Ui.B("#A3ADBD"), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(Sep());
            row.Children.Add(ping);
            shell = new Border { Style = Ui.Res<Style>("GlassShell"), CornerRadius = new CornerRadius(17), Padding = new Thickness(14, 8, 16, 8), Child = row, ToolTip = "Double-click: full widget · drag: move · right-click: menu" };
            Content = shell;

            shell.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { App.SetMini(false); return; }
                try { DragMove(); } catch { }
                E.Cfg.MiniX = Left; E.Cfg.MiniY = Top; E.Cfg.Save();
            };
            var menu = new ContextMenu();
            Action<string, Action> item = (t, a) => { var m = new MenuItem { Header = t }; m.Click += (s, e) => a(); menu.Items.Add(m); };
            item("Full widget", () => App.SetMini(false));
            item("Speed test now", () => E.StartSpeedTest(true));
            item("History and tools", () => HistoryWindow.Open());
            item("Hide (Ctrl+Alt+W)", HideMini);
            shell.ContextMenu = menu;
            SourceInitialized += (s, e) => { Glass.ToolWindow(this); Glass.Apply(this, E.Cfg.Glass); };
            SizeChanged += (s, e) => { Glass.Round(this, 17, E.Cfg.Glass); if (Shown) KeepOnScreen(); };
            E.Changed += Refresh;
        }

        static UIElement Sep() { return new Border { Width = 1, Height = 16, Background = Ui.B("#30FFFFFF"), Margin = new Thickness(10, 0, 10, 0) }; }

        public void ShowMini()
        {
            Shown = true;
            Refresh();   // fill the text first, so the size is right before placing it
            if (!IsVisible) Show();
            UpdateLayout();
            KeepOnScreen();
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
        }

        /// <summary>Saved spot, or bottom-right; always fully on screen (the text width changes as speeds change).</summary>
        void KeepOnScreen()
        {
            var wa = SystemParameters.WorkArea;
            double x = E.Cfg.MiniX ?? (wa.Right - ActualWidth - 16), y = E.Cfg.MiniY ?? (wa.Bottom - ActualHeight - 16);
            var area = Ui.WorkArea(this, new Point(x + 10, y + 10));
            Left = Math.Max(area.Left, Math.Min(x, area.Right - ActualWidth - 4));
            Top = Math.Max(area.Top, Math.Min(y, area.Bottom - ActualHeight - 4));
        }

        public void HideMini()
        {
            Shown = false;
            var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140));
            a.Completed += (s, e) => { if (!Shown) Hide(); };
            BeginAnimation(OpacityProperty, a);
        }

        public void Toggle() { if (Shown) HideMini(); else ShowMini(); }

        public void ApplyGlass() { Glass.Apply(this, E.Cfg.Glass); shell.Background = E.Cfg.Glass ? Ui.Res<Brush>("GlassFill") : Ui.Res<Brush>("GlassFillSolid"); Glass.Round(this, 17, E.Cfg.Glass); }

        void Refresh()
        {
            if (!Shown) return;
            var w = E.Wifi;
            bool cable = E.Primary != null && !E.Primary.IsWifi;
            sig.Text = w.Connected ? (E.WifiLost ? "no signal" : w.Signal != null ? w.Signal + "%" : "Wi-Fi") : cable ? "LAN" : w.RadioOff ? "Wi-Fi off" : "offline";
            down.Text = E.Down.ToString(E.Down >= 100 ? "0" : "0.0");
            up.Text = E.Up.ToString(E.Up >= 100 ? "0" : "0.0");
            ping.Text = E.NetMs != null ? E.NetMs + " ms" : "-- ms";
            bool downNow = E.Outages.DownSince != null || E.NetMs == null;
            bool unnamed = E.Book.Devices.Exists(d => d.Online && !d.Named);
            dot.Fill = Ui.B(downNow ? "#FF7B7B" : unnamed ? "#F5C26B" : "#5FD39A");
            shell.ToolTip = (downNow ? "Internet problem" : unnamed ? "Unnamed devices on your Wi-Fi" : "All good") + "\nDouble-click: full widget · drag: move · right-click: menu";
        }
    }
}
