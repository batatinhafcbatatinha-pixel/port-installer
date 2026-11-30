// The game's launcher.json: what to install, where the game and its settings file are, and the
// settings shown on the PC settings tab (the same keys the in-game F1 menu reads and writes).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace PortLauncher {

sealed class Choice {
  public int Value;
  public string Pt, En;
  public string Word;                                                      // "word" files: the text stored for it
  public Dictionary<string, int> Set = new Dictionary<string, int>();      // several keys at once (PS2 resolution)
  public FileRequirement Files;                                            // "requires_files": offered only when found
}

sealed class Setting {
  public string Key, Pt, En, HelpPt, HelpEn;
  public int Default;
  public string Source;         // null, "monitors", "refresh", "gpus"
  public List<Choice> Choices = new List<Choice>();
  public int Min, Max, Step;    // slider when Max > Min
  public bool Restart;          // read when the game starts (shown for information only)
  public string Requires;       // e.g. "vulkan": hidden when that part is missing
  public FileRequirement Files; // "requires_files" (its own or its group's): hidden until the player's files are found
  // Where the value lives when it is not Key in the game's ini section:
  public string Section;        // another section of the same ini (one game's mouse: [controles])
  public string File;           // another file next to the game, relative to the kit (PS2 video-settings.cfg)
  public string Store;          // null = ini; "word" = the file holds one word; "gpu_pref" = Windows graphics preference
  public int Div;               // stored as value / Div with two decimals (one game's mouse sensitivity 1.00)
}

sealed class Group {
  public string Pt, En;
  public FileRequirement Files; // "requires_files" of the whole group
  public List<Setting> Items = new List<Setting>();

  // The file requirements shown on this group's card (a "found in / not found" row each).
  public List<FileRequirement> Requirements() =>
      new[] { Files }.Concat(Items.SelectMany(s => new[] { s.Files }.Concat(s.Choices.Select(c => c.Files)))).Where(r => r != null).GroupBy(r => r.Id).Select(x => x.First()).ToList();
}

sealed class ToolDep {
  public string Id, Name, Check;
  public double Gb;
}

sealed class GameConfig {
  public double BuildToolsGb = 7, PythonGb = 0.1;
  public List<ToolDep> Tools = new List<ToolDep>();
  public Dictionary<string, string> GameFiles = new Dictionary<string, string>();

  public string Game, Repo, KitAsset, Exe, Ini, Section = "opcoes", Play, Setup = "tools/setup.ps1";
  public string Disc, Minutes, VulkanDir;
  public string ToolsRoot;      // recompiler mode: the repository, whose .local/tools the tool checks are relative to
  public bool PcMenu = true;   // setup.json "pc_menu": false = the game has no F1 menu (AnyPS5); the settings are only here
  public bool PlainIni;         // key=value lines without sections (PS2 pc-settings.ini)
  public int DiskGb;
  public List<Group> Groups = new List<Group>();

  // Every distinct "requires_files" of the settings.
  public List<FileRequirement> Requirements() =>
      Groups.SelectMany(g => g.Requirements()).GroupBy(r => r.Id).Select(x => x.First()).ToList();

  static string Str(IDictionary<string, object> d, string k, string def = null) =>
      d.TryGetValue(k, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : def;
  static int Int(IDictionary<string, object> d, string k, int def = 0) =>
      d.TryGetValue(k, out var v) && v != null ? Convert.ToInt32(v, CultureInfo.InvariantCulture) : def;
  static IEnumerable<IDictionary<string, object>> List(IDictionary<string, object> d, string k) =>
      d.TryGetValue(k, out var v) && v is IEnumerable e ? e.OfType<IDictionary<string, object>>() : Enumerable.Empty<IDictionary<string, object>>();

  public static GameConfig Parse(string json) {
    var d = OS.ForThisSystem(Json.Object(json));
    var c = new GameConfig {
      Game = Str(d, "game", "Game"), Repo = Str(d, "repo"), KitAsset = Str(d, "kit_asset"), Exe = Str(d, "exe"),
      Ini = Str(d, "ini"), Section = Str(d, "section", "opcoes"), Play = OS.ScriptName(Str(d, "play")),
      Setup = OS.ScriptName(Str(d, "setup", "tools/setup.ps1")), Disc = Str(d, "disc", ""), Minutes = Str(d, "minutes", ""),
      DiskGb = Int(d, "disk_gb"), VulkanDir = Str(d, "vulkan_dir"),
      PlainIni = Str(d, "ini_format") == "plain",
    };
    if (d.TryGetValue("deps", out var depsObj) && depsObj is IDictionary<string, object> deps) {
      if (deps.ContainsKey("buildtools_gb")) c.BuildToolsGb = Convert.ToDouble(deps["buildtools_gb"], CultureInfo.InvariantCulture);
      if (deps.ContainsKey("python_gb")) c.PythonGb = Convert.ToDouble(deps["python_gb"], CultureInfo.InvariantCulture);
      foreach (var t in List(deps, "tools"))
        c.Tools.Add(new ToolDep { Id = Str(t, "id"), Name = Str(t, "name"), Check = Str(t, "check"),
                                  Gb = t.TryGetValue("gb", out var gb) ? Convert.ToDouble(gb, CultureInfo.InvariantCulture) : 0 });
      if (deps.TryGetValue("game_files", out var gf) && gf is IDictionary<string, object> files)
        foreach (var kv in files) c.GameFiles[kv.Key] = Convert.ToString(kv.Value);
    }
    ParseGroups(d, c.Groups);
    return c;
  }

  // A recompiler's settings for the games it builds with its generic path (launcher.json "generic": {"settings":
  // {"ini", "section", "ini_format", "groups"}}), in place of the repository's own games' settings.
  public void ApplySettings(IDictionary<string, object> s) {
    Ini = Str(s, "ini", Ini);
    Section = Str(s, "section", Section);
    PlainIni = Str(s, "ini_format") == "plain";
    PcMenu = s.TryGetValue("pc_menu", out var m) && m is bool b && b;
    Groups.Clear();
    ParseGroups(s, Groups);
  }

  static void ParseGroups(IDictionary<string, object> d, List<Group> groups) {
    foreach (var g in List(d, "groups")) {
      var group = new Group { Pt = Str(g, "pt"), En = Str(g, "en"), Files = FileRequirement.Parse(g.TryGetValue("requires_files", out var gr) ? gr : null) };
      foreach (var s in List(g, "items")) {
        var item = new Setting {
          Key = Str(s, "key"), Pt = Str(s, "pt"), En = Str(s, "en"), HelpPt = Str(s, "help_pt", ""),
          HelpEn = Str(s, "help_en", ""), Default = Int(s, "default"), Source = Str(s, "source"),
          Min = Int(s, "min"), Max = Int(s, "max"), Step = Math.Max(1, Int(s, "step", 1)),
          Restart = s.TryGetValue("restart", out var r) && r is bool b && b, Requires = Str(s, "requires"),
          Section = Str(s, "section"), File = Str(s, "file"), Store = Str(s, "store"), Div = Int(s, "div"),
          Files = FileRequirement.Parse(s.TryGetValue("requires_files", out var fr) ? fr : null) ?? group.Files,
        };
        foreach (var ch in List(s, "choices")) {
          var choice = new Choice { Value = Int(ch, "v"), Pt = Str(ch, "pt"), En = Str(ch, "en", Str(ch, "pt")), Word = Str(ch, "word"),
                                    Files = FileRequirement.Parse(ch.TryGetValue("requires_files", out var cr) ? cr : null) };
          if (ch.TryGetValue("set", out var set) && set is IDictionary<string, object> keys)
            foreach (var kv in keys) choice.Set[kv.Key] = Convert.ToInt32(kv.Value, CultureInfo.InvariantCulture);
          item.Choices.Add(choice);
        }
        group.Items.Add(item);
      }
      groups.Add(group);
    }
  }

  // launcher.json next to the launcher (a kit folder) wins over the copy built into the exe.
  public static GameConfig Load(string dir) {
    string path = dir == null ? null : Path.Combine(dir, "launcher.json");
    if (path != null && File.Exists(path)) return Parse(File.ReadAllText(path));
    using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("launcher.json")) {
      if (s == null) return null;
      using (var r = new StreamReader(s)) return Parse(r.ReadToEnd());
    }
  }
}

static class L {
  // Language: "system" follows Windows (Portuguese when Windows is in Portuguese, English for every other
  // language), or "pt" / "en" chosen in Settings > Language. Changing it rebuilds the window.
  public static string Mode = Load();
  public static bool Pt = Resolve(Mode);
  static string Load() { string m = Prefs.Text("language", "system"); return m == "pt" || m == "en" ? m : "system"; }
  static bool Resolve(string m) => m == "pt" || (m == "system" && SystemPt());
  // Windows: the display language. Linux / macOS: .NET reads LANG / LC_ALL (and macOS the first preferred language).
  static bool SystemPt() {
    if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt") return true;
    if (OS.Windows) return false;
    foreach (string v in new[] { "LC_ALL", "LC_MESSAGES", "LANG", "LANGUAGE" }) {
      string x = Environment.GetEnvironmentVariable(v);
      if (!string.IsNullOrEmpty(x)) return x.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
    }
    return false;
  }
  public static void Set(string m) { Mode = m; Pt = Resolve(m); Prefs.Set("language", m); }
  public static string T(string pt, string en) => Pt ? pt : en;
  public static string T(Setting s) => Pt ? s.Pt : s.En;
  public static string T(Choice c) => Pt ? c.Pt : c.En;
  public static string T(Group g) => Pt ? g.Pt : g.En;
}

}
