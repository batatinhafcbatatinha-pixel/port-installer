// A live drawing of a controller on the Controllers page (as launcher/PadView.cs): the sticks move, the buttons and
// triggers light up as the player uses them, and a click on a part maps it. The model is found by the launcher
// (Pads.StyleOf): Xbox 360 / One / Series, DualShock 3 / 4, DualSense, Switch Pro, Joy-Con, a standard pad for the other
// pads SDL knows, the raw buttons and axes of a generic one, and a wheel that turns with the real one, its pedals and
// buttons. Drawn in vectors in the theme's colours, in a 480 x 300 space scaled to the control.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace PortLauncher {

sealed class PadView : Control {
  public Controller Pad;
  public PadState State = new PadState();
  public bool Mini;                    // a player card: no hover, no clicks
  public Color? Back;                  // the background (the page's surface when not given)
  public string Highlight;             // a target to outline (the row under the mouse in the list)
  public string Waiting;               // a target waiting for an input (blinks)
  // Wheels: what the game is told (Pads.ShapeWheel) and which axes are the steering and the pedals.
  public int Deadzone = 2, Sensitivity = 100, Linearity = 100, SteerAxis = 0, ThrottleAxis = 2, BrakeAxis = 3, Degrees = 900;
  public bool PedalsAtMin = true;
  public string[] WheelWords;          // what each wheel button does (labels under the mouse)

  // A part was clicked: its target ("a", "@left" for a stick, "b3" for a raw button, "steer"...) and where (in the view).
  public event Action<string, Point> PartClick;
  public event Action<string> PartHover;

  const double W = 480, H = 300;
  readonly List<KeyValuePair<string, Rect>> parts = new List<KeyValuePair<string, Rect>>();
  string hover;
  double k = 1, ox, oy;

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

  static Color Mix(Color a, Color b, double t) =>
      Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
  static Color Body => Mix(Look.Surface2, Look.Text, Look.Dark ? 0.07 : 0.04);
  static Color BodyEdge => Mix(Look.Border, Look.Text, 0.12);
  // Dark themes: keys and wells darker than the shell; light themes: a shade of the text over it.
  static Color Well => Look.Dark ? Mix(Look.Bg, Look.Surface2, 0.25) : Mix(Body, Look.Text, 0.13);
  static Color Key => Look.Dark ? Mix(Body, Look.Bg, 0.55) : Mix(Body, Look.Text, 0.09);
  static readonly Color White = Colors.White, Black = Colors.Black;

  bool Lit(string target) => target != null && (target == Highlight || target == hover || target == Waiting);

  static IBrush Solid(Color c) => Look.B(c);
  static Pen Stroke(Color c, double w, PenLineCap cap = PenLineCap.Flat, PenLineJoin join = PenLineJoin.Miter) => new Pen(Look.B(c), w, lineCap: cap, lineJoin: join);
  static IBrush Vertical(double top, double bottom, Color a, Color b) {
    var brush = new LinearGradientBrush { StartPoint = new RelativePoint(0, top, RelativeUnit.Absolute), EndPoint = new RelativePoint(0, bottom, RelativeUnit.Absolute) };
    brush.GradientStops.Add(new GradientStop(a, 0));
    brush.GradientStops.Add(new GradientStop(b, 1));
    return brush;
  }

  // ------------------------------------------------------------------ geometry

  static Geometry Round(Rect r, double radius) {
    double rad = Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
    if (rad <= 0) return new RectangleGeometry(r);
    var g = new StreamGeometry();
    using (var c = g.Open()) {
      var s = new Size(rad, rad);
      c.BeginFigure(new Point(r.X + rad, r.Y), true);
      c.LineTo(new Point(r.Right - rad, r.Y));
      c.ArcTo(new Point(r.Right, r.Y + rad), s, 0, false, SweepDirection.Clockwise);
      c.LineTo(new Point(r.Right, r.Bottom - rad));
      c.ArcTo(new Point(r.Right - rad, r.Bottom), s, 0, false, SweepDirection.Clockwise);
      c.LineTo(new Point(r.X + rad, r.Bottom));
      c.ArcTo(new Point(r.X, r.Bottom - rad), s, 0, false, SweepDirection.Clockwise);
      c.LineTo(new Point(r.X, r.Y + rad));
      c.ArcTo(new Point(r.X + rad, r.Y), s, 0, false, SweepDirection.Clockwise);
      c.EndFigure(true);
    }
    return g;
  }

  static Geometry Ellipse(Rect r) => new EllipseGeometry(r);

  static Geometry Polygon(params Point[] pts) {
    var g = new StreamGeometry();
    using (var c = g.Open()) {
      c.BeginFigure(pts[0], true);
      for (int i = 1; i < pts.Length; ++i) c.LineTo(pts[i]);
      c.EndFigure(true);
    }
    return g;
  }

  static Rect Inflate(Rect r, double dx, double dy) => new Rect(r.X - dx, r.Y - dy, r.Width + dx * 2, r.Height + dy * 2);

  // ------------------------------------------------------------------ painting

  DrawingContext g;

  public override void Render(DrawingContext context) {
    g = context;
    g.FillRectangle(Solid(Back ?? Look.Surface), new Rect(Bounds.Size));
    if (Pad == null) return;
    k = Math.Min(Bounds.Width / W, Bounds.Height / H);
    ox = (Bounds.Width - W * k) / 2; oy = (Bounds.Height - H * k) / 2;
    parts.Clear();
    using (g.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation(ox, oy))) {
      var s = Pad.Style;
      if (s == PadStyle.Wheel) DrawWheel();
      else if (s == PadStyle.Joystick) { if (Mini) DrawXboxLike(PadStyle.Xbox360); else DrawRaw(); }   // see the Windows PadView
      else if (Pads.PlayStation(s)) DrawPlayStation(s);
      else if (s == PadStyle.JoyCon) DrawJoyCon();
      else DrawXboxLike(s == PadStyle.Standard ? PadStyle.Xbox360 : s);
    }
    if (!Mini && hover != null) {
      string name = PartName(hover, Pad);
      if (hover.StartsWith("b") && WheelWords != null && int.TryParse(hover.Substring(1), out int b) && b < WheelWords.Length && WheelWords[b] != "none")
        name += "  →  " + Pads.WheelWordLabel(WheelWords[b]);
      var ft = Look.Format(name, Look.Semi, 9, Look.Text);
      var r = new Rect(8, Bounds.Height - ft.Height - 14, ft.WidthIncludingTrailingWhitespace + 16, ft.Height + 6);
      Look.FillRound(g, Look.A(230, Look.Bg), r, 6);
      g.DrawText(ft, new Point(r.X + 8, r.Y + 3));
    }
    g = null;
  }

  // Text in the drawing's units, centred on a point.
  void Say(string text, double cx, double cy, double px, Color c) {
    if (Mini || string.IsNullOrEmpty(text)) return;
    var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Look.UI(FontWeight.Bold), px, Solid(c));
    g.DrawText(ft, new Point(cx - ft.Width / 2, cy - ft.Height / 2));
  }

  // The shell: every shape outlined, then all filled, so the outline runs only around the outside; a soft light on top.
  void Shell(IList<Geometry> shapes, IList<Color?> tints = null) {
    var shadow = Solid(Color.FromArgb((byte)(Look.Dark ? 70 : 28), 0, 0, 0));
    using (g.PushTransform(Matrix.CreateTranslation(0, 6)))
      foreach (var p in shapes) g.DrawGeometry(shadow, null, p);
    var edge = Stroke(BodyEdge, 3);
    foreach (var p in shapes) g.DrawGeometry(null, edge, p);
    // one light over the whole shell, so the parts join without a seam
    var r = shapes.Select(p => p.Bounds).Aggregate((a, b) => a.Union(b));
    for (int i = 0; i < shapes.Count; ++i) {
      var top = tints != null && tints[i] != null ? Mix(Body, tints[i].Value, 0.45) : Body;
      g.DrawGeometry(Vertical(r.Y - 1, r.Bottom + 1, Mix(top, White, Look.Dark ? 0.06 : 0.25), top), null, shapes[i]);
    }
  }

  void Part(string target, Rect r) { if (target != null) parts.Add(new KeyValuePair<string, Rect>(target, r)); }

  void Glow(Geometry p, bool on, bool lit) {
    if (on) g.DrawGeometry(null, Stroke(Look.A(90, Look.Accent), 7), p);
    if (lit) {
      bool blink = Waiting != null && (DateTime.Now.Millisecond / 250) % 2 == 0;
      g.DrawGeometry(null, Stroke(blink ? Look.A(120, Look.Accent) : Look.Accent, 2.6), p);
    }
  }

  delegate void Mark(double x, double y, double r, Color c);

  // A round button: lit when pressed, outlined when pointed at in the list or waiting for an input.
  void Button(string target, double cx, double cy, double r, string label = null, Color? labelColor = null, Mark mark = null) {
    int b = PadButton.Of(target);
    bool on = b >= 0 && State.Buttons[b] || target == "touchpad" && State.Buttons[PadButton.Touchpad] || target == "misc" && State.Buttons[PadButton.Misc];
    var rect = new Rect(cx - r, cy - r, r * 2, r * 2);
    var p = Ellipse(rect);
    g.DrawGeometry(Solid(on ? Look.Accent : Key), Stroke(Mix(BodyEdge, Look.Bg, 0.3), 1.2), p);
    Glow(p, on, Lit(target));
    var lc = on ? Look.OnAccent : labelColor ?? Look.Text2;
    if (mark != null) mark(cx, cy, r, lc);
    else Say(label, cx, cy + 0.5, r * 1.05, lc);
    Part(target, rect);
  }

  // A small flat button (Back, Start, Share...).
  void Pill(string target, double cx, double cy, double w, double h, string label = null) {
    int b = PadButton.Of(target);
    bool on = b >= 0 && State.Buttons[b] || target == "misc" && State.Buttons[PadButton.Misc];
    var rect = new Rect(cx - w / 2, cy - h / 2, w, h);
    var p = Round(rect, Math.Min(w, h) / 2);
    g.DrawGeometry(Solid(on ? Look.Accent : Key), null, p);
    Glow(p, on, Lit(target));
    if (label != null) Say(label, cx, cy + h / 2 + 9, 9, Look.Text3);
    Part(target, Inflate(rect, 4, 4));
  }

  void Stick(string side, double cx, double cy) {
    bool left = side == "@left";
    double x = State.Axes[left ? 0 : 2], y = State.Axes[left ? 1 : 3];
    bool pressed = State.Buttons[left ? PadButton.LeftStick : PadButton.RightStick];
    bool lit = Lit(side) || Lit(left ? "leftx" : "rightx") || Lit(left ? "lefty" : "righty") || Lit(left ? "leftstick" : "rightstick");
    const double well = 29, cap = 20, travel = 10;
    var p = Ellipse(new Rect(cx - well, cy - well, well * 2, well * 2));
    g.DrawGeometry(Solid(Well), Stroke(Mix(BodyEdge, Look.Bg, 0.4), 1.2), p);
    Glow(p, false, lit);
    // where it points, as a faint line from the centre
    double px = cx + x * travel, py = cy + y * travel;
    if (Math.Abs(x) + Math.Abs(y) > 0.08)
      g.DrawLine(Stroke(Look.A(150, Look.Accent), 3, PenLineCap.Round), new Point(cx, cy), new Point(cx + x * (well - 4), cy + y * (well - 4)));
    g.DrawEllipse(Solid(Color.FromArgb((byte)(Look.Dark ? 90 : 40), 0, 0, 0)), null, new Point(px, py + 3), cap, cap);
    var capRect = new Rect(px - cap, py - cap, cap * 2, cap * 2);
    var fill = Vertical(capRect.Y, capRect.Bottom, pressed ? Look.Accent : Mix(Body, White, Look.Dark ? 0.12 : 0.3), pressed ? Mix(Look.Accent, Black, 0.2) : Mix(Body, Look.Bg, 0.25));
    g.DrawEllipse(fill, Stroke(Mix(BodyEdge, Look.Bg, 0.2), 1.2), new Point(px, py), cap, cap);
    g.DrawEllipse(null, Stroke(pressed ? Look.OnAccent : Mix(Body, Look.Bg, 0.45), 1.6), new Point(px, py), cap * 0.62, cap * 0.62);
    Part(side, new Rect(cx - well, cy - well, well * 2, well * 2));
  }

  void DPad(double cx, double cy, double arm = 19, double reach = 26) {
    var arms = new[] { ("dpup", 0.0, -1.0), ("dpdown", 0.0, 1.0), ("dpleft", -1.0, 0.0), ("dpright", 1.0, 0.0) };
    g.DrawEllipse(Solid(Well), null, new Point(cx, cy), reach + 8, reach + 8);
    foreach (var (t, dx, dy) in arms) {
      bool on = State.Buttons[PadButton.Of(t)];
      Rect r = dx == 0 ? new Rect(cx - arm / 2, dy < 0 ? cy - reach : cy, arm, reach) : new Rect(dx < 0 ? cx - reach : cx, cy - arm / 2, reach, arm);
      var p = Round(r, 4);
      g.DrawGeometry(Solid(on ? Look.Accent : Key), null, p);
      Glow(p, on, Lit(t));
      // a small arrow
      double ax = cx + dx * reach * 0.62, ay = cy + dy * reach * 0.62, s = 4.5;
      var pts = dx == 0 ? new[] { new Point(ax, ay + dy * s), new Point(ax - s, ay - dy * s * 0.6), new Point(ax + s, ay - dy * s * 0.6) }
                        : new[] { new Point(ax + dx * s, ay), new Point(ax - dx * s * 0.6, ay - s), new Point(ax - dx * s * 0.6, ay + s) };
      g.DrawGeometry(Solid(on ? Look.OnAccent : Look.Text3), null, Polygon(pts));
      Part(t, r);
    }
  }

  // A trigger behind the shell: fills as it is pulled.
  void Trigger(string target, Rect r, string label) {
    double v = Math.Max(0, Math.Min(1, State.Axes[target == "lefttrigger" ? 4 : 5]));
    var p = Round(r, 12);
    g.DrawGeometry(Solid(Key), Stroke(BodyEdge, 2), p);
    if (v > 0.01) {
      // the part above the shell rises as the trigger is pulled
      double band = Math.Min(r.Height, 36);
      using (g.PushGeometryClip(p))
        g.FillRectangle(Solid(Look.Accent), new Rect(r.X, r.Y + band * (1 - v), r.Width, band * v + r.Height - band));
    }
    Glow(p, false, Lit(target));
    Say(label, r.X + r.Width / 2, r.Y + 13, 10, v > 0.3 ? Look.OnAccent : Look.Text3);
    Part(target, r);
  }

  void Bumper(string target, Rect r, string label) {
    bool on = State.Buttons[PadButton.Of(target)];
    var p = Round(r, r.Height / 2);
    g.DrawGeometry(Solid(on ? Look.Accent : Mix(Body, Look.Bg, 0.3)), Stroke(BodyEdge, 1.5), p);
    Glow(p, on, Lit(target));
    Say(label, r.X + r.Width / 2, r.Y + r.Height / 2 + 0.5, 9.5, on ? Look.OnAccent : Look.Text2);
    Part(target, r);
  }

  // The four face buttons around a centre: south, east, west, north.
  void Face(double cx, double cy, double gap, double r, PadStyle s) {
    var at = new[] { ("a", 0.0, 1.0), ("b", 1.0, 0.0), ("x", -1.0, 0.0), ("y", 0.0, -1.0) };
    foreach (var (t, dx, dy) in at) {
      double x = cx + dx * gap, y = cy + dy * gap;
      if (Pads.PlayStation(s)) {
        Color c = t == "a" ? Color.FromRgb(124, 166, 255) : t == "b" ? Color.FromRgb(255, 110, 110) : t == "x" ? Color.FromRgb(244, 140, 214) : Color.FromRgb(64, 214, 170);
        string face = t;
        Button(t, x, y, r, null, c, (bx, by, br, col) => PsMark(face, bx, by, br, col));
      } else if (s == PadStyle.Standard || Pads.Nintendo(s)) {
        string label = Pads.Nintendo(s) ? (t == "a" ? "B" : t == "b" ? "A" : t == "x" ? "Y" : "X") : t.ToUpperInvariant();
        Button(t, x, y, r, label, Look.Text2);
      } else {
        Color c = t == "a" ? Color.FromRgb(76, 196, 92) : t == "b" ? Color.FromRgb(236, 84, 76) : t == "x" ? Color.FromRgb(70, 140, 255) : Color.FromRgb(244, 196, 48);
        Button(t, x, y, r, t.ToUpperInvariant(), c);
      }
    }
  }

  void PsMark(string t, double x, double y, double r, Color c) {
    double s = r * 0.48;
    var pen = Stroke(c, 2.2, PenLineCap.Round, PenLineJoin.Round);
    if (t == "a") { g.DrawLine(pen, new Point(x - s, y - s), new Point(x + s, y + s)); g.DrawLine(pen, new Point(x - s, y + s), new Point(x + s, y - s)); }
    else if (t == "b") g.DrawEllipse(null, pen, new Point(x, y), s, s);
    else if (t == "x") g.DrawRectangle(null, pen, new Rect(x - s * 0.9, y - s * 0.9, s * 1.8, s * 1.8));
    else g.DrawGeometry(null, pen, Polygon(new Point(x, y - s * 1.05), new Point(x + s * 1.05, y + s * 0.75), new Point(x - s * 1.05, y + s * 0.75)));
  }

  void XboxMark(double x, double y, double r, Color c) {
    var pen = Stroke(c, 2);
    g.DrawEllipse(null, pen, new Point(x, y), r * 0.55, r * 0.55);
    g.DrawLine(pen, new Point(x - r * 0.38, y - r * 0.38), new Point(x + r * 0.38, y + r * 0.38));
    g.DrawLine(pen, new Point(x - r * 0.38, y + r * 0.38), new Point(x + r * 0.38, y - r * 0.38));
  }

  void HomeMark(double x, double y, double r, Color c) {
    double s = r * 0.5;
    g.DrawGeometry(null, Stroke(c, 1.8, PenLineCap.Flat, PenLineJoin.Round),
                   Polygon(new Point(x, y - s), new Point(x + s, y), new Point(x + s * 0.7, y), new Point(x + s * 0.7, y + s * 0.8),
                           new Point(x - s * 0.7, y + s * 0.8), new Point(x - s * 0.7, y), new Point(x - s, y)));
  }

  // ------------------------------------------------------------------ the models

  // A controller's outline as one smooth curve: the right half given as cubic Béziers from the top middle, the left
  // half its mirror (real pads are symmetric).
  static Geometry Silhouette(Point start, double[] right) {
    var pts = new List<Point> { start };
    for (int i = 0; i + 1 < right.Length; i += 2) pts.Add(new Point(right[i], right[i + 1]));
    var all = new List<Point>(pts);
    for (int i = pts.Count - 2; i >= 0; --i) all.Add(new Point(2 * start.X - pts[i].X, pts[i].Y));
    var geo = new StreamGeometry();
    using (var c = geo.Open()) {
      c.BeginFigure(all[0], true);
      for (int i = 1; i + 2 < all.Count; i += 3) c.CubicBezierTo(all[i], all[i + 1], all[i + 2]);
      c.EndFigure(true);
    }
    return geo;
  }

  // A bumper along the shell's top corner (and its mirror on the left).
  void ShoulderArc(string target, Point[] curve, string label, bool mirror) {
    var c = mirror ? curve.Select(q => new Point(W - q.X, q.Y)).Reverse().ToArray() : curve;
    bool on = State.Buttons[PadButton.Of(target)];
    var p = new StreamGeometry();
    using (var ctx = p.Open()) { ctx.BeginFigure(c[0], false); ctx.CubicBezierTo(c[1], c[2], c[3]); ctx.EndFigure(false); }
    // pointed at: an accent line around the band (a wider stroke under it)
    if (Lit(target)) g.DrawGeometry(null, Stroke(Look.Accent, 22.2, PenLineCap.Round), p);
    g.DrawGeometry(null, Stroke(BodyEdge, 17, PenLineCap.Round), p);
    g.DrawGeometry(null, Stroke(on ? Look.Accent : Mix(Body, Look.Bg, 0.22), 14, PenLineCap.Round), p);
    var xs = c.Select(q => q.X); var ys = c.Select(q => q.Y);
    var r = new Rect(xs.Min(), ys.Min(), xs.Max() - xs.Min(), ys.Max() - ys.Min());
    Part(target, Inflate(r, 6, 8));
    var mid = Bez(c, 0.5);
    Say(label, mid.X, mid.Y - 0.5, 9, on ? Look.OnAccent : Look.Text2);
  }

  static Point Bez(Point[] c, double t) {
    double u = 1 - t;
    return new Point(u * u * u * c[0].X + 3 * u * u * t * c[1].X + 3 * u * t * t * c[2].X + t * t * t * c[3].X,
                     u * u * u * c[0].Y + 3 * u * u * t * c[1].Y + 3 * u * t * t * c[2].Y + t * t * t * c[3].Y);
  }

  // Xbox, Switch Pro, a standard pad: left stick high, d-pad low, right stick low, buttons high.
  void DrawXboxLike(PadStyle s) {
    bool nin = Pads.Nintendo(s);
    if (s == PadStyle.JoyConPair) {
      Trigger("lefttrigger", new Rect(92, 4, 76, 44), "ZL");
      Trigger("righttrigger", new Rect(312, 4, 76, 44), "ZR");
      Shell(new[] { Round(new Rect(170, 52, 140, 196), 30), Round(new Rect(62, 30, 128, 248), 60), Round(new Rect(290, 30, 128, 248), 60) },
            new Color?[] { null, Color.FromRgb(0, 170, 230), Color.FromRgb(255, 84, 84) });
      Bumper("leftshoulder", new Rect(82, 24, 92, 18), "L");
      Bumper("rightshoulder", new Rect(306, 24, 92, 18), "R");
      Stick("@left", 126, 102);
      Button("dpup", 126, 164, 11); Button("dpdown", 126, 212, 11); Button("dpleft", 102, 188, 11); Button("dpright", 150, 188, 11);
      Face(354, 102, 24, 12, s);
      Stick("@right", 354, 190);
      Pill("back", 178, 62, 14, 5); Pill("start", 302, 62, 14, 14);
      Button("guide", 314, 240, 10, null, null, HomeMark);
      Pill("misc", 166, 240, 13, 13);
      return;
    }
    Trigger("lefttrigger", new Rect(70, 8, 76, 50), Pads.Label("lefttrigger", s));
    Trigger("righttrigger", new Rect(334, 8, 76, 50), Pads.Label("righttrigger", s));
    Shell(new[] { Silhouette(new Point(240, 58), new double[] {
        282, 56, 322, 48, 358, 48,
        392, 48, 420, 60, 436, 86,
        452, 112, 460, 150, 466, 190,
        472, 232, 470, 274, 442, 290,
        414, 304, 384, 292, 368, 272,
        350, 248, 334, 216, 304, 208,
        280, 202, 262, 208, 240, 208 }) });
    var bump = new[] { new Point(306, 53), new Point(352, 45), new Point(402, 47), new Point(425, 74) };
    ShoulderArc("leftshoulder", bump, Pads.Label("leftshoulder", s), true);
    ShoulderArc("rightshoulder", bump, Pads.Label("rightshoulder", s), false);
    Stick("@left", 146, 120);
    DPad(194, 182, 17, 23);
    Stick("@right", 286, 182);
    Face(334, 120, 24, 12.5, s);
    if (nin) {
      Pill("back", 206, 98, 15, 5, null);
      Pill("start", 274, 98, 13, 13, null);
      Say("+", 274, 98.5, 12, Look.Text2);
      Button("guide", 262, 140, 9, null, null, HomeMark);
      Pill("misc", 218, 140, 11, 11);
    } else {
      Pill("back", 208, 124, 15, 10, s == PadStyle.Standard ? "Back" : null);
      Pill("start", 272, 124, 15, 10, s == PadStyle.Standard ? "Start" : null);
      Button("guide", 240, 88, 15, null, null, s == PadStyle.Standard ? (Mark)HomeMark : XboxMark);
      if (s == PadStyle.XboxSeries) Pill("misc", 240, 146, 13, 8);
    }
  }

  // PlayStation: d-pad and buttons high, both sticks low in the middle, long grips.
  void DrawPlayStation(PadStyle s) {
    Trigger("lefttrigger", new Rect(64, 4, 82, 50), "L2");
    Trigger("righttrigger", new Rect(334, 4, 82, 50), "R2");
    Shell(new[] { Silhouette(new Point(240, 48), new double[] {
        290, 48, 330, 44, 366, 44,
        400, 44, 424, 56, 438, 82,
        452, 110, 462, 160, 470, 210,
        478, 256, 470, 290, 446, 294,
        424, 298, 408, 284, 398, 268,
        380, 236, 362, 214, 332, 212,
        296, 212, 270, 220, 240, 220 }) });
    var bump = new[] { new Point(304, 49), new Point(350, 41), new Point(402, 43), new Point(426, 68) };
    ShoulderArc("leftshoulder", bump, "L1", true);
    ShoulderArc("rightshoulder", bump, "R1", false);
    DPad(128, 122, 17, 23);
    Face(352, 122, 25, 12.5, s);
    Stick("@left", 194, 190);
    Stick("@right", 286, 190);
    if (s == PadStyle.PS3) {
      Pill("back", 210, 116, 18, 7, "Select");
      Pill("start", 270, 116, 18, 7, "Start");
      Button("guide", 240, 152, 11, "PS", Look.Text2);
      return;
    }
    // the touchpad, Share/Create and Options beside it, PS button (and the DualSense's mic) below
    var pad = new Rect(182, 50, 116, 78);
    bool touch = State.Buttons[PadButton.Touchpad];
    var p = Round(pad, 12);
    g.DrawGeometry(Vertical(pad.Y, pad.Bottom, touch ? Look.Accent : Mix(Key, White, Look.Dark ? 0.05 : 0.2), touch ? Look.Accent : Key), Stroke(BodyEdge, 1.2), p);
    Glow(p, touch, Lit("touchpad"));
    Part("touchpad", pad);
    Pill("back", 164, 66, 8, 18);
    Pill("start", 316, 66, 8, 18);
    Button("guide", 240, 158, 10, "PS", Look.Text2);
    if (s == PadStyle.PS5) Pill("misc", 240, 178, 22, 6);
  }

  // One Joy-Con held sideways.
  void DrawJoyCon() {
    Shell(new[] { Round(new Rect(70, 90, 340, 130), 65) });
    Bumper("leftshoulder", new Rect(150, 82, 70, 14), "SL");
    Bumper("rightshoulder", new Rect(260, 82, 70, 14), "SR");
    Stick("@left", 166, 156);
    Face(318, 156, 24, 12, PadStyle.JoyCon);
    Pill("start", 240, 118, 12, 12);
    Button("guide", 240, 196, 9, null, null, HomeMark);
  }

  // A pad SDL does not know: its own buttons and axes, by number (clicking one maps it).
  void DrawRaw() {
    var st = State;
    Say(L.T("EIXOS", "AXES"), 30, 16, 10, Look.Text3);
    int n = Math.Min(st.Raw.Length, 10);
    for (int a = 0; a < n; ++a) {
      double y = 34 + a * 25;
      var r = new Rect(52, y, 170, 12);
      Say(a.ToString(), 36, y + 6.5, 10, Look.Text2);
      var p = Round(r, 6);
      g.DrawGeometry(Solid(Well), null, p);
      Glow(p, false, Lit("ax" + a));
      double v = st.Raw[a], mid = r.X + r.Width / 2;
      double x1 = Math.Min(mid, mid + v * r.Width / 2), x2 = Math.Max(mid, mid + v * r.Width / 2);
      g.FillRectangle(Solid(Look.Accent), new Rect(x1, r.Y + 2, Math.Max(2, x2 - x1), r.Height - 4));
      Part("ax" + a, Inflate(r, 4, 6));
    }
    Say(L.T("BOTÕES", "BUTTONS"), 278, 16, 10, Look.Text3);
    RawButtons(262, 34, 6, 30, 12);
    for (int h = 0; h < st.Hats.Length && h < 2; ++h) HatCross(290 + h * 70, 260, st.Hats[h]);
  }

  void RawButtons(double x0, double y0, int perRow, double step, double r) {
    var st = State;
    for (int b = 0; b < st.RawButtons.Length && b < 32; ++b) {
      double x = x0 + (b % perRow) * step + r, y = y0 + (b / perRow) * step + r;
      bool on = st.RawButtons[b];
      var rect = new Rect(x - r, y - r, r * 2, r * 2);
      var p = Ellipse(rect);
      g.DrawGeometry(Solid(on ? Look.Accent : Key), null, p);
      Glow(p, on, Lit("b" + b));
      Say(b.ToString(), x, y + 0.5, r * 0.95, on ? Look.OnAccent : Look.Text2);
      Part("b" + b, rect);
    }
  }

  void HatCross(double cx, double cy, int v) {
    foreach (var (bit, dx, dy) in new[] { (1, 0.0, -1.0), (4, 0.0, 1.0), (8, -1.0, 0.0), (2, 1.0, 0.0) })
      g.DrawGeometry(Solid((v & bit) != 0 ? Look.Accent : Key), null, Round(new Rect(cx + dx * 13 - 6, cy + dy * 13 - 6, 12, 12), 3));
  }

  // A wheel that turns as far as the real one, the pedals, what the game is told, and the buttons.
  void DrawWheel() {
    var st = State;
    double raw = SteerAxis < st.Raw.Length ? st.Raw[SteerAxis] : 0;
    double angle = raw * Degrees / 2.0;
    const double cx = 138, cy = 128, R = 104, rim = 20;
    g.DrawEllipse(Solid(Color.FromArgb((byte)(Look.Dark ? 70 : 28), 0, 0, 0)), null, new Point(cx, cy + 6), R, R);
    // the wheel, turned
    using (g.PushTransform(Matrix.CreateRotation(angle * Math.PI / 180) * Matrix.CreateTranslation(cx, cy))) {
      // the rim: a leather ring, darker on the inside edge
      var ring = new GeometryGroup { FillRule = FillRule.EvenOdd };
      ring.Children.Add(new EllipseGeometry(new Rect(-R, -R, R * 2, R * 2)));
      ring.Children.Add(new EllipseGeometry(new Rect(-R + rim, -R + rim, (R - rim) * 2, (R - rim) * 2)));
      var leather = Mix(Look.Bg, Look.Text, Look.Dark ? 0.1 : 0.25);
      g.DrawGeometry(Vertical(-R, R, Mix(leather, White, 0.12), Mix(leather, Black, 0.25)), Stroke(BodyEdge, 1.6), ring);
      // stitching
      g.DrawEllipse(null, new Pen(Solid(Look.A(70, Look.Text)), 1, new DashStyle(new double[] { 2, 3 }, 0)), new Point(0, 0), R - rim / 2, R - rim / 2);
      // the centre: a plate across, from 9 to 3 o'clock, and a spoke down to 6
      double inner = R - rim + 3;
      var plate = new StreamGeometry();
      using (var c = plate.Open()) {
        c.BeginFigure(new Point(-inner, -16), true);
        c.CubicBezierTo(new Point(-inner * 0.6, -26), new Point(-40, -34), new Point(0, -34));
        c.CubicBezierTo(new Point(40, -34), new Point(inner * 0.6, -26), new Point(inner, -16));
        c.LineTo(new Point(inner, 20));
        c.CubicBezierTo(new Point(inner * 0.6, 26), new Point(34, 30), new Point(22, 46));
        c.LineTo(new Point(14, inner));
        c.LineTo(new Point(-14, inner));
        c.LineTo(new Point(-22, 46));
        c.CubicBezierTo(new Point(-34, 30), new Point(-inner * 0.6, 26), new Point(-inner, 20));
        c.EndFigure(true);
      }
      g.DrawGeometry(Vertical(-40, R, Mix(Body, White, Look.Dark ? 0.08 : 0.28), Mix(Body, Look.Bg, 0.2)), Stroke(BodyEdge, 1.6), plate);
      // small buttons on the plate, and the hub
      foreach (var (bx, by) in new[] { (-58.0, -6.0), (-44.0, 10.0), (44.0, 10.0), (58.0, -6.0) }) g.DrawEllipse(Solid(Key), null, new Point(bx, by), 6, 6);
      g.DrawEllipse(Vertical(-24, 24, Mix(Key, White, 0.06), Key), Stroke(BodyEdge, 1.2), new Point(0, 0), 26, 24);
      g.FillRectangle(Solid(Look.Accent), new Rect(-6, -R + 1, 12, rim - 2));   // the top of the wheel
    }
    Glow(Ellipse(new Rect(cx - R, cy - R, R * 2, R * 2)), false, Lit("steer"));
    Part("steer", new Rect(cx - R, cy - R, R * 2, R * 2));
    Say((angle >= 0 ? "" : "−") + Math.Abs((int)Math.Round(angle)) + "°", cx, cy + 1, 13, Look.Text);
    // what the game is told
    double game = Pads.ShapeWheel((float)raw, Deadzone, Sensitivity, Linearity);
    var bar = new Rect(cx - 100, 254, 200, 10);
    g.DrawGeometry(Solid(Well), null, Round(bar, 5));
    double mid = bar.X + bar.Width / 2, x1 = Math.Min(mid, mid + game * bar.Width / 2), x2 = Math.Max(mid, mid + game * bar.Width / 2);
    g.FillRectangle(Solid(Look.Accent), new Rect(x1, bar.Y + 2, Math.Max(2, x2 - x1), bar.Height - 4));
    g.DrawLine(Stroke(Look.Text3, 1.5), new Point(mid, bar.Y - 3), new Point(mid, bar.Bottom + 3));
    Say(L.T("o jogo recebe ", "the game gets ") + (int)Math.Round(game * 100) + "%", cx, 280, 10, Look.Text3);
    // pedals
    Pedal("throttle", ThrottleAxis, 300, L.T("Acel.", "Gas"));
    Pedal("brake", BrakeAxis, 360, L.T("Freio", "Brake"));
    for (int h = 0; h < st.Hats.Length && h < 1; ++h) HatCross(444, 70, st.Hats[h]);
    // buttons
    RawButtons(290, 172, 8, 23, 9.5);
  }

  void Pedal(string target, int axis, double x, string label) {
    var st = State;
    double raw = axis < st.Raw.Length ? st.Raw[axis] : (PedalsAtMin ? 1 : -1);
    double v = Math.Max(0, Math.Min(1, PedalsAtMin ? (1 - raw) / 2 : (raw + 1) / 2));
    var r = new Rect(x, 20, 44, 116);
    var p = Round(r, 10);
    g.DrawGeometry(Solid(Well), null, p);
    using (g.PushGeometryClip(p)) g.FillRectangle(Solid(Look.Accent), new Rect(r.X, r.Bottom - r.Height * v, r.Width, r.Height * v));
    g.DrawGeometry(null, Stroke(BodyEdge, 1.5), p);
    Glow(p, false, Lit(target));
    Say((int)Math.Round(v * 100) + "%", x + 22, 34, 10, v > 0.12 ? Look.OnAccent : Look.Text3);
    Say(label, x + 22, 150, 10, Look.Text2);
    Part(target, r);
  }

  // ------------------------------------------------------------------ mouse

  string HitTest(Point p) {
    double x = (p.X - ox) / k, y = (p.Y - oy) / k;
    for (int i = parts.Count - 1; i >= 0; --i) if (parts[i].Value.Contains(new Point(x, y))) return parts[i].Key;
    return null;
  }

  protected override void OnPointerMoved(PointerEventArgs e) {
    base.OnPointerMoved(e);
    if (Mini) return;
    string h = HitTest(e.GetPosition(this));
    if (h == hover) return;
    hover = h;
    Cursor = h != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
    PartHover?.Invoke(h);
    InvalidateVisual();
  }

  protected override void OnPointerExited(PointerEventArgs e) {
    base.OnPointerExited(e);
    if (hover == null) return;
    hover = null;
    PartHover?.Invoke(null);
    InvalidateVisual();
  }

  protected override void OnPointerReleased(PointerReleasedEventArgs e) {
    base.OnPointerReleased(e);
    if (Mini || e.InitialPressMouseButton != MouseButton.Left) return;
    var at = e.GetPosition(this);
    string h = HitTest(at);
    if (h != null) PartClick?.Invoke(h, at);
  }
}

}
