// The game library: the folders the player added, the discs found in them (with a cache so a rescan only
// reads new or changed images) and each game's cover picture (the player's own, the disc's icon, or one
// downloaded from a cover site such as PCSX2 uses; else the list draws a tile from the name).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PortLauncher {

// Launcher preferences (%APPDATA%\port-launcher\launcher.ini) and its caches (%LOCALAPPDATA%\port-launcher);
// Linux: ~/.config/port-launcher and ~/.cache/port-launcher; macOS: ~/Library/Application Support and ~/Library/Caches.
static class Prefs {
  // PORT_LAUNCHER_HOME (test aid) keeps preferences and caches in another folder.
  static string Home => Environment.GetEnvironmentVariable("PORT_LAUNCHER_HOME");
  public static string Dir => Home ?? Path.Combine(OS.ConfigRoot, "port-launcher");
  public static string Cache => Home != null ? Path.Combine(Home, "cache") : Path.Combine(OS.CacheRoot, "port-launcher");
  static string File => Path.Combine(Dir, "launcher.ini");
  public static int Int(string key, int def) { try { return Ini.Get(File, "launcher", key, def); } catch (Exception) { return def; } }
  public static bool Bool(string key, bool def) => Int(key, def ? 1 : 0) != 0;
  public static string Text(string key, string def) { try { string v = Ini.GetText(File, "launcher", key); return v.Length > 0 ? v : def; } catch (Exception) { return def; } }
  public static void Set(string key, int value) { try { Directory.CreateDirectory(Dir); Ini.Put(File, "launcher", key, value); } catch (Exception) { } }
  public static void Set(string key, bool value) => Set(key, value ? 1 : 0);
  public static void Set(string key, string value) { try { Directory.CreateDirectory(Dir); Ini.PutText(File, "launcher", key, value); } catch (Exception) { } }
}

// The folders scanned for disc images, shared by every recompiler on this PC.
static class GameFolders {
  static string FileName => Path.Combine(Prefs.Dir, "game-folders.txt");

  public static List<string> Load() {
    try {
      if (!File.Exists(FileName)) return new List<string>();
      return File.ReadAllLines(FileName).Select(l => l.Trim()).Where(l => l.Length > 0)
                 .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    } catch (Exception) { return new List<string>(); }
  }

  public static void Save(IEnumerable<string> folders) {
    Directory.CreateDirectory(Prefs.Dir);
    File.WriteAllLines(FileName, folders.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
  }

  // Adds the folders not in the list yet; returns how many were new.
  public static int Add(IEnumerable<string> folders) {
    var list = Load();
    int added = 0;
    foreach (string f in folders) {
      char sep = Path.DirectorySeparatorChar;
      string full = Path.GetFullPath(f).TrimEnd(sep);
      if (full.Length == 2 && full[1] == ':') full += "\\";
      if (full.Length == 0) full = "/";
      var cmp = OS.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
      if (list.Any(x => string.Equals(x.TrimEnd(sep), full.TrimEnd(sep), cmp))) continue;
      list.Add(full);
      ++added;
    }
    if (added > 0) Save(list);
    return added;
  }
}

// Cover pictures: which file to show for each game (each window makes its own small bitmap of it).
static class Covers {
  public const string DefaultPs2Url = "https://raw.githubusercontent.com/xlenore/ps2-covers/main/covers/default/{serial}.jpg";
  // Xbox 360: the box art of the Xbox Marketplace, by title id.
  public const string X360Url = "http://download.xbox.com/content/images/66acd000-77fe-1000-9115-d802{serial_lower}/1033/boxartlg.jpg";
  // Original Xbox: MobCat's list of every game (github.com/MobCat/MobCats-original-xbox-game-list), see MobCatCover.
  public const string XboxUrl = "mobcat:{serial}";
  // The front of a DVD case over its height; a wider picture is a scan of the whole case and is cut to its right part.
  public const float FrontAspect = 0.70f;

  // Where a console's covers come from when its recompiler's launcher.json names none ("cover_url").
  public static string UrlFor(string console, Recomp recomp) =>
      recomp?.CoverUrl ?? (console == "ps2" ? DefaultPs2Url : console == "x360" ? X360Url : console == "xbox" ? XboxUrl : null);

  // An original Xbox title id (4541007B) is a publisher (the first two bytes as letters: EA) and a game number
  // (0x007B = 123); MobCat names a cover <publisher><number><version><region>.jpg (EA12302A.jpg), one folder per
  // publisher. The folder's list is read once a month; the American cover comes first, then the European, then any.
  // Null when the list has none for the game; throws when the list could not be read (tried again next time).
  static string MobCatCover(string titleId) {
    if (titleId == null || !Regex.IsMatch(titleId, "^[0-9A-Fa-f]{8}$")) return null;
    string pub = "" + (char)Convert.ToByte(titleId.Substring(0, 2), 16) + (char)Convert.ToByte(titleId.Substring(2, 2), 16);
    if (!Regex.IsMatch(pub, "^[A-Z0-9]{2}$")) return null;
    string prefix = pub + Convert.ToInt32(titleId.Substring(4), 16).ToString("D3");
    string listFile = Path.Combine(CacheDir, "mobcat-" + pub + ".txt");
    string[] names;
    if (File.Exists(listFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(listFile) < TimeSpan.FromDays(30)) names = File.ReadAllLines(listFile);
    else {
      try {
        using (var web = new WebClient()) {
          web.Headers[HttpRequestHeader.UserAgent] = "port-launcher";
          web.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
          var list = Json.Parse(web.DownloadString("https://api.github.com/repos/MobCat/MobCats-original-xbox-game-list/contents/cover/" + pub)) as System.Collections.IEnumerable;
          names = (list ?? new object[0]).Cast<object>().OfType<IDictionary<string, object>>()
                  .Select(d => d.TryGetValue("name", out var n) ? Convert.ToString(n) : null).Where(n => n != null).ToArray();
        }
      } catch (WebException ex) when ((ex.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound) { names = new string[0]; }
      Directory.CreateDirectory(CacheDir);
      File.WriteAllLines(listFile, names);
    }
    string best = names.Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && n.Length == prefix.Length + 7)
                       .OrderBy(n => "AEJ".IndexOf(char.ToUpperInvariant(n[prefix.Length + 2])) is int i && i >= 0 ? i : 9).ThenBy(n => n)
                       .FirstOrDefault();
    return best == null ? null : "https://raw.githubusercontent.com/MobCat/MobCats-original-xbox-game-list/main/cover/" + pub + "/" + best;
  }

  static string CacheDir => Path.Combine(Prefs.Cache, "covers");
  static string CustomDir => Path.Combine(Prefs.Dir, "covers");
  static readonly string[] Exts = { ".png", ".jpg", ".jpeg" };

  // SLUS_123.45 -> SLUS-12345; ULUS-12345 stays.
  public static string Serial(string label) {
    if (string.IsNullOrEmpty(label)) return null;
    var m = Regex.Match(label, @"^([A-Z]{4})[_-]?(\d{3})\.?(\d{2})", RegexOptions.IgnoreCase);
    return m.Success ? (m.Groups[1].Value + "-" + m.Groups[2].Value + m.Groups[3].Value).ToUpperInvariant() : null;
  }

  static string SafeName(string key) => Regex.Replace(key, @"[^A-Za-z0-9._-]", "_");

  public static string CustomFile(string key) {
    foreach (string ext in Exts) { string f = Path.Combine(CustomDir, SafeName(key) + ext); if (File.Exists(f)) return f; }
    return null;
  }

  public static void SetCustom(string key, string image) {
    ClearCustom(key);
    Directory.CreateDirectory(CustomDir);
    string ext = Path.GetExtension(image).ToLowerInvariant();
    File.Copy(image, Path.Combine(CustomDir, SafeName(key) + (ext == ".png" ? ".png" : ".jpg")), true);
  }

  public static void ClearCustom(string key) {
    foreach (string ext in Exts) { try { File.Delete(Path.Combine(CustomDir, SafeName(key) + ext)); } catch (Exception) { } }
  }

  // The best picture for a game (slow: reads the disc or the network; call it off the UI thread). thumb turns a file into
  // the window's bitmap (null when it is not a readable picture: the next candidate is tried).
  public static T Find<T>(string key, string serial, string gameDir, string disc, string urlTemplate, bool online, Func<string, T> thumb) where T : class {
    var Thumb = thumb;
    var files = new List<string> { CustomFile(key) };
    if (gameDir != null) foreach (string ext in Exts) files.Add(Path.Combine(gameDir, "cover" + ext));
    if (serial != null) foreach (string ext in Exts) files.Add(Path.Combine(CacheDir, SafeName(serial) + ext));
    files.Add(Path.Combine(CacheDir, SafeName(key) + ".png"));
    if (gameDir != null) files.Add(Path.Combine(gameDir, "game_files", "PSP_GAME", "ICON0.PNG"));
    if (gameDir != null) files.Add(Path.Combine(gameDir, "game_files", "sce_sys", "icon0.png"));
    foreach (string f in files) {
      if (f != null && File.Exists(f)) { var b = Thumb(f); if (b != null) return b; }
    }
    // The disc's own icon (PSP: PSP_GAME/ICON0.PNG; PS5 dump: sce_sys/icon0.png).
    if (disc != null) {
      try {
        byte[] icon = Recomp.ReadDiscFile(disc, "PSP_GAME/ICON0.PNG") ?? Recomp.ReadDiscFile(disc, "sce_sys/icon0.png");
        if (icon != null) {
          Directory.CreateDirectory(CacheDir);
          string f = Path.Combine(CacheDir, SafeName(serial ?? key) + ".png");
          File.WriteAllBytes(f, icon);
          var b = Thumb(f);
          if (b != null) return b;
        }
      } catch (Exception) { }
    }
    if (online && serial != null && !string.IsNullOrEmpty(urlTemplate)) {
      string miss = Path.Combine(CacheDir, SafeName(serial) + ".none");
      if (File.Exists(miss) && DateTime.UtcNow - File.GetLastWriteTimeUtc(miss) < TimeSpan.FromDays(7)) return null;
      try {
        Directory.CreateDirectory(CacheDir);
        string url = urlTemplate.Replace("{serial}", serial).Replace("{serial_}", serial.Replace('-', '_')).Replace("{serial_lower}", serial.ToLowerInvariant());
        if (url.StartsWith("mobcat:")) {
          url = MobCatCover(url.Substring(7));
          if (url == null) { File.WriteAllText(miss, ""); return null; }
        }
        string ext = url.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
        string f = Path.Combine(CacheDir, SafeName(serial) + ext), part = f + ".part";
        using (var web = new WebClient()) {
          web.Headers[HttpRequestHeader.UserAgent] = "port-launcher";
          web.DownloadFile(url, part);
        }
        if (File.Exists(f)) File.Delete(f);
        File.Move(part, f);
        return Thumb(f);
      } catch (WebException ex) when ((ex.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound) {
        try { File.WriteAllText(miss, ""); } catch (Exception) { }
      } catch (Exception) { }
    }
    return null;
  }
}

}
