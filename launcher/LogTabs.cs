// The log drawer's tabs: one per job (installing a game, updating or downloading a recompiler, patches, a
// dependency), so two jobs at once each keep their own lines. "General" holds what belongs to no job (scan errors).
// A job's tab keeps its step text, its progress and how to stop it; the drawer's header shows the selected tab's.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PortLauncher {

enum LogState { Idle, Running, Done, Failed }

sealed class LogTab {
  public readonly string Key;
  public string Title;
  public readonly TextBox Box;
  public string Step = "";
  public int Value, Maximum = 5;
  public LogState State = LogState.Idle;
  public Action Stop;          // null: the job cannot be stopped from the log
  public string StopText;
  public bool Closable = true;
  readonly LogTabs owner;

  internal LogTab(LogTabs owner, string key, string title) {
    this.owner = owner;
    Key = key; Title = title;
    Box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                        BackColor = Theme.Bg, ForeColor = Theme.Text2, Font = new Font("Consolas", 9.5f), Visible = false, MaxLength = 0 };
    Theme.DarkScroll(Box);
  }

  public bool Running => State == LogState.Running;

  // From any thread. A "== 2/5 Step" line of the setup moves the tab's progress.
  public void Append(string line) {
    if (line == null || Box.IsDisposed) return;
    if (Box.InvokeRequired) { try { Box.BeginInvoke(new Action<string>(Append), line); } catch (Exception) { } return; }
    Box.AppendText(line + Environment.NewLine);
    var m = Runner.StepLine.Match(line);
    if (m.Success) {
      Maximum = int.Parse(m.Groups[2].Value);
      Value = int.Parse(m.Groups[1].Value) - 1;
      Step = m.Groups[1].Value + "/" + m.Groups[2].Value + "   " + m.Groups[3].Value;
      owner.Touched(this);
    }
  }

  public void Clear() { Box.Clear(); Value = 0; Step = ""; owner.Touched(this); }

  public void SetStep(string text) { Step = text ?? ""; owner.Touched(this); }

  public void SetProgress(int value, int maximum = -1) { if (maximum > 0) Maximum = maximum; Value = value; owner.Touched(this); }

  // The job starts: the tab shows it is running and the header's button stops it.
  public void Begin(string step, Action stop = null, string stopText = null) {
    State = LogState.Running; Stop = stop; StopText = stopText; Step = step ?? ""; Value = 0;
    owner.Touched(this);
  }

  public void End(bool ok, string step = null) {
    State = ok ? LogState.Done : LogState.Failed; Stop = null;
    if (step != null) Step = step;
    if (ok) Value = Maximum;
    owner.Touched(this);
  }
}

sealed class LogTabs : Panel {
  readonly List<LogTab> tabs = new List<LogTab>();
  readonly Strip strip;
  readonly Panel body;
  LogTab selected;
  public readonly LogTab General;
  const int MaxTabs = 12;

  // The selection moved, or the selected tab's step, progress or state changed.
  public event EventHandler Changed;
  public event EventHandler StripDoubleClick;

  public LogTabs() {
    BackColor = Theme.Bg;
    strip = new Strip(this) { Dock = DockStyle.Top };
    body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(18, 10, 6, 8) };
    Controls.Add(body);
    Controls.Add(strip);
    General = Open("general", L.T("Geral", "General"), false);
    General.Closable = false;
  }

  public LogTab Selected => selected;
  public IReadOnlyList<LogTab> Tabs => tabs;

  // The tab of a job (made, or the one it had before, emptied); select: false keeps the tab the player is looking at.
  public LogTab Open(string key, string title, bool select = true) {
    var t = tabs.FirstOrDefault(x => x.Key == key);
    if (t == null) {
      t = new LogTab(this, key, title);
      tabs.Add(t);
      body.Controls.Add(t.Box);
      // Too many: the oldest finished job goes.
      while (tabs.Count > MaxTabs) {
        var old = tabs.FirstOrDefault(x => x.Closable && !x.Running && x != t);
        if (old == null) break;
        Close(old);
      }
    } else {
      t.Title = title;
      t.Box.Clear();
      t.Step = ""; t.Value = 0; t.State = LogState.Idle;
    }
    if (select || selected == null) Select(t);
    strip.Invalidate();
    return t;
  }

  public void Select(LogTab t) {
    if (t == null || t == selected) return;
    if (selected != null) selected.Box.Visible = false;
    selected = t;
    t.Box.Visible = true;
    strip.Invalidate();
    Changed?.Invoke(this, EventArgs.Empty);
  }

  public void Close(LogTab t) {
    if (t == null || !t.Closable || t.Running) return;
    int i = tabs.IndexOf(t);
    tabs.Remove(t);
    body.Controls.Remove(t.Box);
    t.Box.Dispose();
    if (selected == t) { selected = null; Select(tabs[Math.Max(0, Math.Min(i, tabs.Count) - 1)]); }
    strip.Invalidate();
  }

  internal void Touched(LogTab t) {
    if (InvokeRequired) { try { BeginInvoke(new Action<LogTab>(Touched), t); } catch (Exception) { } return; }
    strip.Invalidate();
    if (t == selected) Changed?.Invoke(this, EventArgs.Empty);
  }

  // The row of tabs: a dot for the job's state (blue running, green done, red failed), its title, and x to close it.
  sealed class Strip : Control {
    readonly LogTabs owner;
    readonly List<Rectangle> boxes = new List<Rectangle>(), closes = new List<Rectangle>();
    int hover = -1, hoverClose = -1;
    readonly ToolTip tip = new ToolTip();

    public Strip(LogTabs owner) {
      this.owner = owner;
      SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
      Font = Theme.UI(9f);
      Height = 34;
    }

    float K => DeviceDpi / 96f;

    void Arrange(Graphics g) {
      boxes.Clear(); closes.Clear();
      var list = owner.tabs;
      if (list.Count == 0) return;
      int pad = (int)(18 * K), gap = (int)(2 * K), avail = Width - pad - (int)(6 * K);
      var want = list.Select(t => TextRenderer.MeasureText(g, t.Title, Font).Width + (int)((t.Closable ? 48 : 30) * K)).ToList();
      int max = (int)(240 * K), min = (int)(84 * K);
      int total = want.Sum(w => Math.Min(w, max)) + gap * list.Count;
      float shrink = total > avail ? (float)(avail - gap * list.Count) / want.Sum(w => Math.Min(w, max)) : 1f;
      int x = pad, top = (int)(6 * K);
      for (int i = 0; i < list.Count; ++i) {
        int w = Math.Max(min, (int)(Math.Min(want[i], max) * shrink));
        var r = new Rectangle(x, top, w, Height - top);
        boxes.Add(r);
        int c = (int)(16 * K);
        closes.Add(list[i].Closable ? new Rectangle(r.Right - c - (int)(7 * K), r.Y + (r.Height - c) / 2, c, c) : Rectangle.Empty);
        x += w + gap;
      }
    }

    protected override void OnPaint(PaintEventArgs e) {
      var g = e.Graphics;
      g.Clear(Theme.Surface);
      Arrange(g);
      Theme.Smooth(g);
      using (var line = new Pen(Theme.Border)) g.DrawLine(line, 0, Height - 1, Width, Height - 1);
      var list = owner.tabs;
      for (int i = 0; i < list.Count; ++i) {
        var t = list[i];
        var r = boxes[i];
        bool sel = t == owner.selected;
        if (sel || i == hover) {
          using (var b = new SolidBrush(sel ? Theme.Bg : Theme.Hover))
          using (var path = Theme.Round(new RectangleF(r.X, r.Y, r.Width, r.Height + 8), 6)) g.FillPath(b, path);
          if (sel) using (var p = new Pen(Theme.Accent, 2 * K)) g.DrawLine(p, r.X + 6 * K, r.Y + 1, r.Right - 6 * K, r.Y + 1);
        }
        Color dot = t.State == LogState.Running ? Theme.Blue : t.State == LogState.Done ? Theme.Accent : t.State == LogState.Failed ? Theme.Danger : Theme.Text3;
        float d = 7 * K;
        using (var b = new SolidBrush(dot)) g.FillEllipse(b, r.X + 11 * K, r.Y + (r.Height - d) / 2, d, d);
        int textLeft = r.X + (int)(25 * K), textRight = closes[i].IsEmpty ? r.Right - (int)(8 * K) : closes[i].X - (int)(3 * K);
        TextRenderer.DrawText(g, t.Title, Font, new Rectangle(textLeft, r.Y, textRight - textLeft, r.Height), sel ? Theme.Text : Theme.Text2,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        if (!closes[i].IsEmpty && (sel || i == hover) && !t.Running) {
          var c = closes[i];
          if (i == hoverClose) using (var b = new SolidBrush(Theme.Surface2)) using (var path = Theme.Round(c, 4)) g.FillPath(b, path);
          Glyphs.Draw(g, Glyph.Close, new RectangleF(c.X + 2, c.Y + 2, c.Width - 4, c.Height - 4), Theme.Text2);
        }
      }
    }

    int Hit(Point p, out bool onClose) {
      onClose = false;
      for (int i = 0; i < boxes.Count; ++i)
        if (boxes[i].Contains(p)) { onClose = closes[i].Contains(p); return i; }
      return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e) {
      int h = Hit(e.Location, out bool c), hc = c ? h : -1;
      if (h != hover || hc != hoverClose) {
        hover = h; hoverClose = hc; Invalidate();
        tip.SetToolTip(this, h >= 0 ? owner.tabs[h].Title : "");
      }
      base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { hover = hoverClose = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseUp(MouseEventArgs e) {
      int i = Hit(e.Location, out bool onClose);
      if (i >= 0) {
        var t = owner.tabs[i];
        if (e.Button == MouseButtons.Middle || e.Button == MouseButtons.Left && onClose && !t.Running) owner.Close(t);
        else if (e.Button == MouseButtons.Left) owner.Select(t);
      }
      base.OnMouseUp(e);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e) {
      if (Hit(e.Location, out _) < 0) owner.StripDoubleClick?.Invoke(owner, EventArgs.Empty);
      base.OnMouseDoubleClick(e);
    }
  }
}

}
