// A live drawing of a controller on the Controllers page: the sticks move, the buttons and triggers light up as the
// player uses them, and a click on a part maps it. The model is found by the launcher (Pads.StyleOf): Xbox 360 / One /
// Series, DualShock 3 / 4, DualSense, Switch Pro, Joy-Con, a standard pad for the other pads SDL knows, the raw
// buttons and axes of a generic one, and a wheel that turns with the real one, its pedals and buttons.
// Drawn in vectors in the theme's colours, in a 480 x 300 space scaled to the control.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace PortLauncher {

sealed class PadView : Control {
  public Controller Pad;
  public PadState State = new PadState();
  public bool Mini;                    // a player card: no hover, no clicks
  public string Highlight;             // a target to outline (the row under the mouse in the list)
  public string Waiting;               // a target waiting for an input (blinks)
  // Wheels: what the game is told (Pads.ShapeWheel) and which axes are the steering and the pedals.
  public int Deadzone = 2, Sensitivity = 100, Linearity = 100, SteerAxis = 0, ThrottleAxis = 2, BrakeAxis = 3, Degrees = 900;
  public bool PedalsAtMin = true;
  public string[] WheelWords;          // what each wheel button does (labels under the mouse)

  // A part was clicked: its target ("a", "@left" for a stick, "b3" for a raw button, "steer"...) and where.
  public event Action<string, Point> PartClick;
  public event Action<string> PartHover;

  const float W = 480, H = 300;
  readonly List<KeyValuePair<string, RectangleF>> parts = new List<KeyValuePair<string, RectangleF>>();
  string hover;
  float k = 1, ox, oy;

  public PadView() {
    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    BackColor = Theme.Surface;
  }

  public static string PartName(string target, Controller pad) {
    if (target == null) return null;
    if (target.StartsWith("@")) return target == "@left" ? L.T("Analógico esquerdo", "Left stick") : L.T("Analógico direito", "Right stick");
    if (target == "steer") return L.T("Direção", "Steering");
    if (target == "throttle") return L.T("Acelerador", "Throttle");
    if (target == "brake") return L.T("Freio", "Brake");
    if (target.StartsWith("b") && int.TryParse(target.Substring(1), out int b)) return L.T("Botão ", "Button ") + b;
    if (target.StartsWith("ax") && int.TryParse(target.Substring(2), out int a)) return L.T("Eixo ", "Axis ") + a;
    if (target == "touchpad") return "Touchpad";
    return Pads.Label(target, pad?.Style ?? PadStyle.Standard);
  }

  // ------------------------------------------------------------------ colours

  static Color Mix(Color a, Color b, float t) =>
      Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
  Color Body => Mix(Theme.Surface2, Theme.Text, Theme.Dark ? 0.07f : 0.04f);
  Color BodyEdge => Mix(Theme.Border, Theme.Text, 0.12f);
  // Dark themes: keys and wells darker than the shell; light themes: a shade of the text over it.
  Color Well => Theme.Dark ? Mix(Theme.Bg, Theme.Surface2, 0.25f) : Mix(Body, Theme.Text, 0.13f);
  Color Key => Theme.Dark ? Mix(Body, Theme.Bg, 0.55f) : Mix(Body, Theme.Text, 0.09f);

  bool Lit(string target) => target == Highlight || target == hover || target == Waiting;

  // ------------------------------------------------------------------ painting

  protected override void OnPaint(PaintEventArgs e) {
    var g = e.Graphics;
    g.Clear(BackColor);
    if (Pad == null) return;
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
    k = Math.Min(Width / W, Height / H);
    ox = (Width - W * k) / 2; oy = (Height - H * k) / 2;
    g.TranslateTransform(ox, oy);
    g.ScaleTransform(k, k);
    parts.Clear();
    var s = Pad.Style;
    if (s == PadStyle.Wheel) DrawWheel(g);
    // A pad of no known model (a generic DualShock-like pad, say) is drawn as an Xbox 360 controller. One SDL cannot
    // map yet keeps its numbered buttons and axes on the big view, where they are mapped by clicking.
    else if (s == PadStyle.Joystick) { if (Mini) DrawXboxLike(g, PadStyle.Xbox360); else DrawRaw(g); }
    else if (Pads.PlayStation(s)) DrawPlayStation(g, s);
    else if (s == PadStyle.JoyCon) DrawJoyCon(g);
    else DrawXboxLike(g, s == PadStyle.Standard ? PadStyle.Xbox360 : s);
    if (!Mini && hover != null) {
      g.ResetTransform();
      string name = PartName(hover, Pad);
      if (hover.StartsWith("b") && WheelWords != null && int.TryParse(hover.Substring(1), out int b) && b < WheelWords.Length && WheelWords[b] != "none")
        name += "  →  " + Pads.WheelWordLabel(WheelWords[b]);
      using (var f = Theme.Semi(9f))
      using (var bg = new SolidBrush(Color.FromArgb(230, Theme.Bg)))
      using (var fg = new SolidBrush(Theme.Text)) {
        var size = g.MeasureString(name, f);
        var r = new RectangleF(8, Height - size.Height - 14, size.Width + 16, size.Height + 6);
        using (var path = Round(r, 6)) g.FillPath(bg, path);
        g.DrawString(name, f, fg, r.X + 8, r.Y + 3);
      }
    }
  }

  // Text in the drawing's units.
  readonly Dictionary<float, Font> fonts = new Dictionary<float, Font>();
  Font UnitFont(float px) {
    if (!fonts.TryGetValue(px, out var f)) fonts[px] = f = new Font(Theme.UI(9f).FontFamily, px, FontStyle.Bold, GraphicsUnit.Pixel);
    return f;
  }
  void Say(Graphics g, string text, float cx, float cy, float px, Color c) {
    if (Mini || string.IsNullOrEmpty(text)) return;
    using (var b = new SolidBrush(c))
    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
      g.DrawString(text, UnitFont(px), b, new RectangleF(cx - 60, cy - px, 120, px * 2), sf);
  }

  static GraphicsPath Round(RectangleF r, float radius) {
    var p = new GraphicsPath();
    float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
    if (d <= 0) { p.AddRectangle(r); return p; }
    p.AddArc(r.X, r.Y, d, d, 180, 90);
    p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
    p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
    p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
    p.CloseFigure();
    return p;
  }

  static GraphicsPath Ellipse(float cx, float cy, float w, float h, float angle) {
    var p = new GraphicsPath();
    p.AddEllipse(cx - w / 2, cy - h / 2, w, h);
    using (var m = new Matrix()) { m.RotateAt(angle, new PointF(cx, cy)); p.Transform(m); }
    return p;
  }

  // The shell: every shape outlined, then all filled, so the outline runs only around the outside; a soft light on top.
  void Shell(Graphics g, IList<GraphicsPath> shapes, IList<Color> tints = null) {
    using (var shadow = new SolidBrush(Color.FromArgb(Theme.Dark ? 70 : 28, 0, 0, 0)))
      foreach (var p in shapes) { var st = g.Save(); g.TranslateTransform(0, 6); g.FillPath(shadow, p); g.Restore(st); }
    using (var edge = new Pen(BodyEdge, 3f))
      foreach (var p in shapes) g.DrawPath(edge, p);
    // one light over the whole shell, so the parts join without a seam
    var r = shapes.Select(p => p.GetBounds()).Aggregate(RectangleF.Union);
    for (int i = 0; i < shapes.Count; ++i) {
      var top = tints != null && tints[i] != Color.Empty ? Mix(Body, tints[i], 0.45f) : Body;
      using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Mix(top, Color.White, Theme.Dark ? 0.06f : 0.25f), top, 90f))
        g.FillPath(b, shapes[i]);
    }
    foreach (var p in shapes) p.Dispose();
  }

  void Part(string target, RectangleF r) { if (target != null) parts.Add(new KeyValuePair<string, RectangleF>(target, r)); }

  void Glow(Graphics g, GraphicsPath p, bool on, bool lit) {
    if (on) using (var pen = new Pen(Color.FromArgb(90, Theme.Accent), 7f)) g.DrawPath(pen, p);
    if (lit) {
      bool blink = Waiting != null && (DateTime.Now.Millisecond / 250) % 2 == 0;
      using (var pen = new Pen(blink ? Color.FromArgb(120, Theme.Accent) : Theme.Accent, 2.6f)) g.DrawPath(pen, p);
    }
  }

  // A round button: lit when pressed, outlined when pointed at in the list or waiting for an input.
  void Button(Graphics g, string target, float cx, float cy, float r, string label = null, Color? labelColor = null, Action<Graphics, float, float, float, Color> mark = null) {
    int b = PadButton.Of(target);
    bool on = b >= 0 && State.Buttons[b] || target == "touchpad" && State.Buttons[PadButton.Touchpad] || target == "misc" && State.Buttons[PadButton.Misc];
    var rect = new RectangleF(cx - r, cy - r, r * 2, r * 2);
    using (var p = new GraphicsPath()) {
      p.AddEllipse(rect);
      using (var fill = new SolidBrush(on ? Theme.Accent : Key)) g.FillPath(fill, p);
      using (var edge = new Pen(Mix(BodyEdge, Theme.Bg, 0.3f), 1.2f)) g.DrawPath(edge, p);
      Glow(g, p, on, Lit(target));
    }
    var lc = on ? Theme.OnAccent : labelColor ?? Theme.Text2;
    if (mark != null) mark(g, cx, cy, r, lc);
    else Say(g, label, cx, cy + 0.5f, r * 1.05f, lc);
    Part(target, rect);
  }

  // A small flat button (Back, Start, Share...).
  void Pill(Graphics g, string target, float cx, float cy, float w, float h, string label = null) {
    int b = PadButton.Of(target);
    bool on = b >= 0 && State.Buttons[b] || target == "misc" && State.Buttons[PadButton.Misc];
    var rect = new RectangleF(cx - w / 2, cy - h / 2, w, h);
    using (var p = Round(rect, Math.Min(w, h) / 2)) {
      using (var fill = new SolidBrush(on ? Theme.Accent : Key)) g.FillPath(fill, p);
      Glow(g, p, on, Lit(target));
    }
    if (label != null) Say(g, label, cx, cy + h / 2 + 9, 9, Theme.Text3);
    Part(target, RectangleF.Inflate(rect, 4, 4));
  }

  void Stick(Graphics g, string side, float cx, float cy) {
    bool left = side == "@left";
    float x = State.Axes[left ? 0 : 2], y = State.Axes[left ? 1 : 3];
    bool pressed = State.Buttons[left ? PadButton.LeftStick : PadButton.RightStick];
    bool lit = Lit(side) || Lit(left ? "leftx" : "rightx") || Lit(left ? "lefty" : "righty") || Lit(left ? "leftstick" : "rightstick");
    const float well = 29, cap = 20, travel = 10;
    using (var p = new GraphicsPath()) {
      p.AddEllipse(cx - well, cy - well, well * 2, well * 2);
      using (var b = new SolidBrush(Well)) g.FillPath(b, p);
      using (var e = new Pen(Mix(BodyEdge, Theme.Bg, 0.4f), 1.2f)) g.DrawPath(e, p);
      Glow(g, p, false, lit);
    }
    // where it points, as a faint line from the centre
    float px = cx + x * travel, py = cy + y * travel;
    if (Math.Abs(x) + Math.Abs(y) > 0.08f)
      using (var pen = new Pen(Color.FromArgb(150, Theme.Accent), 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(pen, cx, cy, cx + x * (well - 4), cy + y * (well - 4));
    using (var sh = new SolidBrush(Color.FromArgb(Theme.Dark ? 90 : 40, 0, 0, 0))) g.FillEllipse(sh, px - cap, py - cap + 3, cap * 2, cap * 2);
    var capRect = new RectangleF(px - cap, py - cap, cap * 2, cap * 2);
    using (var b = new LinearGradientBrush(capRect, pressed ? Theme.Accent : Mix(Body, Color.White, Theme.Dark ? 0.12f : 0.3f), pressed ? Mix(Theme.Accent, Color.Black, 0.2f) : Mix(Body, Theme.Bg, 0.25f), 90f))
      g.FillEllipse(b, capRect);
    using (var e = new Pen(Mix(BodyEdge, Theme.Bg, 0.2f), 1.2f)) g.DrawEllipse(e, capRect);
    using (var ring = new Pen(pressed ? Theme.OnAccent : Mix(Body, Theme.Bg, 0.45f), 1.6f)) g.DrawEllipse(ring, px - cap * 0.62f, py - cap * 0.62f, cap * 1.24f, cap * 1.24f);
    Part(side, new RectangleF(cx - well, cy - well, well * 2, well * 2));
  }

  void DPad(Graphics g, float cx, float cy, float arm = 19, float reach = 26) {
    var arms = new[] { ("dpup", 0f, -1f), ("dpdown", 0f, 1f), ("dpleft", -1f, 0f), ("dpright", 1f, 0f) };
    using (var plate = new SolidBrush(Well)) g.FillEllipse(plate, cx - reach - 8, cy - reach - 8, (reach + 8) * 2, (reach + 8) * 2);
    foreach (var (t, dx, dy) in arms) {
      bool on = State.Buttons[PadButton.Of(t)];
      RectangleF r = dx == 0 ? new RectangleF(cx - arm / 2, dy < 0 ? cy - reach : cy, arm, reach) : new RectangleF(dx < 0 ? cx - reach : cx, cy - arm / 2, reach, arm);
      using (var p = Round(r, 4)) {
        using (var b = new SolidBrush(on ? Theme.Accent : Key)) g.FillPath(b, p);
        Glow(g, p, on, Lit(t));
      }
      // a small arrow
      using (var b = new SolidBrush(on ? Theme.OnAccent : Theme.Text3)) {
        float ax = cx + dx * reach * 0.62f, ay = cy + dy * reach * 0.62f, s = 4.5f;
        var pts = dx == 0 ? new[] { new PointF(ax, ay + dy * s), new PointF(ax - s, ay - dy * s * 0.6f), new PointF(ax + s, ay - dy * s * 0.6f) }
                          : new[] { new PointF(ax + dx * s, ay), new PointF(ax - dx * s * 0.6f, ay - s), new PointF(ax - dx * s * 0.6f, ay + s) };
        g.FillPolygon(b, pts);
      }
      Part(t, r);
    }
  }

  // A trigger behind the shell: fills as it is pulled.
  void Trigger(Graphics g, string target, RectangleF r, string label) {
    float v = Math.Max(0, Math.Min(1, State.Axes[target == "lefttrigger" ? 4 : 5]));
    using (var p = Round(r, 12)) {
      using (var b = new SolidBrush(Key)) g.FillPath(b, p);
      using (var e = new Pen(BodyEdge, 2f)) g.DrawPath(e, p);
      if (v > 0.01f) {
        var st = g.Save();
        g.SetClip(p);
        // the part above the shell rises as the trigger is pulled
        float band = Math.Min(r.Height, 36);
        using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, r.X, r.Y + band * (1 - v), r.Width, band * v + r.Height - band);
        g.Restore(st);
      }
      Glow(g, p, false, Lit(target));
    }
    Say(g, label, r.X + r.Width / 2, r.Y + 13, 10, v > 0.3f ? Theme.OnAccent : Theme.Text3);
    Part(target, r);
  }

  void Bumper(Graphics g, string target, RectangleF r, string label) {
    bool on = State.Buttons[PadButton.Of(target)];
    using (var p = Round(r, r.Height / 2)) {
      using (var b = new SolidBrush(on ? Theme.Accent : Mix(Body, Theme.Bg, 0.3f))) g.FillPath(b, p);
      using (var e = new Pen(BodyEdge, 1.5f)) g.DrawPath(e, p);
      Glow(g, p, on, Lit(target));
    }
    Say(g, label, r.X + r.Width / 2, r.Y + r.Height / 2 + 0.5f, 9.5f, on ? Theme.OnAccent : Theme.Text2);
    Part(target, r);
  }

  // The four face buttons around a centre: south, east, west, north.
  void Face(Graphics g, float cx, float cy, float gap, float r, PadStyle s) {
    var at = new[] { ("a", 0f, 1f), ("b", 1f, 0f), ("x", -1f, 0f), ("y", 0f, -1f) };
    foreach (var (t, dx, dy) in at) {
      float x = cx + dx * gap, y = cy + dy * gap;
      if (Pads.PlayStation(s)) {
        Color c = t == "a" ? Color.FromArgb(124, 166, 255) : t == "b" ? Color.FromArgb(255, 110, 110) : t == "x" ? Color.FromArgb(244, 140, 214) : Color.FromArgb(64, 214, 170);
        Button(g, t, x, y, r, null, c, (gr, bx, by, br, col) => PsMark(gr, t, bx, by, br, col));
      } else if (s == PadStyle.Standard || Pads.Nintendo(s)) {
        string label = Pads.Nintendo(s) ? (t == "a" ? "B" : t == "b" ? "A" : t == "x" ? "Y" : "X") : t.ToUpperInvariant();
        Button(g, t, x, y, r, label, Theme.Text2);
      } else {
        Color c = t == "a" ? Color.FromArgb(76, 196, 92) : t == "b" ? Color.FromArgb(236, 84, 76) : t == "x" ? Color.FromArgb(70, 140, 255) : Color.FromArgb(244, 196, 48);
        Button(g, t, x, y, r, t.ToUpperInvariant(), c);
      }
    }
  }

  static void PsMark(Graphics g, string t, float x, float y, float r, Color c) {
    float s = r * 0.48f;
    using (var pen = new Pen(c, 2.2f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) {
      if (t == "a") { g.DrawLine(pen, x - s, y - s, x + s, y + s); g.DrawLine(pen, x - s, y + s, x + s, y - s); }
      else if (t == "b") g.DrawEllipse(pen, x - s, y - s, s * 2, s * 2);
      else if (t == "x") g.DrawRectangle(pen, x - s * 0.9f, y - s * 0.9f, s * 1.8f, s * 1.8f);
      else g.DrawPolygon(pen, new[] { new PointF(x, y - s * 1.05f), new PointF(x + s * 1.05f, y + s * 0.75f), new PointF(x - s * 1.05f, y + s * 0.75f) });
    }
  }

  static void XboxMark(Graphics g, float x, float y, float r, Color c) {
    using (var pen = new Pen(c, 2f)) {
      g.DrawEllipse(pen, x - r * 0.55f, y - r * 0.55f, r * 1.1f, r * 1.1f);
      g.DrawLine(pen, x - r * 0.38f, y - r * 0.38f, x + r * 0.38f, y + r * 0.38f);
      g.DrawLine(pen, x - r * 0.38f, y + r * 0.38f, x + r * 0.38f, y - r * 0.38f);
    }
  }

  static void HomeMark(Graphics g, float x, float y, float r, Color c) {
    using (var pen = new Pen(c, 1.8f) { LineJoin = LineJoin.Round }) {
      float s = r * 0.5f;
      g.DrawPolygon(pen, new[] { new PointF(x, y - s), new PointF(x + s, y), new PointF(x + s * 0.7f, y), new PointF(x + s * 0.7f, y + s * 0.8f),
                                 new PointF(x - s * 0.7f, y + s * 0.8f), new PointF(x - s * 0.7f, y), new PointF(x - s, y) });
    }
  }

  // ------------------------------------------------------------------ the models

  // A controller's outline as one smooth curve: the right half given as cubic Béziers from the top middle, the left
  // half its mirror (real pads are symmetric).
  static GraphicsPath Silhouette(PointF start, float[] right) {
    var pts = new List<PointF> { start };
    for (int i = 0; i + 1 < right.Length; i += 2) pts.Add(new PointF(right[i], right[i + 1]));
    var all = new List<PointF>(pts);
    for (int i = pts.Count - 2; i >= 0; --i) all.Add(new PointF(2 * start.X - pts[i].X, pts[i].Y));
    var p = new GraphicsPath();
    p.AddBeziers(all.ToArray());
    p.CloseFigure();
    return p;
  }

  // A bumper along the shell's top corner (and its mirror on the left).
  void ShoulderArc(Graphics g, string target, PointF[] curve, string label, bool mirror) {
    var c = mirror ? curve.Select(q => new PointF(W - q.X, q.Y)).Reverse().ToArray() : curve;
    bool on = State.Buttons[PadButton.Of(target)];
    using (var p = new GraphicsPath()) {
      p.AddBezier(c[0], c[1], c[2], c[3]);
      using (var edge = new Pen(BodyEdge, 17f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawPath(edge, p);
      using (var fill = new Pen(on ? Theme.Accent : Mix(Body, Theme.Bg, 0.22f), 14f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawPath(fill, p);
      if (Lit(target)) using (var glow = new Pen(Theme.Accent, 2.6f)) { using (var wide = (GraphicsPath)p.Clone()) { wide.Widen(new Pen(Color.Black, 17f)); g.DrawPath(glow, wide); } }
      var r = p.GetBounds();
      Part(target, RectangleF.Inflate(r, 6, 8));
      var mid = Bez(c, 0.5f);
      Say(g, label, mid.X, mid.Y - 0.5f, 9, on ? Theme.OnAccent : Theme.Text2);
    }
  }

  static PointF Bez(PointF[] c, float t) {
    float u = 1 - t;
    return new PointF(u * u * u * c[0].X + 3 * u * u * t * c[1].X + 3 * u * t * t * c[2].X + t * t * t * c[3].X,
                      u * u * u * c[0].Y + 3 * u * u * t * c[1].Y + 3 * u * t * t * c[2].Y + t * t * t * c[3].Y);
  }

  // Xbox, Switch Pro, a standard pad: left stick high, d-pad low, right stick low, buttons high.
  void DrawXboxLike(Graphics g, PadStyle s) {
    bool nin = Pads.Nintendo(s);
    if (s == PadStyle.JoyConPair) {
      Trigger(g, "lefttrigger", new RectangleF(92, 4, 76, 44), "ZL");
      Trigger(g, "righttrigger", new RectangleF(312, 4, 76, 44), "ZR");
      Shell(g, new[] { Round(new RectangleF(170, 52, 140, 196), 30), Round(new RectangleF(62, 30, 128, 248), 60), Round(new RectangleF(290, 30, 128, 248), 60) },
            new[] { Color.Empty, Color.FromArgb(0, 170, 230), Color.FromArgb(255, 84, 84) });
      Bumper(g, "leftshoulder", new RectangleF(82, 24, 92, 18), "L");
      Bumper(g, "rightshoulder", new RectangleF(306, 24, 92, 18), "R");
      Stick(g, "@left", 126, 102);
      Button(g, "dpup", 126, 164, 11); Button(g, "dpdown", 126, 212, 11); Button(g, "dpleft", 102, 188, 11); Button(g, "dpright", 150, 188, 11);
      Face(g, 354, 102, 24, 12, s);
      Stick(g, "@right", 354, 190);
      Pill(g, "back", 178, 62, 14, 5); Pill(g, "start", 302, 62, 14, 14);
      Button(g, "guide", 314, 240, 10, null, null, HomeMark);
      Pill(g, "misc", 166, 240, 13, 13);
      return;
    }
    Trigger(g, "lefttrigger", new RectangleF(70, 8, 76, 50), Pads.Label("lefttrigger", s));
    Trigger(g, "righttrigger", new RectangleF(334, 8, 76, 50), Pads.Label("righttrigger", s));
    Shell(g, new[] { Silhouette(new PointF(240, 58), new float[] {
        282, 56, 322, 48, 358, 48,
        392, 48, 420, 60, 436, 86,
        452, 112, 460, 150, 466, 190,
        472, 232, 470, 274, 442, 290,
        414, 304, 384, 292, 368, 272,
        350, 248, 334, 216, 304, 208,
        280, 202, 262, 208, 240, 208 }) });
    var bump = new[] { new PointF(306, 53), new PointF(352, 45), new PointF(402, 47), new PointF(425, 74) };
    ShoulderArc(g, "leftshoulder", bump, Pads.Label("leftshoulder", s), true);
    ShoulderArc(g, "rightshoulder", bump, Pads.Label("rightshoulder", s), false);
    Stick(g, "@left", 146, 120);
    DPad(g, 194, 182, 17, 23);
    Stick(g, "@right", 286, 182);
    Face(g, 334, 120, 24, 12.5f, s);
    if (nin) {
      Pill(g, "back", 206, 98, 15, 5, null);
      Pill(g, "start", 274, 98, 13, 13, null);
      Say(g, "+", 274, 98.5f, 12, Theme.Text2);
      Button(g, "guide", 262, 140, 9, null, null, HomeMark);
      Pill(g, "misc", 218, 140, 11, 11);
    } else {
      Pill(g, "back", 208, 124, 15, 10, s == PadStyle.Standard ? "Back" : null);
      Pill(g, "start", 272, 124, 15, 10, s == PadStyle.Standard ? "Start" : null);
      Button(g, "guide", 240, 88, 15, null, null, s == PadStyle.Standard ? (Action<Graphics, float, float, float, Color>)HomeMark : XboxMark);
      if (s == PadStyle.XboxSeries) Pill(g, "misc", 240, 146, 13, 8);
    }
  }

  // PlayStation: d-pad and buttons high, both sticks low in the middle, long grips.
  void DrawPlayStation(Graphics g, PadStyle s) {
    Trigger(g, "lefttrigger", new RectangleF(64, 4, 82, 50), "L2");
    Trigger(g, "righttrigger", new RectangleF(334, 4, 82, 50), "R2");
    Shell(g, new[] { Silhouette(new PointF(240, 48), new float[] {
        290, 48, 330, 44, 366, 44,
        400, 44, 424, 56, 438, 82,
        452, 110, 462, 160, 470, 210,
        478, 256, 470, 290, 446, 294,
        424, 298, 408, 284, 398, 268,
        380, 236, 362, 214, 332, 212,
        296, 212, 270, 220, 240, 220 }) });
    var bump = new[] { new PointF(304, 49), new PointF(350, 41), new PointF(402, 43), new PointF(426, 68) };
    ShoulderArc(g, "leftshoulder", bump, "L1", true);
    ShoulderArc(g, "rightshoulder", bump, "R1", false);
    DPad(g, 128, 122, 17, 23);
    Face(g, 352, 122, 25, 12.5f, s);
    Stick(g, "@left", 194, 190);
    Stick(g, "@right", 286, 190);
    if (s == PadStyle.PS3) {
      Pill(g, "back", 210, 116, 18, 7, "Select");
      Pill(g, "start", 270, 116, 18, 7, "Start");
      Button(g, "guide", 240, 152, 11, "PS", Theme.Text2);
      return;
    }
    // the touchpad, Share/Create and Options beside it, PS button (and the DualSense's mic) below
    var pad = new RectangleF(182, 50, 116, 78);
    bool touch = State.Buttons[PadButton.Touchpad];
    using (var p = Round(pad, 12)) {
      using (var b = new LinearGradientBrush(pad, touch ? Theme.Accent : Mix(Key, Color.White, Theme.Dark ? 0.05f : 0.2f), touch ? Theme.Accent : Key, 90f)) g.FillPath(b, p);
      using (var e = new Pen(BodyEdge, 1.2f)) g.DrawPath(e, p);
      Glow(g, p, touch, Lit("touchpad"));
    }
    Part("touchpad", pad);
    Pill(g, "back", 164, 66, 8, 18);
    Pill(g, "start", 316, 66, 8, 18);
    Button(g, "guide", 240, 158, 10, "PS", Theme.Text2);
    if (s == PadStyle.PS5) Pill(g, "misc", 240, 178, 22, 6);
  }

  // One Joy-Con held sideways.
  void DrawJoyCon(Graphics g) {
    Shell(g, new[] { Round(new RectangleF(70, 90, 340, 130), 65) });
    Bumper(g, "leftshoulder", new RectangleF(150, 82, 70, 14), "SL");
    Bumper(g, "rightshoulder", new RectangleF(260, 82, 70, 14), "SR");
    Stick(g, "@left", 166, 156);
    Face(g, 318, 156, 24, 12, PadStyle.JoyCon);
    Pill(g, "start", 240, 118, 12, 12);
    Button(g, "guide", 240, 196, 9, null, null, HomeMark);
  }

  // A pad SDL does not know: its own buttons and axes, by number (clicking one maps it).
  void DrawRaw(Graphics g) {
    var st = State;
    Say(g, L.T("EIXOS", "AXES"), 30, 16, 10, Theme.Text3);
    int n = Math.Min(st.Raw.Length, 10);
    for (int a = 0; a < n; ++a) {
      float y = 34 + a * 25;
      var r = new RectangleF(52, y, 170, 12);
      Say(g, a.ToString(), 36, y + 6.5f, 10, Theme.Text2);
      using (var p = Round(r, 6)) {
        using (var b = new SolidBrush(Well)) g.FillPath(b, p);
        Glow(g, p, false, Lit("ax" + a));
      }
      float v = st.Raw[a], mid = r.X + r.Width / 2;
      using (var b = new SolidBrush(Theme.Accent)) {
        float x1 = Math.Min(mid, mid + v * r.Width / 2), x2 = Math.Max(mid, mid + v * r.Width / 2);
        g.FillRectangle(b, x1, r.Y + 2, Math.Max(2, x2 - x1), r.Height - 4);
      }
      Part("ax" + a, RectangleF.Inflate(r, 4, 6));
    }
    Say(g, L.T("BOTÕES", "BUTTONS"), 278, 16, 10, Theme.Text3);
    RawButtons(g, 262, 34, 6, 30, 12);
    for (int h = 0; h < st.Hats.Length && h < 2; ++h) HatCross(g, 290 + h * 70, 260, st.Hats[h]);
  }

  void RawButtons(Graphics g, float x0, float y0, int perRow, float step, float r) {
    var st = State;
    for (int b = 0; b < st.RawButtons.Length && b < 32; ++b) {
      float x = x0 + (b % perRow) * step + r, y = y0 + (b / perRow) * step + r;
      bool on = st.RawButtons[b];
      var rect = new RectangleF(x - r, y - r, r * 2, r * 2);
      using (var p = new GraphicsPath()) {
        p.AddEllipse(rect);
        using (var fill = new SolidBrush(on ? Theme.Accent : Key)) g.FillPath(fill, p);
        Glow(g, p, on, Lit("b" + b));
      }
      Say(g, b.ToString(), x, y + 0.5f, r * 0.95f, on ? Theme.OnAccent : Theme.Text2);
      Part("b" + b, rect);
    }
  }

  void HatCross(Graphics g, float cx, float cy, int v) {
    foreach (var (bit, dx, dy) in new[] { (1, 0f, -1f), (4, 0f, 1f), (8, -1f, 0f), (2, 1f, 0f) }) {
      var r = new RectangleF(cx + dx * 13 - 6, cy + dy * 13 - 6, 12, 12);
      using (var p = Round(r, 3))
      using (var b = new SolidBrush((v & bit) != 0 ? Theme.Accent : Key)) g.FillPath(b, p);
    }
  }

  // A wheel that turns as far as the real one, the pedals, what the game is told, and the buttons.
  void DrawWheel(Graphics g) {
    var st = State;
    float raw = SteerAxis < st.Raw.Length ? st.Raw[SteerAxis] : 0;
    float angle = raw * Degrees / 2f;
    const float cx = 138, cy = 128, R = 104, rim = 20;
    // the wheel, turned
    var save = g.Save();
    g.TranslateTransform(cx, cy);
    g.RotateTransform(angle);
    using (var shadow = new SolidBrush(Color.FromArgb(Theme.Dark ? 70 : 28, 0, 0, 0))) {
      var sv = g.Save(); g.RotateTransform(-angle); g.FillEllipse(shadow, -R, -R + 6, R * 2, R * 2); g.Restore(sv);
    }
    // the rim: a leather ring, darker on the inside edge
    using (var ring = new GraphicsPath()) {
      ring.AddEllipse(-R, -R, R * 2, R * 2);
      ring.AddEllipse(-R + rim, -R + rim, (R - rim) * 2, (R - rim) * 2);
      var leather = Mix(Theme.Bg, Theme.Text, Theme.Dark ? 0.1f : 0.25f);
      using (var b = new LinearGradientBrush(new RectangleF(-R, -R, R * 2, R * 2), Mix(leather, Color.White, 0.12f), Mix(leather, Color.Black, 0.25f), 90f)) g.FillPath(b, ring);
      using (var e = new Pen(BodyEdge, 1.6f)) g.DrawPath(e, ring);
      // stitching
      using (var stitch = new Pen(Color.FromArgb(70, Theme.Text), 1f) { DashPattern = new[] { 2f, 3f } })
        g.DrawEllipse(stitch, -R + rim / 2, -R + rim / 2, R * 2 - rim, R * 2 - rim);
    }
    // the centre: a plate across, from 9 to 3 o'clock, and a spoke down to 6
    using (var plate = new GraphicsPath()) {
      float inner = R - rim + 3;
      plate.AddBezier(-inner, -16, -inner * 0.6f, -26, -40, -34, 0, -34);
      plate.AddBezier(0, -34, 40, -34, inner * 0.6f, -26, inner, -16);
      plate.AddLine(inner, -16, inner, 20);
      plate.AddBezier(inner, 20, inner * 0.6f, 26, 34, 30, 22, 46);
      plate.AddLine(22, 46, 14, inner);
      plate.AddLine(14, inner, -14, inner);
      plate.AddLine(-14, inner, -22, 46);
      plate.AddBezier(-22, 46, -34, 30, -inner * 0.6f, 26, -inner, 20);
      plate.CloseFigure();
      using (var b = new LinearGradientBrush(new RectangleF(-R, -40, R * 2, R + 40), Mix(Body, Color.White, Theme.Dark ? 0.08f : 0.28f), Mix(Body, Theme.Bg, 0.2f), 90f)) g.FillPath(b, plate);
      using (var e = new Pen(BodyEdge, 1.6f)) g.DrawPath(e, plate);
    }
    // small buttons on the plate, and the hub
    using (var kb = new SolidBrush(Key)) {
      foreach (var (bx, by) in new[] { (-58f, -6f), (-44f, 10f), (44f, 10f), (58f, -6f) }) g.FillEllipse(kb, bx - 6, by - 6, 12, 12);
    }
    using (var hub = new GraphicsPath()) {
      hub.AddEllipse(-26, -24, 52, 48);
      using (var b = new LinearGradientBrush(new RectangleF(-26, -24, 52, 48), Mix(Key, Color.White, 0.06f), Key, 90f)) g.FillPath(b, hub);
      using (var e = new Pen(BodyEdge, 1.2f)) g.DrawPath(e, hub);
    }
    using (var mark = new SolidBrush(Theme.Accent)) g.FillRectangle(mark, -6, -R + 1, 12, rim - 2);   // the top of the wheel
    g.Restore(save);
    using (var p = new GraphicsPath()) {
      p.AddEllipse(cx - R, cy - R, R * 2, R * 2);
      Glow(g, p, false, Lit("steer"));
    }
    Part("steer", new RectangleF(cx - R, cy - R, R * 2, R * 2));
    Say(g, (angle >= 0 ? "" : "−") + Math.Abs((int)Math.Round(angle)) + "°", cx, cy + 1, 13, Theme.Text);
    // what the game is told
    float game = Pads.ShapeWheel(raw, Deadzone, Sensitivity, Linearity);
    var bar = new RectangleF(cx - 100, 254, 200, 10);
    using (var p = Round(bar, 5)) using (var b = new SolidBrush(Well)) g.FillPath(b, p);
    using (var b = new SolidBrush(Theme.Accent)) {
      float mid = bar.X + bar.Width / 2, x1 = Math.Min(mid, mid + game * bar.Width / 2), x2 = Math.Max(mid, mid + game * bar.Width / 2);
      g.FillRectangle(b, x1, bar.Y + 2, Math.Max(2, x2 - x1), bar.Height - 4);
    }
    using (var pen = new Pen(Theme.Text3, 1.5f)) g.DrawLine(pen, bar.X + bar.Width / 2, bar.Y - 3, bar.X + bar.Width / 2, bar.Bottom + 3);
    Say(g, L.T("o jogo recebe ", "the game gets ") + (int)Math.Round(game * 100) + "%", cx, 280, 10, Theme.Text3);
    // pedals
    Pedal(g, "throttle", ThrottleAxis, 300, L.T("Acel.", "Gas"));
    Pedal(g, "brake", BrakeAxis, 360, L.T("Freio", "Brake"));
    for (int h = 0; h < st.Hats.Length && h < 1; ++h) HatCross(g, 444, 70, st.Hats[h]);
    // buttons
    RawButtons(g, 290, 172, 8, 23, 9.5f);
  }

  void Pedal(Graphics g, string target, int axis, float x, string label) {
    var st = State;
    float raw = axis < st.Raw.Length ? st.Raw[axis] : (PedalsAtMin ? 1 : -1);
    float v = Math.Max(0, Math.Min(1, PedalsAtMin ? (1 - raw) / 2 : (raw + 1) / 2));
    var r = new RectangleF(x, 20, 44, 116);
    using (var p = Round(r, 10)) {
      using (var b = new SolidBrush(Well)) g.FillPath(b, p);
      var save = g.Save();
      g.SetClip(p);
      using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, r.X, r.Bottom - r.Height * v, r.Width, r.Height * v);
      g.Restore(save);
      using (var e = new Pen(BodyEdge, 1.5f)) g.DrawPath(e, p);
      Glow(g, p, false, Lit(target));
    }
    Say(g, (int)Math.Round(v * 100) + "%", x + 22, 34, 10, v > 0.12f ? Theme.OnAccent : Theme.Text3);
    Say(g, label, x + 22, 150, 10, Theme.Text2);
    Part(target, r);
  }

  // ------------------------------------------------------------------ mouse

  string HitTest(Point p) {
    float x = (p.X - ox) / k, y = (p.Y - oy) / k;
    for (int i = parts.Count - 1; i >= 0; --i) if (parts[i].Value.Contains(x, y)) return parts[i].Key;
    return null;
  }

  protected override void OnMouseMove(MouseEventArgs e) {
    base.OnMouseMove(e);
    if (Mini) return;
    string h = HitTest(e.Location);
    if (h == hover) return;
    hover = h;
    Cursor = h != null ? Cursors.Hand : Cursors.Default;
    PartHover?.Invoke(h);
    Invalidate();
  }

  protected override void OnMouseLeave(EventArgs e) {
    base.OnMouseLeave(e);
    if (hover == null) return;
    hover = null;
    PartHover?.Invoke(null);
    Invalidate();
  }

  protected override void OnMouseClick(MouseEventArgs e) {
    base.OnMouseClick(e);
    if (Mini || e.Button != MouseButtons.Left) return;
    string h = HitTest(e.Location);
    if (h != null) PartClick?.Invoke(h, PointToScreen(e.Location));
  }

  protected override void Dispose(bool disposing) {
    if (disposing) foreach (var f in fonts.Values) f.Dispose();
    base.Dispose(disposing);
  }
}

}
