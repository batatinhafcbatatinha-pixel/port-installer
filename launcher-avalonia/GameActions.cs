// What the launcher does to a game besides building and playing it (Linux / macOS): desktop shortcuts with the
// game's cover as their icon, removing a game from the library (its files stay) and deleting it (to the trash).
// The Windows launcher's GameActions.cs does the same.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace PortLauncher {

sealed partial class MainWindow {
  BuildJob build;            // the build in progress, or null
  Process buildProc;         // its setup (or patches) process
  Process gameProc;          // the game being played, or null
  string playingKey;         // the library key of that game
  Recomp playingRecomp;

  bool Building => build != null;
  bool Playing => gameProc != null && !HasExited(gameProc);
  bool IsBuilding(GameEntry e) => build != null && e != null && e.Key == build.Key;
  bool IsPlaying(GameEntry e) => Playing && e != null && e.Key == playingKey;
  // A recompiler a build or the game in play is using (it is not updated under them).
  bool RecompInUse(Recomp r) => r != null && (build != null && build.Recomp == r || Playing && playingRecomp == r);

  BuildJob NewBuild(string source = null) =>
      new BuildJob { Key = Current?.Key ?? "kit", Root = root, Cfg = cfg, Recomp = recomp, Game = game, Source = source };

  string BuildName => build?.Cfg?.Game ?? "";

  async Task TellBuilding() =>
      await Dialog.Info(this, Title, L.T($"{BuildName} ainda está sendo montado. Dá para jogar outro jogo enquanto isso, mas só uma montagem por vez: espere ela terminar (ou pare ela no log).",
                                         $"{BuildName} is still being built. You can play another game meanwhile, but only one build runs at a time: wait for it to finish (or stop it in the log)."));

  // ------------------------------------------------------------------ desktop shortcuts

  // The launcher itself is the shortcut target: it plays and keeps the settings at hand. Its icon is the game's cover.
  public void CreateShortcut() => CreateShortcut(new BuildJob { Key = Current?.Key ?? "kit", Root = root, Cfg = cfg, Recomp = recomp, Game = game });

  void CreateShortcut(BuildJob b) {
    try {
      string args = Lib && b.Recomp != null && b.Game != null ? "--game " + OS.Quote(registry.KnownFor(b.Recomp)?.Id + "/" + b.Game.Id) : "";
      string icon = GameIcon(library.Entries.FirstOrDefault(x => x.Key == b.Key), b.Root);
      string file = Shortcuts.Create(b.Cfg.Game, OS.ExePath, args, b.Root, icon);
      AppendLog(L.T("Atalho: ", "Shortcut: ") + file);
    } catch (Exception ex) {
      AppendLog("Shortcut: " + ex.Message);
    }
  }

  // The game's cover as a square PNG (icon.png in the game's folder), or null without a cover: the shortcut then
  // keeps the launcher's icon.
  string GameIcon(GameEntry e, string dir) {
    if (e == null || dir == null || !Directory.Exists(dir)) return null;
    try {
      string file = Covers.Find(e.Key, e.Serial, e.Dir, e.Disc, Covers.UrlFor(e.Console, e.Recomp), Prefs.Bool("online_covers", true), f => f);
      if (file == null) return null;
      using (var cover = new Bitmap(file))
      using (var square = new RenderTargetBitmap(new PixelSize(512, 512))) {
        double k = Math.Min(512.0 / cover.PixelSize.Width, 512.0 / cover.PixelSize.Height);
        double w = cover.PixelSize.Width * k, h = cover.PixelSize.Height * k;
        using (var ctx = square.CreateDrawingContext())
          ctx.DrawImage(cover, new Rect(0, 0, cover.PixelSize.Width, cover.PixelSize.Height), new Rect((512 - w) / 2, (512 - h) / 2, w, h));
        string png = Path.Combine(dir, "icon.png");
        square.Save(png);
        return png;
      }
    } catch (Exception) {
      return null;
    }
  }

  // Linux: shortcuts made before they had the game's picture get it once the covers are loaded.
  void UpdateShortcutIcons() {
    if (!Lib || OS.Windows || OS.Mac) return;
    foreach (var e in library.Entries.ToList()) {
      if (e.Cover == null || e.Dir == null || !e.Installed) continue;
      string png = Path.Combine(e.Dir, "icon.png");
      if (!File.Exists(png)) png = GameIcon(e, e.Dir);
      if (png != null) Shortcuts.SetLinuxIcon(e.Key, png);
    }
  }

  // ------------------------------------------------------------------ remove from the library / delete

  async void RemoveFromLibrary(GameEntry e) {
    if (e == null || IsBuilding(e) || IsPlaying(e)) return;
    if (!await Dialog.Ask(this, e.Name, L.T("Tirar este jogo da biblioteca? Nenhum arquivo é apagado: o disco e a versão instalada ficam onde estão.\n\nPara ele voltar: Jogo > Mostrar jogos removidos, ou abrir o disco dele de novo.",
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

  async void DeleteGame(GameEntry e) {
    if (e == null || !Lib) return;
    if (IsBuilding(e) || IsPlaying(e)) {
      await Dialog.Info(this, e.Name, L.T("Pare a montagem (ou feche o jogo) antes de apagar.", "Stop the build (or close the game) before deleting it."));
      return;
    }
    var parts = GameRemoval.InstalledParts(e);
    bool hasDisc = e.Disc != null && (File.Exists(e.Disc) || Directory.Exists(e.Disc));
    if (parts.Count == 0 && !hasDisc) { await Dialog.Info(this, e.Name, L.T("Não há nada deste jogo para apagar no PC.", "There is nothing of this game to delete on the PC.")); return; }
    long installedSize = 0, discSize = 0;
    await Task.Run(() => { installedSize = parts.Sum(GameRemoval.SizeOf); if (hasDisc) discSize = GameRemoval.SizeOf(e.Disc); });
    bool deleteInstalled = false, deleteDisc = false;
    if (parts.Count > 0) {
      if (!await Dialog.Ask(this, e.Name, L.T("Apagar a versão instalada deste jogo (" + GameRemoval.Size(installedSize) + ")? Os arquivos vão para a lixeira.\n\n", "Delete the installed version of this game (" + GameRemoval.Size(installedSize) + ")? The files go to the trash.\n\n") +
                                          string.Join("\n", parts), L.T("Apagar", "Delete"), L.T("Cancelar", "Cancel"), true)) return;
      deleteInstalled = true;
    }
    if (hasDisc)
      deleteDisc = await Dialog.Ask(this, e.Name, L.T("Apagar também o disco do jogo (" + GameRemoval.Size(discSize) + ")? Sem ele, o jogo só pode ser instalado de novo com outra cópia.\n\n", "Delete the game's disc as well (" + GameRemoval.Size(discSize) + ")? Without it the game can only be installed again from another copy.\n\n") + e.Disc,
                                    L.T("Apagar o disco", "Delete the disc"), L.T("Manter o disco", "Keep the disc"), true);
    if (!deleteInstalled && !deleteDisc) return;
    var tab = logs.Open("delete:" + e.Key, L.T("Apagar  ·  ", "Delete  ·  ") + e.Name);
    SetLogVisible(true);
    tab.Begin(L.T("Apagando...", "Deleting..."));
    var targets = (deleteInstalled ? parts : new List<string>()).Concat(deleteDisc ? new[] { e.Disc } : new string[0]).ToList();
    string error = null;
    await Task.Run(() => {
      foreach (string p in targets) {
        try { GameRemoval.Trash(p); tab.Append(L.T("Na lixeira: ", "In the trash: ") + p); }
        catch (Exception ex) { error = ex.Message; tab.Append(ex.Message); }
      }
    });
    tab.End(error == null, error == null ? L.T("Pronto. Os arquivos estão na lixeira.", "Done. The files are in the trash.") : L.T("Alguns arquivos não foram apagados: ", "Some files were not deleted: ") + error);
    if (e.Recomp != null) {
      var fresh = registry.Reload(e.Recomp);
      if (recomp == e.Recomp) { recomp = fresh; game = null; root = null; }
    }
    Covers.ClearCustom(e.Key);
    Rescan();
  }
}

}
