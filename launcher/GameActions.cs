// What the launcher does to a game besides building and playing it: desktop shortcuts with the game's cover as their
// icon, removing a game from the library (its files stay) and deleting it from the PC.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PortLauncher {

sealed partial class MainForm {
  BuildJob build;            // the build in progress, or null
  Process buildProc;         // its setup (or patches) process
  Process gameProc;          // the game being played, or null
  string playingKey;         // the library key of that game
  Recomp playingRecomp;

  bool Building => build != null;
  bool Playing => gameProc != null && !gameProc.HasExited;
  bool IsBuilding(GameEntry e) => build != null && e != null && e.Key == build.Key;
  bool IsPlaying(GameEntry e) => Playing && e != null && e.Key == playingKey;
  // A recompiler a build or the game in play is using (it is not updated under them).
  bool RecompInUse(Recomp r) => r != null && (build != null && build.Recomp == r || Playing && playingRecomp == r);

  BuildJob NewBuild(string source = null) =>
      new BuildJob { Key = Current?.Key ?? "kit", Root = root, Cfg = cfg, Recomp = recomp, Game = game, Source = source };

  string BuildName => build?.Cfg?.Game ?? "";

  void TellBuilding() =>
      Dialog.Info(this, Text, L.T($"{BuildName} ainda está sendo montado. Dá para jogar outro jogo enquanto isso, mas só uma montagem por vez: espere ela terminar (ou pare ela no log).",
                                  $"{BuildName} is still being built. You can play another game meanwhile, but only one build runs at a time: wait for it to finish (or stop it in the log)."));

  // ------------------------------------------------------------------ desktop shortcuts

  static string DesktopDir => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

  static string SafeFileName(string name) =>
      new string((name ?? "Game").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();

  // The launcher itself is the shortcut target: it plays and keeps the settings at hand. Its icon is the game's cover.
  void CreateShortcut() => CreateShortcut(new BuildJob { Key = Current?.Key ?? "kit", Root = root, Cfg = cfg, Recomp = recomp, Game = game });

  void CreateShortcut(BuildJob b) {
    try {
      // Recompiler mode: this launcher, opened on the game; a kit: a copy of the launcher inside it.
      string exe = Lib ? launcherPath : Path.Combine(b.Root, Path.GetFileName(launcherPath));
      if (!File.Exists(exe)) File.Copy(launcherPath, exe);
      var shellType = Type.GetTypeFromProgID("WScript.Shell");
      dynamic shell = Activator.CreateInstance(shellType);
      dynamic link = shell.CreateShortcut(Path.Combine(DesktopDir, SafeFileName(b.Cfg.Game) + ".lnk"));
      link.TargetPath = exe;
      if (Lib && b.Recomp != null && b.Game != null) link.Arguments = $"--game \"{registry.KnownFor(b.Recomp)?.Id}/{b.Game.Id}\"";
      link.WorkingDirectory = b.Root;
      string icon = GameIcon(library.Entries.FirstOrDefault(x => x.Key == b.Key), b.Root);
      link.IconLocation = (icon ?? exe) + ",0";
      link.Save();
    } catch (Exception ex) {
      AppendLog("Shortcut: " + ex.Message);
    }
  }

  // The game's cover as an icon (icon.ico in the game's folder), or null when the game has no cover yet.
  string GameIcon(GameEntry e, string dir) {
    if (dir == null || !Directory.Exists(dir)) return null;
    Bitmap cover = e?.Cover;
    bool own = false;
    try {
      if (cover == null && e != null) {
        cover = Covers.Find(e.Key, e.Serial, e.Dir, e.Disc, Covers.UrlFor(e.Console, e.Recomp), Prefs.Bool("online_covers", true), CoverThumb.Load);
        own = cover != null;
      }
      if (cover == null) return null;
      string file = Path.Combine(dir, "icon.ico");
      IconFile.Write(cover, file);
      return file;
    } catch (Exception) {
      return null;
    } finally {
      if (own) cover.Dispose();
    }
  }

  // The desktop shortcuts this launcher made, by the game they open (their "--game" argument).
  static Dictionary<string, string> GameShortcuts() {
    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    try {
      dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
      foreach (string f in Directory.GetFiles(DesktopDir, "*.lnk")) {
        try {
          dynamic link = shell.CreateShortcut(f);
          string args = (string)link.Arguments ?? "";
          var m = System.Text.RegularExpressions.Regex.Match(args, "--game \"([^\"]+)\"");
          if (m.Success) d[m.Groups[1].Value] = f;
        } catch (Exception) { }
      }
    } catch (Exception) { }
    return d;
  }

  // Shortcuts made before they had the game's picture (the launcher's logo): they get the cover once it is loaded.
  void UpdateShortcutIcons() {
    if (!Lib || !OS.Windows) return;
    var links = GameShortcuts();
    if (links.Count == 0) return;
    try {
      dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
      foreach (var e in library.Entries) {
        if (e.Cover == null || e.Dir == null || !links.TryGetValue(e.Key, out string f)) continue;
        dynamic link = shell.CreateShortcut(f);
        string icon = ((string)link.IconLocation ?? "").Split(',')[0];
        if (icon.Length > 0 && !icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(icon)) continue;
        string ico = GameIcon(e, e.Dir);
        if (ico == null) continue;
        link.IconLocation = ico + ",0";
        link.Save();
      }
    } catch (Exception ex) { AppendLog("Shortcut: " + ex.Message); }
  }

  // ------------------------------------------------------------------ remove from the library / delete

  // The game leaves the library; nothing on the disk changes. Opening its disc again (or Game > Show removed games)
  // brings it back.
  void RemoveFromLibrary(GameEntry e) {
    if (e == null || IsBuilding(e) || IsPlaying(e)) return;
    if (!Dialog.Ask(this, e.Name, L.T("Tirar este jogo da biblioteca? Nenhum arquivo é apagado: o disco e a versão instalada ficam onde estão.\n\nPara ele voltar: Jogo > Mostrar jogos removidos, ou abrir o disco dele de novo.",
                                      "Take this game out of the library? No file is deleted: the disc and the installed version stay where they are.\n\nTo bring it back: Game > Show removed games, or open its disc again."),
                    L.T("Remover", "Remove"), L.T("Cancelar", "Cancel"))) return;
    HiddenGames.Hide(e.Key);
    BuildEntries();
    RefreshStatus();
  }

  void ShowRemovedGames() {
    HiddenGames.Clear();
    BuildEntries();
    RefreshStatus();
  }

  static List<string> InstalledParts(GameEntry e) => GameRemoval.InstalledParts(e);
  static string Gb(long bytes) => GameRemoval.Size(bytes);

  async void DeleteGame(GameEntry e) {
    if (e == null || !Lib) return;
    if (IsBuilding(e) || IsPlaying(e)) {
      Dialog.Info(this, e.Name, L.T("Pare a montagem (ou feche o jogo) antes de apagar.", "Stop the build (or close the game) before deleting it."));
      return;
    }
    var parts = InstalledParts(e);
    bool hasDisc = e.Disc != null && (File.Exists(e.Disc) || Directory.Exists(e.Disc));
    if (parts.Count == 0 && !hasDisc) { Dialog.Info(this, e.Name, L.T("Não há nada deste jogo para apagar no PC.", "There is nothing of this game to delete on the PC.")); return; }
    Cursor = Cursors.WaitCursor;
    long installedSize = 0, discSize = 0;
    await System.Threading.Tasks.Task.Run(() => { installedSize = parts.Sum(GameRemoval.SizeOf); if (hasDisc) discSize = GameRemoval.SizeOf(e.Disc); });
    Cursor = Cursors.Default;
    bool deleteInstalled = false, deleteDisc = false;
    if (parts.Count > 0) {
      if (!Dialog.Ask(this, e.Name, L.T("Apagar a versão instalada deste jogo (" + Gb(installedSize) + ")? Os arquivos vão para a Lixeira.\n\n", "Delete the installed version of this game (" + Gb(installedSize) + ")? The files go to the Recycle Bin.\n\n") +
                                    string.Join("\n", parts), L.T("Apagar", "Delete"), L.T("Cancelar", "Cancel"), true)) return;
      deleteInstalled = true;
    }
    if (hasDisc)
      deleteDisc = Dialog.Ask(this, e.Name, L.T("Apagar também o disco do jogo (" + Gb(discSize) + ")? Sem ele, o jogo só pode ser instalado de novo com outra cópia.\n\n", "Delete the game's disc as well (" + Gb(discSize) + ")? Without it the game can only be installed again from another copy.\n\n") + e.Disc,
                              L.T("Apagar o disco", "Delete the disc"), L.T("Manter o disco", "Keep the disc"), true);
    if (!deleteInstalled && !deleteDisc) return;
    var tab = logs.Open("delete:" + e.Key, L.T("Apagar  ·  ", "Delete  ·  ") + e.Name);
    tab.Begin(L.T("Apagando...", "Deleting..."));
    var targets = (deleteInstalled ? parts : new List<string>()).Concat(deleteDisc ? new[] { e.Disc } : new string[0]).ToList();
    string error = null;
    await System.Threading.Tasks.Task.Run(() => {
      foreach (string p in targets) {
        try {
          if (Directory.Exists(p)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
          else if (File.Exists(p)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
          tab.Append(L.T("Apagado: ", "Deleted: ") + p);
        } catch (Exception ex) { error = ex.Message; tab.Append(p + ": " + ex.Message); }
      }
    });
    // The desktop shortcut goes with the installed version.
    if (deleteInstalled && GameShortcuts().TryGetValue(e.Key, out string lnk)) { try { File.Delete(lnk); } catch (Exception) { } }
    tab.End(error == null, error == null ? L.T("Pronto. Os arquivos estão na Lixeira.", "Done. The files are in the Recycle Bin.") : L.T("Alguns arquivos não foram apagados: ", "Some files were not deleted: ") + error);
    if (e.Recomp != null) {
      var fresh = registry.Reload(e.Recomp);
      if (recomp == e.Recomp) { recomp = fresh; game = null; root = null; }
    }
    Covers.ClearCustom(e.Key);
    Rescan();
  }
}

// A Windows icon made of a picture: the picture fitted into a square with a transparent border, at the sizes Explorer
// asks for (each one a PNG inside the .ico).
static class IconFile {
  public static void Write(Image picture, string file) {
    var sizes = new[] { 256, 64, 48, 32, 16 };
    var pngs = new List<byte[]>();
    foreach (int s in sizes) {
      using (var b = new Bitmap(s, s, PixelFormat.Format32bppArgb))
      using (var g = Graphics.FromImage(b)) {
        g.Clear(Color.Transparent);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = Math.Min((float)s / picture.Width, (float)s / picture.Height);
        float w = picture.Width * k, h = picture.Height * k;
        var r = new RectangleF((s - w) / 2, (s - h) / 2, w, h);
        float radius = s >= 48 ? s / 16f : 0;
        if (radius > 0) {
          using (var path = new GraphicsPath()) {
            path.AddArc(r.X, r.Y, radius * 2, radius * 2, 180, 90);
            path.AddArc(r.Right - radius * 2, r.Y, radius * 2, radius * 2, 270, 90);
            path.AddArc(r.Right - radius * 2, r.Bottom - radius * 2, radius * 2, radius * 2, 0, 90);
            path.AddArc(r.X, r.Bottom - radius * 2, radius * 2, radius * 2, 90, 90);
            path.CloseFigure();
            using (var brush = new TextureBrush(picture, WrapMode.Clamp)) {
              brush.TranslateTransform(r.X, r.Y);
              brush.ScaleTransform(k, k);
              g.FillPath(brush, path);
            }
          }
        } else {
          g.DrawImage(picture, r);
        }
        using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); pngs.Add(ms.ToArray()); }
      }
    }
    string temp = file + ".part";
    using (var f = new BinaryWriter(File.Create(temp))) {
      f.Write((ushort)0); f.Write((ushort)1); f.Write((ushort)sizes.Length);
      int offset = 6 + 16 * sizes.Length;
      for (int i = 0; i < sizes.Length; ++i) {
        f.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); f.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
        f.Write((byte)0); f.Write((byte)0);
        f.Write((ushort)1); f.Write((ushort)32);
        f.Write(pngs[i].Length); f.Write(offset);
        offset += pngs[i].Length;
      }
      foreach (var p in pngs) f.Write(p);
    }
    if (File.Exists(file)) File.Delete(file);
    File.Move(temp, file);
  }
}

}
