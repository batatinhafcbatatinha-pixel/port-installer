// The tools open inside the main window, as pages over the library (as launcher/Pages.cs; the way Steam and Playnite
// show their settings), not as windows of their own: Recompilers, Game folders, Controllers, a game's PC settings and
// dependencies. A page has a title, a back arrow (and Esc) to the library, and what to do when it is left (save, stop a
// capture).
using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace PortLauncher {

sealed class AppPage {
  public string Key, Title, Sub;
  public Control Content;
  public SideNav.Tool Tool;   // the sidebar row lit while the page shows
  public Action Leaving;      // before it goes (save what changed)
  public Action Left;         // after it went (forget its controls, rescan...)
}

sealed partial class MainWindow {
  DockPanel pageHost;
  Panel pageBody;
  TextBlock pageTitle, pageSub;
  AppPage page;

  bool PageOpen => page != null;

  void BuildPageHost() {
    var back = new FlatButton("", ButtonKind.Ghost, 38, 38) { Icon = () => Glyph.ChevronLeft, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    back.Click += (s, e) => LeavePage();
    ToolTip.SetTip(back, L.T("Voltar à biblioteca (Esc)", "Back to the library (Esc)"));
    pageTitle = Words("", Look.Semi, 17, Look.Text, new Thickness(0), false);
    pageSub = Words("", Look.UI(), 9, Look.Text3, new Thickness(2, 0, 0, 0), false);
    var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
    titles.Children.Add(pageTitle);
    titles.Children.Add(pageSub);
    var head = new DockPanel { Height = 76 };
    var headInner = new DockPanel { Margin = new Thickness(16, 16, 20, 8) };
    DockPanel.SetDock(back, Dock.Left);
    headInner.Children.Add(back);
    headInner.Children.Add(titles);
    head.Children.Add(headInner);
    pageBody = new Panel { Background = Look.B(Look.Bg) };
    pageHost = new DockPanel { Background = Look.B(Look.Bg), IsVisible = false };
    DockPanel.SetDock(head, Dock.Top);
    pageHost.Children.Add(head);
    pageHost.Children.Add(pageBody);
  }

  // Shows a page in place of the library (the page shown before is left first).
  void ShowPage(AppPage p) {
    if (logMax) SetLogMax(false);
    LeavePage();
    page = p;
    pageTitle.Text = p.Title;
    pageSub.Text = p.Sub ?? "";
    pageSub.IsVisible = !string.IsNullOrEmpty(p.Sub);
    pageBody.Children.Add(p.Content);
    libraryHost.IsVisible = libraryHeader.IsVisible = detail.IsVisible = detailRail.IsVisible = folderBar.IsVisible = false;
    pageHost.IsVisible = true;
    foreach (var t in nav.Tools) t.On = t == p.Tool || t == navLog && logPanel.IsVisible;
    nav.PageOpen = true;
    nav.InvalidateVisual();
    p.Content.Focus();
  }

  // Back to the library.
  void LeavePage() {
    var p = page;
    if (p == null) return;
    try { p.Leaving?.Invoke(); } catch (Exception ex) { AppendLog(ex.Message); }
    page = null;
    pageBody.Children.Remove(p.Content);
    pageHost.IsVisible = false;
    libraryHost.IsVisible = libraryHeader.IsVisible = !logMax;
    SetDetailVisible(Prefs.Bool("show_details", true));
    foreach (var t in nav.Tools) t.On = t == navLog && logPanel.IsVisible;
    nav.PageOpen = false;
    nav.InvalidateVisual();
    p.Left?.Invoke();
    ShowFolderHint();
    RefreshStatus();
  }

  public void ToggleLogMax() { SetLogVisible(true); SetLogMax(!logMax); }

  // The page's frame: the margins every page has, with what it holds.
  static Control PageFrame(Control content) => new Border { Padding = new Thickness(28, 4, 28, 18), Child = content };
}

// File > Game folders: the folders searched for discs, like an emulator's game directories list.
sealed class FoldersPage : Border {
  readonly StackPanel list = new StackPanel();
  readonly MainWindow owner;
  string selected;

  public FoldersPage(MainWindow owner) {
    this.owner = owner;
    Padding = new Thickness(28, 4, 28, 18);
    var head = StyledWindow.Words(L.T("O launcher procura discos (.iso e pastas de disco extraído) nestas pastas e nas subpastas delas, e reconhece cada jogo pelo próprio disco.",
                                      "The launcher looks for discs (.iso and extracted disc folders) in these folders and their subfolders, and recognises each game from the disc itself."),
                                  Look.UI(), 10, Look.Text2, new Thickness(0, 0, 0, 14));
    var card = new Card { Padding = new Thickness(6), Child = StyledWindow.Scroller(list) };
    var remove = new FlatButton(L.T("Remover", "Remove"), ButtonKind.Secondary, 120, 38);
    remove.Click += (s, e) => {
      if (selected == null) return;
      GameFolders.Save(GameFolders.Load().Where(f => f != selected));
      selected = null;
      Fill();
    };
    var add = new FlatButton(L.T("Adicionar pastas...", "Add folders..."), ButtonKind.Blue, 170, 38) { Margin = new Thickness(0, 0, 10, 0) };
    add.Click += async (s, e) => { GameFolders.Add(await Pickers.Folders(owner, L.T("Escolha uma ou mais pastas com jogos", "Choose one or more folders with games"))); Fill(); };
    var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
    bar.Children.Add(add); bar.Children.Add(remove);
    var dock = new DockPanel();
    DockPanel.SetDock(head, Dock.Top); DockPanel.SetDock(bar, Dock.Bottom);
    dock.Children.Add(head); dock.Children.Add(bar); dock.Children.Add(card);
    Child = dock;
    Fill();
  }

  void Fill() {
    list.Children.Clear();
    foreach (string f in GameFolders.Load()) {
      string path = f;
      bool exists = Directory.Exists(path);
      var row = new Border { Height = 40, CornerRadius = new CornerRadius(6), Background = Look.B(path == selected ? Look.Selection : Look.Surface), Cursor = new Cursor(StandardCursorType.Hand) };
      var line = new DockPanel();
      var icon = new GlyphView(Glyph.Folder, exists ? Look.Accent : Look.Danger) { Width = 18, Height = 18, Margin = new Thickness(12, 0, 12, 0) };
      DockPanel.SetDock(icon, Dock.Left);
      line.Children.Add(icon);
      var text = StyledWindow.Words(path + (exists ? "" : L.T("   (não encontrada)", "   (not found)")), Look.UI(), 10, Look.Text, new Thickness(0), false);
      text.VerticalAlignment = VerticalAlignment.Center;
      line.Children.Add(text);
      row.Child = line;
      row.PointerPressed += (s, e) => { selected = path; Fill(); };
      list.Children.Add(row);
    }
  }
}

}
