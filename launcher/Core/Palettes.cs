// The launcher's themes: one palette of twenty colours each, shared by the Windows launcher (Theme) and the
// Linux/macOS one (Look). Colours are 0xRRGGBB. "dark" and "light" are written out in full; the others give seven
// colours (accent, background, surface, raised, track, muted, text) and the rest is derived from them.
using System;
using System.Collections.Generic;
using System.Linq;

namespace PortLauncher {

sealed class Palette {
  public string Id, Pt, En;
  public bool Dark;
  public int Bg, Surface, Surface2, Hover, Border, Text, Text2, Text3, Accent, AccentHover, OnAccent,
      Blue, BlueHover, Danger, DangerHover, Disabled, DisabledText, Link, Warn, Selection;
}

static class Palettes {
  public const string System = "system";

  static int Rgb(int r, int g, int b) => (r << 16) | (g << 8) | b;
  static int R(int c) => (c >> 16) & 255;
  static int G(int c) => (c >> 8) & 255;
  static int B(int c) => c & 255;

  // a moved towards b by t (0 = a, 1 = b).
  public static int Mix(int a, int b, double t) =>
      Rgb((int)Math.Round(R(a) + (R(b) - R(a)) * t), (int)Math.Round(G(a) + (G(b) - G(a)) * t), (int)Math.Round(B(a) + (B(b) - B(a)) * t));

  // Relative luminance (WCAG), 0 = black, 1 = white.
  public static double Luminance(int c) {
    double f(int v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
    return 0.2126 * f(R(c)) + 0.7152 * f(G(c)) + 0.0722 * f(B(c));
  }

  public static double Contrast(int a, int b) {
    double la = Luminance(a), lb = Luminance(b);
    return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
  }

  static readonly Palette DarkBase = new Palette {
    Id = "dark", Pt = "Escuro", En = "Dark", Dark = true,
    Bg = Rgb(15, 17, 21), Surface = Rgb(24, 27, 33), Surface2 = Rgb(33, 37, 45), Hover = Rgb(44, 49, 59), Border = Rgb(52, 58, 69),
    Text = Rgb(240, 242, 245), Text2 = Rgb(198, 203, 212), Text3 = Rgb(150, 157, 170),
    Accent = Rgb(70, 184, 110), AccentHover = Rgb(90, 205, 130), OnAccent = Rgb(8, 26, 15),
    Blue = Rgb(64, 122, 230), BlueHover = Rgb(86, 142, 246), Danger = Rgb(226, 92, 84), DangerHover = Rgb(240, 114, 106),
    Disabled = Rgb(40, 44, 52), DisabledText = Rgb(118, 125, 137), Link = Rgb(118, 168, 248), Warn = Rgb(230, 172, 62),
    Selection = Rgb(38, 70, 120),
  };

  static readonly Palette LightBase = new Palette {
    Id = "light", Pt = "Claro", En = "Light", Dark = false,
    Bg = Rgb(241, 243, 247), Surface = 0xFFFFFF, Surface2 = Rgb(240, 242, 246), Hover = Rgb(228, 232, 239), Border = Rgb(214, 219, 228),
    Text = Rgb(20, 23, 29), Text2 = Rgb(62, 69, 81), Text3 = Rgb(102, 110, 124),
    Accent = Rgb(28, 150, 80), AccentHover = Rgb(22, 132, 70), OnAccent = 0xFFFFFF,
    Blue = Rgb(38, 99, 214), BlueHover = Rgb(30, 86, 192), Danger = Rgb(206, 62, 54), DangerHover = Rgb(186, 50, 44),
    Disabled = Rgb(229, 232, 237), DisabledText = Rgb(146, 152, 164), Link = Rgb(30, 96, 210), Warn = Rgb(196, 128, 18),
    Selection = Rgb(206, 224, 250),
  };

  // A palette from seven colours. background / surface / raised are three steps of the same tone, track is the
  // colour of dividers, muted the secondary text.
  public static Palette Make(string id, string pt, string en, bool dark, int accent, int background, int surface, int raised,
                             int track, int muted, int text) {
    var b = dark ? DarkBase : LightBase;
    int inkOnAccent = Mix(0x0F1114, accent, 0.10);   // the text on a button: whichever of near-black and white reads better
    int onAccent = Contrast(inkOnAccent, accent) >= Contrast(0xFFFFFF, accent) ? inkOnAccent : 0xFFFFFF;
    return new Palette {
      Id = id, Pt = pt, En = en, Dark = dark,
      Bg = background, Surface = surface, Surface2 = raised,
      Hover = Mix(raised, text, dark ? 0.10 : 0.08), Border = Mix(raised, track, 0.55),
      Text = text, Text2 = Mix(text, muted, 0.40), Text3 = muted,
      Accent = accent, AccentHover = dark ? Mix(accent, 0xFFFFFF, 0.16) : Mix(accent, 0x000000, 0.12), OnAccent = onAccent,
      Blue = b.Blue, BlueHover = b.BlueHover, Danger = b.Danger, DangerHover = b.DangerHover,
      Disabled = Mix(surface, raised, 0.6), DisabledText = Mix(muted, surface, 0.45),
      Link = Contrast(accent, surface) >= 3 ? accent : b.Link, Warn = b.Warn,
      Selection = Mix(surface, accent, dark ? 0.30 : 0.24),
    };
  }

  static Palette With(Palette p, Action<Palette> change) { change(p); return p; }

  // Every theme after "system", in menu order.
  public static readonly List<Palette> All = new List<Palette> {
    DarkBase,
    LightBase,
    Make("amoled", "Preto (AMOLED)", "Black (AMOLED)", true, 0x63D383, 0x000000, 0x0E0E0F, 0x1A1A1C, 0x2A2A2E, 0x85878C, 0xDCDCDC),
    Make("night", "Noturno (luz quente)", "Night (warm light)", true, 0xE8964A, 0x17130F, 0x211B15, 0x2C241C, 0x40352A, 0x8E7F69, 0xD9C9AE),
    Make("coffee", "Café", "Coffee", true, 0xD4A373, 0x1E1410, 0x2C1E17, 0x3B2A21, 0x6B4F3F, 0xC9B29B, 0xF3E9DC),
    Make("tokyo-night", "Tokyo Night", "Tokyo Night", true, 0x7AA2F7, 0x16161E, 0x1A1B26, 0x292E42, 0x3B4261, 0xA9B1D6, 0xC0CAF5),
    Make("catppuccin-mocha", "Catppuccin Mocha", "Catppuccin Mocha", true, 0xCBA6F7, 0x181825, 0x1E1E2E, 0x313244, 0x45475A, 0xA6ADC8, 0xCDD6F4),
    Make("dracula", "Dracula", "Dracula", true, 0xBD93F9, 0x21222C, 0x282A36, 0x44475A, 0x6272A4, 0x9EA8C7, 0xF8F8F2),
    Make("nord", "Nord", "Nord", true, 0x88C0D0, 0x2E3440, 0x3B4252, 0x434C5E, 0x4C566A, 0xA3B1C6, 0xECEFF4),
    Make("gruvbox", "Gruvbox", "Gruvbox", true, 0xFE8019, 0x282828, 0x32302F, 0x3C3836, 0x504945, 0xA89984, 0xEBDBB2),
    Make("solarized-dark", "Solarized Dark", "Solarized Dark", true, 0xB58900, 0x002B36, 0x073642, 0x0E4552, 0x586E75, 0x93A1A1, 0xFDF6E3),
    Make("synthwave", "Synthwave (anos 80)", "80s synthwave", true, 0xFF4FD8, 0x1A0B2E, 0x261447, 0x341D5C, 0x00E5FF, 0x9D8FD0, 0xF6E8FF),
    Make("neon", "Neon", "Neon", true, 0xFCEE0A, 0x050608, 0x101318, 0x1A1F27, 0x00F0FF, 0x00C2CC, 0xEAF6FF),
    Make("terminal", "Terminal", "Terminal", true, 0x33FF66, 0x020A04, 0x07160B, 0x0D2414, 0x1C5A2E, 0x29B34F, 0xB8FFC8),
    With(Make("contrast", "Alto contraste", "High contrast", true, 0xFFE600, 0x000000, 0x111111, 0x222222, 0xB0B0B0, 0xBDBDBD, 0xFFFFFF),
         p => { p.Link = 0x4DE8FF; p.Text2 = 0xE6E6E6; }),
    Make("sepia", "Sépia", "Sepia", false, 0xB4320C, 0xEADFC6, 0xF4ECD8, 0xE6DABF, 0xC9B994, 0x7D6B57, 0x3B2F24),
    Make("paper", "Papel (E-ink)", "Paper (E-ink)", false, 0x222222, 0xE2E2DE, 0xEDEDEA, 0xDDDDD8, 0xB4B4AE, 0x555555, 0x111111),
    Make("everforest-light", "Everforest Light", "Everforest Light", false, 0x6F8000, 0xF4F0D9, 0xFDF6E3, 0xEFEBD4, 0xBDC3AF, 0x6F7F70, 0x3C474D),
    Make("catppuccin-latte", "Catppuccin Latte", "Catppuccin Latte", false, 0x8839EF, 0xE6E9EF, 0xEFF1F5, 0xDCE0E8, 0xBCC0CC, 0x6C6F85, 0x393C56),
    Make("rose", "Rosé", "Rose", false, 0xD63384, 0xFCE1EC, 0xFFF0F6, 0xF8D5E3, 0xF1A7C5, 0x8C5A70, 0x3A1027),
  };

  public static bool Known(string id) => id == System || All.Any(p => p.Id == id);

  // The palette of a theme id; "system" (or an unknown id) follows the system's dark or light setting.
  public static Palette Resolve(string id, bool systemDark) => All.FirstOrDefault(p => p.Id == id) ?? (systemDark ? DarkBase : LightBase);

  // launcher.ini: "theme" holds the id; "tema" (0 system, 1 dark, 2 light) is what launchers before the extra themes
  // wrote and still read, so it is kept in step with the nearest of the three.
  public static string Saved() {
    string id = Prefs.Text("theme", "");
    if (Known(id)) return id;
    int old = Prefs.Int("tema", 0);
    return old == 1 ? "dark" : old == 2 ? "light" : System;
  }

  public static void Save(string id) {
    if (!Known(id)) id = System;
    Prefs.Set("theme", id);
    Prefs.Set("tema", id == System ? 0 : Resolve(id, true).Dark ? 1 : 2);
  }
}

}
