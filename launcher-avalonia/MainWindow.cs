// The launcher window on Linux and macOS, laid out like the Windows one (launcher/MainForm.cs), the way game libraries
// (Playnite, Steam) do: a sidebar with the library by console, the tools and the app menu (macOS: also the system's menu
// bar); a header with the shown console, the search, list or grid, rescan and Open ISO; the game library; the selected
// game at the right; the log at the bottom and a status bar. The tools open as pages in place of the library
// (Pages.cs). The decisions (entries, texts, setup and play commands) come from launcher/Core.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace PortLauncher {

sealed partial class MainWindow : Window {
  GameConfig cfg;
  string root;
  Recomp recomp;
  RecompGame game;
  readonly RecompRegistry registry;
  bool Lib => registry != null;
  string pendingSource;
  public string NextGame;
  public bool Restart;
  public string RootForRestart => root;

  readonly GameLibrary library;
  readonly FlatButton emptyButton;
  readonly InfoBar folderBar = new InfoBar(), updateBar = new InfoBar();
  SideNav nav;
  SideNav.Tool navRecomps, navFolders, navPads, navLog, navMenu;
  Control libraryHeader;
  TextBlock headTitle, headSub;
  FlatButton headRefresh, headOpen;
  Border detail, detailRail, logPanel;
  GridSplitter logSplitter;
  Grid libraryHost;
  RowDefinition libRow, logRow;
  CoverView detailCover;
  ScrollViewer detailScroll;
  TextBlock detailName, detailSub, detailNote;
  PillLabel detailState;
  FlatButton detailPrimary, detailSettings, detailMore;
  Grid detailActions;
  StackPanel detailFacts, detailBelow;
  ViewSwitch viewSwitch;
  SearchBox search;
  TextBlock statusLeft, statusRight, stepLabel;
  FlatButton cancelButton, logMaxButton;
  bool logMax;
  LogTabs logs;
  LogTab job;                 // the tab of the job that makes the launcher busy (an install, a dependency, patches)
  ProgressLine progress;
  CancellationTokenSource copying;   // the game files being copied from the disc (GameInstall, in this process)
  List<FoundDisc> found = new List<FoundDisc>();
  CancellationTokenSource scanCancel;
  bool scanning;
  int coverPass;
  string startKey;
  Menus menus;

  public MainWindow(GameConfig config, string kitDir, RecompRegistry registry = null, string selectKey = null) {
    cfg = config;
    root = kitDir;
    this.registry = registry;
    startKey = selectKey;
    Title = TitleText();
    Width = 1240; Height = 760; MinWidth = 980; MinHeight = 620;
    WindowStartupLocation = WindowStartupLocation.CenterScreen;
    Background = Look.B(Look.Bg);
    Foreground = Look.B(Look.Text);
    FontFamily = Look.UiFamily;
    FontSize = Look.Pt(10);
    App.SetIcon(this);

    library = new GameLibrary { Grid = Prefs.Bool("grid", true), TileSize = Prefs.Int("tile_size", 1) };
    library.EmptyText = Lib
        ? L.T("Nenhum jogo ainda. Adicione uma ou mais pastas onde ficam as suas ISOs: o launcher procura nelas (e nas subpastas), reconhece o console e o jogo de cada disco e mostra as capas.",
              "No games yet. Add one or more folders that hold your ISOs: the launcher searches them (and their subfolders), recognises each disc's console and game and shows the covers.")
        : "";
    emptyButton = new FlatButton(L.T("ADICIONAR PASTA DE JOGOS", "ADD A GAME FOLDER"), ButtonKind.Primary, 300, 48) {
      FontPt = 11.5, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 128, 0, 0),
    };
    emptyButton.Click += (s, e) => AddFolders();
    library.SelectionChanged += (s, e) => OnSelected();
    library.Activated += (s, e) => PrimaryAction();
    library.MenuRequested += (entry, at) => ShowGameMenu(library, at);

    menus = new Menus(this);
    libraryHeader = BuildHeader();
    BuildNav();
    nav.Changed += (s, e) => { LeavePage(); library.Console = nav.Selected; Prefs.Set("console_tab", nav.Selected ?? ""); UpdateEmpty(); UpdateHeader(); };
    library.ConsoleReset += (s, e) => { nav.Selected = null; nav.InvalidateVisual(); UpdateHeader(); };
    BuildPageHost();
    var status = BuildStatusBar();
    BuildLogPanel();
    BuildDetail();
    viewSwitch.Grid = library.Grid;

    // The library (or a page) over the log; the game panel at the right; the header over both; the sidebar at the left.
    libraryHost = new Grid();
    libraryHost.Children.Add(library);
    libraryHost.Children.Add(emptyButton);
    var centre = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
    libRow = centre.RowDefinitions[0];
    logRow = centre.RowDefinitions[2];
    Grid.SetRow(logSplitter, 1); Grid.SetRow(logPanel, 2);
    foreach (var c in new Control[] { libraryHost, pageHost, logSplitter, logPanel }) centre.Children.Add(c);

    var rootPanel = new DockPanel();
    DockPanel.SetDock(nav, Dock.Left);
    rootPanel.Children.Add(nav);
    DockPanel.SetDock(status, Dock.Bottom);
    rootPanel.Children.Add(status);
    foreach (var c in new Control[] { libraryHeader, folderBar, updateBar }) { DockPanel.SetDock(c, Dock.Top); rootPanel.Children.Add(c); }
    DockPanel.SetDock(detailRail, Dock.Right);
    rootPanel.Children.Add(detailRail);
    DockPanel.SetDock(detail, Dock.Right);
    rootPanel.Children.Add(detail);
    rootPanel.Children.Add(centre);
    Content = rootPanel;
    menus.Install();

    SetLogVisible(Prefs.Bool("show_log", false), false);
    SetDetailVisible(Prefs.Bool("show_details", true));

    Closing += OnClosing;
    KeyDown += OnKey;
    DragDrop.SetAllowDrop(this, true);
    AddHandler(DragDrop.DragOverEvent, (s, e) => { e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None; });
    AddHandler(DragDrop.DropEvent, (s, e) => OnDrop(e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToArray()));
    Opened += (s, e) => {
      library.Focus();
      Displays.Provider = () => Screens.All.Select((sc, i) => new MonitorInfo { Device = null, Name = sc.Bounds.Width + "x" + sc.Bounds.Height + (sc.IsPrimary ? L.T(" (principal)", " (main)") : "") })
                                            .OrderByDescending(m => m.Name.Contains("(")).ToList();
      if (pendingSource != null) { string src = pendingSource; pendingSource = null; Install(src); }
      Rescan();
      if (ShotFile == null) CheckUpdates(false);
      // "Same as the system" follows a change of the desktop's light or dark mode at once.
      var ps = Application.Current?.PlatformSettings;
      if (ps != null) ps.ColorValuesChanged += (o, a) => Dispatcher.UIThread.Post(() => {
        if (Look.Mode == Palettes.System && Look.SystemDark() != Look.Dark) SetTheme(Palettes.System);
      });
    };
    BuildEntries();
    ShowFolderHint();
    RefreshStatus();
  }

  string TitleText() => Lib ? "Port launcher" : cfg.Game + " — Launcher";
  // Busy: a build or a game is running (the two can run together, each for its own game; see GameActions.cs).
  bool Busy => Building || Playing;
  static bool HasExited(Process p) { try { return p.HasExited; } catch (Exception) { return true; } }
  GameEntry Current => library?.Selected;
  string GameExe => root == null || cfg.Exe == null ? null : Path.Combine(root, cfg.Exe);
  string IniPath => root == null || cfg.Ini == null ? null : Path.Combine(root, cfg.Ini);
  bool Installed => GameExe != null && File.Exists(GameExe);
  string RepoName => string.IsNullOrEmpty(cfg.Repo) ? "game" : cfg.Repo.Substring(cfg.Repo.LastIndexOf('/') + 1);
  bool IsCurrent(GameEntry e) => e != null && (!Lib ? e.Key == "kit" : e.Game != null && e.Game == game);
  static string FileOf(string path) => string.IsNullOrEmpty(path) ? "" : Path.GetFileName(path.TrimEnd('\\', '/'));

  void UpdateEmpty() {
    emptyButton.IsVisible = Lib && library.Entries.Count == 0 && !scanning;
  }

  // ------------------------------------------------------------------ header and sidebar

  // The top of the library: what is shown (all games or one console) and how many, the search, list or grid,
  // scan again, open a disc.
  Control BuildHeader() {
    headTitle = Words(Lib ? L.T("Todos os jogos", "All games") : cfg.Game, Look.Semi, 17, Look.Text, new Thickness(0), false);
    headSub = Words("", Look.UI(), 9, Look.Text3, new Thickness(2, 0, 0, 0), false);
    var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
    titles.Children.Add(headTitle);
    titles.Children.Add(headSub);
    search = new SearchBox(OS.Mac ? L.T("Procurar jogos  (⌘F)", "Search games  (⌘F)") : L.T("Procurar jogos  (Ctrl+F)", "Search games  (Ctrl+F)")) {
      Width = 280, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
    };
    search.Box.TextChanged += (s, e) => library.Filter = search.Box.Text;
    search.Box.KeyDown += (s, e) => {
      if (e.Key == Key.Escape) { search.Box.Text = ""; library.Focus(); e.Handled = true; }
      if (e.Key == Key.Down || e.Key == Key.Enter) { library.Focus(); e.Handled = true; }
    };
    viewSwitch = new ViewSwitch { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    viewSwitch.Changed += (s, e) => { if (library.Grid != viewSwitch.Grid) SetGrid(viewSwitch.Grid); };
    headRefresh = new FlatButton("", ButtonKind.Ghost, 36, 34) { Icon = () => Glyph.Refresh, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, IsVisible = Lib };
    headRefresh.Click += (s, e) => Rescan();
    ToolTip.SetTip(headRefresh, L.T("Procurar jogos de novo (F5)", "Rescan game folders (F5)"));
    headOpen = new FlatButton(L.T("Abrir ISO", "Open ISO"), ButtonKind.Secondary, 112, 34) { FontPt = 9.75, VerticalAlignment = VerticalAlignment.Center };
    headOpen.Click += (s, e) => ChooseDisc(null);
    ToolTip.SetTip(headOpen, L.T("Abrir uma imagem de disco", "Open a disc image") + (OS.Mac ? " (⌘O)" : " (Ctrl+O)"));
    var inner = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto"), Margin = new Thickness(28, 16, 20, 8) };
    inner.Children.Add(titles);
    Control[] right = { search, viewSwitch, headRefresh, headOpen };
    for (int i = 0; i < right.Length; ++i) { Grid.SetColumn(right[i], i + 1); inner.Children.Add(right[i]); }
    return new Border { Height = 76, Background = Look.B(Look.Bg), Child = inner };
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

  // The sidebar: the library by console, the tools, the app menu (every menu of the menu bar) at the bottom.
  void BuildNav() {
    nav = new SideNav { Footer = Updater.Describe() };
    navRecomps = new SideNav.Tool { Icon = Glyph.Update, Text = L.T("Recompiladores", "Recompilers"), Click = ShowRecomps, Visible = Lib };
    navFolders = new SideNav.Tool { Icon = Glyph.FolderAdd, Text = L.T("Pastas de jogos", "Game folders"), Click = ManageFolders, Visible = Lib };
    navPads = new SideNav.Tool { Icon = Glyph.Gamepad, Text = L.T("Controles", "Controllers"), Click = ShowControllers };
    navLog = new SideNav.Tool { Icon = Glyph.Log, Text = "Log", Click = () => SetLogVisible(!logPanel.IsVisible), On = Prefs.Bool("show_log", false) };
    nav.Tools.AddRange(new[] { navRecomps, navFolders, navPads, navLog });
    navMenu = nav.MenuRow = new SideNav.Tool { Icon = Glyph.List, Text = L.T("Menu", "Menu") };
    navMenu.Click = () => {
      var r = nav.BoundsOf(navMenu);
      var menu = menus.AppMenu();
      menu.PlacementTarget = nav;
      menu.Placement = PlacementMode.AnchorAndGravity;
      menu.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
      menu.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.TopRight;
      menu.HorizontalOffset = r.X;
      menu.VerticalOffset = r.Y;
      menu.Open(nav);
    };
  }

  // The sidebar's signs: recompilers with an update, a job running in the log.
  void UpdateNav() {
    if (nav == null) return;
    navRecomps.Badge = recompNews.Count;
    navLog.Dot = AnyJob || logs != null && logs.Tabs.Any(t => t.Running);
    navLog.On = logPanel.IsVisible;
    nav.InvalidateVisual();
  }

  void OnKey(object sender, KeyEventArgs e) {
    var mod = OS.Mac ? KeyModifiers.Meta : KeyModifiers.Control;
    if (e.Key == Key.Escape && PageOpen && !(FocusManager?.GetFocusedElement() is TextBox)) { LeavePage(); e.Handled = true; return; }
    if (e.KeyModifiers == mod && e.Key == Key.F) { if (PageOpen) LeavePage(); search.Box.Focus(); search.Box.SelectAll(); e.Handled = true; return; }
    if (e.Key == Key.F11 && e.KeyModifiers == KeyModifiers.None) { SetLogVisible(true); SetLogMax(!logMax); e.Handled = true; return; }
    if (menus.HandleKey(e)) e.Handled = true;
  }

  // ------------------------------------------------------------------ the selected game (right panel)

  static TextBlock Words(string text, Typeface face, double points, Color color, Thickness margin, bool wrap = true) =>
      new TextBlock { Text = text, FontFamily = face.FontFamily, FontWeight = face.Weight, FontSize = Look.Pt(points), Foreground = Look.B(color), Margin = margin,
                      TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };

  void BuildDetail() {
    detailCover = new CoverView { Hero = true, Height = 340 };
    ToolTip.SetTip(detailCover, null);
    detailCover.CornerTip = L.T("Esconder o painel do jogo", "Hide the game panel");
    detailCover.CornerClick += (s, e) => SetDetailVisible(false);
    detailName = Words("", Look.Semi, 16, Look.Text, new Thickness(0, 0, 0, 2));
    detailSub = Words("", Look.UI(), 9.5, Look.Text3, new Thickness(0, 0, 0, 12));
    detailState = new PillLabel { Margin = new Thickness(0, 0, 0, 16) };
    detailPrimary = new FlatButton(L.T("JOGAR", "PLAY"), ButtonKind.Primary, double.NaN, 50) { FontPt = 12, Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Stretch };
    detailPrimary.Click += (s, e) => PrimaryAction();
    detailSettings = new FlatButton(L.T("Configurar", "Settings"), ButtonKind.Secondary, double.NaN, 38) { Margin = new Thickness(0, 0, 5, 0) };
    detailSettings.Click += (s, e) => ShowSettings();
    detailMore = new FlatButton(L.T("Mais...", "More..."), ButtonKind.Secondary, double.NaN, 38) { Margin = new Thickness(5, 0, 0, 0) };
    detailMore.Click += (s, e) => ShowGameMenu(detailMore, new Point(0, detailMore.Bounds.Height + 4));
    detailActions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(0, 0, 0, 8) };
    Grid.SetColumn(detailMore, 1);
    detailActions.Children.Add(detailSettings);
    detailActions.Children.Add(detailMore);
    detailFacts = new StackPanel();
    detailNote = Words("", Look.UI(), 9, Look.Text3, new Thickness(0, 14, 0, 0));
    detailBelow = new StackPanel { Margin = new Thickness(24, 4, 24, 16) };
    foreach (var c in new Control[] { detailName, detailSub, detailState, detailPrimary, detailActions, detailFacts, detailNote }) detailBelow.Children.Add(c);
    // Scrolls only when the panel cannot hold everything even with the cover at its smallest.
    detailScroll = new ScrollViewer { Content = detailBelow, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    var dock = new DockPanel();
    DockPanel.SetDock(detailCover, Dock.Top);
    dock.Children.Add(detailCover);
    dock.Children.Add(detailScroll);
    detail = new Border { Width = 340, Background = Look.B(Look.Surface), BorderBrush = Look.B(Look.Border), BorderThickness = new Thickness(1, 0, 0, 0), Child = dock };
    detail.SizeChanged += (s, e) => FitCover();

    // The thin bar left in its place when the panel is hidden: its arrow brings it back.
    var showDetail = new FlatButton("", ButtonKind.Ghost, 26, 28) { Icon = () => Glyph.ChevronLeft, Margin = new Thickness(2, 6, 0, 0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
    showDetail.Click += (s, e) => SetDetailVisible(true);
    ToolTip.SetTip(showDetail, L.T("Mostrar o painel do jogo", "Show the game panel"));
    detailRail = new Border {
      Width = 30, Background = Look.B(Look.Surface), BorderBrush = Look.B(Look.Border), BorderThickness = new Thickness(1, 0, 0, 0), IsVisible = false,
      Cursor = new Cursor(StandardCursorType.Hand), Child = showDetail,
    };
    detailRail.PointerReleased += (s, e) => SetDetailVisible(true);
  }

  // The cover takes what the text and buttons leave (no scrolling at the usual window sizes).
  void FitCover() {
    if (detailBelow == null || detail.Bounds.Width <= 0) return;
    double width = detail.Bounds.Width - 1;
    detailBelow.Measure(new Size(width, double.PositiveInfinity));
    double room = detail.Bounds.Height - detailBelow.DesiredSize.Height;
    double widest = width * 0.5 * 1.38 + 52;
    double h = Math.Max(150, Math.Min(widest, room));
    if (Math.Abs(detailCover.Height - h) > 0.5) detailCover.Height = h;
  }

  // A heading of the panel (DISCO, PASTA DO JOGO...).
  void FactHead(string label, Color color, double top = 12) =>
      detailFacts.Children.Add(Words(label.ToUpperInvariant(), Look.Semi, 7.75, color, new Thickness(0, top, 0, 3), false));

  void Fact(string label, string value, string full = null) {
    if (string.IsNullOrEmpty(value)) return;
    FactHead(label, Look.Text3);
    var v = Words(value, Look.UI(), 9.5, Look.Text2, new Thickness(0), false);
    if (full != null || value.Length > 34) ToolTip.SetTip(v, full ?? value);
    detailFacts.Children.Add(v);
  }

  // One line "name ........ value" (a setting of the game that is not the default, the patches it has on).
  void FactPair(string name, string value, string tip = null, bool tag = false) {
    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("55*,45*"), Height = 22 };
    var a = Words(name, Look.UI(), 9.25, Look.Text2, new Thickness(0), false);
    a.VerticalAlignment = VerticalAlignment.Center;
    var b = Words(value, tag ? Look.UI() : Look.Semi, tag ? 8.5 : 9.25, tag ? Look.Text3 : Look.Text, new Thickness(0), false);
    b.VerticalAlignment = VerticalAlignment.Center;
    b.TextAlignment = TextAlignment.Right;
    Grid.SetColumn(b, 1);
    row.Children.Add(a); row.Children.Add(b);
    ToolTip.SetTip(row, tip ?? name + ": " + value);
    detailFacts.Children.Add(row);
  }

  // What this game has of its own: settings off their default, patches and cheats turned on.
  void GameChanges(GameEntry e) {
    var patches = e.Console != null ? PatchChoices.Active(e, PatchKind.Patch) : new List<string>();
    var cheats = e.Console != null ? PatchChoices.Active(e, PatchKind.Cheat) : new List<string>();
    var settings = IsCurrent(e) && !e.NoProfile && !e.NoRuntime ? SettingsStore.Changed(cfg, root, GameExe, IniPath) : new List<KeyValuePair<Setting, string>>();
    bool any = patches.Count + cheats.Count + settings.Count > 0;
    if (!any && !(IsCurrent(e) && Installed)) return;
    FactHead(L.T("Neste jogo", "In this game"), Look.Accent, 18);
    if (!any) {
      detailFacts.Children.Add(Words(L.T("Tudo no padrão: nenhum patch, cheat ou configuração mudada.", "All default: no patch, cheat or changed setting."),
                                     Look.UI(), 9, Look.Text3, new Thickness(0)));
      return;
    }
    foreach (var kv in settings) FactPair(L.T(kv.Key.Pt, kv.Key.En), kv.Value);
    // Each patch and cheat by name (a long list ends in "+N more", all of them in its tooltip).
    void List(string what, List<string> names) {
      const int most = 6;
      foreach (string n in names.Take(names.Count > most ? most - 1 : most)) FactPair(n, what, null, true);
      if (names.Count > most)
        FactPair("+" + (names.Count - most + 1) + L.T(" outros", " more"), what, string.Join("\n", names.Skip(most - 1)), true);
    }
    List("patch", patches);
    List("cheat", cheats);
  }

  void RenderDetail() {
    var e = Current;
    detailCover.Entry = e;
    detailCover.InvalidateVisual();
    detailFacts.Children.Clear();
    if (e == null) {
      detailName.Text = L.T("Nenhum jogo selecionado", "No game selected");
      detailSub.Text = ""; detailState.IsVisible = false; detailPrimary.IsVisible = false; detailNote.Text = "";
      detailActions.IsVisible = false;
      Dispatcher.UIThread.Post(FitCover, DispatcherPriority.Background);
      return;
    }
    bool current = IsCurrent(e);
    detailName.Text = e.Name;
    detailSub.Text = string.Join("   ·   ", new[] { e.Serial, e.Platform }.Where(x => !string.IsNullOrEmpty(x)));
    detailState.IsVisible = true;
    bool building = IsBuilding(e), playing = IsPlaying(e);
    detailState.Set(building ? L.T("Instalando...", "Installing...") : playing ? L.T("Em jogo", "Playing") : e.StateText,
                    building ? Look.Blue : e.StateColor);
    detailPrimary.IsVisible = true;
    detailActions.IsVisible = true;
    bool stoppable = building || playing;
    detailPrimary.Text = building ? L.T("PARAR A INSTALAÇÃO", "STOP THE SETUP") : playing ? L.T("FECHAR O JOGO", "CLOSE THE GAME") : Texts.Primary(e, Lib);
    detailPrimary.Kind = stoppable ? ButtonKind.Danger : e.State == EntryState.Ready ? ButtonKind.Primary : ButtonKind.Blue;
    // While one game builds another can be played (and the other way round); one build and one game at a time.
    bool plays = current && Installed && e.State == EntryState.Ready;
    detailPrimary.IsEnabled = (stoppable || (plays ? !Playing : !Building || e.NeedsRecomp || e.Unsupported)) && !e.NoRuntime;
    detailPrimary.InvalidateVisual();
    detailSettings.IsEnabled = current && !e.NoProfile && !e.NoRuntime;
    if (e.Disc != null) Fact(L.T("Disco", "Disc"), FileOf(e.Disc), e.Disc);
    if (e.Dir != null) Fact(L.T("Pasta do jogo", "Game folder"), e.Recomp != null && e.Dir.StartsWith(e.Recomp.Root, StringComparison.Ordinal)
                                                                     ? e.Recomp.Name + e.Dir.Substring(e.Recomp.Root.Length) : e.Dir);
    if (Lib && e.Console != null) Fact(L.T("Recompilador", "Recompiler"), e.Recomp?.Name ?? e.Known?.Name ?? L.T("nenhum para este console", "none for this console"));
    if (current && !e.NoProfile && !e.NoRuntime && !Installed) {
      if (cfg.DiskGb > 0) Fact(L.T("Espaço necessário", "Space needed"), "~" + cfg.DiskGb + " GB");
      if (!string.IsNullOrEmpty(cfg.Minutes)) Fact(L.T("Primeira montagem", "First build"), L.T("cerca de ", "about ") + cfg.Minutes + " min");
    }
    GameChanges(e);
    detailNote.Text = Texts.DetailNote(e, cfg);
    Dispatcher.UIThread.Post(FitCover, DispatcherPriority.Background);
  }

  // ------------------------------------------------------------------ log drawer and status bar

  void BuildLogPanel() {
    var title = Words("LOG", Look.Semi, 9, Look.Accent, new Thickness(0, 0, 16, 0), false);
    title.VerticalAlignment = VerticalAlignment.Center;
    stepLabel = Words(L.T("Nada em andamento.", "Nothing running."), Look.Semi, 9.5, Look.Text2, new Thickness(0), false);
    stepLabel.VerticalAlignment = VerticalAlignment.Center;
    progress = new ProgressLine { Width = 220, Maximum = 5, Margin = new Thickness(8, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
    // Stops the job of the tab in view (each tab knows how to stop its own job).
    cancelButton = new FlatButton(L.T("Parar", "Stop"), ButtonKind.Danger, 96, 30) { FontPt = 9.5, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, IsEnabled = false };
    cancelButton.Click += (s, e) => logs.Selected?.Stop?.Invoke();
    logMaxButton = new FlatButton("", ButtonKind.Ghost, 30, 30) { Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
    logMaxButton.Icon = () => logMax ? Glyph.Shrink : Glyph.Expand;
    logMaxButton.Click += (s, e) => SetLogMax(!logMax);
    ToolTip.SetTip(logMaxButton, L.T("Log em tela cheia / voltar (F11)", "Log full window / back (F11)"));
    var hide = new FlatButton("", ButtonKind.Ghost, 30, 30) { Icon = () => Glyph.ChevronDown, VerticalAlignment = VerticalAlignment.Center };
    hide.Click += (s, e) => SetLogVisible(false);
    ToolTip.SetTip(hide, L.T("Esconder o log", "Hide the log"));
    var head = new DockPanel { Height = 42, Margin = new Thickness(18, 6, 10, 4), Background = Brushes.Transparent };
    foreach (var c in new Control[] { hide, logMaxButton, cancelButton, progress }) { DockPanel.SetDock(c, Dock.Right); head.Children.Add(c); }
    DockPanel.SetDock(title, Dock.Left);
    head.Children.Add(title);
    head.Children.Add(stepLabel);
    head.DoubleTapped += (s, e) => SetLogMax(!logMax);
    logs = new LogTabs();
    logs.Changed += (s, e) => ShowLogTab();
    logs.StripDoubleClick += (s, e) => SetLogMax(!logMax);
    var body = new DockPanel();
    DockPanel.SetDock(head, Dock.Top);
    body.Children.Add(head);
    body.Children.Add(new Border { BorderBrush = Look.B(Look.Border), BorderThickness = new Thickness(0, 1, 0, 0), Child = logs });
    logPanel = new Border { Background = Look.B(Look.Surface), Child = body };
    logSplitter = new GridSplitter { Height = 5, Background = Look.B(Look.Border), ResizeDirection = GridResizeDirection.Rows, HorizontalAlignment = HorizontalAlignment.Stretch };
    logSplitter.DragCompleted += (s, e) => { if (!logMax && logRow.ActualHeight > 0) Prefs.Set("log_height", (int)logRow.ActualHeight); };
    ShowLogTab();
  }

  // The header follows the tab in view: its step, its progress and its Stop button.
  void ShowLogTab() {
    var t = logs?.Selected;
    if (t == null || stepLabel == null) return;
    stepLabel.Text = t.Step.Length > 0 ? t.Step : t.Running ? L.T("Em andamento...", "Running...") : L.T("Nada em andamento.", "Nothing running.");
    stepLabel.Foreground = Look.B(t.State == LogState.Failed ? Look.Danger : Look.Text2);
    progress.Maximum = Math.Max(1, t.Maximum);
    progress.Value = Math.Min(t.Value, progress.Maximum);
    progress.IsVisible = t != logs.General;
    cancelButton.IsEnabled = t.Running && t.Stop != null;
    cancelButton.Text = t.StopText ?? L.T("Parar", "Stop");
    UpdateNav();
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
    statusLeft = Words("", Look.UI(), 8.75, Look.Text3, new Thickness(0), false);
    statusLeft.VerticalAlignment = VerticalAlignment.Center;
    statusRight = Words("", Look.UI(), 8.75, Look.Text3, new Thickness(12, 0, 0, 0), false);
    statusRight.VerticalAlignment = VerticalAlignment.Center;
    var bar = new DockPanel { Margin = new Thickness(20, 0, 16, 0) };
    DockPanel.SetDock(statusRight, Dock.Right);
    bar.Children.Add(statusRight);
    bar.Children.Add(statusLeft);
    return new Border { Height = 28, Background = Look.B(Look.Bg), BorderBrush = Look.B(Look.Border), BorderThickness = new Thickness(0, 1, 0, 0), Child = bar };
  }

  public void SetLogVisible(bool on, bool save = true) {
    if (!on && logMax) SetLogMax(false);
    logPanel.IsVisible = on;
    logSplitter.IsVisible = on && !logMax;
    if (!logMax) logRow.Height = on ? new GridLength(Math.Max(160, Prefs.Int("log_height", 260))) : GridLength.Auto;
    if (save) Prefs.Set("show_log", on);
    if (navLog != null) { navLog.On = on; nav.InvalidateVisual(); }
    menus?.Sync();
  }

  // The log over the whole window (the library, its header and the game panel hidden), and back.
  public void SetLogMax(bool on) {
    if (on == logMax) return;
    logMax = on;
    libraryHost.IsVisible = !on && !PageOpen;
    pageHost.IsVisible = !on && PageOpen;
    libraryHeader.IsVisible = !on && !PageOpen;
    logSplitter.IsVisible = !on && logPanel.IsVisible;
    libRow.Height = on ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
    logRow.Height = on ? new GridLength(1, GridUnitType.Star) : logPanel.IsVisible ? new GridLength(Math.Max(160, Prefs.Int("log_height", 260))) : GridLength.Auto;
    if (on || PageOpen) { detail.IsVisible = detailRail.IsVisible = false; } else SetDetailVisible(Prefs.Bool("show_details", true));
    logMaxButton.InvalidateVisual();
  }

  // The game panel at the right, or a thin bar with an arrow that brings it back.
  public void SetDetailVisible(bool on) {
    Prefs.Set("show_details", on);
    if (logMax || PageOpen) return;
    detail.IsVisible = on;
    detailRail.IsVisible = !on;
    if (on) RenderDetail();
  }
  public bool DetailVisible => Prefs.Bool("show_details", true);
  public bool LogVisible => logPanel.IsVisible;

  void UpdateCounts() {
    if (!Lib) { statusRight.Text = ""; UpdateHeader(); return; }
    int folders = GameFolders.Load().Count;
    string text = L.T($"{found.Count} discos em {folders} pasta{(folders == 1 ? "" : "s")}", $"{found.Count} discs in {folders} folder{(folders == 1 ? "" : "s")}");
    if (scanning) text = L.T("Procurando jogos...  ·  ", "Scanning...  ·  ") + text;
    statusRight.Text = text;
    UpdateHeader();
  }

  // ------------------------------------------------------------------ the library

  void BuildEntries() {
    var old = library.Entries.ToDictionary(x => x.Key + "|" + x.Disc, x => x);
    var entries = new List<GameEntry>();
    if (!Lib) entries.Add(new GameEntry { Key = "kit", Name = cfg.Game, Serial = cfg.Disc, Dir = root, Installed = Installed, Platform = L.T("Port para PC", "PC port") });
    else entries = Entries.Library(registry, found, game, cfg);
    foreach (var e in entries)
      if (old.TryGetValue(e.Key + "|" + e.Disc, out var prev)) { e.Cover = prev.Cover; e.CoverDone = prev.CoverDone; }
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
        Dispatcher.UIThread.Post(() => {
          e.Cover = b; e.CoverDone = true;
          library.InvalidateVisual();
          if (e == Current) detailCover.InvalidateVisual();
        });
      }
      Dispatcher.UIThread.Post(() => { if (pass == coverPass) UpdateShortcutIcons(); });
    });
  }

  public void ReloadCovers() {
    foreach (var e in library.Entries) { e.CoverDone = false; e.Cover = null; }
    library.InvalidateVisual();
    LoadCovers();
  }

  public async void ChooseCover() {
    var e = Current;
    if (e == null) return;
    string file = await Pickers.File(this, L.T("Escolha a capa de ", "Choose the cover of ") + e.Name, L.T("Imagens", "Images"), "*.png", "*.jpg", "*.jpeg");
    if (file == null) return;
    try { Covers.SetCustom(e.Key, file); } catch (Exception ex) { await Dialog.Info(this, Title, ex.Message); return; }
    e.CoverDone = false; e.Cover = null;
    LoadCovers();
  }

  public void ClearCover() {
    var e = Current;
    if (e == null) return;
    Covers.ClearCustom(e.Key);
    ReloadCovers();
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
  public async void PrimaryAction() {
    var e = Current;
    if (e == null) return;
    if (IsBuilding(e)) { StopBuild(); return; }
    if (IsPlaying(e)) { CloseGame(); return; }
    if (e.NoRuntime) { await Dialog.Info(this, e.Name, Texts.NoRuntimeNote(e)); return; }
    if (e.NeedsRecomp) { if (e.Known != null) DownloadRecomp(e.Known); return; }
    if (e.Unsupported) { await Dialog.Info(this, e.Name, Texts.DetailNote(e, cfg)); return; }
    if (e.NoProfile) { AddGenericPort(e.Disc, null); return; }
    if (!IsCurrent(e)) return;
    if (Installed) { if (!Playing) Play(); return; }
    if (Building) { await TellBuilding(); return; }
    if (e.Disc != null || e.FilesReady || !Lib) { Install(e.Disc); return; }
    ChooseDisc(e);
  }

  public void PrimaryInstall() {
    var e = Current;
    if (e == null || Building || IsPlaying(e)) return;
    if (e.NeedsRecomp || e.Unsupported || e.NoRuntime) PrimaryAction();
    else if (e.NoProfile) AddGenericPort(e.Disc, null);
    else if (IsCurrent(e)) Install(e.Disc);
  }

  void ShowFolderHint() {
    if (!Lib || GameFolders.Load().Count > 0 || library.Entries.Count == 0) { folderBar.IsVisible = false; return; }
    folderBar.Show(Glyph.FolderAdd, Look.Accent,
        L.T("Adicione as pastas onde ficam as suas ISOs: o launcher procura nelas (e nas subpastas) e reconhece cada jogo pelo disco.",
            "Add the folders that hold your ISOs: the launcher searches them (and their subfolders) and recognises each game from its disc."),
        new KeyValuePair<string, Action>(L.T("Adicionar pastas...", "Add folders..."), AddFolders),
        new KeyValuePair<string, Action>(L.T("Agora não", "Not now"), () => folderBar.IsVisible = false));
  }

  public async void AddFolders() {
    if (!Lib) return;
    var picked = await Pickers.Folders(this, L.T("Escolha uma ou mais pastas com jogos (ISOs)", "Choose one or more folders with games (ISOs)"));
    if (picked.Count == 0) return;
    GameFolders.Add(picked);
    ShowFolderHint();
    Rescan();
  }

  public void ManageFolders() {
    if (!Lib || page?.Key == "folders") return;
    ShowPage(new AppPage {
      Key = "folders", Title = L.T("Pastas de jogos", "Game folders"), Sub = L.T("Onde o launcher procura os seus discos", "Where the launcher looks for your discs"),
      Content = new FoldersPage(this), Tool = navFolders, Left = Rescan,
    });
  }

  public async void Rescan() {
    if (!Lib) return;
    scanCancel?.Cancel();
    var cancel = scanCancel = new CancellationTokenSource();
    var folders = GameFolders.Load();
    if (folders.Count == 0) { found = new List<FoundDisc>(); BuildEntries(); RefreshStatus(); return; }
    scanning = true;
    headRefresh.IsEnabled = false;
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
      Dispatcher.UIThread.Post(() => { if (cancel == scanCancel && scanning) { found = now; BuildEntries(); UpdateCounts(); } });
    };
    try {
      result = await Task.Run(() => DiscScanner.Scan(r, folders, path => Dispatcher.UIThread.Post(() => { if (!Busy) statusLeft.Text = L.T("Lendo ", "Reading ") + path; }), cancel.Token, onFound));
    } catch (OperationCanceledException) { return; }
    catch (Exception ex) { result = found; AppendLog("scan: " + ex.Message); }
    if (cancel != scanCancel) return;
    scanning = false;
    headRefresh.IsEnabled = true;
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
    if (disc != null) Dispatcher.UIThread.Post(() => OpenDisc(disc));
  }

  void ReloadRecomp(string selectId) {
    if (recomp == null) { Rescan(); return; }
    recomp = registry.Reload(recomp);
    var g = recomp.Games.FirstOrDefault(x => x.Id == (selectId ?? game?.Id));
    if (g != null) { game = g; cfg = recomp.ConfigFor(g); root = g.Dir; startKey = registry.KnownFor(recomp)?.Id + "/" + g.Id; }
    BuildEntries();
    if (g != null) SelectGame(g.Id);
    Rescan();
  }

  // ------------------------------------------------------------------ discs

  public async void ChooseDisc(GameEntry forGame) {
    if (Building) { await TellBuilding(); return; }
    string file = await Pickers.File(this, forGame != null ? L.T("Disco de ", "Disc of ") + forGame.Name : L.T("Escolha a imagem do disco do jogo", "Choose the game's disc image"),
                                     L.T("Imagem de disco (*.iso)", "Disc image (*.iso)"), "*.iso");
    if (file != null) OpenDisc(file);
  }

  async void OpenDisc(string path) {
    if (Building) { await TellBuilding(); return; }
    if (!Lib) { Install(path); return; }
    string console = Consoles.Identify(path, out _);
    if (console == null) { await Dialog.Info(this, Title, L.T("Não reconheci este disco (PS2, Xbox, Xbox 360, PSP, dump de PS5 ou de Xbox One/Series). Imagens .iso precisam ter setores de 2048 bytes.", "This disc was not recognised (PS2, Xbox, Xbox 360, PSP or a PS5 dump). .iso images need 2048-byte sectors.")); return; }
    recomp = registry.RecompForConsole(console);
    if (recomp == null) {
      var k = registry.ForConsole(console);
      if (k != null && !k.Supported) { await Dialog.Info(this, Title, L.T($"Este é um disco de {Consoles.Name(console)}. O {k.Name} ainda não tem versão para {OS.Name}.", $"This is a {Consoles.Name(console)} disc. {k.Name} has no {OS.Name} version yet.")); return; }
      if (k != null && await Dialog.Ask(this, Title, L.T($"Este é um disco de {Consoles.Name(console)}. O recompilador dele ({k.Name}) ainda não está neste PC. Baixar agora?", $"This is a {Consoles.Name(console)} disc. Its recompiler ({k.Name}) is not on this PC yet. Download it now?"),
                                        L.T("Baixar", "Download"), L.T("Cancelar", "Cancel"))) DownloadRecomp(k);
      return;
    }
    if (!recomp.Supported) { await Dialog.Info(this, Title, L.T($"O {recomp.Name} ainda não tem versão para {OS.Name}.", $"{recomp.Name} has no {OS.Name} version yet.")); return; }
    var match = recomp.Detect(path, out string boot);
    if (match == null && boot != null && recomp.Generic != null) { AddGenericPort(path, boot); return; }
    if (match == null) {
      await Dialog.Info(this, Title, boot == null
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
    if (e != null && e.Disc == null) { e.Disc = path; library.InvalidateVisual(); }
    if (!match.Supported) { await Dialog.Info(this, match.Name, Texts.NoRuntimeNote(e)); return; }
    Install(path);
  }

  async void AddGenericPort(string path, string boot) {
    if (Current != null && Current.Recomp != null && Current.Disc == path) recomp = Current.Recomp;
    if (Building) { await TellBuilding(); return; }
    if (recomp == null || path == null || await WaitForRecomp(recomp)) return;
    if (boot == null) recomp.Detect(path, out boot);
    if (boot == null) { await Dialog.Info(this, Title, L.T("Não foi possível ler este disco.", "This disc could not be read.")); return; }
    // No question here: the button already says what it does, and the recompilation starts at once.
    string id = recomp.CreateGenericPort(path, boot);
    if (id == null) { await Dialog.Info(this, Title, L.T("Não foi possível ler este disco.", "This disc could not be read.")); return; }
    ReloadRecomp(id);
    if (game?.Id == id) Install(path, false);
  }

  // ------------------------------------------------------------------ status

  void RefreshStatus() {
    bool busy = Busy;
    var e = Current;
    bool current = IsCurrent(e);
    if (current && !e.NoRuntime && e.Installed != Installed) { e.Installed = Installed; library.InvalidateVisual(); }
    library.Locked = false;
    headOpen.IsEnabled = !Building;
    UpdateNav();
    if (IsBuilding(e)) statusLeft.Text = L.T("Instalando ", "Setting up ") + BuildName + L.T("... acompanhe no log. Enquanto isso dá para jogar outro jogo.", "... follow it in the log. You can play another game meanwhile.");
    else if (IsPlaying(e)) statusLeft.Text = L.T("Em jogo: ", "Playing: ") + e.Name + L.T(". O launcher volta quando o jogo fechar.", ". The launcher comes back when the game closes.");
    else if (Building && e != null && !(current && Installed)) statusLeft.Text = L.T("Montando ", "Building ") + BuildName + L.T(": uma montagem por vez. Os jogos prontos podem ser jogados.", ": one build at a time. Games that are ready can be played.");
    else if (e == null) statusLeft.Text = "";
    else if (e.NoRuntime) statusLeft.Text = L.T("Sem versão para ", "No version for ") + OS.Name + ": " + (e.Disc != null ? FileOf(e.Disc) : e.Name);
    else if (e.NeedsRecomp || e.Unsupported) statusLeft.Text = FileOf(e.Disc);
    else if (e.NoProfile) statusLeft.Text = L.T("Disco sem perfil: ", "Disc without a profile: ") + FileOf(e.Disc);
    else if (current && Installed) statusLeft.Text = L.T("Pronto para jogar", "Ready to play");
    else if (root == null) statusLeft.Text = L.T($"Não instalado. Precisa de cerca de {cfg.DiskGb} GB livres e {cfg.Minutes} minutos.", $"Not installed. About {cfg.DiskGb} GB free and {cfg.Minutes} minutes are needed.");
    else if (e.Disc != null) statusLeft.Text = L.T("Disco encontrado: ", "Disc found: ") + FileOf(e.Disc);
    else statusLeft.Text = L.T("Sem disco. Escolha a ISO ou adicione a pasta dela.", "No disc. Choose the ISO or add its folder.");
    Title = TitleText() + (e != null ? "  ·  " + e.Name : "");
    RenderDetail();
    UpdateCounts();
    DepsChanged?.Invoke();
  }

  public event Action DepsChanged;

  // ------------------------------------------------------------------ updates

  public async void CheckUpdates(bool manual) {
    if (!manual && !Prefs.Bool("update_check", true)) return;
    var channel = Updater.Channel;
    LauncherRelease rel = null;
    string error = null;
    await Task.Run(() => { try { rel = Updater.Latest(channel); } catch (Exception ex) { error = ex.Message; } });
    string newsError = await CheckRecompNews();
    error = error ?? newsError;
    // The first recompiler with news (the bar names one; the Recompilers page shows each).
    string id = recompNews.Keys.FirstOrDefault(k => registry.Installed.ContainsKey(k) && !recompJobs.ContainsKey(k));
    var r = id != null ? registry.Installed[id] : null;
    var news = id != null ? recompNews[id] : null;
    int more = recompNews.Count - (id != null ? 1 : 0);
    bool newer = Updater.IsNewer(rel, channel);
    bool launcherNewer = Updater.CanReplaceSelf && newer;
    bool launcherDownload = !Updater.CanReplaceSelf && newer && rel?.Page != null && !Updater.IsLocalBuild;
    bool recompNewer = r != null;
    if (launcherNewer && !manual && Prefs.Bool("update_auto", true) && !Updater.IsLocalBuild && !AnyJob) { UpdateLauncher(rel); return; }
    if (recompNewer && !manual && Prefs.Bool("update_recomp_auto", false)) {
      foreach (var k in recompNews.Keys.ToList()) if (registry.Installed.TryGetValue(k, out var x)) UpdateRecomp(x, recompNews[k]);
    } else if (launcherNewer || launcherDownload || recompNewer) {
      var actions = new List<KeyValuePair<string, Action>>();
      string msg;
      if (launcherNewer || launcherDownload) {
        msg = L.T($"Nova versão do launcher: {rel.Display} (você tem {Updater.Describe()}).", $"New launcher version: {rel.Display} (you have {Updater.Describe()}).");
        if (launcherNewer) actions.Add(new KeyValuePair<string, Action>(L.T("Atualizar launcher", "Update launcher"), () => UpdateLauncher(rel)));
        else actions.Add(new KeyValuePair<string, Action>(L.T("Baixar", "Download"), () => OS.OpenUrl(rel.Page)));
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
      actions.Add(new KeyValuePair<string, Action>(L.T("Depois", "Later"), () => updateBar.IsVisible = false));
      updateBar.Show(Glyph.Update, Look.Blue, msg, actions.ToArray());
    } else if (manual) {
      var first = registry?.Installed.Values.FirstOrDefault(x => x.Repo != null);
      string local = first != null ? Updater.LocalHead(first) : null;
      await Dialog.Info(this, L.T("Atualizações", "Updates"), error != null
          ? L.T("Não foi possível procurar atualizações: ", "Could not check for updates: ") + error
          : L.T("Tudo atualizado.", "Everything is up to date.") + "\n\nLauncher: " + Updater.Describe() +
            (rel == null && channel == UpdateChannel.Nightly ? L.T(" (o canal nightly ainda não tem compilação)", " (the nightly channel has no build yet)") : "") +
            (first != null && local != null ? "\n" + first.Name + ": " + local.Substring(0, Math.Min(7, local.Length)) : ""));
    }
  }

  async void UpdateLauncher(LauncherRelease rel) {
    if (AnyJob) return;
    updateBar.IsVisible = false;
    SetLogVisible(true);
    var tab = logs.Open("launcher", L.T("Atualizar o launcher", "Update the launcher"));
    tab.Begin(L.T("Atualizando o launcher para ", "Updating the launcher to ") + rel.Display + "...");
    try { await Task.Run(() => Updater.ReplaceSelf(rel, tab.Append)); }
    catch (Exception ex) {
      tab.Append(ex.Message);
      tab.End(false, L.T("A atualização do launcher falhou.", "The launcher update failed."));
      return;
    }
    LeavePage();
    Updater.Relaunch();
    Restart = false;
    Close();
  }

  // ------------------------------------------------------------------ install

  // A line of the job in progress (any thread); without one, the General tab.
  public void AppendLog(string line) {
    if (line == null) return;
    (job ?? logs.General).Append(line);
  }

  string DefaultInstallFolder() => Path.Combine(Texts.DefaultGamesFolder(), RepoName);

  // confirm: false starts without the question about what the setup is going to do (the Recompile button).
  public async void Install(string source = null, bool confirm = true) {
    if (Building) { await TellBuilding(); return; }
    if (IsPlaying(Current)) return;
    if (Current != null && !IsCurrent(Current)) return;
    if (Current != null && Current.NoRuntime) { await Dialog.Info(this, Current.Name, Texts.NoRuntimeNote(Current)); return; }
    if (Lib && await WaitForRecomp(recomp)) return;
    string target = root;
    if (target == null) {
      target = DefaultInstallFolder();
      string parent = await Pickers.Folder(this, L.T("Onde instalar o jogo (uma pasta " + RepoName + " é criada dentro)", "Where to install the game (a " + RepoName + " folder is created inside)"), Path.GetDirectoryName(target));
      if (parent == null) return;
      target = Path.Combine(parent, RepoName);
    }
    if (confirm && !await Dialog.Ask(this, cfg.Game, Texts.InstallPlan(cfg, root == null, source, target), L.T("Instalar", "Install"), L.T("Cancelar", "Cancel"))) return;
    // The build keeps its game: the selection may move on while it runs.
    var b = build = NewBuild(source);
    pendingSource = null;
    var entry = Current;
    StartJob("game:" + b.Key, b.Cfg.Game, L.T("Preparando...", "Starting..."));
    RefreshStatus();
    try {
      if (b.Root == null) {
        Step(L.T("Baixando o kit do port...", "Downloading the port kit..."));
        string t = target;
        b.Root = await Task.Run(() => KitDownload.Fetch(b.Cfg, t, AppendLog));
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
    if (!await CopyGameFiles(b)) { build = null; RefreshStatus(); if (autoLog != null) FinishAuto(1); return; }
    RunSetup();
  }

  // The game files, copied and checked from the disc by the launcher itself before the setup runs (the setup then
  // finds them in place). Without a disc chosen yet, the launcher asks for it here.
  async Task<bool> CopyGameFiles(BuildJob b) {
    if (!Runner.NeedsGameFiles(b.Root)) return true;
    string source = b.Source;
    if (source == null) {
      source = await Pickers.File(this, L.T("Escolha o disco do jogo: ", "Choose the game's disc: ") + b.Cfg.Disc, L.T("Imagem de disco (*.iso)", "Disc image (*.iso)"), "*.iso");
      if (source == null) { EndJob(false, L.T("Nenhum disco escolhido.", "No disc chosen.")); return false; }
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
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref shown) < 200 && done < total) return;
        Interlocked.Exchange(ref shown, now);
        copyTab?.SetStep(L.T("Copiando e conferindo os arquivos do jogo: ", "Copying and checking the game files: ") + (100 * done / Math.Max(1, total)) + "%");
      }, token));
      AppendLog(L.T("Arquivos do jogo copiados e conferidos.", "Game files copied and checked."));
      if (result.CanDeleteSource && autoLog == null && await Dialog.Ask(this, b.Cfg.Game,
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

  public void RunSetup(string only = null) {
    ProcessStartInfo psi;
    var b = build ?? (build = NewBuild());
    try { psi = Runner.Setup(Lib ? b.Recomp : null, b.Cfg, b.Root, only, b.Source, AppendLog); }
    catch (Exception ex) { build = null; AppendLog(ex.Message); EndJob(false, ex.Message); RefreshStatus(); return; }
    b.Source = null;
    var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
    p.OutputDataReceived += (s, e) => AppendLog(e.Data);
    p.ErrorDataReceived += (s, e) => AppendLog(e.Data);
    p.Exited += (s, e) => Dispatcher.UIThread.Post(() => SetupFinished(p.ExitCode, only));
    buildProc = p;
    Step(L.T("Preparando...", "Starting..."));
    AppendLog("$ " + psi.FileName + " " + psi.Arguments);
    try {
      p.Start();
      p.StandardInput.Close();
      p.BeginOutputReadLine();
      p.BeginErrorReadLine();
    } catch (Exception ex) {
      build = null;
      buildProc = null;
      AppendLog(ex.Message);
      EndJob(false, L.T("Não foi possível iniciar o setup.", "Could not start the setup."));
    }
    RefreshStatus();
  }

  void SetupFinished(int code, string only) {
    var b = build;
    build = null;
    buildProc = null;
    if (autoLog != null) Dispatcher.UIThread.Post(() => FinishAuto(code));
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

  public async void StopBuild() {
    if (!Building) return;
    if (!await Dialog.Ask(this, BuildName, L.T("Parar agora? Dá para continuar depois: as etapas prontas são puladas.", "Stop now? You can continue later: finished steps are skipped."),
                          L.T("Parar", "Stop"), L.T("Continuar", "Keep going"), true)) return;
    if (copying != null) { copying.Cancel(); return; }
    if (buildProc != null) OS.KillTree(buildProc.Id);
  }

  public async void CloseGame() {
    if (!Playing) return;
    if (!await Dialog.Ask(this, Title, L.T("Fechar o jogo agora? O que não foi salvo no jogo se perde.", "Close the game now? Anything not saved in the game is lost."),
                          L.T("Fechar o jogo", "Close the game"), L.T("Continuar", "Keep going"), true)) return;
    if (gameProc != null) OS.KillTree(gameProc.Id);
  }

  bool closingConfirmed;
  async void OnClosing(object sender, WindowClosingEventArgs e) {
    scanCancel?.Cancel();
    ++coverPass;
    if (closingConfirmed) return;
    if (!Busy && recompJobs.Count > 0) {
      e.Cancel = true;
      if (!await Dialog.Ask(this, Title, L.T("Um recompilador ainda está sendo baixado ou atualizado. Parar e fechar?", "A recompiler is still downloading or updating. Stop it and close?"),
                            L.T("Parar e fechar", "Stop and close"), L.T("Voltar", "Back"), true)) { Restart = false; return; }
      foreach (var c in recompJobs.Values.ToList()) c.Cancel();
      closingConfirmed = true;
      Close();
      return;
    }
    if (!Busy) { LeavePage(); return; }
    e.Cancel = true;
    bool stop = await Dialog.Ask(this, Title, Building ? L.T("A instalação ainda está rodando. Parar e fechar?", "Setup is still running. Stop it and close?")
                                                          : L.T("O jogo ainda está aberto. Fechar o jogo e o launcher?", "The game is still open. Close the game and the launcher?"),
                                 L.T("Parar e fechar", "Stop and close"), L.T("Voltar", "Back"), true);
    if (!stop) { Restart = false; return; }
    copying?.Cancel();
    if (buildProc != null) OS.KillTree(buildProc.Id);
    if (Playing) OS.KillTree(gameProc.Id);
    foreach (var c in recompJobs.Values.ToList()) c.Cancel();
    closingConfirmed = true;
    Close();
  }

  // ------------------------------------------------------------------ play

  public void Play() {
    if (!Installed || Playing || IsBuilding(Current) || !IsCurrent(Current) || Current.NoRuntime) return;
    var output = new StringBuilder();
    ProcessStartInfo psi = Runner.Play(cfg, root);
    var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
    p.Exited += (s, e) => Dispatcher.UIThread.Post(async () => {
      gameProc = null;
      playingKey = null;
      playingRecomp = null;
      WindowState = WindowState.Normal;
      Activate();
      if (p.ExitCode != 0) {
        string text;
        lock (output) text = output.ToString().Trim();
        if (text.Length > 2000) text = "..." + text.Substring(text.Length - 2000);
        await Dialog.Info(this, Title, L.T("O jogo fechou com erro (código ", "The game closed with an error (code ") + p.ExitCode + ").\n\n" + text);
      }
      RefreshStatus();
    });
    gameProc = p;
    playingKey = Current.Key;
    playingRecomp = recomp;
    try {
      p.Start();
      p.StandardInput.Close();
      p.BeginOutputReadLine();
      p.BeginErrorReadLine();
    } catch (Exception ex) { gameProc = null; playingKey = null; AppendLog(ex.Message); RefreshStatus(); return; }
    WindowState = WindowState.Minimized;
    RefreshStatus();
  }

  // ------------------------------------------------------------------ menus

  public void SetGrid(bool grid) {
    library.Grid = grid;
    viewSwitch.Set(grid);
    Prefs.Set("grid", grid);
    menus.Sync();
  }

  public int TileSize { get => library.TileSize; set { library.TileSize = value; Prefs.Set("tile_size", value); } }

  public async void SetLanguage(string mode) {
    if (mode == L.Mode) return;
    if (AnyJob) { await Dialog.Info(this, Title, L.T("Espere terminar para trocar o idioma.", "Wait for it to finish before changing the language.")); return; }
    LeavePage();
    L.Set(mode);
    NextGame = Current?.Key ?? game?.Id;
    Restart = true;
    Close();
  }

  // The new colours at once, with everything open (no restart).
  public void SetTheme(string mode) {
    var roots = new List<Control> { this };
    roots.AddRange(OwnedWindows);
    Look.Switch(mode, roots);
    Look.Save();
    (Application.Current as App)?.ApplyThemeVariant();
  }

  public async void About() {
    await Dialog.Info(this, L.T("Sobre", "About"),
        "Port launcher  " + Updater.Describe() + "  (" + OS.Name + ")\n\n" +
        L.T("Instala, monta e abre jogos recompilados para PC a partir do seu próprio disco. Nada de nenhum jogo é baixado ou enviado: só o código-fonte dos recompiladores.\n\n",
            "Installs, builds and starts games recompiled for PC from your own disc. Nothing from any game is downloaded or uploaded: only the recompilers' source code.\n\n") +
        "github.com/" + Updater.LauncherRepo + "\n" +
        L.T("Canal: ", "Channel: ") + (Updater.Channel == UpdateChannel.Nightly ? "nightly" : L.T("estável", "stable")));
  }

  public void OpenRecompFolder() => OS.OpenFolder(recomp?.Root ?? root);

  // The actions on the selected game: the Game menu, the right-click menu and the panel's "More..." button.
  public List<MenuSpec> GameMenuItems() {
    var e = Current;
    bool building = Building, selected = e != null, current = selected && IsCurrent(e), runnable = selected && !e.NoRuntime, mine = IsBuilding(e) || IsPlaying(e);
    var list = new List<MenuSpec>();
    list.Add(new MenuSpec(L.T("Jogar", "Play"), Play) { Enabled = current && runnable && Installed && !Playing && !IsBuilding(e), Bold = true, GestureText = "Enter" });
    if (selected && e.NoProfile)
      list.Add(new MenuSpec(L.T("Recompilar", "Recompile"), () => AddGenericPort(e.Disc, e.Serial == null ? null : e.Game?.Id)) { Enabled = !building && runnable });
    else
      list.Add(new MenuSpec(Installed && current ? L.T("Reparar / atualizar", "Repair / update") : L.T("Instalar e montar", "Install and build"), () => Install(e?.Disc)) { Enabled = selected && runnable && !building && !IsPlaying(e) });
    list.Add(new MenuSpec(L.T("Parar a instalação", "Stop the setup") + (building && !IsBuilding(e) ? "  (" + BuildName + ")" : ""), StopBuild) { Enabled = building });
    list.Add(new MenuSpec(L.T("Fechar o jogo", "Close the game"), CloseGame) { Enabled = Playing });
    list.Add(MenuSpec.Separator);
    list.Add(new MenuSpec(L.T("Escolher o disco deste jogo...", "Choose this game's disc..."), () => ChooseDisc(e)) { Enabled = selected && !building && Lib && e.Game != null });
    list.Add(new MenuSpec(L.T("Patches...", "Patches..."), () => ShowPatches(PatchKind.Patch)) { Enabled = selected && !building && !IsPlaying(e) && Lib && e.Game != null });
    list.Add(new MenuSpec(L.T("Cheats...", "Cheats..."), () => ShowPatches(PatchKind.Cheat)) { Enabled = selected && !building && !IsPlaying(e) && Lib && e.Game != null });
    list.Add(MenuSpec.Separator);
    list.Add(new MenuSpec(L.T("Escolher capa...", "Choose cover..."), ChooseCover) { Enabled = selected });
    list.Add(new MenuSpec(L.T("Remover capa escolhida", "Remove chosen cover"), ClearCover) { Enabled = selected && Covers.CustomFile(e.Key) != null });
    list.Add(MenuSpec.Separator);
    list.Add(new MenuSpec(L.T("Abrir a pasta do jogo", "Open the game folder"), () => OS.OpenFolder(e?.Dir)) { Enabled = selected && e.Dir != null && Directory.Exists(e.Dir) });
    list.Add(new MenuSpec(L.T("Mostrar o disco no ", "Show the disc in the ") + OS.FileManager(L.Pt), () => OS.Reveal(e.Disc)) { Enabled = selected && e.Disc != null });
    list.Add(new MenuSpec(L.T("Criar atalho na área de trabalho", "Create a desktop shortcut"), CreateShortcut) { Enabled = current && runnable && Installed });
    list.Add(new MenuSpec(L.T("Criar atalho ao terminar a instalação", "Create a shortcut when setup finishes"), null) { Check = Prefs.Bool("shortcut", true), Toggled = on => Prefs.Set("shortcut", on) });
    list.Add(MenuSpec.Separator);
    if (Lib) {
      list.Add(new MenuSpec(L.T("Remover da biblioteca", "Remove from the library"), () => RemoveFromLibrary(e)) { Enabled = selected && !mine });
      list.Add(new MenuSpec(L.T("Apagar o jogo do PC...", "Delete the game from the PC..."), () => DeleteGame(e)) { Enabled = selected && !mine && (e.Disc != null || GameRemoval.InstalledParts(e).Count > 0) });
      int hidden = HiddenGames.Load().Count;
      if (hidden > 0) list.Add(new MenuSpec(L.T($"Mostrar jogos removidos ({hidden})", $"Show removed games ({hidden})"), ShowRemovedGames));
      list.Add(MenuSpec.Separator);
    }
    list.Add(new MenuSpec(L.T("Configurações do PC...", "PC settings..."), ShowSettings) { Enabled = current && runnable });
    return list;
  }

  void ShowGameMenu(Control at, Point where) {
    var menu = Menus.Context(GameMenuItems());
    menu.PlacementTarget = at;
    menu.Placement = PlacementMode.AnchorAndGravity;
    menu.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
    menu.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight;
    menu.HorizontalOffset = where.X;
    menu.VerticalOffset = where.Y;
    menu.Open(at);
  }

  // ------------------------------------------------------------------ test aid (--install)

  string autoLog;

  // Selects the game (its library key, e.g. ps2recomp/some-game) once the scan finds it, installs it with every
  // question answered yes, writes the log to logFile and closes when the setup ends (exit code in the log's last line).
  public void AutoInstall(string key, string logFile, string only) {
    autoLog = logFile;
    Dialog.Auto = line => AppendLog(line);
    Opened += async (o, e) => {
      for (int i = 0; i < 600 && (scanning || !library.Entries.Any(x => x.Key == key)); ++i) await Task.Delay(1000);
      library.SelectKey(key);
      OnSelected();
      AppendLog("auto-install: " + key + " selected=" + (Current?.Key ?? "-") + " state=" + Current?.State + " disc=" + Current?.Disc);
      if (Current?.Key != key) { FinishAuto(2); return; }
      if (only != null) { StartJob("dep:" + only, cfg.Game, L.T("Preparando...", "Starting...")); RunSetup(only); }
      else Install(Current.Disc);
      if (!Busy) FinishAuto(3);
    };
  }

  void FinishAuto(int code) {
    if (autoLog == null) return;
    AppendLog("auto-install: exit " + code + " installed=" + Installed);
    try { File.WriteAllText(autoLog, logs.General.AllText + (job != null ? job.AllText : "")); } catch (Exception) { }
    autoLog = null;
    Close();
  }

  // ------------------------------------------------------------------ test aid (--shot)

  public string ShotFile;

  // 0 library, 1 dependencies, 2 log, 3 PC settings, 4 list view, 5 recompilers, 6 patches, 7 cheats, 8 controllers,
  // 9 game folders (the pages open inside the window, as in the Windows launcher).
  public void ShotOnLoad(string file, int tab, int seconds) {
    ShotFile = file;
    Opened += async (o, e) => {
      Window target = this;
      // The library first (the game asked for with --game is selected when the scan finds it).
      for (int i = 0; i < 120 && (scanning || startKey != null); ++i) await Task.Delay(500);
      if (tab == 2) {
        SetLogVisible(true);
        var t = logs.Open("example", L.T("Atualizar PS2Recomp", "Update PS2Recomp"));
        t.Begin(L.T("Baixando...", "Downloading..."), () => { }, L.T("Parar", "Stop"));
        t.Append("git fetch --tags origin");
        StartJob("example2", cfg.Game ?? "Game", "");
        AppendLog("== 2/5 " + L.T("Exemplo de etapa", "Example step"));
      }
      if (tab == 4) SetGrid(false);
      if (tab == 6 || tab == 7) {
        await Task.Delay(6000);
        if (Current?.Game == null) { Close(); return; }
        var pd = new PatchesWindow(tab == 6 ? PatchKind.Patch : PatchKind.Cheat, PatchChoices.GameOf(Current), Current.Game.Dir, Current.Recomp.Name);
        pd.Show(this);
        target = pd;
      }
      if (tab == 5) ShowRecomps();
      if (tab == 8) { SetLogVisible(false, false); ShowControllers(); }
      if (tab == 9) ManageFolders();
      if (tab == 1) ShowDeps();
      if (tab == 3) ShowSettings();
      await Task.Delay(seconds * 1000);
      App.Snapshot(target, file);
      if (target != this) target.Close();
      Close();
    };
  }

}

}
