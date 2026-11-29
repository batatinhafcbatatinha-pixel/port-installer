// The Recompilers window: every recompiler the launcher knows, whether it is on this PC, and buttons to download
// one (its source from GitHub, nothing from any game), point at a folder that already holds it, open it, or update
// it when its channel (Updates > Update channel) has a newer commit. A download or an update runs in its own log tab
// and its button turns into Stop while it runs; the window can stay open meanwhile, and so can the rest of the launcher.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PortLauncher {

sealed partial class MainForm {
  readonly Dictionary<string, CancellationTokenSource> recompJobs = new Dictionary<string, CancellationTokenSource>();   // recompiler id -> its download or update
  readonly Dictionary<string, RecompNews> recompNews = new Dictionary<string, RecompNews>();                           // recompiler id -> what its channel offers
  Task<string> newsTask;
  bool newsRunning;
  DateTime newsAt = DateTime.MinValue;
  RecompsDialog recompsDialog;

  // Busy, or a recompiler downloading or updating (the language, the theme and a launcher update wait for both).
  bool AnyJob => Busy || recompJobs.Count > 0;

  internal bool RecompRunning(string id) => id != null && recompJobs.ContainsKey(id);
  internal RecompNews NewsFor(string id) => id != null && recompNews.TryGetValue(id, out var n) ? n : null;
  internal bool NewsChecking => newsRunning;
  internal string NewsError;

  bool RecompBusy(Recomp r) => r != null && registry?.KnownFor(r) is KnownRecomp k && recompJobs.ContainsKey(k.Id);

  // A game of a recompiler that is being updated waits for the update (its scripts and profiles are changing).
  bool WaitForRecomp(Recomp r) {
    if (!RecompBusy(r)) return false;
    Dialog.Info(this, r.Name, L.T($"O {r.Name} está sendo atualizado. Espere terminar (acompanhe no log) ou pare a atualização.",
                                  $"{r.Name} is being updated. Wait for it to finish (see the log) or stop the update."));
    return true;
  }

  void RecompsChanged() {
    if (recompsDialog != null && !recompsDialog.IsDisposed) recompsDialog.Fill();
    RefreshStatus();
  }

  internal void StopRecompJob(string id) {
    if (id != null && recompJobs.TryGetValue(id, out var c)) c.Cancel();
  }

  // What each installed recompiler's channel offers (the Recompilers window and the update bar). Returns the first error.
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
    if (recompsDialog != null && !recompsDialog.IsDisposed) recompsDialog.Fill();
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
    if (!IsDisposed) RecompsChanged();
    return error;
  }

  void ShowRecomps() {
    if (!Lib) return;
    if (recompsDialog != null && !recompsDialog.IsDisposed) { recompsDialog.Activate(); return; }
    var d = recompsDialog = new RecompsDialog(this, registry);
    d.FormClosed += (s, e) => { if (recompsDialog == d) recompsDialog = null; if (d.Changed) Rescan(); };
    d.Show(this);
    if (!NewsChecking && (DateTime.Now - newsAt).TotalMinutes > 5) CheckRecompNews();
  }

  string DefaultRecompParent() {
    // Next to the recompiler the launcher came with, else <largest drive>\Games.
    if (registry.Home != null && registry.Installed.TryGetValue(registry.Home, out var home)) return Path.GetDirectoryName(home.Root.TrimEnd('\\'));
    var best = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).OrderByDescending(d => d.AvailableFreeSpace).FirstOrDefault();
    return Path.Combine(best?.RootDirectory.FullName ?? "C:\\", "Games");
  }

  internal async void DownloadRecomp(KnownRecomp k) {
    if (k == null || recompJobs.ContainsKey(k.Id)) return;
    IWin32Window owner = recompsDialog != null && !recompsDialog.IsDisposed ? recompsDialog : (IWin32Window)this;
    string parent = FolderPicker.PickOne(owner, L.T($"Onde guardar o {k.Name} (uma pasta {k.Folder} é criada dentro)", $"Where to keep {k.Name} (a {k.Folder} folder is created inside)"), DefaultRecompParent());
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
    if (IsDisposed) return;
    RecompsChanged();
    if (ok) Rescan();
  }

  internal async void UpdateRecomp(Recomp r, RecompNews news) {
    string id = registry?.KnownFor(r)?.Id ?? r?.Root;
    if (r == null || news?.Sha == null || recompJobs.ContainsKey(id)) return;
    if (Busy && recomp == r) {
      Dialog.Info(this, r.Name, L.T($"Espere terminar a instalação (ou fechar o jogo) para atualizar o {r.Name}.", $"Wait for the setup to finish (or close the game) to update {r.Name}."));
      return;
    }
    updateBar.Visible = false;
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
    if (IsDisposed) return;
    if (ok) {
      // The game in the panel follows its recompiler's new profiles; the others come back with the next scan.
      if (!Busy && recomp == r) ReloadRecomp(game?.Id);
      else { registry.Reload(r); Rescan(); }
    }
    RecompsChanged();
  }
}

sealed class RecompsDialog : Form {
  readonly RecompRegistry reg;
  readonly MainForm main;
  readonly TableLayoutPanel list;
  readonly FlatButton check;
  readonly Label checkState;
  public bool Changed;

  public RecompsDialog(MainForm main, RecompRegistry registry) {
    this.main = main;
    reg = registry;
    Text = L.T("Recompiladores", "Recompilers");
    Font = Theme.UI(10f);
    AutoScaleMode = AutoScaleMode.Dpi;
    ClientSize = new Size(880, 580);
    MinimumSize = new Size(700, 420);
    StartPosition = FormStartPosition.CenterParent;
    MinimizeBox = MaximizeBox = false;
    ShowInTaskbar = false;
    KeyPreview = true;
    KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
    BackColor = Theme.Bg;
    ForeColor = Theme.Text;
    Theme.DarkTitle(this);
    var outer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.Bg, Padding = new Padding(26, 20, 26, 18) };
    var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Theme.Bg, Margin = new Padding(0, 0, 0, 14) };
    top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    top.Controls.Add(new Label {
      Text = L.T("Cada console tem o seu recompilador. Baixe os que quiser: só o código-fonte vem do GitHub, nada de nenhum jogo. Os jogos de cada um aparecem na aba do console.",
                 "Each console has its own recompiler. Get the ones you want: only source code comes from GitHub, nothing from any game. Each one's games show up in its console tab."),
      AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Theme.Text2, Margin = new Padding(0, 0, 16, 0) }, 0, 0);
    var checkBox = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Bg, Anchor = AnchorStyles.Right | AnchorStyles.Top, Margin = Padding.Empty };
    check = new FlatButton(L.T("Procurar atualizações", "Check for updates"), ButtonKind.Secondary, 200, 34) { Margin = Padding.Empty };
    check.Click += (s, e) => main.CheckRecompNews();
    checkState = new Label { AutoSize = true, ForeColor = Theme.Text3, Font = Theme.UI(8.5f), Margin = new Padding(0, 4, 0, 0), MaximumSize = new Size(200, 0) };
    checkBox.Controls.Add(check);
    checkBox.Controls.Add(checkState);
    top.Controls.Add(checkBox, 1, 0);
    outer.Controls.Add(top);
    list = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Top, BackColor = Theme.Bg };
    list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg };
    scroll.Controls.Add(list);
    Theme.DarkScroll(scroll);
    outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
    outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    outer.Controls.Add(scroll);
    Controls.Add(outer);
    Fill();
  }

  FlatButton Button(string text, ButtonKind kind, int width, Action click, bool last = false) {
    var b = new FlatButton(text, kind, width, 38) { Margin = last ? Padding.Empty : new Padding(0, 0, 8, 0) };
    b.Click += (s, e) => click();
    return b;
  }

  // Called again whenever a download, an update or the check for updates starts or ends.
  public void Fill() {
    if (IsDisposed) return;
    check.Enabled = !main.NewsChecking;
    checkState.Text = main.NewsChecking ? L.T("Procurando...", "Checking...")
                    : main.NewsError != null ? L.T("Não deu para procurar: ", "Could not check: ") + main.NewsError : "";
    checkState.ForeColor = main.NewsError != null && !main.NewsChecking ? Theme.Danger : Theme.Text3;
    int scrollY = list.Parent is Panel sp ? -sp.AutoScrollPosition.Y : 0;
    list.SuspendLayout();
    foreach (Control c in list.Controls.Cast<Control>().ToList()) c.Dispose();
    list.Controls.Clear();
    foreach (var k in reg.Known) {
      reg.Installed.TryGetValue(k.Id, out var r);
      bool running = main.RecompRunning(k.Id);
      var news = r != null ? main.NewsFor(k.Id) : null;
      var card = new Card { BackColor = Theme.Surface, Height = r != null ? 124 : 104, Dock = DockStyle.Top, Padding = new Padding(18, 12, 14, 12), Margin = new Padding(0, 0, 0, 10), Width = 800 };
      var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.Surface };
      row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
      var text = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.Surface };
      text.Controls.Add(new Label { Text = k.Name, Font = Theme.Semi(11.5f), AutoSize = true, ForeColor = Theme.Text });
      text.Controls.Add(new Label { Text = r != null ? L.T("Instalado", "Installed") + "  ·  " + r.Games.Count + L.T(" perfis de jogos", " game profiles") + "\n" + Compact(r.Root)
                                                     : (L.Pt ? k.Pt : k.En), AutoSize = true, MaximumSize = new Size(470, 0),
                                    ForeColor = r != null ? Theme.Accent : Theme.Text3, Margin = new Padding(0, 4, 0, 0) });
      string state = running ? (r != null ? L.T("Atualizando... acompanhe no log.", "Updating... see the log.") : L.T("Baixando... acompanhe no log.", "Downloading... see the log."))
                   : news != null ? L.T("Atualização disponível: ", "Update available: ") + news.Display : null;
      if (state != null)
        text.Controls.Add(new Label { Text = state, AutoSize = true, Font = Theme.Semi(9f), ForeColor = running ? Theme.Text2 : Theme.Blue, Margin = new Padding(0, 4, 0, 0) });
      var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Anchor = AnchorStyles.Right };
      string id = k.Id;
      if (running) {
        // The same place as the button that started it: a click stops the download or the update at once.
        buttons.Controls.Add(Button(L.T("Parar", "Stop"), ButtonKind.Danger, 120, () => main.StopRecompJob(id), r == null));
      } else if (r == null) {
        buttons.Controls.Add(Button(L.T("Baixar", "Download"), ButtonKind.Primary, 120, () => main.DownloadRecomp(k)));
        buttons.Controls.Add(Button(L.T("Já tenho...", "Locate..."), ButtonKind.Secondary, 120, () => Locate(k), true));
      } else if (news != null) {
        buttons.Controls.Add(Button(L.T("Atualizar", "Update"), ButtonKind.Primary, 120, () => main.UpdateRecomp(r, news)));
      }
      if (r != null) {
        buttons.Controls.Add(Button(L.T("Abrir pasta", "Open folder"), ButtonKind.Secondary, 130, () => System.Diagnostics.Process.Start("explorer.exe", "\"" + r.Root + "\""), reg.Home == k.Id));
        if (reg.Home != k.Id) {
          var forget = Button(L.T("Tirar da lista", "Remove"), ButtonKind.Secondary, 130, () => {
            if (!Dialog.Ask(this, Text, L.T($"Tirar o {k.Name} do launcher? A pasta fica no disco ({r.Root}).", $"Remove {k.Name} from the launcher? The folder stays on disk ({r.Root})."),
                            L.T("Tirar", "Remove"), L.T("Cancelar", "Cancel"))) return;
            reg.Forget(k.Id); Changed = true; Fill();
          }, true);
          forget.Enabled = !running;
          buttons.Controls.Add(forget);
        }
      }
      row.Controls.Add(text, 0, 0);
      row.Controls.Add(buttons, 1, 0);
      card.Controls.Add(row);
      list.Controls.Add(card);
    }
    list.ResumeLayout();
    if (list.Parent is Panel p && scrollY > 0) p.AutoScrollPosition = new Point(0, scrollY);
  }

  // A long folder path cut in the middle.
  static string Compact(string path) => path.Length <= 52 ? path : path.Substring(0, 14) + "..." + path.Substring(path.Length - 35);

  void Locate(KnownRecomp k) {
    string folder = FolderPicker.PickOne(this, L.T("A pasta do ", "The folder of ") + k.Name);
    if (folder == null) return;
    Recomp r = null;
    try { r = Recomp.Find(folder); } catch (Exception) { }
    if (r == null || reg.Match(r)?.Id != k.Id) {
      Dialog.Info(this, Text, L.T("Esta pasta não é do ", "This folder is not ") + k.Name + ".");
      return;
    }
    reg.Remember(k.Id, r.Root);
    reg.Installed[k.Id] = r;
    Changed = true;
    Fill();
    main.CheckRecompNews();
  }
}

}
