// A game's files as the launcher manages them, shared by the Windows and the Linux / macOS launchers: the build
// that runs for one game while another is played, games taken out of the library, and what deleting a game removes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace PortLauncher {

// A build (game files copied, setup, patches) and the game it was started for: the selection can move to another
// game, and that game can be played, while the build goes on.
sealed class BuildJob {
  public string Key, Root, Source;
  public GameConfig Cfg;
  public Recomp Recomp;
  public RecompGame Game;
  public bool Installed => Root != null && Cfg?.Exe != null && File.Exists(Path.Combine(Root, Cfg.Exe));
}

// Games the player took out of the library (their keys, in the launcher's preferences). Their files stay.
static class HiddenGames {
  public static HashSet<string> Load() =>
      new HashSet<string>(Prefs.Text("hidden_games", "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
  public static void Hide(string key) { var s = Load(); s.Add(key); Prefs.Set("hidden_games", string.Join("|", s)); }
  public static void Show(string key) { var s = Load(); if (s.Remove(key)) Prefs.Set("hidden_games", string.Join("|", s)); }
  public static void Clear() => Prefs.Set("hidden_games", "");
}

static class GameRemoval {
  // What deleting the game removes: the installed version (a port the player added: its whole folder; a game of the
  // recompiler's repository: only what the install made in it, its profile stays).
  public static List<string> InstalledParts(GameEntry e) {
    var parts = new List<string>();
    if (e?.Dir == null || !Directory.Exists(e.Dir) || e.Recomp == null) return parts;
    char sep = Path.DirectorySeparatorChar;
    string full = Path.GetFullPath(e.Dir).TrimEnd(sep);
    string ports = Path.GetFullPath(e.Recomp.PortsDir).TrimEnd(sep) + sep;
    if (full.StartsWith(ports, OS.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) { parts.Add(full); return parts; }
    foreach (string name in new[] { "build", "game_files", "game-install-report.json", "setup-log.txt", "icon.ico", "icon.png" }) {
      string p = Path.Combine(full, name);
      if (Directory.Exists(p) || File.Exists(p)) parts.Add(p);
    }
    return parts;
  }

  public static long SizeOf(string path) {
    try {
      if (File.Exists(path)) return new FileInfo(path).Length;
      return new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => { try { return f.Length; } catch (Exception) { return 0L; } });
    } catch (Exception) { return 0; }
  }

  public static string Size(long bytes) => bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0") + " GB" : Math.Max(1, bytes >> 20) + " MB";

  // Linux / macOS: a file or folder to the trash (gio on Linux, the Finder on macOS). Throws when it could not go
  // there: nothing is deleted for good behind the player's back.
  public static void Trash(string path) {
    if (OS.Windows) throw new PlatformNotSupportedException();
    ProcessStartInfo psi = OS.Mac
        ? new ProcessStartInfo("osascript", "-e " + OS.Quote("tell application \"Finder\" to delete POSIX file \"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""))
        : new ProcessStartInfo("gio", "trash " + OS.Quote(path));
    psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardError = true; psi.RedirectStandardOutput = true;
    using (var p = Process.Start(psi)) {
      string err = p.StandardError.ReadToEnd();
      p.WaitForExit();
      if (p.ExitCode != 0 || File.Exists(path) || Directory.Exists(path))
        throw new IOException(L.T("Não foi possível mandar para a lixeira: ", "Could not move to the trash: ") + path + (err.Trim().Length > 0 ? " (" + err.Trim() + ")" : ""));
    }
  }
}

}
