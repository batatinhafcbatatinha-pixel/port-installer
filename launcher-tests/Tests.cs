// Unit tests of the launcher's shared logic, run on Windows, Linux and macOS (CI runs them on all three).
// Each test is a method; a failed check throws. Exit code = number of failed tests.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace PortLauncher {

static class Tests {
  static int failed, passed;

  static void Check(bool ok, string what) { if (!ok) throw new Exception("check failed: " + what); }
  static void Equal<T>(T want, T got, string what) { if (!Equals(want, got)) throw new Exception($"{what}: want <{want}> got <{got}>"); }

  static string Temp() {
    string d = Path.Combine(Path.GetTempPath(), "pl-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
    Directory.CreateDirectory(d);
    return d;
  }

  public static int Main() {
    // Preferences and caches of the tests stay in a temporary folder.
    Environment.SetEnvironmentVariable("PORT_LAUNCHER_HOME", Temp());
    foreach (var m in typeof(Tests).GetMethods(BindingFlags.NonPublic | BindingFlags.Static).Where(m => m.Name.StartsWith("Test")).OrderBy(m => m.Name)) {
      try { m.Invoke(null, null); ++passed; Console.WriteLine("ok   " + m.Name); }
      catch (TargetInvocationException e) { ++failed; Console.WriteLine("FAIL " + m.Name + ": " + e.InnerException?.Message); }
    }
    Console.WriteLine($"{passed} passed, {failed} failed ({OS.Name})");
    return failed;
  }

  // ------------------------------------------------------------------ JSON

  static void TestJsonShapes() {
    var d = Json.Object("﻿{\"a\": 1, \"b\": [true, null, \"x\\u00e9\\n\"], \"c\": {\"d\": 12345678901, \"e\": 1.25, \"f\": -2e3}}");
    Equal(1, d["a"], "int");
    var b = (object[])d["b"];
    Equal(3, b.Length, "array length");
    Equal(true, b[0], "bool");
    Check(b[1] == null, "null");
    Equal("xé\n", b[2], "escapes");
    var c = (IDictionary<string, object>)d["c"];
    Equal(12345678901L, c["d"], "long");
    Equal(1.25m, c["e"], "decimal");
    Equal(-2000.0, c["f"], "exponent");
  }

  static void TestJsonErrors() {
    foreach (string bad in new[] { "{", "[1,]x", "{\"a\" 1}", "\"open", "tru" }) {
      bool threw = false;
      try { Json.Parse(bad); } catch (FormatException) { threw = true; }
      Check(threw, "rejects " + bad);
    }
  }

  static void TestJsonWriteRoundTrip() {
    var src = new Dictionary<string, object> { ["name"] = "A <b> & 'c'", ["n"] = 3, ["list"] = new object[] { 1, "x", false }, ["inner"] = new Dictionary<string, object> { ["k"] = 2.5m } };
    string text = Json.Write(src);
    Check(!text.Contains("<") && !text.Contains("&"), "html characters escaped like JavaScriptSerializer");
    var back = Json.Object(text);
    Equal("A <b> & 'c'", back["name"], "string");
    Equal(3, back["n"], "number");
    Equal(2.5m, ((IDictionary<string, object>)back["inner"])["k"], "nested");
  }

  // ------------------------------------------------------------------ per-system configuration

  static void TestForThisSystemMerges() {
    var d = Json.Object("{\"exe\": \"a.exe\", \"play\": \"Play.cmd\", \"" + OS.Key + "\": {\"exe\": \"a-native\"}, \"other\": {\"exe\": \"no\"}}");
    var m = OS.ForThisSystem(d);
    Equal("a-native", m["exe"], "this system's block wins");
    Equal("Play.cmd", m["play"], "other keys stay");
    Equal("a.exe", d["exe"], "the original is not changed");
  }

  static void TestSupports() {
    var plain = Json.Object("{\"games_dir\": \"games\"}");
    Equal(OS.Windows, OS.Supports(plain), "a recompiler without a block runs on Windows only");
    Equal(true, OS.Supports(Json.Object("{\"" + OS.Key + "\": {}}")), "a block says it runs here");
    Equal(false, OS.Supports(Json.Object("{\"" + OS.Key + "\": false}")), "false says it does not");
    var cmdGame = Json.Object("{\"steps\": [{\"run\": [\"cmd\", \"/c\", \"build.cmd\"]}]}");
    var pyGame = Json.Object("{\"steps\": [{\"run\": [\"{python}\", \"../../tools/ps2port/ps2port.py\", \"prepare\"]}]}");
    Equal(OS.Windows, OS.Supports(cmdGame, false), "a game built by Windows scripts");
    Equal(true, OS.Supports(pyGame, false), "a game built by Python");
    Check(OS.WindowsOnlySteps(cmdGame) && !OS.WindowsOnlySteps(pyGame), "WindowsOnlySteps");
    Check(OS.WindowsOnlySteps(Json.Object("{\"steps\": [{\"run\": [\"tools/build.ps1\"]}]}")), "a .ps1 step");
  }

  static void TestScriptNames() {
    if (OS.Windows) {
      Equal("Play.cmd", OS.ScriptName("Play.cmd"), "Windows keeps .cmd");
      Equal("tools/setup.ps1", OS.ScriptName("tools/setup.ps1"), "Windows keeps .ps1");
    } else {
      Equal("Play-Game.sh", OS.ScriptName("Play-Game.cmd"), ".cmd -> .sh");
      Equal("tools/port-installer/setup/setup.sh", OS.ScriptName("tools/port-installer/setup/setup.ps1"), ".ps1 -> .sh");
      Equal("run.bin", OS.ScriptName("run.bin"), "other names stay");
    }
    Check(OS.ScriptName(null) == null, "null");
  }

  static void TestScriptStart() {
    var psi = OS.ScriptStart(Path.Combine("dir", OS.Windows ? "Play.cmd" : "Play.sh"), "", "dir");
    Check(psi.RedirectStandardOutput && psi.RedirectStandardError && !psi.UseShellExecute, "output is read by the launcher");
    if (OS.Windows) Check(psi.FileName.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase), "cmd runs .cmd");
    else { Equal("/bin/bash", psi.FileName, "bash runs .sh"); Check(psi.RedirectStandardInput, "no keyboard for questions"); }
  }

  // ------------------------------------------------------------------ ini files

  static void TestIniFile() {
    string f = Path.Combine(Temp(), "x.ini");
    IniFile.Write(f, "opcoes", "modo", "1");
    IniFile.Write(f, "opcoes", "hz", "60");
    IniFile.Write(f, "outra", "a", "b");
    IniFile.Write(f, "opcoes", "modo", "2");
    Equal("2", IniFile.Read(f, "opcoes", "modo"), "replaced");
    Equal("60", IniFile.Read(f, "OPCOES", "HZ"), "case-insensitive like Windows");
    Equal("b", IniFile.Read(f, "outra", "a"), "second section");
    Check(IniFile.Read(f, "opcoes", "none") == null, "missing key");
    var lines = File.ReadAllLines(f).Where(l => l.Length > 0).ToArray();
    Equal("[opcoes]|modo=2|hz=60|[outra]|a=b", string.Join("|", lines), "layout kept");
    IniFile.Write(f, "opcoes", "hz", null);
    Check(IniFile.Read(f, "opcoes", "hz") == null, "removed");
    if (!OS.Windows) {
      Ini.Put(f, "n", "v", -7);
      Equal(-7, Ini.Get(f, "n", "v", 0), "Ini on Linux/macOS");
      Equal(5, Ini.Get(f, "n", "missing", 5), "default");
      Ini.PutText(f, "n", "t", "word");
      Equal("word", Ini.GetText(f, "n", "t"), "text");
    }
  }

  static void TestPlainIniKeepsUnknownLines() {
    string f = Path.Combine(Temp(), "pc-settings.ini");
    File.WriteAllText(f, "# comment\nfps=60\nother=1\n");
    var d = PlainIni.Read(f);
    d["fps"] = "120"; d["new"] = "x";
    PlainIni.Write(f, d);
    Equal("# comment|fps=120|other=1|new=x", string.Join("|", File.ReadAllLines(f)), "plain ini");
  }

  // ------------------------------------------------------------------ displays (Linux)

  static void TestPspPatchList() {
    string text = "# title: 60 fps\r\n# description: Removes a wait.\n# author: someone\n# version: TEST-12345, 1.00\n" +
                  "# tested: here\n\n[[patches]]\naddress = 0x08804000\noriginal = 0x1000FFF7\nreplace = 0x00000000\n" +
                  "name = \"frame wait\"\nenabled_by = \"Timing.FrameRate>30\"\n";
    var e = PatchLibrary.PatchList(text, "psp/TEST-12345/60fps.toml");
    Check(e != null && e.Supported, "a [[patches]] list is a supported entry");
    Equal("60 fps", e.Title, "title comment");
    Equal("someone", e.Author, "author comment");
    Check(e.Description.Contains("Removes a wait.") && e.Description.Contains("TEST-12345, 1.00") && e.Description.Contains("here"),
          "description, version and tested lines");
    Check(e.Lines.Contains("enabled_by = \"Timing.FrameRate>30\""), "the list's lines are kept for patches.toml");
    e = PatchLibrary.PatchList("[[patches]]\naddress = 0x08804000\nname = \"only a name\"\n", "x.toml");
    Equal("only a name", e.Title, "without a title comment the first patch's name");
    Check(PatchLibrary.PatchList("[[hooks]]\nguest_function = 1\n", "h.toml") == null, "no [[patches]] table: not a patch list");
  }

  static void TestXrandr() {
#if !NETFRAMEWORK
    string text = "Screen 0: minimum 320 x 200, current 2560 x 1080\n" +
                  "XWAYLAND0 connected primary 2560x1080+0+0 (normal left inverted right x axis y axis) 0mm x 0mm\n" +
                  "   2560x1080     74.99*+  59.98    50.00  \n   1920x1080     60.00  \n" +
                  "HDMI-1 disconnected (normal left inverted right x axis y axis)\n" +
                  "DP-1 connected 1920x1080+2560+0\n   1920x1080    144.00*  60.00\n";
    var rates = Displays.ParseXrandr(text, null, out int cur);
    Equal("75,60,50", string.Join(",", rates), "first connected output, its current resolution");
    Equal(75, cur, "current rate");
    rates = Displays.ParseXrandr(text, "DP-1", out cur);
    Equal("144,60", string.Join(",", rates), "named output");
    Equal(144, cur, "its current rate");
#endif
  }

  // ------------------------------------------------------------------ recompilers and the library

  static string FakeRecomp() {
    string root = Temp();
    File.WriteAllText(Path.Combine(root, "launcher.json"),
        "{\"recomp\": \"PS2Recomp\", \"repo\": \"batatinhafcbatatinha-pixel/PS2Recomp\", \"games_dir\": \"games\", \"exe\": \"build/r.exe\"," +
        " \"linux\": {\"exe\": \"build/r\"}, \"macos\": {\"exe\": \"build/r\"}}");
    foreach (var g in new[] { new[] { "py", "{\"game\": \"Py Game\", \"disc\": \"PS2 (SLUS-00001)\", \"play\": \"Play.cmd\", \"steps\": [{\"run\": [\"{python}\", \"x.py\"]}]}" },
                              new[] { "cmd", "{\"game\": \"Cmd Game\", \"disc\": \"PS2 (SLUS-00002)\", \"play\": \"Play-Cmd.cmd\", \"steps\": [{\"run\": [\"cmd\", \"/c\", \"b.cmd\"]}]}" } }) {
      string dir = Path.Combine(root, "games", g[0]);
      Directory.CreateDirectory(dir);
      File.WriteAllText(Path.Combine(dir, "setup.json"), g[1]);
      File.WriteAllText(Path.Combine(dir, "installer.json"), "{\"required_files\": {\"SLUS_000." + (g[0] == "py" ? "01" : "02") + "\": \"00\"}}");
    }
    return root;
  }

  static void TestRecompPerSystem() {
    var r = Recomp.Load(FakeRecomp());
    Check(r != null && r.Supported, "a recompiler with this system's block");
    var py = r.Games.First(g => g.Id == "py");
    var cmd = r.Games.First(g => g.Id == "cmd");
    Check(py.Supported, "a Python-built game runs everywhere its recompiler does");
    Equal(OS.Windows, cmd.Supported, "a cmd-built game only on Windows");
    var c = r.ConfigFor(py);
    Equal(OS.Windows ? "build/r.exe" : "build/r", c.Exe, "the executable of this system");
    Equal(OS.Windows ? "Play.cmd" : "Play.sh", c.Play, "the start script of this system");
    Check(r.Setup.EndsWith(OS.Windows ? "setup.ps1" : "setup.sh"), "the setup script of this system");
  }

  static void TestLibraryStates() {
    string home = Environment.GetEnvironmentVariable("PORT_LAUNCHER_HOME");
    string root = FakeRecomp();
    File.WriteAllText(Path.Combine(home, "recomps.txt"), "ps2recomp\t" + root + "\n");
    var reg = RecompRegistry.Load(null);
    Check(reg.Installed.ContainsKey("ps2recomp"), "registry loads the saved recompiler");
    var rc = reg.Installed["ps2recomp"];
    var found = rc.Games.Select(g => new FoundDisc { Path = "/discs/" + g.Id + ".iso", Console = "ps2", Recomp = rc, Game = g, Label = g.Executables.First() }).ToList();
    var entries = Entries.Library(reg, found, null, null);
    Equal(EntryState.HasDisc, entries.First(e => e.Game.Id == "py").State, "a game that builds here");
    Equal(OS.Windows ? EntryState.HasDisc : EntryState.NoRuntime, entries.First(e => e.Game.Id == "cmd").State, "a Windows-only game");
    var known = reg.Known.First(k => k.Id == "anyps5");
    Equal(OS.Windows, known.Supported, "recomps.json platforms");
  }

  // An Xbox One / Series dump is a folder with MicrosoftGame.config: recognised, and made into a linked port.
  static void TestPadModelsAndWheels() {
    Equal("XboxSeries", new Controller { Gamepad = true, PadType = 3, Vendor = 0x045e, Product = 0x0b12 }.Style.ToString(), "Xbox Series by its product id");
    Equal("XboxOne", new Controller { Gamepad = true, PadType = 3, Vendor = 0x045e, Product = 0x02ea }.Style.ToString(), "Xbox One");
    Equal("PS5", new Controller { Gamepad = true, PadType = 6 }.Style.ToString(), "DualSense");
    Equal("SwitchPro", new Controller { Gamepad = true, PadType = 7 }.Style.ToString(), "Switch Pro");
    Equal("Standard", new Controller { Gamepad = true, PadType = 1 }.Style.ToString(), "another pad SDL knows");
    Equal("Joystick", new Controller().Style.ToString(), "a pad SDL does not know");
    Equal("Wheel", new Controller { Wheel = true, Gamepad = true }.Style.ToString(), "a wheel, even with a mapping");
    Equal("B", Pads.Label("a", PadStyle.SwitchPro), "Nintendo's bottom button is B");
    Equal("L1", Pads.Label("leftshoulder", PadStyle.PS4), "PlayStation shoulder");
    Equal("900", Pads.WheelDegrees(new Controller { Wheel = true, Vendor = 0x046d, Product = 0xc24f }).ToString(), "G29 turns 900 degrees");
    // the same steering the games get (port_input_shape_wheel)
    Check(Pads.ShapeWheel(0.01f, 2, 100, 100) == 0f, "inside the dead zone");
    Check(Math.Abs(Pads.ShapeWheel(0.51f, 2, 100, 100) - 0.5f) < 0.01f, "straight");
    Check(Math.Abs(Pads.ShapeWheel(0.51f, 2, 100, 200) - 0.25f) < 0.01f, "curve 200%: gentler in the middle");
    Check(Pads.ShapeWheel(-0.8f, 0, 200, 100) == -1f, "sensitivity 200%: full lock at half the rotation");
    var words = Pads.WheelButtons("a,b,,x");
    Equal("a,b,x", Pads.WheelButtonsText(words), "wheel buttons round trip (empty entries skipped)");
    words[5] = "start";
    Equal("a,b,x,none,none,start", Pads.WheelButtonsText(words), "a button with nothing is 'none' (port_input keeps the numbers)");
    // one wheel's own settings over the general ones
    string game = Temp();
    var wheel = new Controller { Wheel = true, Guid = "0300abcd" };
    InputSettings.Put("wheel_sensitivity", 150, game);
    Equal("150", Pads.WheelInt("wheel_sensitivity", wheel, game, 100).ToString(), "the general setting when the wheel has none");
    InputSettings.Put(Pads.WheelKey("wheel_sensitivity", wheel), 220, game);
    Equal("220", Pads.WheelInt("wheel_sensitivity", wheel, game, 100).ToString(), "the wheel's own setting");
    Equal("150", Pads.WheelInt("wheel_sensitivity", new Controller { Wheel = true, Guid = "other" }, game, 100).ToString(), "another wheel keeps the general one");
  }

  static void TestXboxSeriesDump() {
    string dump = Temp();
    File.WriteAllText(Path.Combine(dump, "MicrosoftGame.config"),
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Game configVersion=\"1\">\n  <Identity Name=\"TestGame\" Publisher=\"CN=Test\" Version=\"1.0.0.0\"/>\n" +
        "  <ExecutableList><Executable Name=\"game.exe\" TargetDeviceFamily=\"Scarlett\" Id=\"Game\"/></ExecutableList>\n" +
        "  <TitleId>1a2B3c4D</TitleId>\n  <ShellVisuals DefaultDisplayName=\"Test &amp; Game\" PublisherDisplayName=\"Test\"/>\n</Game>\n");
    Check(Recomp.XsTitle(dump, out _) == null, "a config without the executable it names is not a dump (a project's sample)");
    File.WriteAllText(Path.Combine(dump, "game.exe"), "MZ");
    Equal("xseries", Consoles.Identify(dump, out string label), "console of a dump with MicrosoftGame.config");
    Equal("1A2B3C4D", label, "title id");
    Equal("1A2B3C4D", Recomp.XsTitle(dump, out string name), "title id again");
    Equal("Test & Game", name, "display name");
    Check(DiscScanner.IsExtractedDisc(dump), "the scan sees the dump folder");

    string bare = Temp();
    File.WriteAllText(Path.Combine(bare, "MicrosoftGame.config"), "<Game configVersion=\"1\"><ShellVisuals DefaultDisplayName=\"ms-resource:Name\"/></Game>");
    File.WriteAllText(Path.Combine(bare, "Game.exe"), "MZ");
    string id = Recomp.XsTitle(bare, out name);
    Check(id != null && id.Length == 8 && id == Recomp.XsTitle(bare, out _), "a config without a title id still gets a stable one");
    Check(name == null, "a resource reference is not a name");
    Check(Recomp.XsTitle(Temp(), out _) == null, "an empty folder is not a dump");
    string sample = Temp();
    File.WriteAllText(Path.Combine(sample, "MicrosoftGame.config"), "<Game><ExecutableList><Executable Name=\"t.exe\"/></ExecutableList><TitleId>FFFFFFFF</TitleId></Game>");
    File.WriteAllText(Path.Combine(sample, "t.exe"), "MZ");
    Check(Recomp.XsTitle(sample, out _) == null, "the placeholder title id FFFFFFFF (SDL's GDK test projects) is not a game");

    string root = Temp();
    File.WriteAllText(Path.Combine(root, "launcher.json"),
        "{\"recomp\": \"xs\", \"repo\": \"a/xseriesrecomp\", \"games_dir\": \"games\", \"exe\": \"build/run/plan.json\", \"generic_label\": \"^[0-9A-Fa-f]{8}$\"," +
        " \"generic\": {\"play\": \"Play.cmd\", \"exe\": \"build/run/plan.json\", \"link_game\": true, \"play_cmd\": \"@echo off\\r\\n\", \"play_sh\": \"#!/usr/bin/env bash\\n\"," +
        " \"steps\": [{\"run\": [\"{python}\", \"x.py\"]}]}}");
    var r = Recomp.Load(root);
    Equal("1A2B3C4D", r.CreateGenericPort(dump, label), "port id");
    string port = Path.Combine(r.PortsDir, "1A2B3C4D");
    var setup = Json.Object(File.ReadAllText(Path.Combine(port, "setup.json")));
    Equal("Test & Game", Convert.ToString(setup["game"]), "setup.json game");
    Equal("Xbox One / Series (1A2B3C4D)", Convert.ToString(setup["disc"]), "setup.json disc");
    var inst = Json.Object(File.ReadAllText(Path.Combine(port, "installer.json")));
    Equal("link", Convert.ToString(inst["mode"]), "the dump is linked, not copied");
    Check(((IDictionary<string, object>)inst["required_files"]).ContainsKey("MicrosoftGame.config"), "recognised by its config");
    Check(File.Exists(Path.Combine(port, OS.ScriptName("Play.cmd"))), "play script");
    Check(File.ReadAllText(Path.Combine(port, OS.ScriptName("Play.cmd"))).StartsWith(OS.Windows ? "@echo off" : "#!/usr/bin/env bash"),
        "the play script is this system's (play_cmd on Windows, play_sh elsewhere)");
    Check(!File.ReadAllText(Path.Combine(port, "setup.json")).Contains("play_sh"), "the script templates stay out of setup.json");
    r = Recomp.Load(root);
    var again = r.Detect(dump, out string l2);
    Check(again != null && again.Id == "1A2B3C4D", "the same dump is the same game the next time");
    Equal("1A2B3C4D", l2, "label on detection");
    var known = KnownRecomp.List().First(k => k.Id == "xseriesrecomp");
    Equal("xseries", known.Console, "recomps.json console");
  }

  static void TestSetupCommandLine() {
    var r = Recomp.Load(FakeRecomp());
    var c = r.ConfigFor(r.Games.First(g => g.Id == "py"));
    string game = r.Games.First(g => g.Id == "py").Dir;
    var psi = Runner.Setup(r, c, game, "game", "/discs/a b.iso", null);
    if (OS.Windows) {
      Check(psi.FileName.EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase), "powershell");
      Check(psi.Arguments.Contains("-Only game") && psi.Arguments.Contains("-GameDir"), "ps1 options");
    } else {
      Equal("/bin/bash", psi.FileName, "bash");
      Check(psi.Arguments.Contains("setup.sh") && psi.Arguments.Contains("--only game") && psi.Arguments.Contains("--game-dir") &&
            psi.Arguments.Contains("--source \"/discs/a b.iso\""), "sh options: " + psi.Arguments);
      Equal("1", psi.Environment["PORT_LAUNCHER"], "the script knows the launcher runs it");
    }
  }

  static void TestPreferencePaths() {
    string saved = Environment.GetEnvironmentVariable("PORT_LAUNCHER_HOME");
    try {
      Environment.SetEnvironmentVariable("PORT_LAUNCHER_HOME", null);
      if (OS.Linux) {
        string cfg = Temp(), cache = Temp();
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", cfg);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", cache);
        Equal(Path.Combine(cfg, "port-launcher"), Prefs.Dir, "XDG_CONFIG_HOME");
        Equal(Path.Combine(cache, "port-launcher"), Prefs.Cache, "XDG_CACHE_HOME");
        File.WriteAllText(Path.Combine(cfg, "user-dirs.dirs"), "XDG_DESKTOP_DIR=\"$HOME/Área de Trabalho\"\n");
        Check(OS.DesktopDir.EndsWith("Área de Trabalho"), "localised desktop folder");
      } else if (OS.Mac) {
        Check(Prefs.Dir.EndsWith(Path.Combine("Library", "Application Support", "port-launcher")), "macOS preferences");
        Check(Prefs.Cache.EndsWith(Path.Combine("Library", "Caches", "port-launcher")), "macOS caches");
      } else {
        Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "port-launcher"), Prefs.Dir, "Windows %APPDATA%");
      }
    } finally {
      Environment.SetEnvironmentVariable("PORT_LAUNCHER_HOME", saved);
      Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", null);
      Environment.SetEnvironmentVariable("XDG_CACHE_HOME", null);
    }
  }

  static void TestUpdaterAsset() {
    string a = Updater.AssetName;
    if (OS.Windows) Equal("Launcher.exe", a, "Windows asset");
    else if (OS.Mac) Equal("Launcher-macos.zip", a, "macOS asset");
    else Check(a.StartsWith("Launcher-linux-") && (a.EndsWith(".tar.gz") || a.EndsWith(".AppImage")), "Linux asset " + a);
  }

  static void TestGameFoldersAdd() {
    string a = Temp();
    int n = GameFolders.Add(new[] { a, a + Path.DirectorySeparatorChar });
    Equal(1, n, "the same folder once");
    Check(GameFolders.Load().Contains(a), "saved without the trailing separator");
  }

  // ------------------------------------------------------------------ game files (GameInstall)

  static string Sha(byte[] b) { using (var h = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(h.ComputeHash(b)).Replace("-", "").ToLowerInvariant(); }

  static void TestGameInstallFromFolder() {
    string src = Temp(), root = Temp();
    byte[] boot = System.Text.Encoding.ASCII.GetBytes("BOOT2 = cdrom0:\\SLUS_000.01;1\n"), elf = new byte[5 << 20];
    new Random(1).NextBytes(elf);
    File.WriteAllBytes(Path.Combine(src, "SYSTEM.CNF"), boot);
    File.WriteAllBytes(Path.Combine(src, "SLUS_000.01"), elf);
    Directory.CreateDirectory(Path.Combine(src, "DATA"));
    File.WriteAllText(Path.Combine(src, "DATA", "a.txt"), "hello");
    string json = Path.Combine(root, "installer.json");
    File.WriteAllText(json, "{\"schema\": 1, \"name\": \"T\", \"filesystem\": \"iso9660\", \"destination\": \"game_files\", " +
                            "\"required_files\": {\"SLUS_000.01\": \"" + Sha(elf) + "\"}, \"expected_files\": {\"SYSTEM.CNF\": " + boot.Length + "}, \"required_paths\": [\"DATA\"]}");
    Check(Runner.NeedsGameFiles(root), "needs files before the copy");
    long last = 0, total = 0;
    var r = GameInstall.Install(src, root, json, _ => { }, (d, t) => { last = d; total = t; }, System.Threading.CancellationToken.None);
    Equal(total, last, "progress reaches the total");
    Check(!r.CanDeleteSource, "a folder is never offered for deletion");
    Check(GameInstall.GameOk(root, json) && !Runner.NeedsGameFiles(root), "files in place");
    Equal("hello", File.ReadAllText(Path.Combine(root, "game_files", "DATA", "a.txt")), "copied file");
    string tsv = File.ReadAllText(Path.Combine(root, "game_files", ".disc", "layout.tsv"));
    Check(tsv.StartsWith("EXTRACTED_DISC_V1\t") && tsv.Contains("\tSLUS_000.01\n"), "disc index written");
    // A second run compares instead of copying; a different executable is refused and the copy is kept.
    GameInstall.Install(src, root, json, _ => { }, (d, t) => { }, System.Threading.CancellationToken.None);
    elf[0] ^= 1;
    File.WriteAllBytes(Path.Combine(src, "SLUS_000.01"), elf);
    bool refused = false;
    try { GameInstall.Install(src, root, json, _ => { }, (d, t) => { }, System.Threading.CancellationToken.None); } catch (InvalidDataException) { refused = true; }
    Check(refused && GameInstall.GameOk(root, json), "another revision is refused, the good copy stays");
    // A cancelled copy leaves no partial file behind.
    string root2 = Temp();
    File.Copy(json, Path.Combine(root2, "installer.json"));
    elf[0] ^= 1;
    File.WriteAllBytes(Path.Combine(src, "SLUS_000.01"), elf);
    var cts = new System.Threading.CancellationTokenSource();
    bool cancelled = false;
    try { GameInstall.Install(src, root2, Path.Combine(root2, "installer.json"), _ => { }, (d, t) => cts.Cancel(), cts.Token); } catch (OperationCanceledException) { cancelled = true; }
    Check(cancelled, "cancel stops the copy");
    Check(!Directory.EnumerateFiles(root2, "*.part", SearchOption.AllDirectories).Any() && !File.Exists(Path.Combine(root2, ".game-install.lock")), "no partial files or lock left");
  }

  // A read-only STFS package (one hash table per level): the file table in block 0, default.xex contiguous in blocks
  // 1-2, media/a.bin chained through the hash table (block 4, then block 3). Block b is at 0xA000 + (b + 1) * 0x1000
  // (the level-0 table sits at 0xA000).
  static byte[] Stfs(out byte[] xex, out byte[] bin) {
    var p = new byte[0x10000];
    void Be(int o, uint v) { p[o] = (byte)(v >> 24); p[o + 1] = (byte)(v >> 16); p[o + 2] = (byte)(v >> 8); p[o + 3] = (byte)v; }
    System.Text.Encoding.ASCII.GetBytes("LIVE").CopyTo(p, 0);
    Be(0x340, 0xA000);
    p[0x379] = 0x24; p[0x37B] = 1; p[0x37C] = 1;   // descriptor size, read-only, 1 file table block (at block 0)
    Be(0x395, 5);
    System.Text.Encoding.BigEndianUnicode.GetBytes("Test Arcade").CopyTo(p, 0x411);
    int Block(int b) => 0xA000 + (b + 1) * 0x1000;
    void Entry(int i, string name, byte flags, int start, int parent, uint size) {
      int o = Block(0) + i * 0x40;
      System.Text.Encoding.ASCII.GetBytes(name).CopyTo(p, o);
      p[o + 0x28] = (byte)(name.Length | flags);
      p[o + 0x2F] = (byte)start; p[o + 0x32] = (byte)(parent >> 8); p[o + 0x33] = (byte)parent;
      Be(o + 0x34, size);
    }
    Entry(0, "media", 0x80, 0, 0xFFFF, 0);
    Entry(1, "default.xex", 0x40, 1, 0xFFFF, 0x1800);
    Entry(2, "a.bin", 0, 4, 0, 0x1100);
    xex = new byte[0x1800]; bin = new byte[0x1100];
    new Random(2).NextBytes(xex); new Random(3).NextBytes(bin);
    System.Text.Encoding.ASCII.GetBytes("XEX2").CopyTo(xex, 0);
    Array.Copy(xex, 0, p, Block(1), 0x1800);
    Array.Copy(bin, 0, p, Block(4), 0x1000);
    Array.Copy(bin, 0x1000, p, Block(3), 0x100);
    p[0xA000 + 4 * 0x18 + 0x17] = 3;   // block 4 -> block 3
    return p;
  }

  static void TestStfsPackage() {
    string src = Temp(), root = Temp();
    string dir = Path.Combine(src, "584100FF", "000D0000");
    Directory.CreateDirectory(dir);
    byte[] package = Stfs(out byte[] xex, out byte[] bin);
    File.WriteAllBytes(Path.Combine(dir, "ABCDEF0123"), package);
    string found = GameInstall.StfsPackage(src);
    Equal(Path.Combine(dir, "ABCDEF0123"), found, "the package in the console's folder layout");
    Equal("Test Arcade", GameInstall.StfsTitle(found), "the package's display name");
    using (var s = File.OpenRead(found)) {
      var entries = GameInstall.Inventory(s, s.Length, "stfs");
      Equal(2, entries.Count, "files (the directory is not one)");
      var x = entries.Single(e => e.Path == "default.xex");
      Equal(1, x.Extents.Count, "a contiguous file is one extent");
      var a = entries.Single(e => e.Path == "media/a.bin");
      Equal(2, a.Extents.Count, "a chained file follows the hash table");
    }
    Equal(Sha(xex).ToLowerInvariant(), Recomp.DiscFileSha256(src, "default.xex", out long size).ToLowerInvariant(), "the identity file's hash");
    Equal((long)xex.Length, size, "its size");
    string json = Path.Combine(root, "installer.json");
    File.WriteAllText(json, "{\"schema\": 1, \"name\": \"T\", \"filesystem\": \"stfs\", \"destination\": \"game_files\", " +
                            "\"required_files\": {\"default.xex\": \"" + Sha(xex) + "\"}, \"required_paths\": []}");
    GameInstall.Install(src, root, json, _ => { }, (d, t) => { }, System.Threading.CancellationToken.None);
    Check(File.ReadAllBytes(Path.Combine(root, "game_files", "media", "a.bin")).SequenceEqual(bin), "chained file extracted");
    Check(GameInstall.GameOk(root, json), "game files in place");
  }

  // The scan finds an arcade game by its title id folder or its 000D0000 folder (the same path for both), and the
  // library names it after the package.
  static void TestArcadeFolder() {
    string src = Temp();
    string title = Path.Combine(src, "584100FF"), dir = Path.Combine(title, "000D0000");
    Directory.CreateDirectory(dir);
    File.WriteAllBytes(Path.Combine(dir, "ABCDEF0123"), Stfs(out _, out _));
    Equal(dir, DiscScanner.ArcadeFolder(title), "the title id folder");
    Equal(dir, DiscScanner.ArcadeFolder(dir), "the content folder itself");
    Equal(null, DiscScanner.ArcadeFolder(src), "a folder that is not a title id");
    string other = Path.Combine(src, "58410000", "000D0000");
    Directory.CreateDirectory(other);
    File.WriteAllText(Path.Combine(other, "README"), "not a package");
    Equal(null, DiscScanner.ArcadeFolder(Path.GetDirectoryName(other)), "a title id folder without a package");
  }

  // One ISO9660 directory record.
  static byte[] IsoRecord(uint lba, uint size, byte flags, byte[] name) {
    int n = 33 + name.Length; if (n % 2 == 1) ++n;
    var r = new byte[n];
    r[0] = (byte)n;
    BitConverter.GetBytes(lba).CopyTo(r, 2); Enumerable.Reverse(BitConverter.GetBytes(lba)).ToArray().CopyTo(r, 6);
    BitConverter.GetBytes(size).CopyTo(r, 10); Enumerable.Reverse(BitConverter.GetBytes(size)).ToArray().CopyTo(r, 14);
    r[25] = flags; r[28] = 1; r[32] = (byte)name.Length;
    name.CopyTo(r, 33);
    return r;
  }

  // A volume of an ISO: its descriptor at sector base+16, the root directory at base+17 with one file at base+18.
  static void IsoVolume(byte[] img, int baseSector, uint sectors, string file, byte[] data) {
    const int S = 2048;
    var pvd = new byte[S];
    pvd[0] = 1; System.Text.Encoding.ASCII.GetBytes("CD001").CopyTo(pvd, 1); pvd[6] = 1;
    BitConverter.GetBytes(sectors).CopyTo(pvd, 80); Enumerable.Reverse(BitConverter.GetBytes(sectors)).ToArray().CopyTo(pvd, 84);
    BitConverter.GetBytes((ushort)S).CopyTo(pvd, 128); Enumerable.Reverse(BitConverter.GetBytes((ushort)S)).ToArray().CopyTo(pvd, 130);
    IsoRecord(17, S, 2, new byte[] { 0 }).CopyTo(pvd, 156);
    pvd.CopyTo(img, (baseSector + 16) * S);
    var dir = new List<byte>();
    dir.AddRange(IsoRecord(17, S, 2, new byte[] { 0 }));
    dir.AddRange(IsoRecord(17, S, 2, new byte[] { 1 }));
    dir.AddRange(IsoRecord(18, (uint)data.Length, 0, System.Text.Encoding.ASCII.GetBytes(file + ";1")));
    dir.ToArray().CopyTo(img, (baseSector + 17) * S);
    data.CopyTo(img, (baseSector + 18) * S);
  }

  // A dual-layer PS2 DVD (Gran Turismo 4): the second layer's files are in a volume of its own, found after the first.
  static void TestDualLayerIso() {
    const int S = 2048;
    var img = new byte[23 * S];
    byte[] a = System.Text.Encoding.ASCII.GetBytes("layer zero"), b = System.Text.Encoding.ASCII.GetBytes("layer one!");
    IsoVolume(img, 0, 20, "A.BIN", a);    // sectors 0..19
    IsoVolume(img, 4, 19, "B.BIN", b);    // its descriptor at sector 20, sectors counted from 4
    string iso = Path.Combine(Temp(), "dual.iso");
    File.WriteAllBytes(iso, img);
    using (var s = File.OpenRead(iso)) {
      var entries = GameInstall.Inventory(s, s.Length, "iso9660");
      Equal("A.BIN,B.BIN", string.Join(",", entries.Select(e => e.Path).OrderBy(x => x)), "files of both layers");
      var e1 = entries.Single(e => e.Path == "B.BIN");
      Equal((long)22 * S, e1.Extents[0].Offset, "the second layer's file, at its absolute place in the image");
      Equal((long)b.Length, e1.Size, "its size");
    }
    var single = img.Take(20 * S).ToArray();
    using (var s = new MemoryStream(single))
      Equal(1, GameInstall.Inventory(s, s.Length, "iso9660").Count, "a single-layer image");
  }

  // A game whose build stopped after its files were copied stays in the library with no disc, to resume the build.
  static void TestLibraryKeepsCopiedGame() {
    string home = Environment.GetEnvironmentVariable("PORT_LAUNCHER_HOME");
    string root = FakeRecomp();
    File.WriteAllText(Path.Combine(home, "recomps.txt"), "ps2recomp\t" + root + "\n");
    var reg = RecompRegistry.Load(null);
    var rc = reg.Installed["ps2recomp"];
    Check(!Entries.Library(reg, new List<FoundDisc>(), null, null).Any(e => e.Game?.Id == "py"), "no disc and nothing copied: not listed");
    File.WriteAllText(Path.Combine(root, "games", "py", "game-install-report.json"), "{\n  \"game\": \"Py Game\",\n  \"verified\": true,\n  \"files\": []\n}\n");
    var e = Entries.Library(reg, new List<FoundDisc>(), null, null).FirstOrDefault(x => x.Game?.Id == "py");
    Check(e != null, "files copied: listed");
    Check(e.FilesReady && e.Disc == null, "with its files and no disc");
    Equal(EntryState.HasDisc, e.State, "ready to build");
  }

  // A game taken out of the library stays out until it is shown again; its files are untouched.
  static void TestHiddenGames() {
    string home = Environment.GetEnvironmentVariable("PORT_LAUNCHER_HOME");
    string root = FakeRecomp();
    File.WriteAllText(Path.Combine(home, "recomps.txt"), "ps2recomp\t" + root + "\n");
    var reg = RecompRegistry.Load(null);
    var rc = reg.Installed["ps2recomp"];
    var found = rc.Games.Select(g => new FoundDisc { Path = "/discs/" + g.Id + ".iso", Console = "ps2", Recomp = rc, Game = g, Label = g.Executables.First() }).ToList();
    HiddenGames.Hide("ps2recomp/py");
    try {
      var keys = Entries.Library(reg, found, null, null).Select(e => e.Key).ToList();
      Check(!keys.Contains("ps2recomp/py") && keys.Contains("ps2recomp/cmd"), "the removed game is not listed, the other one is");
      Check(Directory.Exists(Path.Combine(root, "games", "py")), "its folder stays");
      HiddenGames.Show("ps2recomp/py");
      Check(Entries.Library(reg, found, null, null).Any(e => e.Key == "ps2recomp/py"), "shown again");
    } finally { HiddenGames.Clear(); }
  }

  // Deleting a game: a port the player added goes whole; a repository game keeps its profile.
  static void TestInstalledParts() {
    string root = FakeRecomp();
    var rc = Recomp.Load(root);
    string own = Path.Combine(root, "games", "py");
    Directory.CreateDirectory(Path.Combine(own, "build"));
    Directory.CreateDirectory(Path.Combine(own, "game_files"));
    File.WriteAllText(Path.Combine(own, "setup-log.txt"), "");
    var parts = GameRemoval.InstalledParts(new GameEntry { Dir = own, Recomp = rc }).Select(Path.GetFileName).OrderBy(x => x).ToList();
    Equal("build,game_files,setup-log.txt", string.Join(",", parts), "only what the install made");
    string port = Path.Combine(rc.PortsDir, "SLUS-12345");
    Directory.CreateDirectory(port);
    var whole = GameRemoval.InstalledParts(new GameEntry { Dir = port, Recomp = rc });
    Equal(1, whole.Count, "a port the player added");
    Equal(Path.GetFullPath(port), whole[0], "its whole folder");
  }

  // A PARAM.SFO with one TITLE entry.
  static byte[] Sfo(string title) {
    byte[] key = System.Text.Encoding.ASCII.GetBytes("TITLE\0\0\0"), value = new byte[128];
    byte[] t = System.Text.Encoding.UTF8.GetBytes(title);
    Array.Copy(t, value, t.Length);
    var d = new List<byte>();
    d.AddRange(new byte[] { 0, (byte)'P', (byte)'S', (byte)'F', 1, 1, 0, 0 });
    d.AddRange(BitConverter.GetBytes(20 + 16));            // key table
    d.AddRange(BitConverter.GetBytes(20 + 16 + key.Length)); // data table
    d.AddRange(BitConverter.GetBytes(1));
    d.AddRange(BitConverter.GetBytes((ushort)0)); d.AddRange(BitConverter.GetBytes((ushort)0x0204));
    d.AddRange(BitConverter.GetBytes(t.Length + 1)); d.AddRange(BitConverter.GetBytes(128)); d.AddRange(BitConverter.GetBytes(0));
    d.AddRange(key); d.AddRange(value);
    return d.ToArray();
  }

  static void TestGenericPspPort() {
    string disc = Temp(), repo = Temp();
    Directory.CreateDirectory(Path.Combine(disc, "PSP_GAME", "SYSDIR"));
    File.WriteAllText(Path.Combine(disc, "UMD_DATA.BIN"), "ULUS-12345|0123456789ABCDEF|0001|G");
    File.WriteAllBytes(Path.Combine(disc, "PSP_GAME", "PARAM.SFO"), Sfo("Test Game"));
    File.WriteAllBytes(Path.Combine(disc, "PSP_GAME", "SYSDIR", "EBOOT.BIN"), new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' });
    Directory.CreateDirectory(Path.Combine(repo, "profiles"));
    File.WriteAllText(Path.Combine(repo, "launcher.json"),
        "{\"recomp\": \"PSPRecomp\", \"games_dir\": \"profiles\", \"generic\": {\"play\": \"Play.cmd\", \"play_cmd\": \"@echo off\\r\\n\", " +
        "\"exe\": \"build/native/bin/PSPNative.exe\", \"steps\": []}, \"generic_label\": \"^[A-Z]{4}-\\\\d{5}$\"}");
    Equal("psp", Consoles.Identify(disc, out string label), "console");
    Equal("ULUS-12345", label, "label");
    var r = Recomp.Load(repo);
    Check(r.Generic != null && System.Text.RegularExpressions.Regex.IsMatch(label, r.LabelRegex), "generic label matches");
    Check(r.Detect(disc, out _) == null, "no profile before");
    string id = r.CreateGenericPort(disc, label);
    Equal("ULUS-12345", id, "port id");
    r = Recomp.Load(repo);
    var g = r.Detect(disc, out _);
    Check(g != null && g.Id == id, "the disc is recognised as the new port");
    Equal("Test Game", g.Name, "name from PARAM.SFO");
    Check(File.Exists(Path.Combine(g.Dir, OS.ScriptName("Play.cmd"))), "start script");
    Equal("build/native/bin/PSPNative.exe", r.ConfigFor(g).Exe, "exe from the generic block");
  }

  // A generic port takes the generic block's settings (not the repository's games'), and a choice with a word
  // stores that word in the ini key.
  // ------------------------------------------------------------------ controllers (input.ini, port_input)

  static void TestInputSettingsScope() {
    string game = Temp();
    InputSettings.Put("stick_deadzone", 20, null);
    Equal(20, InputSettings.GetInt("stick_deadzone", game, 12), "global seen by a game");
    InputSettings.Put("stick_deadzone", 7, game);
    Equal(7, InputSettings.GetInt("stick_deadzone", game, 12), "game over global");
    Equal(20, InputSettings.GetInt("stick_deadzone", null, 12), "global untouched");
    Equal(100, InputSettings.GetInt("mouse_sensitivity", game, 100), "default");
  }

  static void TestRemapRoundTrip() {
    var c = new Controller { Guid = "03000000de280000ff11000000000000", Name = "Pad" };
    var r = Remap.Parse("03000000de280000ff11000000000000,Pad,a:b0,b:b1,leftx:a0,dpup:h0.1,platform:Windows,");
    Equal("b0", r.Fields["a"], "parsed a");
    Check(!r.Fields.ContainsKey("platform"), "platform dropped");
    r.Set("a", new RawInput { Source = "b5" });
    r.Set("leftx", new RawInput { Source = "-a3" });
    r.Set("righttrigger", new RawInput { Source = "a5" });
    // SDL reads a mapping only when its platform is the running one, so the written name follows the system.
    string platform = OS.Windows ? "Windows" : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "Mac OS X" : "Linux";
    Equal("03000000de280000ff11000000000000,Pad,a:b5,b:b1,righttrigger:a5,dpup:h0.1,leftx:a3,platform:" + platform + ",", r.ToMapping(c), "mapping");
  }

  static void TestSdlLists() {
    if (!OS.Windows) return;
    Check(Sdl.Start(), "SDL3 starts: " + Sdl.Error);
    var list = Sdl.List();   // usually empty on a test machine; must not throw
    foreach (var c in list) Check(c.Guid.Length == 32, "GUID text");
  }

  static void TestGenericPortSettings() {
    string repo = Temp();
    Directory.CreateDirectory(Path.Combine(repo, "games"));
    string port = Path.Combine(repo, ".local", "ports", "584108B7");
    Directory.CreateDirectory(port);
    File.WriteAllText(Path.Combine(port, "setup.json"), "{\"game\": \"T\", \"play\": \"Play.cmd\"}");
    File.WriteAllText(Path.Combine(port, "installer.json"), "{\"required_files\": {\"default.xex\": \"00\"}}");
    File.WriteAllText(Path.Combine(repo, "launcher.json"),
        "{\"recomp\": \"rexglue-ports\", \"games_dir\": \"games\", \"ini\": \"own.ini\", " +
        "\"groups\": [{\"pt\": \"Seus\", \"en\": \"Own\", \"items\": [{\"key\": \"x\", \"pt\": \"X\", \"en\": \"X\"}]}], " +
        "\"generic\": {\"play\": \"Play.cmd\", \"steps\": [], \"settings\": {\"ini\": \"pc-settings.ini\", \"section\": \"video\", " +
        "\"groups\": [{\"pt\": \"Vídeo\", \"en\": \"Video\", \"items\": [" +
        "{\"key\": \"post_effect\", \"pt\": \"AA\", \"en\": \"AA\", \"default\": 0, \"choices\": [" +
        "{\"v\": 0, \"pt\": \"Desligado\", \"en\": \"Off\", \"word\": \"none\"}, {\"v\": 1, \"pt\": \"FXAA\", \"en\": \"FXAA\", \"word\": \"fxaa\"}]}," +
        "{\"key\": \"resolution_scale\", \"pt\": \"R\", \"en\": \"R\", \"default\": 1, \"choices\": [{\"v\": 1, \"pt\": \"1\"}, {\"v\": 3, \"pt\": \"3\"}]}" +
        "]}]}}}");
    var r = Recomp.Load(repo);
    var g = r.Games.Single(x => x.Id == "584108B7");
    var cfg = r.ConfigFor(g);
    Equal("pc-settings.ini", cfg.Ini, "the generic block's ini");
    Equal("video", cfg.Section, "its section");
    Equal("post_effect", cfg.Groups.Single().Items[0].Key, "its settings, not the repository's games'");
    string ini = Path.Combine(port, cfg.Ini);
    var aa = cfg.Groups[0].Items[0];
    var scale = cfg.Groups[0].Items[1];
    Equal(0, SettingsStore.Read(aa, cfg, port, null, ini, null), "default while the ini has nothing");
    SettingsStore.Write(aa, 1, cfg, port, null, ini, null);
    SettingsStore.Write(scale, 3, cfg, port, null, ini, null);
    Equal("fxaa", Ini.GetText(ini, "video", "post_effect"), "the word goes into the ini");
    Equal("3", Ini.GetText(ini, "video", "resolution_scale"), "a number stays a number");
    Equal(1, SettingsStore.Read(aa, cfg, port, null, ini, null), "and reads back as its choice");
  }

  // ------------------------------------------------------------------ themes and workers

  static void TestPalettesAreReadable() {
    Check(Palettes.All.Count >= 10, "more than dark and light");
    Equal(Palettes.All.Count, Palettes.All.Select(p => p.Id).Distinct().Count(), "theme ids are unique");
    var bad = new List<string>();
    void Note(bool ok, string what) { if (!ok) bad.Add(what); }
    foreach (var p in Palettes.All) {
      Note(p.Pt.Length > 0 && p.En.Length > 0, p.Id + " has a name in both languages");
      foreach (int back in new[] { p.Bg, p.Surface, p.Surface2 }) {
        Note(Palettes.Contrast(p.Text, back) >= 7, p.Id + ": text on its backgrounds " + Palettes.Contrast(p.Text, back).ToString("0.0"));
        Note(Palettes.Contrast(p.Text3, back) >= 3.5, p.Id + ": hints on its backgrounds " + Palettes.Contrast(p.Text3, back).ToString("0.0"));
      }
      // Button labels are semibold and larger than body text: 3.5 is enough there.
      Note(Palettes.Contrast(p.OnAccent, p.Accent) >= 3.5, p.Id + ": text on the accent " + Palettes.Contrast(p.OnAccent, p.Accent).ToString("0.0"));
      Note(Palettes.Contrast(p.Accent, p.Surface) >= 3, p.Id + ": the accent on a card " + Palettes.Contrast(p.Accent, p.Surface).ToString("0.0"));
      Note(Palettes.Contrast(p.Text, p.Selection) >= 4.5, p.Id + ": text on the selection " + Palettes.Contrast(p.Text, p.Selection).ToString("0.0"));
      Note(Palettes.Contrast(p.Link, p.Surface) >= 3, p.Id + ": links on a card");
      Note(p.Dark == Palettes.Luminance(p.Bg) < 0.2, p.Id + ": dark says what the background is");
    }
    if (bad.Count > 0) throw new Exception(string.Join("; ", bad));
  }

  static void TestThemeChoiceIsSaved() {
    Equal(Palettes.System, Palettes.Saved(), "nothing saved yet");
    Equal("dark", Palettes.Resolve(Palettes.System, true).Id, "system follows a dark desktop");
    Equal("light", Palettes.Resolve("no-such-theme", false).Id, "an unknown id follows the system");
    Palettes.Save("sepia");
    Equal("sepia", Palettes.Saved(), "a named theme");
    Equal(2, Prefs.Int("tema", -1), "a launcher from before the themes shows the nearest: light");
    Palettes.Save("tokyo-night");
    Equal(1, Prefs.Int("tema", -1), "and dark for a dark one");
    Prefs.Set("theme", "");
    Equal("dark", Palettes.Saved(), "the old setting alone still works");
    Palettes.Save(Palettes.System);
    Equal(Palettes.System, Palettes.Saved(), "back to the system");
  }

  // [asio]: a game's own value over the general one, key by key (as port_input_asio_start reads them).
  static void TestAsioSettings() {
    string game = Temp();
    AsioSettings.Put("driver", "Focusrite USB ASIO", null);
    AsioSettings.Put("buffer", 128, null);
    AsioSettings.Put("buffer", 64, game);
    Equal("Focusrite USB ASIO", AsioSettings.Get("driver", game, ""), "the general driver in a game");
    Equal(64, AsioSettings.GetInt("buffer", game, 0), "the game's own buffer");
    Equal(128, AsioSettings.GetInt("buffer", null, 0), "the general buffer");
    Equal("", AsioSettings.Own("driver", game), "the game has no driver of its own");
    AsioSettings.Put("driver", "none", game);
    Equal("none", AsioSettings.Get("driver", game, ""), "none in this game");
    AsioSettings.Put("driver", "", null);
  }

  static void TestAsioBufferSizes() {
    var pow2 = new AsioDrivers.Info { MinBuffer = 32, MaxBuffer = 512, PreferredBuffer = 128, Granularity = -1 };
    Equal("32 64 128 256 512", string.Join(" ", AsioDrivers.BufferSizes(pow2)), "powers of two");
    var step = new AsioDrivers.Info { MinBuffer = 16, MaxBuffer = 256, PreferredBuffer = 144, Granularity = 16 };
    Equal("16 32 48 64 96 128 144 192 256", string.Join(" ", AsioDrivers.BufferSizes(step)), "steps of 16, with the preferred");
    var one = new AsioDrivers.Info { MinBuffer = 256, MaxBuffer = 256, PreferredBuffer = 256, Granularity = 0 };
    Equal("256", string.Join(" ", AsioDrivers.BufferSizes(one)), "a single size");
    Equal(0, AsioDrivers.BufferSizes(null).Count, "nothing read");
  }

  static void TestWorkersChoice() {
    Equal("1 2 3 4 5 6 7 8 10 12 14 16 20 24", string.Join(" ", Workers.Choices(24)), "counts offered on 24 cores");
    Equal("1 2 3 4 5 6", string.Join(" ", Workers.Choices(6)), "six cores");
    Equal("1 2 3 4 5 6 7 8 10 12 14 16 20 22", string.Join(" ", Workers.Choices(22)), "the core count closes the list");
    var r = Recomp.Load(FakeRecomp());
    var g = r.Games.First(x => x.Id == "py");
    try {
      Workers.Save(Workers.Default);
      var psi = Runner.Setup(r, r.ConfigFor(g), g.Dir, null, null, null);
      Check(!psi.Arguments.ToLowerInvariant().Contains("jobs") && !psi.EnvironmentVariables.ContainsKey(Workers.Variable), "default: the setup decides");
      Workers.Save(6);
      psi = Runner.Setup(r, r.ConfigFor(g), g.Dir, null, null, null);
      Check(psi.Arguments.Contains(OS.Windows ? "-Jobs 6" : "--jobs 6"), "a number is the setup's jobs option: " + psi.Arguments);
      Equal("6", psi.EnvironmentVariables[Workers.Variable], "and PORT_WORKERS");
      Workers.Save(Workers.Auto);
      psi = Runner.Setup(r, r.ConfigFor(g), g.Dir, null, null, null);
      Check(!psi.Arguments.ToLowerInvariant().Contains("jobs"), "automatic: no fixed count");
      Equal("auto", psi.EnvironmentVariables[Workers.Variable], "automatic: the monitor is asked for");
    } finally { Workers.Save(Workers.Default); }
  }

  static void TestScanShowsDiscsAsItFindsThem() {
    var a = new FoundDisc { Path = "/g/b.iso" };
    var b = new FoundDisc { Path = "/g/a.iso" };
    var old = new FoundDisc { Path = "/g/A.iso" };          // the same disc, from the scan before
    var gone = new FoundDisc { Path = "/g/z.iso" };
    var merged = DiscScanner.Merge(new[] { a, b }, new[] { old, gone });
    Equal(3, merged.Count, "found so far plus what the scan has not reached");
    Check(ReferenceEquals(merged[0], b) && ReferenceEquals(merged[1], a) && ReferenceEquals(merged[2], gone), "sorted by path, the new reading wins");
    Equal(0, DiscScanner.Merge(new FoundDisc[0], null).Count, "nothing yet");
    // A scan reports each disc while it runs.
    string folder = Temp();
    var seen = new List<string>();
    var result = DiscScanner.Scan(RecompRegistry.Load(FakeRecomp()), new[] { folder }, null, default, d => seen.Add(d.Path));
    Equal(result.Count, seen.Count, "every disc of the result was reported");
  }

  static void TestRecompileButton() {
    var e = new GameEntry { NoProfile = true };
    Equal(L.T("RECOMPILAR", "RECOMPILE"), Texts.Primary(e, true), "a disc without a profile");
  }

  static void TestGameInstallSafePaths() {
    foreach (string bad in new[] { "../x", "a/../b", "CON", "a/NUL.txt", "a\\b", "/abs", "x:y", "trail." })
      try { GameInstall.SafePath(bad); throw new Exception("accepted " + bad); } catch (InvalidDataException) { }
    GameInstall.SafePath("PSP_GAME/SYSDIR/EBOOT.BIN");
  }

  // ------------------------------------------------------------------ requires_files

  static GameConfig FilesConfig(string search) => GameConfig.Parse(@"{""ini"": ""pc-settings.ini"", ""ini_format"": ""plain"", ""groups"": [
    {""pt"": ""Sistema"", ""en"": ""System"", ""items"": [{""key"": ""always"", ""pt"": ""A"", ""en"": ""A"", ""default"": 0}]},
    {""pt"": ""Extra"", ""en"": ""Extra"", ""requires_files"": {""id"": ""testfiles"", ""key"": ""testfiles_dir"", ""en"": ""Test files"",
      ""files"": [""one.dll"", ""two.dll|two-alt.dll"", ""sub/three.txt""], ""search"": [" + search + @"]},
     ""items"": [{""key"": ""extra_on"", ""pt"": ""B"", ""en"": ""B"", ""default"": 0},
                 {""key"": ""extra_x"", ""pt"": ""C"", ""en"": ""C"", ""default"": 2, ""requires_files"": {""id"": ""other"", ""files"": [""four.dll""], ""search"": []}}]}]}");

  static void ForgetFiles() { FileRequirements.Forget(); Prefs.Set("files_testfiles", ""); Prefs.Set("files_other", ""); }

  static string FilesFolder(string parent, string name, bool complete) {
    string d = Path.Combine(parent, name);
    Directory.CreateDirectory(Path.Combine(d, "sub"));
    File.WriteAllText(Path.Combine(d, "one.dll"), "x");
    File.WriteAllText(Path.Combine(d, "two-alt.dll"), "x");
    if (complete) File.WriteAllText(Path.Combine(d, "sub", "three.txt"), "x");
    return d;
  }

  static void TestRequiresFilesParse() {
    var cfg = FilesConfig("");
    var extra = cfg.Groups[1];
    Check(cfg.Groups[0].Items[0].Files == null, "a setting without requirement");
    Equal("testfiles", extra.Items[0].Files?.Id, "an item takes its group's requirement");
    Equal("other", extra.Items[1].Files?.Id, "an item's own requirement wins");
    Equal("other_dir", extra.Items[1].Files.Key, "default ini key");
    Equal(2, extra.Requirements().Count, "two rows on the group's card");
    Equal(2, cfg.Requirements().Count, "two distinct requirements");
  }

  static void TestRequiresFilesFoundAndHidden() {
    ForgetFiles();
    string port = Temp(), downloads = Temp();
    FilesFolder(downloads, "sdk-incomplete", false);
    string sdk = Path.Combine(downloads, "kit-1.2", "bin", "x64");
    Directory.CreateDirectory(Path.GetDirectoryName(sdk));
    FilesFolder(Path.GetDirectoryName(sdk), "x64", true);
    var cfg = FilesConfig(@"""{port}/game_files"", """ + downloads.Replace("\\", "/") + @""", """ + downloads.Replace("\\", "/") + @"/kit-*/bin/x64""");
    var r = cfg.Groups[1].Files;
    Equal(Path.GetFullPath(sdk), FileRequirements.Found(r, port, null), "found through a wildcard (an SDK's bin/x64)");
    Check(SettingsStore.Visible(cfg.Groups[0].Items[0], cfg, port), "a setting without requirement is shown");
    Check(SettingsStore.Visible(cfg.Groups[1].Items[0], cfg, port), "found: shown");
    Check(!SettingsStore.Visible(cfg.Groups[1].Items[1], cfg, port), "not found: hidden");
    Equal(Path.GetFullPath(sdk), Prefs.Text("files_testfiles", ""), "remembered in the launcher's settings");
    // Written into the ini for the game's scripts.
    File.WriteAllText(Path.Combine(port, "pc-settings.ini"), "always=0\n");
    SettingsStore.WriteFolders(cfg, port);
    var ini = PlainIni.Read(Path.Combine(port, "pc-settings.ini"));
    Equal(Path.GetFullPath(sdk), ini["testfiles_dir"], "folder key in the ini");
    Equal("", ini["other_dir"], "empty when not found");
    // Gone: looked for again, not found, hidden.
    Directory.Delete(Path.Combine(downloads, "kit-1.2"), true);
    Check(FileRequirements.Found(r, port, null) == null, "files removed: not found any more");
    Check(!SettingsStore.Visible(cfg.Groups[1].Items[0], cfg, port), "then hidden");
    Equal("", Prefs.Text("files_testfiles", ""), "the remembered folder is dropped");
    // In the game folder (an immediate subfolder of a search entry).
    FilesFolder(Path.Combine(port, "game_files"), "extras", true);
    Equal(Path.GetFullPath(Path.Combine(port, "game_files", "extras")), FileRequirements.Refresh(r, port, null), "found in a subfolder of the game folder");
  }

  static void TestRequiresFilesNotFound() {
    ForgetFiles();
    var cfg = FilesConfig(@"""{port}/nothing"", ""%PL_TEST_UNSET_VARIABLE%/x"", ""{repo}/y""");
    var r = cfg.Groups[1].Files;
    Check(FileRequirements.Refresh(r, Temp(), null) == null, "nothing anywhere");
    Check(!SettingsStore.Visible(cfg.Groups[1].Items[0], cfg, null), "hidden without a game folder");
    Equal(0, FileRequirements.Expand("%PL_TEST_UNSET_VARIABLE%/x", null, null).Count, "an unset variable names no folder");
    Equal(0, FileRequirements.Expand("{port}/x", null, null).Count, "no game folder: no {port}");
  }

  static void TestRequiresFilesPick() {
    ForgetFiles();
    string port = Temp(), mine = Temp();
    var cfg = FilesConfig("");
    var r = cfg.Groups[1].Files;
    Check(FileRequirements.Refresh(r, port, null) == null, "not found before the pick");
    string bad = FilesFolder(mine, "bad", false);
    Check(!FileRequirements.Pick(r, port, bad, out var missing), "an incomplete folder is refused");
    Equal(1, missing.Count, "one file missing");
    Equal("sub/three.txt", missing[0], "named");
    Check(!SettingsStore.Visible(cfg.Groups[1].Items[0], cfg, port), "still hidden");
    Check(!FileRequirements.Pick(r, port, Path.Combine(mine, "none"), out missing) && missing.Count == 3, "a folder that does not exist");
    string good = FilesFolder(mine, "good", true);
    Check(FileRequirements.Pick(r, port, good, out missing), "a complete folder is kept");
    Check(SettingsStore.Visible(cfg.Groups[1].Items[0], cfg, port), "shown at once");
    FileRequirements.Forget();
    Equal(Path.GetFullPath(good), FileRequirements.Found(r, Temp(), null), "the picked folder is remembered (next start, any game)");
  }
  static void TestRequiresFilesOnAChoice() {
    ForgetFiles();
    string port = Temp(), mine = Temp();
    var cfg = GameConfig.Parse(@"{""groups"": [{""pt"": ""V"", ""en"": ""V"", ""items"": [{""key"": ""up"", ""pt"": ""U"", ""en"": ""U"", ""default"": 0, ""choices"": [
      {""v"": 0, ""pt"": ""A"", ""en"": ""A""}, {""v"": 2, ""pt"": ""B"", ""en"": ""B"", ""requires_files"": {""id"": ""other"", ""files"": [""four.dll""], ""search"": []}}]}]}]}");
    var s = cfg.Groups[0].Items[0];
    Check(SettingsStore.Visible(s, cfg, port), "the setting itself is shown");
    Check(SettingsStore.Offered(s.Choices[0], cfg, port), "a plain choice is offered");
    Check(!SettingsStore.Offered(s.Choices[1], cfg, port), "a choice without its files is not");
    Equal(1, cfg.Groups[0].Requirements().Count, "its row is on the group's card");
    File.WriteAllText(Path.Combine(mine, "four.dll"), "x");
    Check(FileRequirements.Pick(s.Choices[1].Files, port, mine, out _), "picked");
    Check(SettingsStore.Offered(s.Choices[1], cfg, port), "then offered");
  }
}

}
