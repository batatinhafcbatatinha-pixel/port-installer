// The sidebar of the main window, the way game libraries (Playnite, Steam, GOG Galaxy) lay it out: the launcher's
// name at the top, the library by console with each one's count, the tools under it, the app menu at the bottom.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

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
  public string Footer = "";
  public event EventHandler Changed;

  readonly Font semi = Theme.Semi(10f), small = Theme.UI(9f), head = Theme.Semi(7.75f), badgeFont = Theme.Semi(8f), foot = Theme.UI(8f),
                title = Theme.Semi(12.5f), subtitle = Theme.UI(8.5f), consoleFont = new Font("Segoe UI", 6.75f, FontStyle.Bold);
  readonly List<KeyValuePair<Rectangle, object>> hits = new List<KeyValuePair<Rectangle, object>>();
  object hover;

  public SideNav() {
    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    Dock = DockStyle.Left;
    Width = 228;
    Font = Theme.UI(10f);
  }

  float K => DeviceDpi / 96f;

  public void Set(List<Tab> tabs, string selected) {
    Tabs = tabs;
    Selected = tabs.Any(t => t.Id == selected) ? selected : null;
    Invalidate();
  }

  public void Select(string id) {
    if (id == Selected) return;
    Selected = id;
    Invalidate();
    Changed?.Invoke(this, EventArgs.Empty);
  }

  // PlayStation blue, Xbox green, PSP graphite: the small badge before each console's name.
  static Color ConsoleColor(string id) {
    switch (id) {
      case "ps2": case "ps5": return Color.FromArgb(46, 96, 200);
      case "psp": return Color.FromArgb(92, 98, 112);
      case "xbox": case "x360": case "xseries": return Color.FromArgb(40, 140, 64);
      default: return Theme.Accent;
    }
  }

  object Hit(Point p) {
    foreach (var h in hits) if (h.Key.Contains(p)) return h.Value;
    return null;
  }

  protected override void OnMouseMove(MouseEventArgs e) {
    var h = Hit(e.Location);
    if (!Equals(h, hover)) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
    base.OnMouseMove(e);
  }

  protected override void OnMouseLeave(EventArgs e) { hover = null; Invalidate(); base.OnMouseLeave(e); }

  protected override void OnMouseUp(MouseEventArgs e) {
    if (e.Button == MouseButtons.Left) {
      var h = Hit(e.Location);
      if (h is Tab t) Select(t.Id);
      else if (h is Tool tool) tool.Click?.Invoke();
    }
    base.OnMouseUp(e);
  }

  public Rectangle BoundsOf(Tool tool) => hits.FirstOrDefault(h => h.Value == tool).Key;

  protected override void OnPaint(PaintEventArgs e) {
    var g = e.Graphics;
    g.Clear(Theme.Surface);
    Theme.Smooth(g);
    hits.Clear();
    float k = K;
    int pad = (int)(14 * k), rowH = (int)(38 * k), w = Width - pad * 2;

    // The launcher's mark and name.
    var mark = new RectangleF(pad + 6 * k, 22 * k, 30 * k, 30 * k);
    using (var b = new LinearGradientBrush(mark, Theme.Accent, Theme.Blue, 45f))
    using (var path = Theme.Round(mark, 8 * k)) g.FillPath(b, path);
    Glyphs.Draw(g, Glyph.Play, new RectangleF(mark.X + 8 * k, mark.Y + 7.5f * k, 15 * k, 15 * k), Color.White, 1.4f);
    TextRenderer.DrawText(g, "Port", title, new Point((int)(mark.Right + 10 * k), (int)(mark.Y - 2 * k)), Theme.Text, TextFormatFlags.NoPadding);
    TextRenderer.DrawText(g, "Launcher", subtitle, new Point((int)(mark.Right + 10 * k), (int)(mark.Y + 17 * k)), Theme.Text3, TextFormatFlags.NoPadding);

    int y = (int)(78 * k);
    if (Tabs.Count > 0) {
      y = Heading(g, L.T("BIBLIOTECA", "LIBRARY"), y);
      foreach (var t in Tabs) {
        var r = new Rectangle(pad, y, w, rowH);
        bool on = t.Id == Selected;
        Row(g, r, on, Equals(hover, t));
        float bw = 30 * k, bh = 18 * k;
        var badge = new RectangleF(r.X + 10 * k, r.Y + (r.Height - bh) / 2, bw, bh);
        if (t.Id == null) {
          Glyphs.Draw(g, Glyph.Grid, new RectangleF(badge.X + 6 * k, r.Y + (r.Height - 18 * k) / 2, 18 * k, 18 * k), on ? Theme.Accent : Theme.Text2);
        } else {
          using (var b = new SolidBrush(ConsoleColor(t.Id))) using (var path = Theme.Round(badge, 4 * k)) g.FillPath(b, path);
          TextRenderer.DrawText(g, Short(t.Text), consoleFont, Rectangle.Round(badge), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        string name = t.Id == null ? t.Text : Consoles.Name(t.Id);
        DrawText(g, name, on ? semi : Font, on ? Theme.Text : Theme.Text2, new Rectangle((int)(badge.Right + 10 * k), r.Y, r.Right - (int)(badge.Right + 10 * k) - (int)(40 * k), r.Height));
        DrawText(g, t.Count.ToString(), small, Theme.Text3, new Rectangle(r.Right - (int)(40 * k), r.Y, (int)(30 * k), r.Height), TextFormatFlags.Right);
        hits.Add(new KeyValuePair<Rectangle, object>(r, t));
        y += rowH + (int)(2 * k);
      }
      y += (int)(18 * k);
    }

    var tools = Tools.Where(t => t.Visible).ToList();
    if (tools.Count > 0) {
      y = Heading(g, L.T("FERRAMENTAS", "TOOLS"), y);
      foreach (var t in tools) { ToolRow(g, t, new Rectangle(pad, y, w, rowH)); y += rowH + (int)(2 * k); }
    }

    // The app menu and the version at the bottom.
    int bottom = Height - (int)(14 * k);
    if (!string.IsNullOrEmpty(Footer)) {
      DrawText(g, Footer, foot, Theme.Text3, new Rectangle(pad + (int)(10 * k), bottom - (int)(18 * k), w - (int)(10 * k), (int)(18 * k)));
      bottom -= (int)(24 * k);
    }
    if (MenuRow != null) ToolRow(g, MenuRow, new Rectangle(pad, bottom - rowH, w, rowH));

    using (var p = new Pen(Theme.Border)) g.DrawLine(p, Width - 1, 0, Width - 1, Height);
  }

  static string Short(string s) => s != null && s.Length > 4 ? s.Substring(0, 4) : s;

  int Heading(Graphics g, string text, int y) {
    float k = K;
    DrawText(g, text, head, Theme.Text3, new Rectangle((int)(24 * k), y, Width, (int)(20 * k)));
    return y + (int)(24 * k);
  }

  void Row(Graphics g, Rectangle r, bool on, bool hot) {
    float k = K;
    if (!on && !hot) return;
    using (var path = Theme.Round(r, 8 * k)) using (var b = new SolidBrush(on ? Theme.Selection : Theme.Hover)) g.FillPath(b, path);
    if (on) using (var path = Theme.Round(new RectangleF(r.X, r.Y + 9 * k, 3.5f * k, r.Height - 18 * k), 2 * k)) using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, path);
  }

  void ToolRow(Graphics g, Tool t, Rectangle r) {
    float k = K;
    Row(g, r, t.On, Equals(hover, t));
    float s = 18 * k;
    Glyphs.Draw(g, t.Icon, new RectangleF(r.X + 16 * k, r.Y + (r.Height - s) / 2, s, s), t.On ? Theme.Accent : Theme.Text2);
    DrawText(g, t.Text, Font, t.On ? Theme.Text : Theme.Text2, new Rectangle(r.X + (int)(50 * k), r.Y, r.Width - (int)(90 * k), r.Height));
    if (t.Badge > 0) {
      string n = t.Badge.ToString();
      float bw = Math.Max(20 * k, TextRenderer.MeasureText(n, badgeFont).Width + 8 * k), bh = 18 * k;
      var badge = new RectangleF(r.Right - bw - 10 * k, r.Y + (r.Height - bh) / 2, bw, bh);
      using (var b = new SolidBrush(Theme.Blue)) using (var path = Theme.Round(badge, bh / 2)) g.FillPath(b, path);
      DrawText(g, n, badgeFont, Color.White, Rectangle.Round(badge), TextFormatFlags.HorizontalCenter);
    } else if (t.Dot) {
      float d = 8 * k;
      using (var b = new SolidBrush(Theme.Blue)) g.FillEllipse(b, r.Right - d - 16 * k, r.Y + (r.Height - d) / 2, d, d);
    }
    hits.Add(new KeyValuePair<Rectangle, object>(r, t));
  }

  static void DrawText(Graphics g, string text, Font font, Color color, Rectangle r, TextFormatFlags extra = 0) =>
      TextRenderer.DrawText(g, text, font, r, color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | extra);
}

}
