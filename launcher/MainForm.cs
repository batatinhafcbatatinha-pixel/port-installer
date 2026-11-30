// The launcher window, laid out like an emulator's: a menu bar, a toolbar, the game library (a list or a grid
// of covers, filled from the recompiler's games and the discs found in the player's game folders), the
// selected game at the right, the log at the bottom and a status bar. PC settings and dependencies open in
// their own windows. Drawn with Theme's controls.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PortLauncher {

sealed partial class MainForm : Form {
  GameConfig cfg;
  string root;                // the selected game's folder (kit: the kit folder; null before it is downloaded)
  readonly string launcherPath = Application.ExecutablePath;
  // Recompiler mode (games/<game> of PS2Recomp, xboxrecomp...): the repository and the selected game; null for a single-game kit.
  Recomp recomp;
  RecompGame game;
  // Library mode: every installed recompiler (null for a single-game kit).
  RecompRegistry registry;
  bool Lib => registry != null;
  SideNav nav;
  SideNav.Tool navRecomps, navFolders, navPads, navLog, navMenu;
  ContextMenuStrip appMenu;
  Label headTitle, headSub;
  FlatButton headRefresh, headOpen;
  FlatButton emptyButton;
  string pendingSource;       // the disc image the next setup copies the game from
  public string NextGame;
  public string NextSource => null;

  // Set when the theme changes: Program opens the window again in the new colours.
  public bool Restart;
  public string RootForRestart => root;
  public int PageForRestart => 0;

  GameLibrary library;
  InfoBar folderBar, updateBar;
  Panel detail, logPanel;
  Splitter logSplitter;
  CoverView detailCover;
  Label detailName, detailSub, detailNote;
  PillLabel detailState;
  FlatButton detailPrimary, detailSettings, detailFolder;
  TableLayoutPanel detailFacts, detailStack;
  ViewSwitch viewSwitch;
  SearchBox search;
  Label statusLeft, statusRight;
  Label stepLabel, settingsNote, saveState;
  FlatButton saveButton, defaultsButton, cancelButton;
  LogTabs logs;
  LogTab job;                 // the tab of the job that makes the launcher busy (an install, a dependency, patches)
  FlatButton logMaxButton;
  bool logMax;
  Panel detailRail;
  ToolStripMenuItem detailMenuItem, logMenuItem;
  ProgressLine progress;
  Panel pageDeps, pageSettings;
  Control depsDialog;   // the dependencies page while it shows
  readonly Dictionary<Setting, Control> editors = new Dictionary<Setting, Control>();
  readonly Dictionary<Setting, Control> rows = new Dictionary<Setting, Control>();
  ChoiceBox monitorCombo, refreshCombo;
  CancellationTokenSource copying;   // the game files being copied from the disc (GameInstall, in this process)
  bool dirty, loading;
  List<FoundDisc> found = new List<FoundDisc>();
  CancellationTokenSource scanCancel;
  bool scanning;
  int coverPass;
  string shotFile;

  string startKey;

  public MainForm(GameConfig config, string kitDir, int page = 0, RecompRegistry registry = null, string selectKey = null) {
    cfg = config;
    root = kitDir;
    this.registry = registry;
    startKey = selectKey;
    Text = Title();
    try { Icon = Lib ? Logo.WindowIcon() : Icon.ExtractAssociatedIcon(launcherPath); } catch (Exception) { }
    Font = Theme.UI(10f);
    AutoScaleMode = AutoScaleMode.Dpi;
    ClientSize = new Size(1240, 760);
    MinimumSize = new Size(980, 620);
    StartPosition = FormStartPosition.CenterScreen;
    BackColor = Theme.Bg;
    ForeColor = Theme.Text;
    KeyPreview = true;
    AllowDrop = true;
    Theme.DarkTitle(this);

    var menu = BuildMenu();
    appMenu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Theme.Surface2, ForeColor = Theme.Text, Font = Theme.UI(9.75f), ShowImageMargin = false };
    foreach (var top in menu.Items.OfType<ToolStripMenuItem>().ToList()) { appMenu.Items.Add(top); PrepareDropDown(top); }
    var header = libraryHeader = BuildHeader();
    BuildNav();
    BuildPageHost();
    folderBar = new InfoBar();
    updateBar = new InfoBar();
    var status = BuildStatusBar();
    BuildLogPanel();
    BuildDetail();
    library = new GameLibrary { Dock = DockStyle.Fill, Grid = Prefs.Bool("grid", true), TileSize = Prefs.Int("tile_size", 1) };
    library.EmptyText = Lib
        ? L.T("Nenhum jogo ainda. Adicione uma ou mais pastas onde ficam as suas ISOs: o launcher procura nelas (e nas subpastas), reconhece o console e o jogo de cada disco e mostra as capas.",
              "No games yet. Add one or more folders that hold your ISOs: the launcher searches them (and their subfolders), recognises each disc's console and game and shows the covers.")
        : "";
    nav.Changed += (s, e) => { LeavePage(); library.Console = nav.Selected; Prefs.Set("console_tab", nav.Selected ?? ""); UpdateEmpty(); UpdateHeader(); };
    library.ConsoleReset += (s, e) => { nav.Selected = null; nav.Invalidate(); UpdateHeader(); };
    emptyButton = new FlatButton(L.T("ADICIONAR PASTA DE JOGOS", "ADD A GAME FOLDER"), ButtonKind.Primary, 300, 48) { Font = Theme.Semi(11.5f), Visible = false };
    emptyButton.Click += (s, e) => AddFolders();
    library.Controls.Add(emptyButton);
    library.Resize += (s, e) => PlaceEmpty();
    library.SelectionChanged += (s, e) => OnSelected();
    library.Activated += (s, e) => PrimaryAction();
    library.MenuRequested += (entry, at) => GameMenu().Show(library, at);
    viewSwitch.Grid = library.Grid;

    // Docking order: the last added sits outermost.
    Controls.Add(library);
    Controls.Add(pageHost);
    Controls.Add(logSplitter);
    Controls.Add(logPanel);
    Controls.Add(detail);
    Controls.Add(detailRail);
    Controls.Add(updateBar);
    Controls.Add(folderBar);
    Controls.Add(header);
    Controls.Add(status);
    Controls.Add(nav);
    menu.Dispose();
    logPanel.Visible = logSplitter.Visible = Prefs.Bool("show_log", false);
    SetDetailVisible(Prefs.Bool("show_details", true));

    FormClosing += OnClosing;
    // "Same as Windows" follows a change of Windows' app mode at once.
    Microsoft.Win32.UserPreferenceChangedEventHandler follow = (o, e) => {
      if (Theme.Mode != Palettes.System || Theme.SystemDark() == Theme.Dark) return;
      try { BeginInvoke(new Action(() => SetTheme(Palettes.System))); } catch (Exception) { }
    };
    Microsoft.Win32.SystemEvents.UserPreferenceChanged += follow;
    FormClosed += (s, e) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= follow;
    KeyDown += OnKey;
    DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
    DragDrop += (s, e) => OnDrop(e.Data.GetData(DataFormats.FileDrop) as string[]);
    Shown += (s, e) => {
      ActiveControl = library;
      if (pendingSource != null) { string src = pendingSource; pendingSource = null; Install(src); }
      Rescan();
      if (shotFile == null) CheckUpdates(false);
    };
    BuildEntries();
    ShowFolderHint();
    RefreshStatus();
  }

  string Title() => Lib ? "Port launcher" : cfg.Game + " — Launcher";

  void PlaceEmpty() {
    if (emptyButton == null) return;
    emptyButton.Location = new Point((library.ClientSize.Width - emptyButton.Width) / 2, library.ClientSize.Height / 2 + K(64));
  }

  void UpdateEmpty() {
    if (emptyButton == null) return;
    emptyButton.Visible = Lib && library.Entries.Count == 0 && !scanning;
    PlaceEmpty();
  }

  // Test aid (--shot): 0 library, 1 dependencies, 2 log, 3 PC settings, 4 list view, 5 recompilers, 6 patches, 7 cheats.
  public void ShotOnLoad(string file, int tab) {
    shotFile = file;
    Shown += (o, e) => {
      Control target = this;
      if (tab == 2) {
        SetLogVisible(true);
        var t = logs.Open("example", L.T("Atualizar PS2Recomp", "Update PS2Recomp"));
        t.Begin(L.T("Baixando...", "Downloading..."), () => { }, L.T("Parar", "Stop"));
        t.Append("git fetch --tags origin");
        StartJob("example2", cfg.Game ?? "Game", "");
        AppendLog("== 2/5 " + L.T("Exemplo de etapa", "Example step"));
      }
      if (tab == 4) { library.Grid = false; viewSwitch.Grid = false; viewSwitch.Invalidate(); }
      if (tab == 5) ShowRecomps();
      if (tab == 8) { SetLogVisible(false); ShowControllers(); }
      if (tab == 6 || tab == 7) {
        // After the folder scan (the game must be in the library): open the window, picture it 12 s later.
        var opener = new System.Windows.Forms.Timer { Interval = 6000 };
        opener.Tick += (t, a) => {
          opener.Stop();
          if (Current?.Game == null) { Close(); return; }
          var pd = new PatchesDialog(tab == 6 ? PatchKind.Patch : PatchKind.Cheat, PatchGameOf(Current), Current.Game.Dir, Current.Recomp.Name);
          pd.Show(this);
          var shot = new System.Windows.Forms.Timer { Interval = 12000 };
          shot.Tick += (t2, a2) => {
            shot.Stop();
            using (var bmp = new Bitmap(pd.Width, pd.Height)) { pd.DrawToBitmap(bmp, new Rectangle(0, 0, pd.Width, pd.Height)); bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png); }
            Close();
          };
          shot.Start();
        };
        opener.Start();
        return;
      }
      if (tab == 1) ShowDeps();
      if (tab == 3) ShowSettings();
      var timer = new System.Windows.Forms.Timer { Interval = 15000 };
      timer.Tick += (t, a) => {
        timer.Stop();
        var f = (Form)target;
        using (var bmp = new Bitmap(f.Width, f.Height)) {
          f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
          bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
        Close();
      };
      timer.Start();
    };
  }

  public static bool IsKit(string dir) => dir != null && File.Exists(Path.Combine(dir, "setup.json")) && File.Exists(Path.Combine(dir, "tools", "setup.ps1"));
  string GameExe => root == null || cfg.Exe == null ? null : Path.Combine(root, cfg.Exe);
  string IniPath => root == null || cfg.Ini == null ? null : Path.Combine(root, cfg.Ini);
  bool Installed => GameExe != null && File.Exists(GameExe);
  // Busy: a build or a game is running (the two can run together, each for its own game; see GameActions.cs).
  bool Busy => Building || Playing;
  GameEntry Current => library?.Selected;
  string RepoName => string.IsNullOrEmpty(cfg.Repo) ? "game" : cfg.Repo.Substring(cfg.Repo.LastIndexOf('/') + 1);
  int K(float v) => (int)Math.Round(v * DeviceDpi / 96f);

  // ------------------------------------------------------------------ layout helpers (also used by the dialogs)

  static TableLayoutPanel Stack(Color back) {
    var t = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = back, Margin = Padding.Empty, Padding = Padding.Empty };
    t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    return t;
  }

  static Label Words(string text, Font font, Color color, Padding margin) =>
      new Label { Text = text, Font = font, ForeColor = color, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = margin };

  static TableLayoutPanel AddCard(TableLayoutPanel parent, out Card card, Padding? margin = null) {
    // The card follows its content's height: an AutoSize panel around a docked stack is measured before the
    // help texts wrap to the final width, which cut off the last row of short cards.
    card = new Card { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = margin ?? new Padding(0, 0, 0, 16) };
    var inner = Stack(Theme.Surface);
    var c = card;
    inner.SizeChanged += (s, e) => { int h = inner.Height + c.Padding.Vertical; if (c.Height != h) c.Height = h; };
    card.Controls.Add(inner);
    parent.Controls.Add(card);
    return inner;
  }

  static Panel Scroller(TableLayoutPanel content) {
    var p = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg };
    p.Controls.Add(content);
    Theme.DarkScroll(p);
    return p;
  }

  static FlowLayoutPanel Row(Color back, Padding margin) =>
      new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = back, Margin = margin, Padding = Padding.Empty };

  // ------------------------------------------------------------------ menu bar

  ToolStripMenuItem Item(string text, Action action, Keys keys = Keys.None, string shortcutText = null) {
    var i = new ToolStripMenuItem(text) { ForeColor = Theme.Text, Padding = new Padding(2, 3, 2, 3) };
    if (keys != Keys.None) { i.ShortcutKeys = keys; }
    if (shortcutText != null) i.ShortcutKeyDisplayString = shortcutText;
    if (action != null) i.Click += (s, e) => action();
    return i;
  }

  ToolStripMenuItem Check(string text, bool on, Action<bool> changed) {
    var i = new ToolStripMenuItem(text) { ForeColor = Theme.Text, Checked = on, CheckOnClick = true, Padding = new Padding(2, 3, 2, 3) };
    i.CheckedChanged += (s, e) => changed(i.Checked);
    return i;
  }

  ToolStripMenuItem MenuTop(string text, params ToolStripItem[] items) {
    var top = new ToolStripMenuItem(text) { ForeColor = Theme.Text, Padding = new Padding(8, 2, 8, 2) };
    top.DropDownItems.AddRange(items);
    PrepareDropDown(top);
    return top;
  }

  static void PrepareDropDown(ToolStripMenuItem item) {
    if (item.DropDown is ToolStripDropDownMenu dd) {
      dd.ShowImageMargin = false; dd.ShowCheckMargin = true; dd.BackColor = Theme.Surface2; dd.ForeColor = Theme.Text;
      dd.Renderer = new DarkMenuRenderer();
    }
    foreach (var sub in item.DropDownItems.OfType<ToolStripMenuItem>()) if (sub.HasDropDownItems) PrepareDropDown(sub);
  }

  static ToolStripSeparator Sep() => new ToolStripSeparator();

  MenuStrip BuildMenu() {
    var menu = new MenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.UI(9.5f), Padding = new Padding(8, 3, 0, 3) };
    bool rc = Lib;

    var file = MenuTop(L.T("Arquivo", "File"),
        Item(L.T("Abrir disco (ISO)...", "Open disc (ISO)..."), () => ChooseDisc(null), Keys.Control | Keys.O),
        Item(L.T("Adicionar pastas de jogos...", "Add game folders..."), AddFolders, Keys.Control | Keys.Shift | Keys.O),
        Item(L.T("Pastas de jogos...", "Game folders..."), ManageFolders),
        Item(L.T("Procurar jogos de novo", "Rescan game folders"), Rescan, Keys.F5),
        Sep(),
        Item(L.T("Recompiladores...", "Recompilers..."), ShowRecomps, Keys.Control | Keys.R),
        Item(L.T("Abrir a pasta do recompilador", "Open the recompiler folder"), () => Explore(recomp?.Root ?? root)),
        Sep(),
        Item(L.T("Sair", "Exit"), Close, Keys.Alt | Keys.F4));
    foreach (ToolStripItem i in file.DropDownItems) if (i.Text != L.T("Sair", "Exit") && !(i is ToolStripSeparator) && i.Text != L.T("Abrir disco (ISO)...", "Open disc (ISO)...")) i.Enabled = rc;

    var gameMenu = new ToolStripMenuItem(L.T("Jogo", "Game")) { ForeColor = Theme.Text, Padding = new Padding(8, 2, 8, 2) };
    gameMenu.DropDownItems.Add(new ToolStripMenuItem("-"));
    gameMenu.DropDownOpening += (s, e) => {
      gameMenu.DropDownItems.Clear();
      foreach (var i in GameMenuItems()) gameMenu.DropDownItems.Add(i);
      PrepareDropDown(gameMenu);
    };
    PrepareDropDown(gameMenu);

    var config = MenuTop(L.T("Configurações", "Settings"),
        Item(L.T("Configurações do PC...", "PC settings..."), ShowSettings, Keys.Control | Keys.P),
        Item(L.T("Dependências...", "Dependencies..."), ShowDeps, Keys.Control | Keys.D),
        Item(L.T("Controles...", "Controllers..."), ShowControllers, Keys.Control | Keys.J),
        Sep(),
        WorkersMenu(),
        LanguageMenu());

    var sizes = new[] { L.T("Pequenas", "Small"), L.T("Médias", "Medium"), L.T("Grandes", "Large") };
    var sizeMenu = new ToolStripMenuItem(L.T("Tamanho das capas", "Cover size")) { ForeColor = Theme.Text };
    for (int i = 0; i < 3; ++i) {
      int n = i;
      var it = new ToolStripMenuItem(sizes[i]) { ForeColor = Theme.Text, Checked = library?.TileSize == i };
      it.Click += (s, e) => { library.TileSize = n; Prefs.Set("tile_size", n); foreach (ToolStripMenuItem x in sizeMenu.DropDownItems) x.Checked = x == it; };
      sizeMenu.DropDownItems.Add(it);
    }
    sizeMenu.DropDownOpening += (s, e) => { for (int i = 0; i < 3; ++i) ((ToolStripMenuItem)sizeMenu.DropDownItems[i]).Checked = library.TileSize == i; };
    var themeMenu = new ToolStripMenuItem(L.T("Tema", "Theme")) { ForeColor = Theme.Text };
    // The system's own, dark and light first; the named themes (Core/Palettes.cs) after a line.
    var themeNames = new List<string[]> { new[] { Palettes.System, L.T("Igual ao Windows", "Same as Windows") } };
    themeNames.AddRange(Palettes.All.Select(p => new[] { p.Id, L.T(p.Pt, p.En) }));
    foreach (var t in themeNames) {
      string mode = t[0];
      var it = new ToolStripMenuItem(t[1]) { ForeColor = Theme.Text, Checked = Theme.Mode == mode };
      it.Click += (s, e) => { SetTheme(mode); foreach (var x in themeMenu.DropDownItems.OfType<ToolStripMenuItem>()) x.Checked = x == it; };
      themeMenu.DropDownItems.Add(it);
      if (mode == "light") themeMenu.DropDownItems.Add(Sep());
    }
    var view = MenuTop(L.T("Exibir", "View"),
        Item(L.T("Lista", "List"), () => SetGrid(false), Keys.Control | Keys.D1),
        Item(L.T("Grade de capas", "Cover grid"), () => SetGrid(true), Keys.Control | Keys.D2),
        sizeMenu,
        Sep(),
        (detailMenuItem = Check(L.T("Painel do jogo", "Game panel"), Prefs.Bool("show_details", true), on => SetDetailVisible(on))),
        (logMenuItem = Check(L.T("Log", "Log"), Prefs.Bool("show_log", false), on => SetLogVisible(on))),
        Item(L.T("Log em tela cheia", "Log full window"), () => { SetLogVisible(true); SetLogMax(!logMax); }, Keys.F11),
        Sep(),
        Check(L.T("Baixar capas da internet", "Download covers from the internet"), Prefs.Bool("online_covers", true), on => { Prefs.Set("online_covers", on); ReloadCovers(); }),
        Sep(),
        themeMenu);

    var channel = Updater.Channel;
    var stable = new ToolStripMenuItem(L.T("Estável (último release)", "Stable (latest release)")) { ForeColor = Theme.Text, Checked = channel == UpdateChannel.Stable };
    var nightly = new ToolStripMenuItem(L.T("Nightly (última compilação)", "Nightly (latest build)")) { ForeColor = Theme.Text, Checked = channel == UpdateChannel.Nightly };
    stable.Click += (s, e) => { Updater.Channel = UpdateChannel.Stable; stable.Checked = true; nightly.Checked = false; CheckUpdates(true); };
    nightly.Click += (s, e) => { Updater.Channel = UpdateChannel.Nightly; stable.Checked = false; nightly.Checked = true; CheckUpdates(true); };
    var channelMenu = new ToolStripMenuItem(L.T("Canal de atualização", "Update channel")) { ForeColor = Theme.Text };
    channelMenu.DropDownItems.Add(stable);
    channelMenu.DropDownItems.Add(nightly);
    var updates = MenuTop(L.T("Atualizações", "Updates"),
        Item(L.T("Procurar atualizações agora", "Check for updates now"), () => CheckUpdates(true)),
        channelMenu,
        Sep(),
        Check(L.T("Procurar ao abrir", "Check when the launcher opens"), Prefs.Bool("update_check", true), on => Prefs.Set("update_check", on)),
        Check(L.T("Atualizar o launcher sozinho", "Update the launcher automatically"), Prefs.Bool("update_auto", true), on => Prefs.Set("update_auto", on)),
        Check(L.T("Atualizar o recompilador sozinho", "Update the recompiler automatically"), Prefs.Bool("update_recomp_auto", false), on => Prefs.Set("update_recomp_auto", on)),
        Sep(),
        Item(L.T("Sobre o launcher", "About the launcher"), About));

    menu.Items.AddRange(new ToolStripItem[] { file, gameMenu, config, view, updates });
    return menu;
  }

  void About() {
    Dialog.Info(this, L.T("Sobre", "About"),
        "Port launcher  " + Updater.Describe() + "\n\n" +
        L.T("Instala, monta e abre jogos recompilados para PC a partir do seu próprio disco. Nada de nenhum jogo é baixado ou enviado: só o código-fonte dos recompiladores.\n\n",
            "Installs, builds and starts games recompiled for PC from your own disc. Nothing from any game is downloaded or uploaded: only the recompilers' source code.\n\n") +
        "github.com/" + Updater.LauncherRepo + "\n" +
        L.T("Canal: ", "Channel: ") + (Updater.Channel == UpdateChannel.Nightly ? "nightly" : L.T("estável", "stable")));
  }

  ToolStripMenuItem LanguageMenu() {
    var langMenu = new ToolStripMenuItem(L.T("Idioma (Language)", "Language (Idioma)")) { ForeColor = Theme.Text };
    foreach (var t in new[] { new[] { "system", L.T("Igual ao Windows", "Same as Windows") }, new[] { "pt", "Português" }, new[] { "en", "English" } }) {
      string mode = t[0];
      var it = new ToolStripMenuItem(t[1]) { ForeColor = Theme.Text, Checked = L.Mode == mode };
      it.Click += (s, e) => SetLanguage(mode);
      langMenu.DropDownItems.Add(it);
    }
    return langMenu;
  }

  // How many compile jobs the recompilation runs (Workers, Core/Flow.cs).
  ToolStripMenuItem WorkersMenu() {
    var menu = new ToolStripMenuItem(L.T("Workers da recompilação", "Recompilation workers")) { ForeColor = Theme.Text };
    var entries = new List<KeyValuePair<int, string>> {
      new KeyValuePair<int, string>(Workers.Auto, L.T("Automático (monitor de RAM e CPU)", "Automatic (RAM and CPU monitor)")),
      new KeyValuePair<int, string>(Workers.Default, L.T("Padrão do recompilador", "Recompiler default")),
    };
    entries.AddRange(Workers.Choices().Select(n => new KeyValuePair<int, string>(n, Workers.Label(n))));
    foreach (var entry in entries) {
      int value = entry.Key;
      var it = new ToolStripMenuItem(entry.Value) { ForeColor = Theme.Text, Tag = value };
      it.Click += (s, e) => Workers.Save(value);
      menu.DropDownItems.Add(it);
      if (value == Workers.Default) menu.DropDownItems.Add(Sep());
    }
    menu.DropDownOpening += (s, e) => { foreach (var it in menu.DropDownItems.OfType<ToolStripMenuItem>()) it.Checked = (int)it.Tag == Workers.Saved; };
    return menu;
  }

  void SetLanguage(string mode) {
    if (mode == L.Mode) return;
    if (AnyJob) { Dialog.Info(this, Text, L.T("Espere terminar para trocar o idioma.", "Wait for it to finish before changing the language.")); return; }
    L.Set(mode);
    NextGame = Current?.Key ?? game?.Id;
    Restart = true;
    Close();
  }

  // The new colours at once, with everything open (no restart).
  void SetTheme(string mode) {
    Theme.Switch(mode);
    Theme.Save();
    Theme.RecolorItems(appMenu.Items, Theme.LastMap);
    appMenu.BackColor = Theme.Surface2;
    foreach (var e in library.Entries.Where(x => x.Cover == null)) e.CoverDone = false;
    library.Invalidate();
    Invalidate(true);
  }

  void SetGrid(bool grid) {
    library.Grid = grid;
    viewSwitch.Set(grid);
    Prefs.Set("grid", grid);
  }

  void SetLogVisible(bool on) {
    if (!on && logMax) SetLogMax(false);
    logPanel.Visible = on;
    logSplitter.Visible = on && !logMax;
    Prefs.Set("show_log", on);
    if (navLog != null) { navLog.On = on; nav.Invalidate(); }
    if (logMenuItem != null && logMenuItem.Checked != on) logMenuItem.Checked = on;
  }

  // The log over the whole window (the library, its tabs and the game panel hidden), and back.
  void SetLogMax(bool on) {
    if (on == logMax) return;
    logMax = on;
    SuspendLayout();
    library.Visible = !on && !PageOpen;
    pageHost.Visible = !on && PageOpen;
    libraryHeader.Visible = !on && !PageOpen;
    logSplitter.Visible = !on && logPanel.Visible;
    logPanel.Dock = on ? DockStyle.Fill : DockStyle.Bottom;
    if (on || PageOpen) { detail.Visible = detailRail.Visible = false; } else SetDetailVisible(Prefs.Bool("show_details", true));
    ResumeLayout();
    logMaxButton.Invalidate();
  }

  // The game panel at the right, or a thin bar with an arrow that brings it back.
  void SetDetailVisible(bool on) {
    Prefs.Set("show_details", on);
    if (detailMenuItem != null && detailMenuItem.Checked != on) detailMenuItem.Checked = on;
    if (logMax || PageOpen) return;
    detail.Visible = on;
    detailRail.Visible = !on;
    if (on) { FitCover(); RenderDetail(); }
  }

  // The actions on the selected game: the Game menu and the right-click menu.
  List<ToolStripItem> GameMenuItems() {
    var e = Current;
    bool selected = e != null, current = selected && IsCurrent(e), building = Building, mine = IsBuilding(e) || IsPlaying(e);
    var list = new List<ToolStripItem>();
    var play = Item(L.T("Jogar", "Play"), Play, Keys.None, "Enter");
    play.Enabled = current && Installed && !Playing && !IsBuilding(e);
    play.Font = new Font(play.Font, FontStyle.Bold);
    list.Add(play);
    if (selected && e.NoProfile) {
      var build = Item(L.T("Recompilar", "Recompile"), () => AddGenericPort(e.Disc, e.Serial == null ? null : e.Game?.Id));
      build.Enabled = !building;
      list.Add(build);
    } else {
      var inst = Item(Installed && current ? L.T("Reparar / atualizar", "Repair / update") : L.T("Instalar e montar", "Install and build"), () => Install(e?.Disc));
      inst.Enabled = selected && !building && !IsPlaying(e);
      list.Add(inst);
    }
    var stop = Item(L.T("Parar a instalação", "Stop the setup") + (building && !IsBuilding(e) ? "  (" + BuildName + ")" : ""), StopBuild);
    stop.Enabled = building;
    list.Add(stop);
    var close = Item(L.T("Fechar o jogo", "Close the game"), CloseGame);
    close.Enabled = Playing;
    list.Add(close);
    list.Add(Sep());
    var disc = Item(L.T("Escolher o disco deste jogo...", "Choose this game's disc..."), () => ChooseDisc(e));
    disc.Enabled = selected && !building && Lib && e.Game != null;
    list.Add(disc);
    var patches = Item(L.T("Patches...", "Patches..."), () => ShowPatches(PatchKind.Patch));
    patches.Enabled = selected && !building && !IsPlaying(e) && Lib && e.Game != null;
    list.Add(patches);
    var cheats = Item(L.T("Cheats...", "Cheats..."), () => ShowPatches(PatchKind.Cheat));
    cheats.Enabled = patches.Enabled;
    list.Add(cheats);
    list.Add(Sep());
    var cover = Item(L.T("Escolher capa...", "Choose cover..."), ChooseCover);
    cover.Enabled = selected;
    list.Add(cover);
    var clear = Item(L.T("Remover capa escolhida", "Remove chosen cover"), () => { Covers.ClearCustom(e.Key); ReloadCovers(); });
    clear.Enabled = selected && Covers.CustomFile(e.Key) != null;
    list.Add(clear);
    list.Add(Sep());
    var folder = Item(L.T("Abrir a pasta do jogo", "Open the game folder"), () => Explore(e?.Dir));
    folder.Enabled = selected && e.Dir != null && Directory.Exists(e.Dir);
    list.Add(folder);
    var discFolder = Item(L.T("Mostrar o disco no Explorer", "Show the disc in Explorer"), () => Process.Start("explorer.exe", "/select,\"" + e.Disc + "\""));
    discFolder.Enabled = selected && e.Disc != null;
    list.Add(discFolder);
    var shortcut = Item(L.T("Criar atalho na área de trabalho", "Create a desktop shortcut"), CreateShortcut);
    shortcut.Enabled = current && Installed;
    list.Add(shortcut);
    list.Add(Check(L.T("Criar atalho ao terminar a instalação", "Create a shortcut when setup finishes"), Prefs.Bool("shortcut", true), on => Prefs.Set("shortcut", on)));
    list.Add(Sep());
    if (Lib) {
      var remove = Item(L.T("Remover da biblioteca", "Remove from the library"), () => RemoveFromLibrary(e));
      remove.Enabled = selected && !mine;
      list.Add(remove);
      var delete = Item(L.T("Apagar o jogo do PC...", "Delete the game from the PC..."), () => DeleteGame(e));
      delete.Enabled = selected && !mine && (e.Disc != null || InstalledParts(e).Count > 0);
      delete.ForeColor = Theme.Danger;
      list.Add(delete);
      int hidden = HiddenGames.Load().Count;
      if (hidden > 0) list.Add(Item(L.T($"Mostrar jogos removidos ({hidden})", $"Show removed games ({hidden})"), ShowRemovedGames));
      list.Add(Sep());
    }
    var settings = Item(L.T("Configurações do PC...", "PC settings..."), ShowSettings);
    settings.Enabled = current;
    list.Add(settings);
    return list;
  }

  ContextMenuStrip GameMenu() {
    var m = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true, BackColor = Theme.Surface2, ForeColor = Theme.Text, Font = Theme.UI(9.5f) };
    m.Items.AddRange(GameMenuItems().ToArray());
    m.Closed += (s, e) => BeginInvoke(new Action(m.Dispose));
    return m;
  }

  static void Explore(string dir) { if (dir != null && Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\""); }

  // ------------------------------------------------------------------ toolbar

  // The top of the library: what is shown (all games or one console) and how many, the search, list or grid,
  // scan again, open a disc.
  Control BuildHeader() {
    var bar = new TableLayoutPanel { Dock = DockStyle.Top, Height = 76, ColumnCount = 5, BackColor = Theme.Bg, Padding = new Padding(28, 16, 20, 8) };
    bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    for (int i = 0; i < 4; ++i) bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    var titles = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Bg, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
    headTitle = new Label { Text = Lib ? L.T("Todos os jogos", "All games") : cfg.Game, Font = Theme.Semi(17f), ForeColor = Theme.Text, AutoSize = true, Margin = Padding.Empty };
    headSub = new Label { Text = "", Font = Theme.UI(9f), ForeColor = Theme.Text3, AutoSize = true, Margin = new Padding(2, 0, 0, 0) };
    titles.Controls.Add(headTitle);
    titles.Controls.Add(headSub);
    search = new SearchBox(L.T("Procurar jogos  (Ctrl+F)", "Search games  (Ctrl+F)")) { Width = 280, Margin = new Padding(0, 0, 12, 0), Anchor = AnchorStyles.Right };
    search.Box.TextChanged += (s, e) => library.Filter = search.Box.Text;
    search.Box.KeyDown += (s, e) => {
      if (e.KeyCode == Keys.Escape) { search.Box.Text = ""; library.Focus(); e.SuppressKeyPress = true; }
      if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Enter) { library.Focus(); e.SuppressKeyPress = true; }
    };
    viewSwitch = new ViewSwitch { Margin = new Padding(0, 0, 8, 0), Anchor = AnchorStyles.Right };
    viewSwitch.Changed += (s, e) => { if (library.Grid != viewSwitch.Grid) SetGrid(viewSwitch.Grid); };
    var tip = new ToolTip();
    headRefresh = new FlatButton("", ButtonKind.Ghost, 36, 34) { Icon = () => Glyph.Refresh, Margin = new Padding(0, 0, 8, 0), Anchor = AnchorStyles.Right, Visible = Lib };
    headRefresh.Click += (s, e) => Rescan();
    tip.SetToolTip(headRefresh, L.T("Procurar jogos de novo (F5)", "Rescan game folders (F5)"));
    headOpen = new FlatButton(L.T("Abrir ISO", "Open ISO"), ButtonKind.Secondary, 112, 34) { Margin = Padding.Empty, Anchor = AnchorStyles.Right, Font = Theme.Semi(9.75f) };
    headOpen.Click += (s, e) => ChooseDisc(null);
    tip.SetToolTip(headOpen, L.T("Abrir uma imagem de disco (Ctrl+O)", "Open a disc image (Ctrl+O)"));
    bar.Controls.Add(titles, 0, 0);
    bar.Controls.Add(search, 1, 0);
    bar.Controls.Add(viewSwitch, 2, 0);
    bar.Controls.Add(headRefresh, 3, 0);
    bar.Controls.Add(headOpen, 4, 0);
    return bar;
  }

  void UpdateHeader() {
    if (headTitle == null || library == null) return;
    if (!Lib) { headTitle.Text = cfg.Game; headSub.Text = Installed ? L.T("Pronto para jogar", "Ready to play") : L.T("Não instalado", "Not installed"); return; }
    string c = nav?.Selected;
    headTitle.Text = c == null ? L.T("Todos os jogos", "All games") : Consoles.Name(c);
    var shown = library.Entries.Where(x => c == null || x.Console == c).ToList();
    int ready = shown.Count(x => x.State == EntryState.Ready);
    headSub.Text = scanning ? L.T("Procurando jogos nas suas pastas...", "Looking for games in your folders...")
                 : L.T($"{shown.Count} jogo{(shown.Count == 1 ? "" : "s")}  ·  {ready} pronto{(ready == 1 ? "" : "s")} para jogar",
                       $"{shown.Count} game{(shown.Count == 1 ? "" : "s")}  ·  {ready} ready to play");
  }

  // The sidebar: the library by console, the tools, the app menu (every menu of the old menu bar) at the bottom.
  void BuildNav() {
    nav = new SideNav { Footer = Updater.Describe() };
    navRecomps = new SideNav.Tool { Icon = Glyph.Update, Text = L.T("Recompiladores", "Recompilers"), Click = ShowRecomps, Visible = Lib };
    navFolders = new SideNav.Tool { Icon = Glyph.FolderAdd, Text = L.T("Pastas de jogos", "Game folders"), Click = ManageFolders, Visible = Lib };
    navPads = new SideNav.Tool { Icon = Glyph.Gamepad, Text = L.T("Controles", "Controllers"), Click = ShowControllers };
    navLog = new SideNav.Tool { Icon = Glyph.Log, Text = "Log", Click = () => SetLogVisible(!logPanel.Visible), On = Prefs.Bool("show_log", false) };
    nav.Tools.AddRange(new[] { navRecomps, navFolders, navPads, navLog });
    navMenu = nav.MenuRow = new SideNav.Tool { Icon = Glyph.List, Text = L.T("Menu", "Menu") };
    navMenu.Click = () => {
      var r = nav.BoundsOf(navMenu);
      appMenu.Show(nav, new Point(r.X, r.Y), ToolStripDropDownDirection.AboveRight);
    };
  }

  // The sidebar's signs: recompilers with an update, a job running in the log.
  void UpdateNav() {
    if (nav == null) return;
    navRecomps.Badge = recompNews.Count;
    navLog.Dot = AnyJob || logs != null && logs.Tabs.Any(t => t.Running);
    navLog.On = logPanel.Visible;
    nav.Invalidate();
  }

  // The shortcuts of the app menu work without opening it.
  protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
    if (appMenu != null && !appMenu.Visible && RunShortcut(appMenu.Items, keyData)) return true;
    return base.ProcessCmdKey(ref msg, keyData);
  }

  static bool RunShortcut(ToolStripItemCollection items, Keys keys) {
    foreach (var item in items.OfType<ToolStripMenuItem>()) {
      if (item.ShortcutKeys == keys && item.Enabled && !item.HasDropDownItems) { item.PerformClick(); return true; }
      if (item.HasDropDownItems && RunShortcut(item.DropDownItems, keys)) return true;
    }
    return false;
  }

  void OnKey(object sender, KeyEventArgs e) {
    if (e.KeyCode == Keys.Escape && PageOpen && !(ActiveControl is TextBox)) { LeavePage(); e.SuppressKeyPress = true; return; }
    if (e.Control && e.KeyCode == Keys.F) { search.Box.Focus(); search.Box.SelectAll(); e.SuppressKeyPress = true; }
  }

  // ------------------------------------------------------------------ the selected game (right panel)

  void BuildDetail() {
    detail = new Panel { Dock = DockStyle.Right, Width = 340, BackColor = Theme.Surface, Padding = Padding.Empty };
    var edge = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border };
    var stack = detailStack = Stack(Theme.Surface);
    detailCover = new CoverView { Hero = true, Height = 340, Dock = DockStyle.Top };
    detailName = Words("", Theme.Semi(16f), Theme.Text, new Padding(0, 0, 0, 2));
    detailSub = Words("", Theme.UI(9.5f), Theme.Text3, new Padding(0, 0, 0, 12));
    detailState = new PillLabel { Margin = new Padding(0, 0, 0, 16) };
    detailPrimary = new FlatButton(L.T("JOGAR", "PLAY"), ButtonKind.Primary, 280, 50) { Font = Theme.Semi(12f), Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 0, 10) };
    detailPrimary.Click += (s, e) => PrimaryAction();
    var actions = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.Surface, Margin = new Padding(0, 0, 0, 8) };
    actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
    actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
    detailSettings = new FlatButton(L.T("Configurar", "Settings"), ButtonKind.Secondary, 130, 38) { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 5, 0) };
    detailSettings.Click += (s, e) => ShowSettings();
    detailFolder = new FlatButton(L.T("Mais...", "More..."), ButtonKind.Secondary, 130, 38) { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(5, 0, 0, 0) };
    detailFolder.Click += (s, e) => GameMenu().Show(detailFolder, new Point(0, detailFolder.Height + 4));
    actions.Controls.Add(detailSettings, 0, 0);
    actions.Controls.Add(detailFolder, 1, 0);
    detailFacts = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.Surface, Margin = Padding.Empty };
    detailFacts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    detailNote = Words("", Theme.UI(9f), Theme.Text3, new Padding(0, 14, 0, 0));
    stack.Controls.Add(detailName);
    stack.Controls.Add(detailSub);
    stack.Controls.Add(detailState);
    stack.Controls.Add(detailPrimary);
    stack.Controls.Add(actions);
    stack.Controls.Add(detailFacts);
    stack.Controls.Add(detailNote);
    // Scrolls only when the panel cannot hold everything even with the cover at its smallest.
    var scroll = detailScroll = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(24, 4, 24, 16), AutoScroll = true };
    scroll.Controls.Add(stack);
    Theme.DarkScroll(scroll);
    detail.Controls.Add(scroll);
    detail.Controls.Add(detailCover);
    detail.Controls.Add(edge);
    detailCover.CornerTip = L.T("Esconder o painel do jogo", "Hide the game panel");
    detailCover.CornerClick += (s, e) => SetDetailVisible(false);

    detailRail = new Panel { Dock = DockStyle.Right, Width = 30, BackColor = Theme.Surface, Visible = false, Cursor = Cursors.Hand };
    var railEdge = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border };
    var showDetail = new FlatButton("", ButtonKind.Ghost, 26, 28) { Location = new Point(3, 6) };
    showDetail.Icon = () => Glyph.ChevronLeft;
    showDetail.Click += (s, e) => SetDetailVisible(true);
    detailRail.Click += (s, e) => SetDetailVisible(true);
    var railTip = new ToolTip();
    railTip.SetToolTip(showDetail, L.T("Mostrar o painel do jogo", "Show the game panel"));
    railTip.SetToolTip(detailRail, L.T("Mostrar o painel do jogo", "Show the game panel"));
    detailRail.Controls.Add(showDetail);
    detailRail.Controls.Add(railEdge);
    detail.Resize += (s, e) => FitCover();
  }

  // The cover takes what the text and buttons leave (no scrolling at the usual window sizes).
  void FitCover() {
    if (detailStack == null) return;
    int others = detailStack.PreferredSize.Height + K(24);
    int room = detail.ClientSize.Height - others;
    int widest = (int)(detail.ClientSize.Width * 0.5f * 1.38f) + K(52);
    int h = Math.Max(K(150), Math.Min(widest, room));
    if (h != detailCover.Height) detailCover.Height = h;
    // The estimate above can miss by a few lines (text wraps): the cover gives what the scroll bar would need.
    detail.PerformLayout();
    int over = detailStack.Bottom + detailScroll.Padding.Bottom - detailScroll.ClientSize.Height - detailScroll.AutoScrollPosition.Y;
    if (over > 0 && detailCover.Height > K(150)) { detailCover.Height = Math.Max(K(150), detailCover.Height - over); detail.PerformLayout(); }
  }

  readonly ToolTip factTip = new ToolTip();
  Panel detailScroll;

  // A heading of the panel (DISCO, PASTA DO JOGO...).
  void FactHead(string label, Color color, int top = 12) =>
      detailFacts.Controls.Add(Words(label.ToUpperInvariant(), Theme.Semi(7.75f), color, new Padding(0, top, 0, 3)));

  int FactWidth => Math.Max(100, detailScroll.ClientSize.Width - detailScroll.Padding.Horizontal - 2);

  // One line "name ........ value" (a setting of the game that is not the default, the patches it has on).
  void FactPair(string name, string value, string tip = null, bool tag = false) {
    var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Width = FactWidth, Height = K(22), Margin = Padding.Empty, BackColor = Theme.Surface,
                                     Anchor = AnchorStyles.Left | AnchorStyles.Right };
    row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
    row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
    var a = new Label { Text = name, Font = Theme.UI(9.25f), ForeColor = Theme.Text2, AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill,
                        TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
    var b = new Label { Text = value, Font = tag ? Theme.UI(8.5f) : Theme.Semi(9.25f), ForeColor = tag ? Theme.Text3 : Theme.Text, AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill,
                        TextAlign = ContentAlignment.MiddleRight, Margin = Padding.Empty };
    factTip.SetToolTip(a, tip ?? name + ": " + value);
    factTip.SetToolTip(b, tip ?? name + ": " + value);
    row.Controls.Add(a, 0, 0);
    row.Controls.Add(b, 1, 0);
    detailFacts.Controls.Add(row);
  }

  // What this game has of its own: settings off their default, patches and cheats turned on.
  void GameChanges(GameEntry e) {
    var patches = e.Console != null ? PatchChoices.Active(e, PatchKind.Patch) : new List<string>();
    var cheats = e.Console != null ? PatchChoices.Active(e, PatchKind.Cheat) : new List<string>();
    var settings = IsCurrent(e) && !e.NoProfile ? SettingsStore.Changed(cfg, root, GameExe, IniPath) : new List<KeyValuePair<Setting, string>>();
    bool any = patches.Count + cheats.Count + settings.Count > 0;
    if (!any && !(IsCurrent(e) && Installed)) return;
    FactHead(L.T("Neste jogo", "In this game"), Theme.Accent, 18);
    if (!any) {
      detailFacts.Controls.Add(Words(L.T("Tudo no padrão: nenhum patch, cheat ou configuração mudada.", "All default: no patch, cheat or changed setting."),
                                     Theme.UI(9f), Theme.Text3, Padding.Empty));
      return;
    }
    foreach (var kv in settings) FactPair(L.T(kv.Key.Pt, kv.Key.En), kv.Value);
    // Each patch and cheat by name (a long list ends in "+N more", all of them in its tooltip).
    Action<string, List<string>> list = (what, names) => {
      const int most = 6;
      foreach (string n in names.Take(names.Count > most ? most - 1 : most)) FactPair(n, what, null, true);
      if (names.Count > most)
        FactPair("+" + (names.Count - most + 1) + L.T(" outros", " more"), what, string.Join("\n", names.Skip(most - 1)), true);
    };
    list("patch", patches);
    list("cheat", cheats);
  }

  void Fact(string label, string value, string full = null) {
    if (string.IsNullOrEmpty(value)) return;
    FactHead(label, Theme.Text3);
    var v = new Label { Text = value, Font = Theme.UI(9.5f), ForeColor = Theme.Text2, AutoSize = false, AutoEllipsis = true, Margin = Padding.Empty,
                        Width = FactWidth, Height = K(20), Anchor = AnchorStyles.Left | AnchorStyles.Right };
    if (full != null || value.Length > 34) factTip.SetToolTip(v, full ?? value);
    detailFacts.Controls.Add(v);
  }

  void RenderDetail() {
    var e = Current;
    detail.SuspendLayout();
    detailCover.Entry = e;
    detailCover.Invalidate();
    detailFacts.Controls.Clear();
    if (e == null) {
      detailName.Text = L.T("Nenhum jogo selecionado", "No game selected");
      detailSub.Text = ""; detailState.Visible = false; detailPrimary.Visible = false; detailNote.Text = "";
      detailSettings.Parent.Visible = false;
      detail.ResumeLayout();
      return;
    }
    bool current = IsCurrent(e);
    detailName.Text = e.Name;
    detailSub.Text = string.Join("   ·   ", new[] { e.Serial, e.Platform }.Where(x => !string.IsNullOrEmpty(x)));
    detailState.Visible = true;
    bool building = IsBuilding(e), playing = IsPlaying(e);
    detailState.Set(building ? L.T("Instalando...", "Installing...") : playing ? L.T("Em jogo", "Playing") : e.StateText,
                    building ? Theme.Blue : e.StateColor);
    detailPrimary.Visible = true;
    detailSettings.Parent.Visible = true;
    bool stoppable = building || playing;
    detailPrimary.Text = building ? L.T("PARAR A INSTALAÇÃO", "STOP THE SETUP") : playing ? L.T("FECHAR O JOGO", "CLOSE THE GAME") : PrimaryText(e);
    detailPrimary.Kind = stoppable ? ButtonKind.Danger : e.State == EntryState.Ready ? ButtonKind.Primary : ButtonKind.Blue;
    // While one game builds another can be played (and the other way round); one build and one game at a time.
    bool plays = current && Installed && e.State == EntryState.Ready;
    detailPrimary.Enabled = stoppable || (plays ? !Playing : !Building || e.NeedsRecomp || e.Unsupported);
    detailPrimary.Invalidate();
    detailSettings.Enabled = current && !e.NoProfile;
    if (e.Disc != null) Fact(L.T("Disco", "Disc"), FileOf(e.Disc), e.Disc);
    if (e.Dir != null) Fact(L.T("Pasta do jogo", "Game folder"), e.Recomp != null && e.Dir.StartsWith(e.Recomp.Root, StringComparison.OrdinalIgnoreCase)
                                                                     ? e.Recomp.Name + e.Dir.Substring(e.Recomp.Root.Length) : e.Dir);
    if (Lib && e.Console != null) Fact(L.T("Recompilador", "Recompiler"), e.Recomp?.Name ?? e.Known?.Name ?? L.T("nenhum para este console", "none for this console"));
    if (current && !e.NoProfile && !Installed) {
      if (cfg.DiskGb > 0) Fact(L.T("Espaço necessário", "Space needed"), "~" + cfg.DiskGb + " GB");
      if (!string.IsNullOrEmpty(cfg.Minutes)) Fact(L.T("Primeira montagem", "First build"), L.T("cerca de ", "about ") + cfg.Minutes + " min");
    }
    GameChanges(e);
    detailNote.Text = DetailNote(e);
    detail.ResumeLayout();
    FitCover();
  }

  string PrimaryText(GameEntry e) => Texts.Primary(e, Lib);

  string DetailNote(GameEntry e) => Texts.DetailNote(e, cfg);

  // ------------------------------------------------------------------ log drawer and status bar

  void BuildLogPanel() {
    logPanel = new Panel { Dock = DockStyle.Bottom, Height = Math.Max(160, Prefs.Int("log_height", 260)), BackColor = Theme.Surface };
    logSplitter = new Splitter { Dock = DockStyle.Bottom, Height = 5, BackColor = Theme.Border, MinSize = 120, MinExtra = 160, Cursor = Cursors.HSplit };
    logSplitter.SplitterMoved += (s, e) => { if (!logMax) Prefs.Set("log_height", logPanel.Height); };
    var head = new TableLayoutPanel { Dock = DockStyle.Top, Height = 42, ColumnCount = 6, BackColor = Theme.Surface, Padding = new Padding(18, 6, 10, 4) };
    head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
    head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    var title = new Label { Text = "LOG", Font = Theme.Semi(9f), ForeColor = Theme.Accent, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 16, 0) };
    stepLabel = new Label { Text = L.T("Nada em andamento.", "Nothing running."), Font = Theme.Semi(9.5f), ForeColor = Theme.Text2, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    progress = new ProgressLine { Anchor = AnchorStyles.Left | AnchorStyles.Right, Height = 6, Maximum = 5, Margin = new Padding(8, 0, 14, 0) };
    // Stops the job of the tab in view (each tab knows how to stop its own job).
    cancelButton = new FlatButton(L.T("Parar", "Stop"), ButtonKind.Danger, 96, 30) { Margin = new Padding(0, 0, 8, 0), Anchor = AnchorStyles.Right, Font = Theme.Semi(9.5f), Enabled = false };
    cancelButton.Click += (s, e) => logs.Selected?.Stop?.Invoke();
    var tip = new ToolTip();
    logMaxButton = new FlatButton("", ButtonKind.Ghost, 30, 30) { Margin = new Padding(0, 0, 2, 0), Anchor = AnchorStyles.Right };
    logMaxButton.Icon = () => logMax ? Glyph.Shrink : Glyph.Expand;
    logMaxButton.Click += (s, e) => SetLogMax(!logMax);
    tip.SetToolTip(logMaxButton, L.T("Log em tela cheia / voltar (F11)", "Log full window / back (F11)"));
    var hide = new FlatButton("", ButtonKind.Ghost, 30, 30) { Margin = Padding.Empty, Anchor = AnchorStyles.Right };
    hide.Icon = () => Glyph.ChevronDown;
    hide.Click += (s, e) => SetLogVisible(false);
    tip.SetToolTip(hide, L.T("Esconder o log", "Hide the log"));
    head.Controls.Add(title, 0, 0);
    head.Controls.Add(stepLabel, 1, 0);
    head.Controls.Add(progress, 2, 0);
    head.Controls.Add(cancelButton, 3, 0);
    head.Controls.Add(logMaxButton, 4, 0);
    head.Controls.Add(hide, 5, 0);
    head.DoubleClick += (s, e) => SetLogMax(!logMax);
    logs = new LogTabs { Dock = DockStyle.Fill };
    logs.Changed += (s, e) => ShowLogTab();
    logs.StripDoubleClick += (s, e) => SetLogMax(!logMax);
    var top = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border };
    logPanel.Controls.Add(logs);
    logPanel.Controls.Add(top);
    logPanel.Controls.Add(head);
    ShowLogTab();
  }

  // The header follows the tab in view: its step, its progress and its Stop button.
  void ShowLogTab() {
    var t = logs?.Selected;
    if (t == null || stepLabel == null) return;
    stepLabel.Text = t.Step.Length > 0 ? t.Step : t.Running ? L.T("Em andamento...", "Running...") : L.T("Nada em andamento.", "Nothing running.");
    stepLabel.ForeColor = t.State == LogState.Failed ? Theme.Danger : Theme.Text2;
    progress.Maximum = Math.Max(1, t.Maximum);
    progress.Value = Math.Min(t.Value, progress.Maximum);
    progress.Visible = t != logs.General;
    cancelButton.Enabled = t.Running && t.Stop != null;
    cancelButton.Text = t.StopText ?? L.T("Parar", "Stop");
    cancelButton.Invalidate();
  }

  // A job that makes the launcher busy gets its own tab (made, or emptied when the same job runs again).
  LogTab StartJob(string key, string title, string step) {
    SetLogVisible(true);
    job = logs.Open(key, title);
    job.Begin(step, StopBuild, L.T("Parar", "Stop"));
    return job;
  }

  void EndJob(bool ok, string step) => job?.End(ok, step);

  // The step text of the job in progress.
  void Step(string text) => (job ?? logs.General).SetStep(text);

  Control BuildStatusBar() {
    var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 28, ColumnCount = 2, BackColor = Theme.Bg, Padding = new Padding(20, 0, 16, 0) };
    bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    statusLeft = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Text3, Font = Theme.UI(8.75f), AutoEllipsis = true };
    statusRight = new Label { AutoSize = true, Anchor = AnchorStyles.Right, ForeColor = Theme.Text3, Font = Theme.UI(8.75f), Margin = new Padding(12, 0, 0, 0) };
    bar.Controls.Add(statusLeft, 0, 0);
    bar.Controls.Add(statusRight, 1, 0);
    bar.Paint += (s, e) => { using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, 0, 0, bar.Width, 0); };
    return bar;
  }

  void UpdateCounts() {
    if (!Lib) { statusRight.Text = ""; return; }
    int folders = GameFolders.Load().Count;
    string text = L.T($"{found.Count} discos em {folders} pasta{(folders == 1 ? "" : "s")}", $"{found.Count} discs in {folders} folder{(folders == 1 ? "" : "s")}");
    if (scanning) text = L.T("Procurando jogos...  ·  ", "Scanning...  ·  ") + text;
    statusRight.Text = text;
    UpdateHeader();
  }

  static string FileOf(string path) => string.IsNullOrEmpty(path) ? "" : Path.GetFileName(path.TrimEnd('\\', '/'));

  // ------------------------------------------------------------------ the library

  bool IsCurrent(GameEntry e) => e != null && (!Lib ? e.Key == "kit" : e.Game != null && e.Game == game);

  // Library mode: the discs found in the player's folders (one entry per game), plus games already built from an
  // earlier disc; each with its console, its recompiler and what it takes to play it. Nothing else is listed.
  void BuildEntries() {
    var old = library.Entries.ToDictionary(x => x.Key + "|" + x.Disc, x => x);
    var entries = new List<GameEntry>();
    if (!Lib) {
      entries.Add(new GameEntry { Key = "kit", Name = cfg.Game, Serial = cfg.Disc, Dir = root, Installed = Installed, Platform = L.T("Port para PC", "PC port") });
    } else {
      entries = Entries.Library(registry, found, game, cfg);
    }
    foreach (var e in entries)
      if (old.TryGetValue(e.Key + "|" + e.Disc, out var prev)) { e.Cover = prev.Cover; e.CoverDone = prev.CoverDone; }
    // A game asked for (--game, a shortcut) stays wanted until a scan finds it.
    library.SetEntries(entries, startKey ?? Current?.Key ?? (Prefs.Text("last_game", "") is var lg && lg.Length > 0 ? lg : null) ?? "kit");
    if (startKey != null && entries.Any(x => x.Key == startKey)) startKey = null;
    if (Lib) {
      var list = new List<SideNav.Tab> { new SideNav.Tab { Id = null, Text = L.T("Todos os jogos", "All games"), Count = entries.Count } };
      foreach (string c in Consoles.Order) {
        int n = entries.Count(x => x.Console == c);
        if (n > 0) list.Add(new SideNav.Tab { Id = c, Text = Consoles.Short(c), Count = n });
      }
      string want = nav.Selected ?? Prefs.Text("console_tab", "");
      nav.Set(list, want.Length > 0 ? want : null);
      library.Console = nav.Selected;
    }
    LoadCovers();
    UpdateCounts();
    UpdateEmpty();
    UpdateHeader();
  }

  void LoadCovers() {
    int pass = ++coverPass;
    var todo = library.Entries.Where(x => !x.CoverDone).ToList();
    if (todo.Count == 0) return;
    bool online = Prefs.Bool("online_covers", true);
    Task.Run(() => {
      foreach (var e in todo) {
        if (pass != coverPass) return;
        Bitmap b = null;
        string url = Covers.UrlFor(e.Console, e.Recomp);
        try { b = Covers.Find(e.Key, e.Serial, e.Dir, e.Disc, url, online, CoverThumb.Load); } catch (Exception) { }
        try {
          BeginInvoke(new Action(() => {
            e.Cover = b; e.CoverDone = true;
            library.Invalidate();
            if (e == Current) detailCover.Invalidate();
          }));
        } catch (Exception) { return; }
      }
      try { BeginInvoke(new Action(() => { if (pass == coverPass) UpdateShortcutIcons(); })); } catch (Exception) { }
    });
  }

  void ReloadCovers() {
    foreach (var e in library.Entries) { e.CoverDone = false; e.Cover = null; }
    library.Invalidate();
    LoadCovers();
  }

  void ChooseCover() {
    var e = Current;
    if (e == null) return;
    using (var d = new OpenFileDialog { Title = L.T("Escolha a capa de ", "Choose the cover of ") + e.Name, Filter = L.T("Imagens|*.png;*.jpg;*.jpeg", "Images|*.png;*.jpg;*.jpeg") }) {
      if (d.ShowDialog(this) != DialogResult.OK) return;
      try { Covers.SetCustom(e.Key, d.FileName); } catch (Exception ex) { Dialog.Info(this, Text, ex.Message); return; }
    }
    e.CoverDone = false; e.Cover = null;
    LoadCovers();
  }

  void OnSelected() {
    var e = Current;
    if (e != null && Lib) {
      recomp = e.Recomp;
      if (e.Game != null && e.Game != game) {
        try {
          cfg = e.Recomp.ConfigFor(e.Game);
          game = e.Game;
          root = game.Dir;
        } catch (Exception ex) { AppendLog(e.Game.Id + ": " + ex.Message); }
      } else if (e.Game == null) {
        game = null;
        root = null;
      }
      Prefs.Set("last_game", e.Key);
    }
    RefreshStatus();
  }

  void SelectGame(string id) {
    library.SelectKey(id.Contains("/") || id.StartsWith("disc:") ? id : (registry?.KnownFor(recomp)?.Id + "/" + id));
    OnSelected();
  }

  // Enter / double-click / the panel's big button: whatever brings the game closer to playing.
  void PrimaryAction() {
    var e = Current;
    if (e == null) return;
    if (IsBuilding(e)) { StopBuild(); return; }
    if (IsPlaying(e)) { CloseGame(); return; }
    if (e.NeedsRecomp) { if (e.Known != null) DownloadRecomp(e.Known); return; }
    if (e.Unsupported) { Dialog.Info(this, e.Name, DetailNote(e)); return; }
    if (e.NoProfile) { AddGenericPort(e.Disc, null); return; }
    if (!IsCurrent(e)) return;
    if (Installed) { if (!Playing) Play(); return; }
    if (Building) { TellBuilding(); return; }
    if (e.Disc != null || e.FilesReady || !Lib) { Install(e.Disc); return; }
    ChooseDisc(e);
  }

  void PrimaryInstall() {
    var e = Current;
    if (e == null || Building || IsPlaying(e)) return;
    if (e.NeedsRecomp || e.Unsupported) PrimaryAction();
    else if (e.NoProfile) AddGenericPort(e.Disc, null);
    else if (IsCurrent(e)) Install(e.Disc);
  }

  void ShowFolderHint() {
    // Library mode: the empty library has its own big button; the bar would only repeat it.
    if (!Lib || GameFolders.Load().Count > 0 || library.Entries.Count == 0) { folderBar.Visible = false; return; }
    folderBar.Show(Glyph.FolderAdd, Theme.Accent,
        L.T("Adicione as pastas onde ficam as suas ISOs: o launcher procura nelas (e nas subpastas) e reconhece cada jogo pelo disco.",
            "Add the folders that hold your ISOs: the launcher searches them (and their subfolders) and recognises each game from its disc."),
        new KeyValuePair<string, Action>(L.T("Adicionar pastas...", "Add folders..."), AddFolders),
        new KeyValuePair<string, Action>(L.T("Agora não", "Not now"), () => folderBar.Visible = false));
  }

  void AddFolders() {
    if (!Lib) return;
    var picked = FolderPicker.Pick(this, L.T("Escolha uma ou mais pastas com jogos (ISOs)", "Choose one or more folders with games (ISOs)"));
    if (picked.Count == 0) return;
    GameFolders.Add(picked);
    ShowFolderHint();
    Rescan();
  }

  void ManageFolders() {
    if (!Lib) return;
    ShowPage(new AppPage {
      Key = "folders", Title = L.T("Pastas de jogos", "Game folders"), Sub = L.T("Onde o launcher procura os seus discos", "Where the launcher looks for your discs"),
      Content = new FoldersPage(), Tool = navFolders, Left = Rescan,
    });
  }

  async void Rescan() {
    if (!Lib) return;
    scanCancel?.Cancel();
    var cancel = scanCancel = new CancellationTokenSource();
    var folders = GameFolders.Load();
    if (folders.Count == 0) { found = new List<FoundDisc>(); BuildEntries(); RefreshStatus(); return; }
    scanning = true;
    headRefresh.Enabled = false;
    UpdateCounts();
    var r = registry;
    List<FoundDisc> result;
    // Each disc shows up as the scan recognises it (at most a few redraws a second), not only when the scan ends.
    var before = found;
    var soFar = new List<FoundDisc>();
    var shown = System.Diagnostics.Stopwatch.StartNew();
    Action<FoundDisc> onFound = disc => {
      List<FoundDisc> now;
      lock (soFar) {
        soFar.Add(disc);
        if (shown.ElapsedMilliseconds < 300 && soFar.Count > 1) return;
        shown.Restart();
        now = DiscScanner.Merge(soFar, before);
      }
      try { BeginInvoke(new Action(() => { if (cancel == scanCancel && scanning) { found = now; BuildEntries(); UpdateCounts(); } })); } catch (Exception) { }
    };
    try {
      result = await Task.Run(() => DiscScanner.Scan(r, folders, path => {
        try { BeginInvoke(new Action(() => { if (!Busy) statusLeft.Text = L.T("Lendo ", "Reading ") + path; })); } catch (Exception) { }
      }, cancel.Token, onFound));
    } catch (OperationCanceledException) { return; }
    catch (Exception ex) { result = found; AppendLog("scan: " + ex.Message); }
    if (cancel != scanCancel) return;
    scanning = false;
    headRefresh.Enabled = true;
    found = result;
    BuildEntries();
    RefreshStatus();
  }

  void OnDrop(string[] paths) {
    if (paths == null || paths.Length == 0) return;
    var dirs = paths.Where(Directory.Exists).Where(d => !DiscScanner.IsExtractedDisc(d)).ToList();
    var disc = paths.FirstOrDefault(p => File.Exists(p) && p.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || Directory.Exists(p) && DiscScanner.IsExtractedDisc(p));
    if (dirs.Count > 0 && Lib) {
      int added = GameFolders.Add(dirs);
      statusLeft.Text = L.T($"{added} pasta(s) adicionada(s).", $"{added} folder(s) added.");
      ShowFolderHint();
      Rescan();
    }
    if (disc != null) BeginInvoke(new Action(() => OpenDisc(disc)));
  }

  void ReloadRecomp(string selectId) {
    if (recomp == null) { Rescan(); return; }
    recomp = registry.Reload(recomp);
    var g = recomp.Games.FirstOrDefault(x => x.Id == (selectId ?? game?.Id));
    if (g != null) { game = g; cfg = recomp.ConfigFor(g); root = g.Dir; startKey = registry.KnownFor(recomp)?.Id + "/" + g.Id; }
    // A new profile may now match discs found before: the next scan reads them again.
    BuildEntries();
    if (g != null) SelectGame(g.Id);
    Rescan();
  }

  // ------------------------------------------------------------------ discs

  void ChooseDisc(GameEntry forGame) {
    if (Building) { TellBuilding(); return; }
    using (var d = new OpenFileDialog { Title = forGame != null ? L.T("Disco de ", "Disc of ") + forGame.Name : L.T("Escolha a imagem do disco do jogo", "Choose the game's disc image"),
                                        Filter = L.T("Imagem de disco (*.iso)|*.iso|Todos os arquivos|*.*", "Disc image (*.iso)|*.iso|All files|*.*") }) {
      if (d.ShowDialog(this) != DialogResult.OK) return;
      OpenDisc(d.FileName);
    }
  }

  // A disc image (or extracted folder) picks its game; with a profile it is installed, without one the generic path is offered.
  void OpenDisc(string path) {
    if (Building) { TellBuilding(); return; }
    if (!Lib) { Install(path); return; }
    string console = Consoles.Identify(path, out _);
    if (console == null) { Dialog.Info(this, Text, L.T("Não reconheci este disco (PS2, Xbox, Xbox 360, PSP, dump de PS5 ou de Xbox One/Series). Imagens .iso precisam ter setores de 2048 bytes.", "This disc was not recognised (PS2, Xbox, Xbox 360, PSP or a PS5 dump). .iso images need 2048-byte sectors.")); return; }
    recomp = registry.RecompForConsole(console);
    if (recomp == null) {
      var k = registry.ForConsole(console);
      if (k != null && Dialog.Ask(this, Text, L.T($"Este é um disco de {Consoles.Name(console)}. O recompilador dele ({k.Name}) ainda não está neste PC. Baixar agora?", $"This is a {Consoles.Name(console)} disc. Its recompiler ({k.Name}) is not on this PC yet. Download it now?"),
                                  L.T("Baixar", "Download"), L.T("Cancelar", "Cancel"))) DownloadRecomp(k);
      return;
    }
    var match = recomp.Detect(path, out string boot);
    if (match == null && boot != null && recomp.Generic != null) { AddGenericPort(path, boot); return; }
    if (match == null) {
      Dialog.Info(this, Text, boot == null
          ? L.T("Este disco não é de nenhum jogo de " + recomp.Name + ", ou a imagem não é uma .iso de setores de 2048 bytes.", "This disc is not one of the " + recomp.Name + " games, or the image is not an .iso with 2048-byte sectors.")
          : L.T($"Este disco ({boot}) não é de nenhum jogo de {recomp.Name}. Jogos suportados:\n\n", $"This disc ({boot}) is not one of the {recomp.Name} games. Supported games:\n\n") +
            string.Join("\n", recomp.Games.Select(g => "•  " + g.Name + "  (" + g.Disc + ")")));
      return;
    }
    HiddenGames.Show(registry.KnownFor(recomp)?.Id + "/" + match.Id);
    BuildEntries();
    SelectGame(match.Id);
    if (game != match) return;
    var e = Current;
    if (e != null && e.Disc == null) { e.Disc = path; library.Invalidate(); }
    Install(path);
  }

  void AddGenericPort(string path, string boot) {
    if (Current != null && Current.Recomp != null && Current.Disc == path) recomp = Current.Recomp;
    if (Building) { TellBuilding(); return; }
    if (recomp == null || path == null || WaitForRecomp(recomp)) return;
    if (boot == null) recomp.Detect(path, out boot);
    if (boot == null) { Dialog.Info(this, Text, L.T("Não foi possível ler este disco.", "This disc could not be read.")); return; }
    // No question here: the button already says what it does, and the recompilation starts at once.
    string id = recomp.CreateGenericPort(path, boot);
    if (id == null) { Dialog.Info(this, Text, L.T("Não foi possível ler este disco.", "This disc could not be read.")); return; }
    ReloadRecomp(id);
    if (game?.Id == id) Install(path, false);
  }

  // ------------------------------------------------------------------ status

  void RefreshStatus() {
    bool busy = Busy;
    var e = Current;
    bool current = IsCurrent(e);
    if (current && e.Installed != Installed) { e.Installed = Installed; library.Invalidate(); }
    library.Locked = false;
    headOpen.Enabled = !Building;
    UpdateNav();
    if (IsBuilding(e)) statusLeft.Text = L.T("Instalando ", "Setting up ") + BuildName + L.T("... acompanhe no log. Enquanto isso dá para jogar outro jogo.", "... follow it in the log. You can play another game meanwhile.");
    else if (IsPlaying(e)) statusLeft.Text = L.T("Em jogo: ", "Playing: ") + e.Name + L.T(". O launcher volta quando o jogo fechar.", ". The launcher comes back when the game closes.");
    else if (Building && e != null && !(current && Installed)) statusLeft.Text = L.T("Montando ", "Building ") + BuildName + L.T(": uma montagem por vez. Os jogos prontos podem ser jogados.", ": one build at a time. Games that are ready can be played.");
    else if (e == null) statusLeft.Text = "";
    else if (e.NeedsRecomp || e.Unsupported) statusLeft.Text = FileOf(e.Disc);
    else if (e.NoProfile) statusLeft.Text = L.T("Disco sem perfil: ", "Disc without a profile: ") + FileOf(e.Disc);
    else if (current && Installed) statusLeft.Text = L.T("Pronto para jogar", "Ready to play");
    else if (root == null) statusLeft.Text = L.T($"Não instalado. Precisa de cerca de {cfg.DiskGb} GB livres e {cfg.Minutes} minutos.", $"Not installed. About {cfg.DiskGb} GB free and {cfg.Minutes} minutes are needed.");
    else if (e.Disc != null) statusLeft.Text = L.T("Disco encontrado: ", "Disc found: ") + FileOf(e.Disc);
    else if (e.FilesReady) statusLeft.Text = L.T("Arquivos do jogo já copiados. A montagem continua de onde parou.", "Game files already copied. The build resumes where it stopped.");
    else statusLeft.Text = L.T("Sem disco. Escolha a ISO ou adicione a pasta dela.", "No disc. Choose the ISO or add its folder.");
    Text = Title() + (e != null ? "  ·  " + e.Name : "");
    RenderDetail();
    UpdateCounts();
    UpdateDepButtons();
    if (!busy && depsDialog != null) CheckDeps();
  }

  // ------------------------------------------------------------------ updates

  async void CheckUpdates(bool manual) {
    if (!manual && !Prefs.Bool("update_check", true)) return;
    var channel = Updater.Channel;
    LauncherRelease rel = null;
    string error = null;
    await Task.Run(() => { try { rel = Updater.Latest(channel); } catch (Exception ex) { error = ex.Message; } });
    string newsError = await CheckRecompNews();
    if (IsDisposed) return;
    error = error ?? newsError;
    // The first recompiler with news (the bar names one; the Recompilers window shows each).
    string id = recompNews.Keys.FirstOrDefault(k => registry.Installed.ContainsKey(k) && !recompJobs.ContainsKey(k));
    var r = id != null ? registry.Installed[id] : null;
    var news = id != null ? recompNews[id] : null;
    int more = recompNews.Count - (id != null ? 1 : 0);
    bool launcherNewer = Updater.CanReplaceSelf && Updater.IsNewer(rel, channel);
    bool recompNewer = r != null;
    if (launcherNewer && !manual && Prefs.Bool("update_auto", true) && !Updater.IsLocalBuild && !AnyJob) { UpdateLauncher(rel); return; }
    if (recompNewer && !manual && Prefs.Bool("update_recomp_auto", false)) {
      foreach (var k in recompNews.Keys.ToList()) if (registry.Installed.TryGetValue(k, out var x)) UpdateRecomp(x, recompNews[k]);
    } else if (launcherNewer || recompNewer) {
      var actions = new List<KeyValuePair<string, Action>>();
      string msg;
      if (launcherNewer) {
        msg = L.T($"Nova versão do launcher: {rel.Display} (você tem {Updater.Describe()}).", $"New launcher version: {rel.Display} (you have {Updater.Describe()}).");
        actions.Add(new KeyValuePair<string, Action>(L.T("Atualizar launcher", "Update launcher"), () => UpdateLauncher(rel)));
        if (recompNewer) {
          msg += L.T($"  O {r.Name} também tem novidades ({news.Label}).", $"  {r.Name} has news too ({news.Label}).");
          actions.Add(new KeyValuePair<string, Action>(L.T("Atualizar ", "Update ") + r.Name, () => UpdateRecomp(r, news)));
        }
      } else {
        msg = L.T($"Há uma versão nova do {r.Name} ({news.Display}): perfis de jogos e correções.",
                  $"A new version of {r.Name} is out ({news.Display}): game profiles and fixes.");
        if (more > 0) msg += L.T($"  Mais {more} recompilador(es) também: veja em Recompiladores.", $"  {more} more recompiler(s) too: see Recompilers.");
        actions.Add(new KeyValuePair<string, Action>(L.T("Atualizar agora", "Update now"), () => UpdateRecomp(r, news)));
        if (more > 0 && Lib) actions.Add(new KeyValuePair<string, Action>(L.T("Recompiladores", "Recompilers"), ShowRecomps));
      }
      actions.Add(new KeyValuePair<string, Action>(L.T("Depois", "Later"), () => updateBar.Visible = false));
      updateBar.Show(Glyph.Update, Theme.Blue, msg, actions.ToArray());
    } else if (manual) {
      var first = registry?.Installed.Values.FirstOrDefault(x => x.Repo != null);
      string local = first != null ? Updater.LocalHead(first) : null;
      Dialog.Info(this, L.T("Atualizações", "Updates"), error != null
          ? L.T("Não foi possível procurar atualizações: ", "Could not check for updates: ") + error
          : L.T("Tudo atualizado.", "Everything is up to date.") + "\n\nLauncher: " + Updater.Describe() +
            (rel == null && channel == UpdateChannel.Nightly ? L.T(" (o canal nightly ainda não tem compilação)", " (the nightly channel has no build yet)") : "") +
            (first != null && local != null ? "\n" + first.Name + ": " + local.Substring(0, Math.Min(7, local.Length)) : ""));
    }
  }

  async void UpdateLauncher(LauncherRelease rel) {
    if (AnyJob) return;
    updateBar.Visible = false;
    SetLogVisible(true);
    var tab = logs.Open("launcher", L.T("Atualizar o launcher", "Update the launcher"));
    tab.Begin(L.T("Atualizando o launcher para ", "Updating the launcher to ") + rel.Display + "...");
    try {
      await Task.Run(() => Updater.ReplaceSelf(rel, tab.Append));
    } catch (Exception ex) {
      tab.Append(ex.Message);
      tab.End(false, L.T("A atualização do launcher falhou.", "The launcher update failed."));
      return;
    }
    if (dirty && root != null) SaveSettings();
    Updater.Relaunch();
    Restart = false;
    Close();
  }

  // ------------------------------------------------------------------ install

  void ShowLog() => SetLogVisible(true);

  // A line of the job in progress (any thread); without one, the General tab.
  void AppendLog(string line) {
    if (line == null) return;
    (job ?? logs.General).Append(line);
  }

  string DefaultInstallFolder() => Path.Combine(Texts.DefaultGamesFolder(), RepoName);

  // confirm: false starts without the question about what the setup is going to do (the Recompile button).
  async void Install(string source = null, bool confirm = true) {
    if (Building) { TellBuilding(); return; }
    if (IsPlaying(Current)) return;
    if (Current != null && !IsCurrent(Current)) return;
    if (Lib && WaitForRecomp(recomp)) return;
    string target = root;
    if (target == null) {
      target = DefaultInstallFolder();
      string parent = FolderPicker.PickOne(this, L.T("Onde instalar o jogo (uma pasta " + RepoName + " é criada dentro)", "Where to install the game (a " + RepoName + " folder is created inside)"),
                                           Path.GetDirectoryName(target));
      if (parent == null) return;
      target = Path.Combine(parent, RepoName);
    }
    string msg = Texts.InstallPlan(cfg, root == null, source, target);
    if (confirm && !Dialog.Ask(this, cfg.Game, msg, L.T("Instalar", "Install"), L.T("Cancelar", "Cancel"))) return;

    // The build keeps its game: the selection may move on while it runs.
    var b = build = NewBuild(source);
    pendingSource = null;
    var entry = Current;
    StartJob("game:" + b.Key, b.Cfg.Game, L.T("Preparando...", "Starting..."));
    RefreshStatus();
    try {
      if (b.Root == null) {
        Step(L.T("Baixando o kit do port...", "Downloading the port kit..."));
        b.Root = await Task.Run(() => KitDownload.Fetch(b.Cfg, target, AppendLog));
        if (entry != null) entry.Dir = b.Root;
        if (cfg == b.Cfg) root = b.Root;
      }
    } catch (Exception ex) {
      AppendLog(ex.Message);
      build = null;
      EndJob(false, L.T("O download do kit falhou.", "Downloading the kit failed."));
      RefreshStatus();
      return;
    }
    if (!await CopyGameFiles(b)) { build = null; RefreshStatus(); return; }
    RunSetup();
  }

  // The game files, copied and checked from the disc by the launcher itself before the setup runs (the setup then
  // finds them in place). Without a disc chosen yet, the launcher asks for it here.
  async Task<bool> CopyGameFiles(BuildJob b) {
    if (!Runner.NeedsGameFiles(b.Root)) return true;
    string source = b.Source;
    if (source == null) {
      using (var d = new OpenFileDialog { Title = L.T("Escolha o disco do jogo: ", "Choose the game's disc: ") + b.Cfg.Disc,
                                          Filter = L.T("Imagem de disco (*.iso)|*.iso|Todos os arquivos|*.*", "Disc image (*.iso)|*.iso|All files|*.*") }) {
        if (d.ShowDialog(this) != DialogResult.OK) { EndJob(false, L.T("Nenhum disco escolhido.", "No disc chosen.")); return false; }
        source = d.FileName;
      }
    }
    b.Source = null;
    copying = new CancellationTokenSource();
    var token = copying.Token;
    RefreshStatus();
    Step(L.T("Copiando os arquivos do jogo...", "Copying the game files..."));
    var copyTab = job;
    AppendLog(L.T("== Arquivos do jogo (", "== Game files (") + source + ")");
    long shown = 0;
    try {
      var result = await Task.Run(() => GameInstall.Install(source, b.Root, Path.Combine(b.Root, "installer.json"), AppendLog, (done, total) => {
        long now = Environment.TickCount;
        if (now - Interlocked.Read(ref shown) < 200 && done < total) return;
        Interlocked.Exchange(ref shown, now);
        copyTab?.SetStep(L.T("Copiando e conferindo os arquivos do jogo: ", "Copying and checking the game files: ") + (100 * done / Math.Max(1, total)) + "%");
      }, token));
      AppendLog(L.T("Arquivos do jogo copiados e conferidos.", "Game files copied and checked."));
      if (result.CanDeleteSource && Dialog.Ask(this, b.Cfg.Game,
            L.T("Todos os arquivos foram conferidos e o jogo não precisa mais da imagem do disco.\n\nApagar permanentemente a ISO original?\n", "Every file was checked and the game no longer needs the disc image.\n\nPermanently delete the original ISO?\n") + result.Source,
            L.T("Apagar", "Delete"), L.T("Manter", "Keep"), true)) {
        try { GameInstall.DeleteSource(result); AppendLog(L.T("ISO original apagada.", "Original ISO deleted.")); }
        catch (Exception ex) { AppendLog(ex.Message); }
      }
      return true;
    } catch (Exception ex) {
      AppendLog(ex.Message);
      EndJob(false, token.IsCancellationRequested ? L.T("Cópia cancelada. O disco não foi alterado.", "Copy cancelled. The disc was not changed.")
                                                  : L.T("A cópia dos arquivos do jogo parou: ", "Copying the game files stopped: ") + ex.Message);
      return false;
    } finally {
      copying.Dispose();
      copying = null;
    }
  }

  static readonly Encoding Oem = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);

  void RunSetup(string only = null) {
    var b = build ?? (build = NewBuild());
    var psi = Runner.Setup(Lib ? b.Recomp : null, b.Cfg, b.Root, only, b.Source, AppendLog);
    b.Source = null;
    psi.StandardOutputEncoding = Oem;
    psi.StandardErrorEncoding = Oem;
    // PowerShell writes the console's OEM code page into the pipe; Python is told to do the same.
    psi.EnvironmentVariables["PYTHONIOENCODING"] = "cp" + Oem.CodePage + ":replace";
    var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
    p.OutputDataReceived += (s, e) => AppendLog(e.Data);
    p.ErrorDataReceived += (s, e) => AppendLog(e.Data);
    p.Exited += (s, e) => BeginInvoke(new Action(() => SetupFinished(p.ExitCode, only)));
    buildProc = p;
    Step(L.T("Preparando...", "Starting..."));
    p.Start();
    p.BeginOutputReadLine();
    p.BeginErrorReadLine();
    RefreshStatus();
  }

  void SetupFinished(int code, string only) {
    var b = build;
    build = null;
    buildProc = null;
    if (only != null) {
      EndJob(code == 0, code == 0 ? L.T("Pronto.", "Done.") : L.T("Parou com erro. Veja o log (também em setup-log.txt).", "Stopped with an error. See the log (also in setup-log.txt)."));
      RefreshStatus();
      return;
    }
    if (code == 0 && b != null && b.Installed) {
      EndJob(true, L.T("Pronto! O jogo está instalado.", "Done! The game is installed."));
      if (Prefs.Bool("shortcut", true)) CreateShortcut(b);
    } else {
      EndJob(false, L.T("A instalação parou. Veja o log (também em setup-log.txt) e tente de novo: as etapas prontas são puladas.",
                        "Setup stopped. See the log (also in setup-log.txt) and try again: finished steps are skipped."));
    }
    // The built game's entry (perhaps not the selected one any more) shows its new state.
    if (Lib) BuildEntries();
    RefreshStatus();
  }

  void StopBuild() {
    if (!Building) return;
    if (!Dialog.Ask(this, BuildName, L.T("Parar agora? Dá para continuar depois: as etapas prontas são puladas.", "Stop now? You can continue later: finished steps are skipped."),
                    L.T("Parar", "Stop"), L.T("Continuar", "Keep going"), true)) return;
    if (copying != null) { copying.Cancel(); return; }
    if (buildProc != null) KillTree(buildProc.Id);
  }

  void CloseGame() {
    if (!Playing) return;
    if (!Dialog.Ask(this, Text, L.T("Fechar o jogo agora? O que não foi salvo no jogo se perde.", "Close the game now? Anything not saved in the game is lost."),
                    L.T("Fechar o jogo", "Close the game"), L.T("Continuar", "Keep going"), true)) return;
    KillTree(gameProc.Id);
  }

  static void KillTree(int pid) {
    try { Process.Start(new ProcessStartInfo("taskkill", $"/T /F /PID {pid}") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit(); }
    catch (Exception) { }
  }

  void OnClosing(object sender, FormClosingEventArgs e) {
    scanCancel?.Cancel();
    ++coverPass;
    if (Busy) {
      if (!Dialog.Ask(this, Text, Building ? L.T("A instalação ainda está rodando. Parar e fechar?", "Setup is still running. Stop it and close?")
                                           : L.T("O jogo ainda está aberto. Fechar o jogo e o launcher?", "The game is still open. Close the game and the launcher?"),
                      L.T("Parar e fechar", "Stop and close"), L.T("Voltar", "Back"), true)) { e.Cancel = true; Restart = false; return; }
      copying?.Cancel();
      if (buildProc != null) KillTree(buildProc.Id);
      if (Playing) KillTree(gameProc.Id);
    } else if (recompJobs.Count > 0) {
      if (!Dialog.Ask(this, Text, L.T("Um recompilador ainda está sendo baixado ou atualizado. Parar e fechar?", "A recompiler is still downloading or updating. Stop it and close?"),
                      L.T("Parar e fechar", "Stop and close"), L.T("Voltar", "Back"), true)) { e.Cancel = true; Restart = false; return; }
    }
    foreach (var c in recompJobs.Values.ToList()) c.Cancel();
  }

  // ------------------------------------------------------------------ play

  void Play() {
    if (!Installed || Playing || IsBuilding(Current) || !IsCurrent(Current)) return;
    var output = new StringBuilder();
    var psi = Runner.Play(cfg, root);
    var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
    p.Exited += (s, e) => BeginInvoke(new Action(() => {
      gameProc = null;
      playingKey = null;
      playingRecomp = null;
      WindowState = FormWindowState.Normal;
      Activate();
      if (p.ExitCode != 0) {
        string text;
        lock (output) text = output.ToString().Trim();
        if (text.Length > 2000) text = "..." + text.Substring(text.Length - 2000);
        Dialog.Info(this, Text, L.T("O jogo fechou com erro (código ", "The game closed with an error (code ") + p.ExitCode + ").\n\n" + text);
      }
      RefreshStatus();
    }));
    gameProc = p;
    playingKey = Current.Key;
    playingRecomp = recomp;
    p.Start();
    p.BeginOutputReadLine();
    p.BeginErrorReadLine();
    WindowState = FormWindowState.Minimized;
    RefreshStatus();
  }

  // ------------------------------------------------------------------ PC settings and dependencies windows

  void ShowSettings() {
    if (Current == null || !IsCurrent(Current) || Current.NoProfile) return;
    LeavePage();
    editors.Clear(); rows.Clear(); monitorCombo = refreshCombo = null;
    pageSettings = new Panel { BackColor = Theme.Bg, Padding = new Padding(28, 4, 28, 18) };
    BuildSettingsPage();
    LoadSettings();
    ShowPage(new AppPage {
      Key = "settings", Title = L.T("Configurações do PC", "PC settings"), Sub = cfg.Game, Content = pageSettings,
      Leaving = () => { if (dirty && root != null) SaveSettings(); dirty = false; },
      Left = () => { editors.Clear(); rows.Clear(); monitorCombo = refreshCombo = null; pageSettings = null; },
    });
  }

  void ShowDeps() {
    if (Current == null || !IsCurrent(Current) || Current.NoProfile) return;
    LeavePage();
    pageDeps = new Panel { BackColor = Theme.Bg, Padding = new Padding(28, 4, 28, 18) };
    BuildDepsPage();
    depsDialog = pageDeps;
    ShowPage(new AppPage {
      Key = "deps", Title = L.T("Dependências", "Dependencies"), Sub = cfg.Game, Content = pageDeps,
      Left = () => { depsDialog = null; depsList = null; depsAllButton = null; depsRecheckButton = null; depsSummary = null; depButtons.Clear(); pageDeps = null; },
    });
    depsChecking = false;
    CheckDeps();
  }

  // A button of the dependencies page: back to the library, then act there (the log shows there).
  void FromDeps(Action action) {
    if (page?.Key == "deps") LeavePage();
    BeginInvoke(action);
  }
}

// The state pill of the game panel.
sealed class PillLabel : Control {
  Color color = Theme.Text3;
  public PillLabel() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); Size = new Size(200, 26); }
  public void Set(string text, Color c) { Text = text; color = c; Invalidate(); }
  protected override void OnPaint(PaintEventArgs e) {
    e.Graphics.Clear(Parent?.BackColor ?? Theme.Surface);
    Theme.Smooth(e.Graphics);
    GameLibrary.Pill(e.Graphics, Text, color, new Point(0, Height / 2), false);
  }
}

// File > Game folders: the folders searched for discs, like an emulator's game directories list.
sealed class FoldersPage : Panel {
  readonly ListBox list = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false };
  public FoldersPage() {
    Text = L.T("Pastas de jogos", "Game folders");
    BackColor = Theme.Bg; ForeColor = Theme.Text;
    Padding = new Padding(28, 4, 28, 18);
    var head = new Label {
      Dock = DockStyle.Top, Height = 54, ForeColor = Theme.Text2,
      Text = L.T("O launcher procura discos (.iso e pastas de disco extraído) nestas pastas e nas subpastas delas, e reconhece cada jogo pelo próprio disco.",
                 "The launcher looks for discs (.iso and extracted disc folders) in these folders and their subfolders, and recognises each game from the disc itself."),
    };
    var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(6, 6, 6, 6) };
    list.BackColor = Theme.Surface; list.ForeColor = Theme.Text; list.ItemHeight = (int)(40 * DeviceDpi / 96f);
    list.DrawItem += DrawItem;
    Theme.DarkScroll(list);
    card.Controls.Add(list);
    var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 58, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 14, 0, 0), BackColor = Theme.Bg };
    var remove = new FlatButton(L.T("Remover", "Remove"), ButtonKind.Secondary, 120, 38) { Margin = new Padding(0, 0, 10, 0) };
    remove.Click += (s, e) => {
      if (list.SelectedItem == null) return;
      list.Items.Remove(list.SelectedItem);
      GameFolders.Save(list.Items.Cast<string>());
    };
    var add = new FlatButton(L.T("Adicionar pastas...", "Add folders..."), ButtonKind.Blue, 170, 38) { Margin = new Padding(0, 0, 10, 0) };
    add.Click += (s, e) => {
      GameFolders.Add(FolderPicker.Pick(FindForm(), L.T("Escolha uma ou mais pastas com jogos", "Choose one or more folders with games")));
      Fill();
    };
    bar.Controls.Add(remove);
    bar.Controls.Add(add);
    Controls.Add(card);
    Controls.Add(head);
    Controls.Add(bar);
    Fill();
  }

  void Fill() {
    list.Items.Clear();
    foreach (string f in GameFolders.Load()) list.Items.Add(f);
  }

  void DrawItem(object sender, DrawItemEventArgs e) {
    var g = e.Graphics;
    Theme.Smooth(g);
    bool sel = (e.State & DrawItemState.Selected) != 0;
    using (var b = new SolidBrush(Theme.Surface)) g.FillRectangle(b, e.Bounds);
    if (e.Index < 0) return;
    if (sel) using (var b = new SolidBrush(Theme.Selection)) using (var path = Theme.Round(new RectangleF(e.Bounds.X + 2, e.Bounds.Y + 2, e.Bounds.Width - 4, e.Bounds.Height - 4), 6)) g.FillPath(b, path);
    string path0 = (string)list.Items[e.Index];
    float k = DeviceDpi / 96f, s = 18 * k;
    Glyphs.Draw(g, Glyph.Folder, new RectangleF(e.Bounds.X + 12 * k, e.Bounds.Y + (e.Bounds.Height - s) / 2, s, s), Directory.Exists(path0) ? Theme.Accent : Theme.Danger);
    TextRenderer.DrawText(g, path0 + (Directory.Exists(path0) ? "" : L.T("   (não encontrada)", "   (not found)")), Font,
                          new Rectangle(e.Bounds.X + (int)(42 * k), e.Bounds.Y, e.Bounds.Width - (int)(50 * k), e.Bounds.Height), Theme.Text,
                          TextFormatFlags.VerticalCenter | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPadding);
  }
}

}
