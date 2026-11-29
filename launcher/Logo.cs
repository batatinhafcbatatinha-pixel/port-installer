// The launcher's mark, drawn in vectors at any size: a rounded square in violet to blue, a disc with a rainbow sheen
// and a play button coming out of it (your disc becomes a game). The sidebar, the window icon, Launcher.exe's icon and
// the Linux/macOS PNG all come from here (`Launcher.exe --logo <folder>` writes the files).
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace PortLauncher {

static class Logo {
  static readonly Color Violet = Color.FromArgb(118, 76, 255), Blue = Color.FromArgb(38, 120, 255), Deep = Color.FromArgb(52, 64, 214);

  public static void Draw(Graphics g, RectangleF box) {
    var state = g.Save();
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.TranslateTransform(box.X, box.Y);
    g.ScaleTransform(box.Width / 256f, box.Height / 256f);

    // The tile.
    var tile = new RectangleF(8, 8, 240, 240);
    using (var path = Round(tile, 58))
    using (var bg = new LinearGradientBrush(tile, Violet, Blue, 135f)) {
      g.FillPath(bg, path);
      using (var glow = new GraphicsPath()) {
        glow.AddEllipse(-60, -80, 280, 260);
        using (var pg = new PathGradientBrush(glow) { CenterColor = Color.FromArgb(70, 255, 255, 255), SurroundColors = new[] { Color.FromArgb(0, 255, 255, 255) } }) {
          var clip = g.Save();
          g.SetClip(path);
          g.FillPath(pg, glow);
          g.Restore(clip);
        }
      }

      // The disc, at the left.
      var c = new PointF(98, 136);
      const float R = 74;
      using (var shadow = new SolidBrush(Color.FromArgb(50, 10, 10, 60))) g.FillEllipse(shadow, c.X - R + 3, c.Y - R + 7, R * 2, R * 2);
      var disc = new RectangleF(c.X - R, c.Y - R, R * 2, R * 2);
      using (var b = new LinearGradientBrush(disc, Color.White, Color.FromArgb(222, 228, 255), 60f)) g.FillEllipse(b, disc);
      // A rainbow sheen, as light on the grooves.
      var sheen = new[] { Color.FromArgb(90, 0, 210, 255), Color.FromArgb(80, 255, 90, 200), Color.FromArgb(80, 255, 210, 60) };
      for (int i = 0; i < 3; ++i) {
        float rr = 58 - i * 9;
        using (var p = new Pen(sheen[i], 7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
          g.DrawArc(p, c.X - rr, c.Y - rr, rr * 2, rr * 2, 200 + i * 12, 58);
      }
      using (var p = new Pen(Color.FromArgb(200, 205, 214, 245), 3f)) g.DrawEllipse(p, c.X - 27, c.Y - 27, 54, 54);
      using (var hole = new SolidBrush(Deep)) g.FillEllipse(hole, c.X - 13, c.Y - 13, 26, 26);

      // The play button over the disc's right side, cut out of it by a ring of the tile's colour.
      using (var tri = new GraphicsPath()) {
        tri.AddPolygon(new[] { new PointF(140, 92), new PointF(140, 184), new PointF(210, 138) });
        using (var cut = new Pen(bg, 34f) { LineJoin = LineJoin.Round }) g.DrawPath(cut, tri);
        g.FillPath(bg, tri);
        using (var soft = new Pen(Color.FromArgb(40, 10, 10, 60), 18f) { LineJoin = LineJoin.Round }) {
          var m = g.Save(); g.TranslateTransform(0, 5); g.DrawPath(soft, tri); g.Restore(m);
        }
        using (var fill = new LinearGradientBrush(new RectangleF(126, 84, 92, 108), Color.White, Color.FromArgb(214, 224, 255), 90f)) {
          using (var edge = new Pen(fill, 14f) { LineJoin = LineJoin.Round }) g.DrawPath(edge, tri);
          g.FillPath(fill, tri);
        }
      }
    }
    g.Restore(state);
  }

  static GraphicsPath Round(RectangleF r, float radius) {
    var p = new GraphicsPath();
    float d = radius * 2;
    p.AddArc(r.X, r.Y, d, d, 180, 90);
    p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
    p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
    p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
    p.CloseFigure();
    return p;
  }

  public static Bitmap Render(int size) {
    var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(b)) { g.Clear(Color.Transparent); Draw(g, new RectangleF(0, 0, size, size)); }
    return b;
  }

  // The window's icon (the exe's own icon is the game's in a single-game kit).
  public static Icon WindowIcon() {
    using (var ms = new MemoryStream()) { WriteIco(ms); ms.Position = 0; return new Icon(ms); }
  }

  // An .ico with PNG images (Windows Vista and later read them) at the usual sizes.
  public static void WriteIco(Stream output) {
    int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
    var images = new byte[sizes.Length][];
    for (int i = 0; i < sizes.Length; ++i)
      using (var bmp = Render(sizes[i])) using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); images[i] = ms.ToArray(); }
    var w = new BinaryWriter(output);
    w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
    int offset = 6 + 16 * sizes.Length;
    for (int i = 0; i < sizes.Length; ++i) {
      w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
      w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
      w.Write(images[i].Length); w.Write(offset);
      offset += images[i].Length;
    }
    foreach (var img in images) w.Write(img);
    w.Flush();
  }

  // --logo <folder>: port-launcher.png (256) and port-launcher.ico.
  public static void WriteFiles(string folder) {
    Directory.CreateDirectory(folder);
    using (var b = Render(256)) b.Save(Path.Combine(folder, "port-launcher.png"), ImageFormat.Png);
    using (var f = File.Create(Path.Combine(folder, "port-launcher.ico"))) WriteIco(f);
  }
}

}
