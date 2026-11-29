// The log drawer's tabs (as launcher/LogTabs.cs): one per job (installing a game, updating or downloading a
// recompiler, patches, a dependency), so two jobs at once each keep their own lines. "General" holds what belongs to
// no job (scan errors). A job's tab keeps its step text, its progress and how to stop it; the drawer's header shows
// the selected tab's.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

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
  internal readonly StringBuilder Text = new StringBuilder();
  internal readonly List<string> Pending = new List<string>();

  internal LogTab(LogTabs owner, string key, string title) {
    this.owner = owner;
    Key = key; Title = title;
    Box = new TextBox {
      AcceptsReturn = true, IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, BorderThickness = new Thickness(0), Background = Look.B(Look.Bg),
      Foreground = Look.B(Look.Text2), FontFamily = Look.MonoFamily, FontSize = Look.Pt(9.5), Padding = new Thickness(18, 10, 6, 8), IsVisible = false,
    };
    Box.Resources["TextControlBackgroundFocused"] = Look.B(Look.Bg);
    Box.Resources["TextControlBackgroundPointerOver"] = Look.B(Look.Bg);
  }

  public bool Running => State == LogState.Running;

  // From any thread; the lines are shown a few times a second. A "== 2/5 Step" line of the setup moves the progress.
  public void Append(string line) {
    if (line == null) return;
    lock (Pending) Pending.Add(line);
    owner.Wake();
  }

  public string AllText { get { owner.Flush(); return Text.ToString(); } }

  public void Clear() { lock (Pending) Pending.Clear(); Text.Clear(); Box.Text = ""; Value = 0; Step = ""; owner.Touched(this); }

  public void SetStep(string text) => owner.OnUi(() => { Step = text ?? ""; owner.Touched(this); });

  public void SetProgress(int value, int maximum = -1) => owner.OnUi(() => { if (maximum > 0) Maximum = maximum; Value = value; owner.Touched(this); });

  // The job starts: the tab shows it is running and the header's button stops it.
  public void Begin(string step, Action stop = null, string stopText = null) {
    State = LogState.Running; Stop = stop; StopText = stopText; Step = step ?? ""; Value = 0;
    owner.Touched(this);
  }

  public void End(bool ok, string step = null) => owner.OnUi(() => {
    owner.Flush();
    State = ok ? LogState.Done : LogState.Failed; Stop = null;
    if (step != null) Step = step;
    if (ok) Value = Maximum;
    owner.Touched(this);
  });

  // The lines that came in since the last time (UI thread).
  internal bool Drain() {
    List<string> lines;
    lock (Pending) { if (Pending.Count == 0) return false; lines = new List<string>(Pending); Pending.Clear(); }
    foreach (string line in lines) {
      Text.Append(line).Append('\n');
      var m = Runner.StepLine.Match(line);
      if (m.Success) {
        Maximum = int.Parse(m.Groups[2].Value);
        Value = int.Parse(m.Groups[1].Value) - 1;
        Step = m.Groups[1].Value + "/" + m.Groups[2].Value + "   " + m.Groups[3].Value;
        owner.Touched(this);
      }
    }
    if (Text.Length > 400000) Text.Remove(0, Text.Length - 300000);
    Box.Text = Text.ToString();
    Box.CaretIndex = Box.Text.Length;
    return true;
  }
}

sealed class LogTabs : DockPanel {
  readonly List<LogTab> tabs = new List<LogTab>();
  readonly Strip strip;
  readonly Panel body;
  LogTab selected;
  public readonly LogTab General;
  const int MaxTabs = 12;
  DispatcherTimer timer;

  // The selection moved, or the selected tab's step, progress or state changed.
  public event EventHandler Changed;
  public event EventHandler StripDoubleClick;

  public LogTabs() {
    Background = Look.B(Look.Bg);
    strip = new Strip(this);
    body = new Panel { Background = Look.B(Look.Bg) };
    SetDock(strip, Dock.Top);
    Children.Add(strip);
    Children.Add(body);
    General = Open("general", L.T("Geral", "General"), false);
    General.Closable = false;
  }

  public LogTab Selected => selected;
  public IReadOnlyList<LogTab> Tabs => tabs;

  internal void OnUi(Action a) { if (Dispatcher.UIThread.CheckAccess()) a(); else Dispatcher.UIThread.Post(a); }

  internal void Wake() => OnUi(() => {
    if (timer != null) return;
    timer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (s, e) => Flush());
    timer.Start();
    Flush();
  });

  public void Flush() { foreach (var t in tabs.ToList()) t.Drain(); }

  // The tab of a job (made, or the one it had before, emptied); select: false keeps the tab the player is looking at.
  public LogTab Open(string key, string title, bool select = true) {
    var t = tabs.FirstOrDefault(x => x.Key == key);
    if (t == null) {
      t = new LogTab(this, key, title);
      tabs.Add(t);
      body.Children.Add(t.Box);
      // Too many: the oldest finished job goes.
      while (tabs.Count > MaxTabs) {
        var old = tabs.FirstOrDefault(x => x.Closable && !x.Running && x != t);
        if (old == null) break;
        Close(old);
      }
    } else {
      t.Title = title;
      t.Clear();
      t.State = LogState.Idle;
    }
    if (select || selected == null) Select(t);
    strip.InvalidateVisual();
    return t;
  }

  public void Select(LogTab t) {
    if (t == null || t == selected) return;
    if (selected != null) selected.Box.IsVisible = false;
    selected = t;
    t.Box.IsVisible = true;
    strip.InvalidateVisual();
    Changed?.Invoke(this, EventArgs.Empty);
  }

  public void Close(LogTab t) {
    if (t == null || !t.Closable || t.Running) return;
    int i = tabs.IndexOf(t);
    tabs.Remove(t);
    body.Children.Remove(t.Box);
    if (selected == t) { selected = null; Select(tabs[Math.Max(0, Math.Min(i, tabs.Count) - 1)]); }
    strip.InvalidateVisual();
  }

  internal void Touched(LogTab t) => OnUi(() => {
    strip.InvalidateVisual();
    if (t == selected) Changed?.Invoke(this, EventArgs.Empty);
  });

  // The row of tabs: a dot for the job's state (blue running, green done, red failed), its title, and x to close it.
  sealed class Strip : Control {
    readonly LogTabs owner;
    readonly List<Rect> boxes = new List<Rect>(), closes = new List<Rect>();
    int hover = -1, hoverClose = -1;

    public Strip(LogTabs owner) { this.owner = owner; Height = 34; ClipToBounds = true; }

    void Arrange() {
      boxes.Clear(); closes.Clear();
      var list = owner.tabs;
      if (list.Count == 0) return;
      double pad = 18, gap = 2, avail = Bounds.Width - pad - 6;
      var want = list.Select(t => Look.Measure(t.Title, Look.UI(), 9).Width + (t.Closable ? 48 : 30)).ToList();
      double max = 240, min = 84;
      double total = want.Sum(w => Math.Min(w, max)) + gap * list.Count;
      double shrink = total > avail ? (avail - gap * list.Count) / want.Sum(w => Math.Min(w, max)) : 1;
      double x = pad, top = 6;
      for (int i = 0; i < list.Count; ++i) {
        double w = Math.Max(min, Math.Min(want[i], max) * shrink);
        var r = new Rect(x, top, w, Bounds.Height - top);
        boxes.Add(r);
        double c = 16;
        closes.Add(list[i].Closable ? new Rect(r.Right - c - 7, r.Y + (r.Height - c) / 2, c, c) : default);
        x += w + gap;
      }
    }

    public override void Render(DrawingContext g) {
      g.FillRectangle(Look.B(Look.Surface), new Rect(Bounds.Size));
      Arrange();
      g.DrawLine(Look.P(Look.Border), new Point(0, Bounds.Height - 0.5), new Point(Bounds.Width, Bounds.Height - 0.5));
      var list = owner.tabs;
      for (int i = 0; i < list.Count; ++i) {
        var t = list[i];
        var r = boxes[i];
        bool sel = t == owner.selected;
        if (sel || i == hover) {
          using (g.PushClip(r)) Look.FillRound(g, sel ? Look.Bg : Look.Hover, new Rect(r.X, r.Y, r.Width, r.Height + 8), 6);
          if (sel) g.DrawLine(new Pen(Look.B(Look.Accent), 2), new Point(r.X + 6, r.Y + 1), new Point(r.Right - 6, r.Y + 1));
        }
        Color dot = t.State == LogState.Running ? Look.Blue : t.State == LogState.Done ? Look.Accent : t.State == LogState.Failed ? Look.Danger : Look.Text3;
        double d = 7;
        g.DrawEllipse(Look.B(dot), null, new Point(r.X + 11 + d / 2, r.Y + r.Height / 2), d / 2, d / 2);
        double textLeft = r.X + 25, textRight = closes[i].Width == 0 ? r.Right - 8 : closes[i].X - 3;
        Look.DrawLeft(g, t.Title, Look.UI(), 9, sel ? Look.Text : Look.Text2, new Rect(textLeft, r.Y, Math.Max(1, textRight - textLeft), r.Height));
        if (closes[i].Width > 0 && (sel || i == hover) && !t.Running) {
          var c = closes[i];
          if (i == hoverClose) Look.FillRound(g, Look.Surface2, c, 4);
          Glyphs.Draw(g, Glyph.Close, c.Deflate(2), Look.Text2);
        }
      }
    }

    int Hit(Point p, out bool onClose) {
      onClose = false;
      for (int i = 0; i < boxes.Count; ++i)
        if (boxes[i].Contains(p)) { onClose = closes[i].Width > 0 && closes[i].Contains(p); return i; }
      return -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
      int h = Hit(e.GetPosition(this), out bool c), hc = c ? h : -1;
      if (h != hover || hc != hoverClose) {
        hover = h; hoverClose = hc; InvalidateVisual();
        ToolTip.SetTip(this, h >= 0 ? owner.tabs[h].Title : null);
      }
      base.OnPointerMoved(e);
    }

    protected override void OnPointerExited(PointerEventArgs e) { hover = hoverClose = -1; InvalidateVisual(); base.OnPointerExited(e); }

    protected override void OnPointerPressed(PointerPressedEventArgs e) {
      if (e.ClickCount == 2 && Hit(e.GetPosition(this), out _) < 0) owner.StripDoubleClick?.Invoke(owner, EventArgs.Empty);
      base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
      int i = Hit(e.GetPosition(this), out bool onClose);
      if (i >= 0) {
        var t = owner.tabs[i];
        if (e.InitialPressMouseButton == MouseButton.Middle || e.InitialPressMouseButton == MouseButton.Left && onClose && !t.Running) owner.Close(t);
        else if (e.InitialPressMouseButton == MouseButton.Left) owner.Select(t);
      }
      base.OnPointerReleased(e);
    }
  }
}

}
