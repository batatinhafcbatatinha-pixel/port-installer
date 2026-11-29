// The sidebar of the main window (as launcher/SideNav.cs), the way game libraries (Playnite, Steam, GOG Galaxy) lay
// it out: the launcher's name at the top, the library by console with each one's count, the tools under it, the app
// menu at the bottom.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace PortLauncher {

sealed class SideNav : Control {
  public sealed class Tab { public string Id, Text; public int Count; }

  // A tool row: an icon, a name, and optionally a number (blue) or a dot (a job is running) at its right.
  public sealed class Tool {
    public Glyph Icon;
    public string Text;
    public Action Click;
    public int Badge;
    public bool Dot, On;
    public bool Visible = true;
  }

  public List<Tab> Tabs = new List<Tab>();
  public readonly List<Tool> Tools = new List<Tool>();
  public Tool MenuRow;
  public string Selected;
  public bool PageOpen;     // a tool's page covers the library: no console row is lit
  public string Footer = "";
  public event EventHandler Changed;

  readonly List<KeyValuePair<Rect, object>> hits = new List<KeyValuePair<Rect, object>>();
  object hover;

  public SideNav() { Width = 228; ClipToBounds = true; }

  public void Set(List<Tab> tabs, string selected) {
    Tabs = tabs;
    Selected = tabs.Any(t => t.Id == selected) ? selected : null;
    InvalidateVisual();
  }

  public void Select(string id) {
    if (id == Selected) return;
    Selected = id;
    InvalidateVisual();
    Changed?.Invoke(this, EventArgs.Empty);
  }

  // PlayStation blue, Xbox green, PSP graphite: the small badge before each console's name.
  static Color ConsoleColor(string id) {
    switch (id) {
      case "ps2": case "ps5": return Color.FromRgb(46, 96, 200);
      case "psp": return Color.FromRgb(92, 98, 112);
      case "xbox": case "x360": case "xseries": return Color.FromRgb(40, 140, 64);
      default: return Look.Accent;
    }
  }

  object Hit(Point p) {
    foreach (var h in hits) if (h.Key.Contains(p)) return h.Value;
    return null;
  }

  public Rect BoundsOf(Tool tool) => hits.FirstOrDefault(h => h.Value == tool).Key;

  protected override void OnPointerMoved(PointerEventArgs e) {
    var h = Hit(e.GetPosition(this));
    if (!Equals(h, hover)) { hover = h; Cursor = h != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default; InvalidateVisual(); }
    base.OnPointerMoved(e);
  }

  protected override void OnPointerExited(PointerEventArgs e) { hover = null; InvalidateVisual(); base.OnPointerExited(e); }

  protected override void OnPointerReleased(PointerReleasedEventArgs e) {
    if (e.InitialPressMouseButton == MouseButton.Left) {
      var h = Hit(e.GetPosition(this));
      if (h is Tab t) { if (PageOpen) { Selected = t.Id; InvalidateVisual(); Changed?.Invoke(this, EventArgs.Empty); } else Select(t.Id); }
      else if (h is Tool tool) tool.Click?.Invoke();
    }
    base.OnPointerReleased(e);
  }

  public override void Render(DrawingContext g) {
    double W = Bounds.Width, H = Bounds.Height;
    g.FillRectangle(Look.B(Look.Surface), new Rect(Bounds.Size));
    hits.Clear();
    double pad = 14, rowH = 38, w = W - pad * 2;

    // The launcher's mark and name.
    var mark = new Rect(pad + 4, 20, 36, 36);
    var logo = Look.Logo;
    if (logo != null) g.DrawImage(logo, new Rect(logo.Size), mark);
    g.DrawText(Look.Format("Port", Look.Semi, 12.5, Look.Text), new Point(mark.Right + 10, mark.Y - 2));
    g.DrawText(Look.Format("Launcher", Look.UI(), 8.5, Look.Text3), new Point(mark.Right + 10, mark.Y + 19));

    double y = 78;
    if (Tabs.Count > 0) {
      y = Heading(g, L.T("BIBLIOTECA", "LIBRARY"), y);
      foreach (var t in Tabs) {
        var r = new Rect(pad, y, w, rowH);
        bool on = t.Id == Selected && !PageOpen;
        Row(g, r, on, Equals(hover, t));
        double bw = 30, bh = 18;
        var badge = new Rect(r.X + 10, r.Y + (r.Height - bh) / 2, bw, bh);
        if (t.Id == null) {
          Glyphs.Draw(g, Glyph.Grid, new Rect(badge.X + 6, r.Y + (r.Height - 18) / 2, 18, 18), on ? Look.Accent : Look.Text2);
        } else {
          Look.FillRound(g, ConsoleColor(t.Id), badge, 4);
          Look.DrawCentered(g, Short(t.Text), Look.UI(FontWeight.Bold), 6.75, Colors.White, badge);
        }
        string name = t.Id == null ? t.Text : Consoles.Name(t.Id);
        double nx = badge.Right + 10;
        Look.DrawLeft(g, name, on ? Look.Semi : Look.UI(), 10, on ? Look.Text : Look.Text2, new Rect(nx, r.Y, r.Right - nx - 40, r.Height));
        var count = Look.Format(t.Count.ToString(), Look.UI(), 9, Look.Text3, 30, TextAlignment.Right);
        g.DrawText(count, new Point(r.Right - 40, r.Y + (r.Height - count.Height) / 2));
        hits.Add(new KeyValuePair<Rect, object>(r, t));
        y += rowH + 2;
      }
      y += 18;
    }

    var tools = Tools.Where(t => t.Visible).ToList();
    if (tools.Count > 0) {
      y = Heading(g, L.T("FERRAMENTAS", "TOOLS"), y);
      foreach (var t in tools) { ToolRow(g, t, new Rect(pad, y, w, rowH)); y += rowH + 2; }
    }

    // The app menu and the version at the bottom.
    double bottom = H - 14;
    if (!string.IsNullOrEmpty(Footer)) {
      Look.DrawLeft(g, Footer, Look.UI(), 8, Look.Text3, new Rect(pad + 10, bottom - 18, w - 10, 18));
      bottom -= 24;
    }
    if (MenuRow != null) ToolRow(g, MenuRow, new Rect(pad, bottom - rowH, w, rowH));

    g.DrawLine(Look.P(Look.Border), new Point(W - 0.5, 0), new Point(W - 0.5, H));
  }

  static string Short(string s) => s != null && s.Length > 4 ? s.Substring(0, 4) : s;

  double Heading(DrawingContext g, string text, double y) {
    Look.DrawLeft(g, text, Look.Semi, 7.75, Look.Text3, new Rect(24, y, Bounds.Width, 20));
    return y + 24;
  }

  static void Row(DrawingContext g, Rect r, bool on, bool hot) {
    if (!on && !hot) return;
    Look.FillRound(g, on ? Look.Selection : Look.Hover, r, 8);
    if (on) Look.FillRound(g, Look.Accent, new Rect(r.X, r.Y + 9, 3.5, r.Height - 18), 2);
  }

  void ToolRow(DrawingContext g, Tool t, Rect r) {
    Row(g, r, t.On, Equals(hover, t));
    double s = 18;
    Glyphs.Draw(g, t.Icon, new Rect(r.X + 16, r.Y + (r.Height - s) / 2, s, s), t.On ? Look.Accent : Look.Text2);
    Look.DrawLeft(g, t.Text, Look.UI(), 10, t.On ? Look.Text : Look.Text2, new Rect(r.X + 50, r.Y, r.Width - 90, r.Height));
    if (t.Badge > 0) {
      string n = t.Badge.ToString();
      double bw = Math.Max(20, Look.Measure(n, Look.Semi, 8).Width + 8), bh = 18;
      var badge = new Rect(r.Right - bw - 10, r.Y + (r.Height - bh) / 2, bw, bh);
      Look.FillRound(g, Look.Blue, badge, bh / 2);
      Look.DrawCentered(g, n, Look.Semi, 8, Colors.White, badge);
    } else if (t.Dot) {
      double d = 8;
      g.DrawEllipse(Look.B(Look.Blue), null, new Point(r.Right - d / 2 - 16, r.Y + r.Height / 2), d / 2, d / 2);
    }
    hits.Add(new KeyValuePair<Rect, object>(r, t));
  }
}

}
