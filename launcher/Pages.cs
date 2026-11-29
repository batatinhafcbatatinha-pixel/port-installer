// The tools open inside the main window, as pages over the library (the way Steam and Playnite show their settings),
// not as windows of their own: Recompilers, Game folders, Controllers, a game's PC settings and dependencies.
// A page has a title, a back arrow (and Esc) to the library, and what to do when it is left (save, stop a capture).
using System;
using System.Drawing;
using System.Windows.Forms;

namespace PortLauncher {

sealed class AppPage {
  public string Key, Title, Sub;
  public Control Content;
  public SideNav.Tool Tool;   // the sidebar row lit while the page shows
  public Action Leaving;      // before it goes (save what changed)
  public Action Left;         // after it went (forget its controls, rescan...)
}

sealed partial class MainForm {
  Panel pageHost, pageBody;
  Label pageTitle, pageSub;
  AppPage page;
  Control libraryHeader;

  bool PageOpen => page != null;

  void BuildPageHost() {
    pageHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Visible = false };
    var head = new TableLayoutPanel { Dock = DockStyle.Top, Height = 76, ColumnCount = 2, BackColor = Theme.Bg, Padding = new Padding(16, 16, 20, 8) };
    head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    var back = new FlatButton("", ButtonKind.Ghost, 38, 38) { Icon = () => Glyph.ChevronLeft, Margin = new Padding(0, 0, 8, 0), Anchor = AnchorStyles.Left };
    back.Click += (s, e) => LeavePage();
    new ToolTip().SetToolTip(back, L.T("Voltar à biblioteca (Esc)", "Back to the library (Esc)"));
    var titles = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Bg, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
    pageTitle = new Label { Font = Theme.Semi(17f), ForeColor = Theme.Text, AutoSize = true, Margin = Padding.Empty };
    pageSub = new Label { Font = Theme.UI(9f), ForeColor = Theme.Text3, AutoSize = true, Margin = new Padding(2, 0, 0, 0) };
    titles.Controls.Add(pageTitle);
    titles.Controls.Add(pageSub);
    head.Controls.Add(back, 0, 0);
    head.Controls.Add(titles, 1, 0);
    pageBody = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
    pageHost.Controls.Add(pageBody);
    pageHost.Controls.Add(head);
  }

  // Shows a page in place of the library (the page shown before is left first).
  void ShowPage(AppPage p) {
    if (logMax) SetLogMax(false);
    LeavePage();
    page = p;
    pageTitle.Text = p.Title;
    pageSub.Text = p.Sub ?? "";
    pageSub.Visible = !string.IsNullOrEmpty(p.Sub);
    p.Content.Dock = DockStyle.Fill;
    SuspendLayout();
    pageBody.Controls.Add(p.Content);
    library.Visible = libraryHeader.Visible = detail.Visible = detailRail.Visible = folderBar.Visible = false;
    pageHost.Visible = true;
    pageHost.BringToFront();
    ResumeLayout();
    foreach (var t in nav.Tools) t.On = t == p.Tool || t == navLog && logPanel.Visible;
    nav.PageOpen = true;
    nav.Invalidate();
    p.Content.Focus();
  }

  // Back to the library.
  void LeavePage() {
    var p = page;
    if (p == null) return;
    try { p.Leaving?.Invoke(); } catch (Exception ex) { AppendLog(ex.Message); }
    page = null;
    SuspendLayout();
    pageBody.Controls.Remove(p.Content);
    pageHost.Visible = false;
    library.Visible = libraryHeader.Visible = true;
    SetDetailVisible(Prefs.Bool("show_details", true));
    ResumeLayout();
    p.Content.Dispose();
    foreach (var t in nav.Tools) t.On = t == navLog && logPanel.Visible;
    nav.PageOpen = false;
    nav.Invalidate();
    p.Left?.Invoke();
    ShowFolderHint();
    RefreshStatus();
  }
}

}
