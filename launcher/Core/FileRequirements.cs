// Files the player provides for some settings (launcher.json "requires_files" on a group or an item): looked for
// automatically in the listed folders and their immediate subfolders, or picked by hand on the PC settings page.
// The settings that need them are hidden until every file is in one folder; the folder is remembered in the
// launcher's preferences (files_<id>) and written into the game's ini (key, default <id>_dir) for its scripts.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PortLauncher {

sealed class FileRequirement {
  public string Id, Key, Pt, En;
  public List<string> Files = new List<string>();    // each "a|b" is satisfied by either name; "/" may name a subfolder
  public List<string> Search = new List<string>();   // %ENV%, ~, {port}, {repo}; * and ? in a folder name

  public static FileRequirement Parse(object value) {
    if (!(value is IDictionary<string, object> d)) return null;
    string Str(string k) => d.TryGetValue(k, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
    List<string> Strings(string k) =>
        d.TryGetValue(k, out var v) && v is IEnumerable e && !(v is string) ? e.OfType<object>().Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)).Where(x => !string.IsNullOrWhiteSpace(x)).ToList() : new List<string>();
    var r = new FileRequirement { Id = Str("id"), Files = Strings("files"), Search = Strings("search") };
    if (string.IsNullOrWhiteSpace(r.Id) || r.Files.Count == 0) return null;
    r.Key = Str("key") ?? r.Id + "_dir";
    r.Pt = Str("pt") ?? Str("en") ?? r.Id;
    r.En = Str("en") ?? r.Pt;
    return r;
  }
}

static class FileRequirements {
  // Id + the game folder -> the folder found (null: looked for, not found). Filled on first use (the launcher's start)
  // and again by Refresh (the settings page opening) and Pick.
  static readonly Dictionary<string, string> found = new Dictionary<string, string>();
  static readonly object gate = new object();

  static string PrefKey(FileRequirement r) => "files_" + r.Id;
  static string CacheKey(FileRequirement r, string root) => r.Id + "|" + (root ?? "");

  // The listed files that are not in dir (for "a|b", the whole entry).
  public static List<string> Missing(FileRequirement r, string dir) {
    var missing = new List<string>();
    foreach (string entry in r.Files) {
      bool any = false;
      foreach (string name in entry.Split('|')) {
        string n = name.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        try { if (n.Length > 0 && dir != null && File.Exists(Path.Combine(dir, n))) { any = true; break; } } catch (Exception) { }
      }
      if (!any) missing.Add(entry.Replace("|", " / "));
    }
    return missing;
  }

  public static bool Has(FileRequirement r, string dir) {
    try { return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) && Missing(r, dir).Count == 0; } catch (Exception) { return false; }
  }

  // The folder with every file, or null. Uses what was found before while it still holds the files.
  public static string Found(FileRequirement r, string root, string repo) {
    if (r == null) return null;
    lock (gate) {
      if (found.TryGetValue(CacheKey(r, root), out var d) && (d == null || Has(r, d))) return d;
    }
    return Refresh(r, root, repo);
  }

  // Looks again: the remembered folder first, then the search list.
  public static string Refresh(FileRequirement r, string root, string repo) {
    if (r == null) return null;
    string saved = Prefs.Text(PrefKey(r), "");
    string d = Has(r, saved) ? saved : Candidates(r, root, repo).FirstOrDefault(x => Has(r, x));
    if (d != null && d != saved) Prefs.Set(PrefKey(r), d);
    else if (d == null && saved.Length > 0) Prefs.Set(PrefKey(r), "");
    lock (gate) found[CacheKey(r, root)] = d;
    return d;
  }

  // A folder the player chose: kept when every file is there; otherwise missing names what is not.
  public static bool Pick(FileRequirement r, string root, string dir, out List<string> missing) {
    missing = new List<string>();
    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) { missing.AddRange(r.Files.Select(f => f.Replace("|", " / "))); return false; }
    string full = Path.GetFullPath(dir);
    missing = Missing(r, full);
    if (missing.Count > 0) return false;
    Prefs.Set(PrefKey(r), full);
    lock (gate) {
      foreach (string k in found.Keys.Where(k => k.StartsWith(r.Id + "|", StringComparison.Ordinal)).ToList()) found.Remove(k);
      found[CacheKey(r, root)] = full;
    }
    return true;
  }

  // Test aid: forget what was found in this process.
  public static void Forget() { lock (gate) found.Clear(); }

  // Every folder to look in: each search entry (expanded) and its immediate subfolders.
  public static IEnumerable<string> Candidates(FileRequirement r, string root, string repo) {
    var seen = new HashSet<string>(OS.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    foreach (string pattern in r.Search)
      foreach (string dir in Expand(pattern, root, repo)) {
        if (seen.Add(dir)) yield return dir;
        string[] subs;
        try { subs = Directory.GetDirectories(dir); } catch (Exception) { continue; }
        foreach (string sub in subs) if (seen.Add(sub)) yield return sub;
      }
  }

  // The existing folders a search entry names: {port} the game's folder, {repo} the recompiler, ~ the user's home,
  // %NAME% a variable, * and ? a wildcard within one folder name. An entry whose token or variable is unknown names none.
  public static List<string> Expand(string pattern, string root, string repo) {
    var list = new List<string>();
    if (string.IsNullOrWhiteSpace(pattern)) return list;
    string p = pattern.Trim();
    if (p.Contains("{port}")) { if (root == null) return list; p = p.Replace("{port}", root); }
    if (p.Contains("{repo}")) { if (repo == null) return list; p = p.Replace("{repo}", repo); }
    if (p == "~" || p.StartsWith("~/") || p.StartsWith("~\\"))
      p = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + p.Substring(1);
    p = Environment.ExpandEnvironmentVariables(p);
    if (p.Contains("%") || p.Contains("{")) return list;
    char sep = Path.DirectorySeparatorChar;
    p = p.Replace('/', sep).Replace('\\', sep);
    string start;
    try { if (!Path.IsPathRooted(p)) return list; start = Path.GetPathRoot(p); } catch (Exception) { return list; }
    var current = new List<string> { start };
    foreach (string part in p.Substring(start.Length).Split(new[] { sep }, StringSplitOptions.RemoveEmptyEntries)) {
      var next = new List<string>();
      foreach (string dir in current) {
        try {
          if (part.IndexOfAny(new[] { '*', '?' }) >= 0) next.AddRange(Directory.GetDirectories(dir, part).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
          else if (part == "..") next.Add(Path.GetDirectoryName(dir.TrimEnd(sep)) ?? dir);
          else if (part != ".") next.Add(Path.Combine(dir, part));
          else next.Add(dir);
        } catch (Exception) { }
      }
      current = next.Take(256).ToList();
      if (current.Count == 0) break;
    }
    foreach (string dir in current) { try { if (Directory.Exists(dir)) list.Add(Path.GetFullPath(dir)); } catch (Exception) { } }
    return list;
  }
}

}
