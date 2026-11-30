// The Recompilers page (as launcher/RecompsPage.cs): every recompiler the launcher knows, whether it is on this computer
// and whether it has a version for this system, and buttons to download one (its source from GitHub, nothing from any
// game), point at a folder that already holds it, open it, or update it when its channel (Updates > Update channel) has
// a newer commit. A download or an update runs in its own log tab and its button turns into Stop while it runs; the
// page can stay open meanwhile, and so can the rest of the launcher.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PortLauncher {

sealed partial class MainWindow {
  readonly Dictionary<string, CancellationTokenSource> recompJobs = new Dictionary<string, CancellationTokenSource>();   // recompiler id -> its download or update
  readonly Dictionary<string, RecompNews> recompNews = new Dictionary<string, RecompNews>();                           // recompiler id -> what its channel offers
  Task<string> newsTask;
  bool newsRunning;
  DateTime newsAt = DateTime.MinValue;
  RecompsPage recompsPage;   // the Recompilers page while it shows

  // Busy, or a recompiler downloading or updating (the language and a launcher update wait for both).
  bool AnyJob => Busy || recompJobs.Count > 0;

  internal bool RecompRunning(string id) => id != null && recompJobs.ContainsKey(id);
  internal RecompNews NewsFor(string id) => id != null && recompNews.TryGetValue(id, out var n) ? n : null;
  internal bool NewsChecking => newsRunning;
  internal string NewsError;

  bool RecompBusy(Recomp r) => r != null && registry?.KnownFor(r) is KnownRecomp k && recompJobs.ContainsKey(k.Id);

  // A game of a recompiler that is being updated waits for the update (its scripts and profiles are changing).
  async Task<bool> WaitForRecomp(Recomp r) {
    if (!RecompBusy(r)) return false;
    await Dialog.Info(this, r.Name, L.T($"O {r.Name} está sendo atualizado. Espere terminar (acompanhe no log) ou pare a atualização.",
                                        $"{r.Name} is being updated. Wait for it to finish (see the log) or stop the update."));
    return true;
  }

  void RecompsChanged() {
    recompsPage?.Fill();
    RefreshStatus();
  }

  internal void StopRecompJob(string id) {
    if (id != null && recompJobs.TryGetValue(id, out var c)) c.Cancel();
  }

  // What each installed recompiler's channel offers (the Recompilers page and the update bar). Returns the first error.
  internal Task<string> CheckRecompNews() {
    if (newsRunning) return newsTask;
    newsRunning = true;
    return newsTask = RunNewsCheck();
  }

  async Task<string> RunNewsCheck() {
    var channel = Updater.Channel;
    var all = registry?.Installed.ToList() ?? new List<KeyValuePair<string, Recomp>>();
    var news = new Dictionary<string, RecompNews>();
    string error = null;
    recompsPage?.Fill();
    try {
      await Task.Run(() => {
        foreach (var kv in all) {
          try { var n = Updater.News(kv.Value, channel); if (n != null) news[kv.Key] = n; }
          catch (Exception ex) { error = error ?? kv.Value.Name + ": " + ex.Message; }
        }
      });
    } finally { newsRunning = false; }
    recompNews.Clear();
    foreach (var kv in news) recompNews[kv.Key] = kv.Value;
    NewsError = error;
    newsAt = DateTime.Now;
    RecompsChanged();
    return error;
  }

  public void ShowRecomps() {
    if (!Lib || page?.Key == "recomps") return;
    var d = new RecompsPage(this, registry);
    ShowPage(new AppPage {
      Key = "recomps", Title = L.T("Recompiladores", "Recompilers"), Sub = L.T("Um por console; os jogos de cada um aparecem na biblioteca", "One per console; each one's games show up in the library"),
      Content = d, Tool = navRecomps,
      Left = () => { if (recompsPage == d) recompsPage = null; if (d.Changed) Rescan(); },
    });
    recompsPage = d;
    if (!NewsChecking && (DateTime.Now - newsAt).TotalMinutes > 5) _ = CheckRecompNews();
  }

  string DefaultRecompParent() {
    if (registry.Home != null && registry.Installed.TryGetValue(registry.Home, out var home)) return Path.GetDirectoryName(home.Root.TrimEnd(Path.DirectorySeparatorChar));
    return Texts.DefaultGamesFolder();
  }

  internal async void DownloadRecomp(KnownRecomp k) {
    if (k == null || recompJobs.ContainsKey(k.Id)) return;
    if (!k.Supported) { await Dialog.Info(this, k.Name, L.T($"O {k.Name} ainda não tem versão para {OS.Name}.", $"{k.Name} has no {OS.Name} version yet.")); return; }
    string parent = DefaultRecompParent();
    try { Directory.CreateDirectory(parent); } catch (Exception) { }
    parent = await Pickers.Folder(this, L.T($"Onde guardar o {k.Name} (uma pasta {k.Folder} é criada dentro)", $"Where to keep {k.Name} (a {k.Folder} folder is created inside)"), parent);
    if (parent == null || recompJobs.ContainsKey(k.Id)) return;
    string target = Path.Combine(parent, k.Folder);
    // A folder this download makes (or that was empty) goes away again when the download stops halfway.
    bool fresh = !Directory.Exists(target) || !Directory.EnumerateFileSystemEntries(target).Any();
    var cancel = new CancellationTokenSource();
    recompJobs[k.Id] = cancel;
    var tab = logs.Open("recomp:" + k.Id, L.T("Baixar ", "Download ") + k.Name);
    tab.Begin(L.T("Baixando ", "Downloading ") + k.Name + "...", cancel.Cancel, L.T("Parar", "Stop"));
    SetLogVisible(true);
    RecompsChanged();
    bool ok = false;
    try {
      string dir = File.Exists(Path.Combine(target, "launcher.json")) ? target
          : await Task.Run(() => Recomp.Download(k.Repo, k.Branch, target, tab.Append, cancel.Token));
      var r = Recomp.Load(dir);
      if (r == null) throw new IOException(L.T("A pasta baixada não tem launcher.json.", "The downloaded folder has no launcher.json."));
      r.EnsureInstallerFiles(tab.Append);
      registry.Remember(k.Id, r.Root);
      registry.Installed[k.Id] = r;
      ok = true;
      tab.End(true, k.Name + L.T(" pronto. Procurando os jogos dele nas suas pastas...", " ready. Looking for its games in your folders..."));
    } catch (Exception ex) {
      bool stopped = ex is OperationCanceledException;
      tab.Append(stopped ? L.T("Parado.", "Stopped.") : ex.Message);
      if (fresh) try { if (Directory.Exists(target)) Directory.Delete(target, true); } catch (Exception) { }
      tab.End(false, stopped ? L.T("Download parado. Nada ficou na pasta; baixe de novo quando quiser.", "Download stopped. Nothing was left in the folder; download it again whenever you like.")
                             : L.T("O download parou. Veja o log.", "The download stopped. See the log."));
    } finally {
      recompJobs.Remove(k.Id);
      cancel.Dispose();
    }
    RecompsChanged();
    if (ok) Rescan();
  }

  internal async void UpdateRecomp(Recomp r, RecompNews news) {
    string id = registry?.KnownFor(r)?.Id ?? r?.Root;
    if (r == null || news?.Sha == null || recompJobs.ContainsKey(id)) return;
    if (RecompInUse(r)) {
      await Dialog.Info(this, r.Name, L.T($"Espere terminar a instalação (ou fechar o jogo) para atualizar o {r.Name}.", $"Wait for the setup to finish (or close the game) to update {r.Name}."));
      return;
    }
    updateBar.IsVisible = false;
    var cancel = new CancellationTokenSource();
    recompJobs[id] = cancel;
    var tab = logs.Open("recomp:" + id, L.T("Atualizar ", "Update ") + r.Name);
    tab.Begin(L.T("Atualizando ", "Updating ") + r.Name + " (" + news.Display + ")...", cancel.Cancel, L.T("Parar", "Stop"));
    SetLogVisible(true);
    RecompsChanged();
    bool ok = false;
    try {
      await Task.Run(() => { Updater.UpdateRecomp(r, news.Sha, tab.Append, cancel.Token); r.EnsureInstallerFiles(tab.Append); });
      ok = true;
      recompNews.Remove(id);
      tab.End(true, r.Name + L.T(" atualizado.", " updated."));
    } catch (OperationCanceledException) {
      tab.Append(L.T("Parado.", "Stopped."));
      tab.End(false, L.T("Atualização parada. O " + r.Name + " continua funcionando; atualize de novo quando quiser.", "Update stopped. " + r.Name + " still works; update it again whenever you like."));
    } catch (Exception ex) {
      tab.Append(ex.Message);
      tab.End(false, L.T("A atualização parou. Veja o log.", "The update stopped. See the log."));
    } finally {
      recompJobs.Remove(id);
      cancel.Dispose();
    }
    if (ok) {
      // The game in the panel follows its recompiler's new profiles; the others come back with the next scan.
      if (!RecompInUse(r) && recomp == r) ReloadRecomp(game?.Id);
      else { registry.Reload(r); Rescan(); }
    }
    RecompsChanged();
  }
}

sealed class RecompsPage : Border {
  readonly RecompRegistry reg;
  readonly MainWindow main;
  readonly StackPanel list = new StackPanel();
  readonly FlatButton check;
  readonly TextBlock checkState;
  public bool Changed;

  public RecompsPage(MainWindow main, RecompRegistry registry) {
    this.main = main;
    reg = registry;
    Padding = new Thickness(28, 4, 28, 18);
    var head = StyledWindow.Words(L.T("Baixe os que quiser: só o código-fonte vem do GitHub, nada de nenhum jogo.",
                                      "Get the ones you want: only source code comes from GitHub, nothing from any game."),
                                  Look.UI(), 10, Look.Text2, new Thickness(0, 0, 16, 0));
    head.MaxWidth = 560;
    head.HorizontalAlignment = HorizontalAlignment.Left;
    check = new FlatButton(L.T("Procurar atualizações", "Check for updates"), ButtonKind.Secondary, 200, 34);
    check.Click += (s, e) => main.CheckRecompNews();
    checkState = StyledWindow.Words("", Look.UI(), 8.5, Look.Text3, new Thickness(0, 4, 0, 0));
    checkState.MaxWidth = 200;
    var checkBox = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
    checkBox.Children.Add(check);
    checkBox.Children.Add(checkState);
    var top = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
    DockPanel.SetDock(checkBox, Dock.Right);
    top.Children.Add(checkBox);
    top.Children.Add(head);
    var dock = new DockPanel();
    DockPanel.SetDock(top, Dock.Top);
    dock.Children.Add(top);
    dock.Children.Add(StyledWindow.Scroller(list));
    Child = dock;
    Fill();
  }

  FlatButton Button(string text, ButtonKind kind, double width, Action click, bool last = false) {
    var b = new FlatButton(text, kind, width, 38) { Margin = last ? new Thickness(0) : new Thickness(0, 0, 8, 0) };
    b.Click += (s, e) => click();
    return b;
  }

  // Called again whenever a download, an update or the check for updates starts or ends.
  public void Fill() {
    check.IsEnabled = !main.NewsChecking;
    checkState.Text = main.NewsChecking ? L.T("Procurando...", "Checking...")
                    : main.NewsError != null ? L.T("Não deu para procurar: ", "Could not check: ") + main.NewsError : "";
    checkState.Foreground = Look.B(main.NewsError != null && !main.NewsChecking ? Look.Danger : Look.Text3);
    list.Children.Clear();
    foreach (var k in reg.Known) {
      reg.Installed.TryGetValue(k.Id, out var r);
      bool here = r != null ? r.Supported : k.Supported;
      bool running = main.RecompRunning(k.Id);
      var news = r != null ? main.NewsFor(k.Id) : null;
      var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
      text.Children.Add(StyledWindow.Words(k.Name, Look.Semi, 11.5, Look.Text, new Thickness(0)));
      string sub = r != null ? L.T("Instalado", "Installed") + "  ·  " + r.Games.Count + L.T(" perfis de jogos", " game profiles") + "\n" + Compact(r.Root) : (L.Pt ? k.Pt : k.En);
      var subText = StyledWindow.Words(sub, Look.UI(), 10, r != null ? Look.Accent : Look.Text3, new Thickness(0, 4, 0, 0));
      subText.MaxWidth = 470;
      subText.HorizontalAlignment = HorizontalAlignment.Left;
      text.Children.Add(subText);
      if (!here) text.Children.Add(StyledWindow.Words(L.T($"Ainda sem versão para {OS.Name}: os jogos dele só montam no Windows por enquanto.", $"No {OS.Name} version yet: its games only build on Windows for now."),
                                                      Look.UI(), 9.5, Look.Warn, new Thickness(0, 4, 0, 0)));
      string state = running ? (r != null ? L.T("Atualizando... acompanhe no log.", "Updating... see the log.") : L.T("Baixando... acompanhe no log.", "Downloading... see the log."))
                   : news != null ? L.T("Atualização disponível: ", "Update available: ") + news.Display : null;
      if (state != null) text.Children.Add(StyledWindow.Words(state, Look.Semi, 9, running ? Look.Text2 : Look.Blue, new Thickness(0, 4, 0, 0)));
      var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      string id = k.Id;
      if (running) {
        // The same place as the button that started it: a click stops the download or the update at once.
        buttons.Children.Add(Button(L.T("Parar", "Stop"), ButtonKind.Danger, 120, () => main.StopRecompJob(id), r == null));
      } else if (r == null) {
        var get = Button(L.T("Baixar", "Download"), ButtonKind.Primary, 120, () => main.DownloadRecomp(k));
        get.IsEnabled = here;
        buttons.Children.Add(get);
        buttons.Children.Add(Button(L.T("Já tenho...", "Locate..."), ButtonKind.Secondary, 120, () => Locate(k), true));
      } else if (news != null) {
        buttons.Children.Add(Button(L.T("Atualizar", "Update"), ButtonKind.Primary, 120, () => main.UpdateRecomp(r, news)));
      }
      if (r != null) {
        var rootDir = r.Root;
        buttons.Children.Add(Button(L.T("Abrir pasta", "Open folder"), ButtonKind.Secondary, 130, () => OS.OpenFolder(rootDir), reg.Home == k.Id));
        if (reg.Home != k.Id) {
          var forget = Button(L.T("Tirar da lista", "Remove"), ButtonKind.Secondary, 130, async () => {
            if (!await Dialog.Ask(main, L.T("Recompiladores", "Recompilers"), L.T($"Tirar o {k.Name} do launcher? A pasta fica no disco ({rootDir}).", $"Remove {k.Name} from the launcher? The folder stays on disk ({rootDir})."),
                                  L.T("Tirar", "Remove"), L.T("Cancelar", "Cancel"))) return;
            reg.Forget(k.Id); Changed = true; Fill();
          }, true);
          forget.IsEnabled = !running;
          buttons.Children.Add(forget);
        }
      }
      var row = new DockPanel();
      DockPanel.SetDock(buttons, Dock.Right);
      row.Children.Add(buttons);
      row.Children.Add(text);
      list.Children.Add(new Card { Padding = new Thickness(18, 12, 14, 12), Margin = new Thickness(0, 0, 0, 10), Child = row });
    }
  }

  // A long folder path cut in the middle.
  static string Compact(string path) => path.Length <= 52 ? path : path.Substring(0, 14) + "..." + path.Substring(path.Length - 35);

  async void Locate(KnownRecomp k) {
    string dir = await Pickers.Folder(main, L.T("A pasta do ", "The folder of ") + k.Name);
    if (dir == null) return;
    Recomp r = null;
    try { r = Recomp.Find(dir); } catch (Exception) { }
    if (r == null || reg.Match(r)?.Id != k.Id) {
      await Dialog.Info(main, L.T("Recompiladores", "Recompilers"), L.T("Esta pasta não é do ", "This folder is not ") + k.Name + ".");
      return;
    }
    reg.Remember(k.Id, r.Root);
    reg.Installed[k.Id] = r;
    Changed = true;
    Fill();
    _ = main.CheckRecompNews();
  }
}

}
