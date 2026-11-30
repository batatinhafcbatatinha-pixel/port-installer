// The Controllers page: every controller connected, each drawn live as its model (PadView), in player order; the one
// clicked is shown large with its mapping (a click on a part of the drawing maps it) and, for a wheel, that wheel's
// own settings. Then the dead zones and sensitivities of the sticks, the mouse and vibration, for every game or for
// the selected one. It writes input.ini, which port_input (the input layer every recompiler's runtime shares) reads
// when the game starts.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PortLauncher {

// A connected controller on the page: a small live drawing, its player number and name; lit when it is the one set up.
sealed class PlayerCard : Panel {
  public bool Selected;
  public readonly PadView View;
  public readonly Label Player, Name2;
  public PlayerCard(Controller c, PadState state, int player) {
    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    Size = new Size(206, 176);
    Margin = new Padding(0, 0, 12, 12);
    Padding = new Padding(10, 8, 10, 8);
    BackColor = Theme.Surface2;
    Cursor = Cursors.Hand;
    View = new PadView { Pad = c, State = state, Mini = true, BackColor = Theme.Surface2, Bounds = new Rectangle(10, 8, 186, 112), Cursor = Cursors.Hand };
    Player = new Label { Text = L.T("JOGADOR ", "PLAYER ") + player + "  ·  " + Pads.StyleName(c.Style).ToUpperInvariant(), Font = Theme.Semi(7.75f),
                         ForeColor = Theme.Accent, AutoSize = false, AutoEllipsis = true, Bounds = new Rectangle(12, 124, 182, 18), BackColor = Theme.Surface2 };
    Name2 = new Label { Text = c.Name, Font = Theme.UI(9f), ForeColor = Theme.Text2, AutoSize = false, AutoEllipsis = true,
                        Bounds = new Rectangle(12, 144, 182, 20), BackColor = Theme.Surface2 };
    Controls.Add(View); Controls.Add(Player); Controls.Add(Name2);
    foreach (Control x in Controls) { x.Click += (s, e) => OnClick(e); }
  }
  protected override void OnPaint(PaintEventArgs e) {
    var g = e.Graphics;
    g.Clear(Parent?.BackColor ?? Theme.Surface);
    Theme.Smooth(g);
    using (var path = Theme.Round(new RectangleF(1, 1, Width - 2.5f, Height - 2.5f), 10)) {
      using (var b = new SolidBrush(BackColor)) g.FillPath(b, path);
      using (var p = new Pen(Selected ? Theme.Accent : Theme.Border, Selected ? 2f : 1f)) g.DrawPath(p, path);
    }
  }
}

sealed partial class MainForm {
  // A menu for a part of the controller picture (themed like the game menu).
  static ContextMenuStrip PadMenu() {
    var m = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true, BackColor = Theme.Surface2, ForeColor = Theme.Text, Font = Theme.UI(9.5f) };
    m.Closed += (s, e) => m.BeginInvoke(new Action(m.Dispose));
    return m;
  }

  void ShowControllers() {
    if (page?.Key == "pads") return;
    LeavePage();
    string gameDir = root;
    string scopeDir = null;           // null: every game (the global file)
    bool loading = false;
    var content = new Panel { BackColor = Theme.Bg, Padding = new Padding(28, 4, 28, 18) };
    var stack = Stack(Theme.Bg);
    var loaders = new List<Action>();  // re-read every editor for the current scope

    stack.Controls.Add(Words(L.T(
        "Valem para os jogos de todos os recompiladores (PS2, PSP, Xbox, Xbox 360) na próxima vez que abrirem. " +
        "Controles de Xbox, PlayStation, Nintendo, genéricos e volantes são reconhecidos pelo SDL3.",
        "They apply to the games of every recompiler (PS2, PSP, Xbox, Xbox 360) the next time they start. " +
        "Xbox, PlayStation, Nintendo, generic controllers and wheels are recognized through SDL3."),
        Theme.UI(9.5f), Theme.Text3, new Padding(4, 0, 4, 14)));

    // Rows ------------------------------------------------------------------------------------------------------
    TableLayoutPanel card = null;
    bool firstRow = true;
    void NewCard(string title, TableLayoutPanel into = null) {
      card = AddCard(into ?? stack, out _);
      card.Controls.Add(Words(title.ToUpperInvariant(), Theme.Semi(9.5f), Theme.Accent, new Padding(0, 0, 0, 4)));
      firstRow = true;
    }
    TableLayoutPanel AddRow(string title, string help, Control editor, TableLayoutPanel into = null) {
      into = into ?? card;
      var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.Surface, Margin = Padding.Empty, Padding = new Padding(0, 10, 0, 10) };
      row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 380));
      var left = Stack(Theme.Surface);
      left.Dock = DockStyle.None; left.Anchor = AnchorStyles.Left | AnchorStyles.Right; left.Margin = new Padding(0, 0, 24, 0);
      left.Controls.Add(Words(title, Theme.Semi(10.5f), Theme.Text, new Padding(0, 0, 0, 2)));
      if (!string.IsNullOrEmpty(help)) left.Controls.Add(Words(help, Theme.UI(9f), Theme.Text3, Padding.Empty));
      row.Controls.Add(left, 0, 0);
      editor.Margin = Padding.Empty;
      editor.Anchor = AnchorStyles.Right;
      row.Controls.Add(editor, 1, 0);
      if (!firstRow) into.Controls.Add(new Panel { Height = 1, BackColor = Theme.Border, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty });
      firstRow = false;
      into.Controls.Add(row);
      return row;
    }
    Slider PercentSlider(int min, int max, int step, Func<int> get, Action<int> put) {
      var s = new Slider { Width = 360 };
      s.Range(min, max, step);
      s.ValueChanged += (o, e) => { if (!loading) put(s.Value); };
      loading = true; s.Value = get(); loading = false;
      return s;
    }
    void Percent(string key, int def, int min, int max, int step, string title, string help) {
      var s = new Slider { Width = 360 };
      s.Range(min, max, step);
      s.ValueChanged += (o, e) => { if (!loading) InputSettings.Put(key, s.Value, scopeDir); };
      loaders.Add(() => s.Value = InputSettings.GetInt(key, scopeDir, def));
      AddRow(title, help, s);
    }
    void Toggle(string key, bool def, string on, string off, string title, string help) {
      var t = new ToggleSwitch { Width = 360, OnText = on, OffText = off };
      t.CheckedChanged += (o, e) => { if (!loading) InputSettings.Put(key, t.Checked ? 1 : 0, scopeDir); };
      loaders.Add(() => t.Checked = InputSettings.GetInt(key, scopeDir, def ? 1 : 0) != 0);
      AddRow(title, help, t);
    }

    // Scope -----------------------------------------------------------------------------------------------------
    NewCard(L.T("Onde salvar", "Where to save"));
    var scope = new ChoiceBox { Width = 360 };
    scope.Items.Add(new ChoiceBox.Entry { Value = 0, Text = L.T("Todos os jogos", "Every game") });
    if (gameDir != null) scope.Items.Add(new ChoiceBox.Entry { Value = 1, Text = L.T("Só este jogo: ", "This game only: ") + cfg.Game });
    AddRow(L.T("Configurações de", "Settings for"),
        L.T("As do jogo valem por cima das gerais, opção por opção.", "A game's own settings apply over the general ones, option by option."), scope);

    // Connected controllers, as players ---------------------------------------------------------------------------
    NewCard(L.T("Controles conectados", "Connected controllers"));
    var status = Words(L.T("Procurando controles...", "Looking for controllers..."), Theme.UI(9.5f), Theme.Text2, new Padding(0, 6, 0, 6));
    card.Controls.Add(status);
    var strip = new FlowLayoutPanel { AutoSize = true, WrapContents = true, BackColor = Theme.Surface, Margin = new Padding(0, 8, 0, 4),
                                      Anchor = AnchorStyles.Left | AnchorStyles.Right, Padding = Padding.Empty };
    card.Controls.Add(strip);
    var player = new ChoiceBox { Width = 360 };
    var connected = new List<Controller>();
    string chosenGuid = "auto";
    Action refreshStrip = null;
    player.SelectedIndexChanged += (o, e) => {
      if (loading || player.Selected == null || player.Selected.Value == -2) return;   // -2: the saved choice, kept
      chosenGuid = player.Selected.Value < 0 ? "auto" : connected[player.Selected.Value].Guid;
      InputSettings.Put("controller", chosenGuid, scopeDir);
      refreshStrip?.Invoke();
    };
    AddRow(L.T("Jogador 1", "Player 1"),
        L.T("Automático: o primeiro conectado. Os outros seguem como jogadores 2, 3...", "Automatic: the first one connected. The others follow as players 2, 3..."), player);

    // The controller being set up ------------------------------------------------------------------------------
    var setupHost = Stack(Theme.Bg);
    setupHost.Dock = DockStyle.None; setupHost.Anchor = AnchorStyles.Left | AnchorStyles.Right; setupHost.Margin = Padding.Empty;
    stack.Controls.Add(setupHost);

    // Sticks, mouse, vibration (every pad) -------------------------------------------------------------------------
    NewCard(L.T("Analógicos e gatilhos", "Sticks and triggers"));
    Percent("stick_sensitivity", 100, 10, 300, 5, L.T("Sensibilidade do analógico", "Stick sensitivity"),
        L.T("Acima de 100% chega ao máximo antes do fim do curso.", "Above 100% reaches full tilt before the end of travel."));
    Percent("stick_deadzone", 12, 0, 50, 1, L.T("Zona morta do analógico", "Stick dead zone"),
        L.T("Aumente se o personagem anda sozinho.", "Raise it if the character moves on its own."));
    Percent("trigger_deadzone", 5, 0, 50, 1, L.T("Zona morta dos gatilhos", "Trigger dead zone"), null);

    NewCard(L.T("Mouse", "Mouse"));
    Percent("mouse_sensitivity", 100, 10, 500, 5, L.T("Sensibilidade do mouse", "Mouse sensitivity"),
        L.T("Nos jogos que aceitam mouse para a câmera.", "In games that take the mouse for the camera."));

    NewCard(L.T("Vibração", "Vibration"));
    Toggle("vibration", true, L.T("Ligada", "On"), L.T("Desligada", "Off"), L.T("Vibração", "Vibration"), null);
    Percent("vibration_strength", 100, 0, 200, 10, L.T("Força da vibração", "Vibration strength"), null);

    // Audio: which output and microphone the games open -------------------------------------------------------------
    NewCard(L.T("Áudio", "Audio"));
    var audioLoaders = new List<Action>();   // again once SDL runs (it lists the devices)
    void AudioChoice(string key, bool recording, string title, string help) {
      var box = new ChoiceBox { Width = 360 };
      var names = new List<string>();
      box.SelectedIndexChanged += (o, e) => {
        if (loading || box.Selected == null) return;
        InputSettings.PutAudio(key, box.Selected.Value == 0 ? "" : names[box.Selected.Value - 1], scopeDir);
      };
      Action load = () => {
        names.Clear();
        names.AddRange(Sdl.AudioDevices(recording));
        string chosen = InputSettings.Audio(key, scopeDir);
        // still offered when it is not connected now, so opening the page does not lose the choice
        if (chosen.Length > 0 && !names.Any(n => string.Equals(n, chosen, StringComparison.OrdinalIgnoreCase))) names.Add(chosen);
        box.Items.Clear();
        box.Items.Add(new ChoiceBox.Entry { Value = 0, Text = scopeDir != null ? L.T("Igual à de todos os jogos", "Same as every game") : L.T("Padrão do sistema", "System default") });
        var live = Sdl.AudioDevices(recording);
        for (int i = 0; i < names.Count; ++i)
          box.Items.Add(new ChoiceBox.Entry { Value = i + 1, Text = live.Contains(names[i]) ? names[i] : names[i] + L.T("  (desconectado)", "  (not connected)") });
        int at = names.FindIndex(n => string.Equals(n, chosen, StringComparison.OrdinalIgnoreCase));
        box.SelectedIndex = at + 1;
        box.Invalidate();
      };
      loaders.Add(load);
      audioLoaders.Add(load);
      AddRow(title, help, box);
    }
    AudioChoice("output", false, L.T("Saída de som", "Sound output"),
        L.T("Caixas de som, fone ou TV. Se não estiver conectado quando o jogo abrir, ele usa o padrão do sistema.",
            "Speakers, headphones or TV. When it is not connected as the game starts, the game uses the system default."));
    AudioChoice("input", true, L.T("Microfone", "Microphone"),
        L.T("Nos jogos que usam microfone.", "In games that use a microphone."));

    // Audio interface: instruments and microphones through the interface's ASIO driver (port_input_asio_*) ----------
    NewCard(L.T("Placa de áudio · instrumentos e microfone", "Audio interface · instruments and microphone"));
    var asioCard = card;
    card.Controls.Add(Words(L.T(
        "Para guitarra, baixo, teclado ou microfone ligados numa placa de áudio (Focusrite, Behringer, PreSonus, " +
        "Steinberg, M-Audio, Real Tone Cable com ASIO4ALL...). O jogo abre a placa pelo driver ASIO dela, com pouco " +
        "atraso, cada instrumento na sua entrada, e o som do jogo sai pela própria placa.",
        "For a guitar, bass, keyboard or microphone plugged into an audio interface (Focusrite, Behringer, PreSonus, " +
        "Steinberg, M-Audio, a Real Tone Cable with ASIO4ALL...). The game opens the interface through its ASIO driver, " +
        "with little delay, each instrument on its own input, and the game's sound comes out of the interface itself."),
        Theme.UI(9f), Theme.Text3, new Padding(0, 2, 0, 6)));
    var asioDrivers = AsioDrivers.List();
    AsioDrivers.Info asioInfo = null;
    int asioProbe = 0;   // the probe whose answer is wanted (a newer choice wins)
    var asioBox = new ChoiceBox { Width = 360 };
    var asioState = Words("", Theme.UI(9f), Theme.Text3, new Padding(0, 0, 0, 6));
    var asioPanel = new FlatButton(L.T("Abrir o painel da placa", "Open the interface's panel"), ButtonKind.Secondary, 360, 32);
    var asioRows = new List<Control>();
    var asioChannel = new Dictionary<string, ChoiceBox>();
    var asioOut = new ToggleSwitch { Width = 360, OnText = L.T("Pela placa", "Through the interface"), OffText = L.T("Pela saída de som acima", "Through the sound output above") };
    var asioPair = new ChoiceBox { Width = 360 };
    var asioBuffer = new ChoiceBox { Width = 360 };
    AsioDrivers.Driver AsioDriver() {
      string name = AsioSettings.Get("driver", scopeDir, "");
      return asioDrivers.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
    }
    string Ms(int samples, int rate) => (samples * 1000.0 / Math.Max(rate, 1)).ToString("0.0", CultureInfo.CurrentCulture) + " ms";
    void FillAsioChannels() {
      bool was = loading;
      loading = true;
      var d = AsioDriver();
      foreach (var r in asioRows) r.Visible = d != null;
      if (d == null) {
        string name = AsioSettings.Get("driver", scopeDir, "");
        asioState.Text = name.Length > 0 && !name.Equals("none", StringComparison.OrdinalIgnoreCase)
            ? L.T("A placa \"" + name + "\" não está instalada neste PC.", "The interface \"" + name + "\" is not installed on this PC.")
            : asioDrivers.Count == 0
            ? L.T("Nenhum driver ASIO instalado. Instale o driver da sua placa (no site do fabricante) ou o ASIO4ALL.",
                  "No ASIO driver installed. Install your interface's driver (from its maker's site) or ASIO4ALL.")
            : L.T("Os jogos usam a saída de som e o microfone escolhidos acima.", "Games use the sound output and microphone chosen above.");
        asioState.ForeColor = Theme.Text3;
        loading = was;
        return;
      }
      var info = asioInfo;
      bool read = info != null && info.Error == null;
      int rate = read && info.Rate > 0 ? info.Rate : 48000;
      if (info == null) { asioState.Text = L.T("Lendo a placa...", "Reading the interface..."); asioState.ForeColor = Theme.Text3; }
      else if (read) {
        asioState.Text = string.Format(L.T("{0} Hz · {1} entradas · {2} saídas · buffer do driver: {3} amostras ({4})",
                                           "{0} Hz · {1} inputs · {2} outputs · driver buffer: {3} samples ({4})"),
            rate, info.Inputs.Count, info.Outputs.Count, info.PreferredBuffer, Ms(info.PreferredBuffer, rate));
        asioState.ForeColor = Theme.Text2;
      } else {
        asioState.Text = info.Error == "32-bit"
            ? L.T("Este driver é só de 32 bits: vale nos jogos de 32 bits; os canais aparecem por número.", "This driver is 32-bit only: it works in 32-bit games; channels are shown by number.")
            : info.Error == "timeout" || info.Error.StartsWith("init")
            ? L.T("A placa não abriu (desligada, ou outro programa está usando). Os canais aparecem por número.", "The interface did not open (it is off, or another program is using it). Channels are shown by number.")
            : L.T("Não foi possível ler a placa; os canais aparecem por número.", "Could not read the interface; channels are shown by number.");
        asioState.ForeColor = Theme.Warn;
      }
      var ins = read ? info.Inputs : Enumerable.Repeat("", 8).ToList();
      var outs = read ? info.Outputs : Enumerable.Repeat("", 8).ToList();
      foreach (var kv in asioChannel) {
        var box = kv.Value;
        int chosen = AsioSettings.GetInt(kv.Key, scopeDir, kv.Key == "instrument1" ? 1 : 0);
        box.Items.Clear();
        box.Items.Add(new ChoiceBox.Entry { Value = 0, Text = L.T("Nenhuma", "None") });
        for (int c = 0; c < Math.Max(ins.Count, chosen); ++c)
          box.Items.Add(new ChoiceBox.Entry { Value = c + 1, Text = L.T("Entrada ", "Input ") + (c + 1) +
              (c >= ins.Count ? L.T("  (não existe nesta placa)", "  (not on this interface)") : ins[c].Length > 0 ? "  ·  " + ins[c] : "") });
        box.Select(chosen, 0);
        box.Invalidate();
      }
      asioOut.Checked = AsioSettings.GetInt("output", scopeDir, 1) != 0;
      asioPair.Items.Clear();
      for (int c = 0; c == 0 || c + 1 < outs.Count; c += 2) {
        string names = c + 1 < outs.Count && outs[c].Length > 0 ? "  ·  " + outs[c] + " / " + outs[c + 1] : "";
        asioPair.Items.Add(new ChoiceBox.Entry { Value = c + 1, Text = L.T("Saídas ", "Outputs ") + (c + 1) + "-" + (c + 2) + names });
      }
      asioPair.Select(AsioSettings.GetInt("output_channel", scopeDir, 1), 1);
      asioPair.Enabled = asioOut.Checked;
      asioPair.Invalidate();
      int buffer = AsioSettings.GetInt("buffer", scopeDir, 0);
      asioBuffer.Items.Clear();
      asioBuffer.Items.Add(new ChoiceBox.Entry { Value = 0, Text = L.T("O do driver", "The driver's") +
          (read && info.PreferredBuffer > 0 ? "  (" + info.PreferredBuffer + " · " + Ms(info.PreferredBuffer, rate) + ")" : "") });
      var sizes = AsioDrivers.BufferSizes(read ? info : null);
      if (sizes.Count == 0) sizes.AddRange(new[] { 64, 128, 256, 512 });
      if (buffer > 0 && !sizes.Contains(buffer)) { sizes.Add(buffer); sizes.Sort(); }
      foreach (int s in sizes)
        asioBuffer.Items.Add(new ChoiceBox.Entry { Value = s, Text = s + L.T(" amostras  ·  ", " samples  ·  ") + Ms(s, rate) });
      asioBuffer.Select(buffer, 0);
      asioBuffer.Invalidate();
      loading = was;
    }
    void ProbeAsio() {
      asioInfo = null;
      var d = AsioDriver();
      FillAsioChannels();
      if (d == null) return;
      int ticket = ++asioProbe;
      Task.Run(() => AsioDrivers.Probe(d)).ContinueWith(t => {
        if (content.IsDisposed) return;
        try {
          BeginInvoke(new Action(() => {
            if (content.IsDisposed || ticket != asioProbe) return;
            asioInfo = t.Result;
            FillAsioChannels();
          }));
        } catch (Exception) { }
      });
    }
    void LoadAsio() {
      bool was = loading;
      loading = true;
      string own = AsioSettings.Own("driver", scopeDir);
      asioBox.Items.Clear();
      if (scopeDir != null) asioBox.Items.Add(new ChoiceBox.Entry { Value = -1, Text = L.T("Igual à de todos os jogos", "Same as every game") });
      asioBox.Items.Add(new ChoiceBox.Entry { Value = 0, Text = L.T("Nenhuma: saída de som e microfone acima", "None: the sound output and microphone above") });
      for (int i = 0; i < asioDrivers.Count; ++i)
        asioBox.Items.Add(new ChoiceBox.Entry { Value = i + 1, Text = asioDrivers[i].Name + (asioDrivers[i].Has64 ? "" : L.T("  (só 32 bits)", "  (32-bit only)")) });
      int at = asioDrivers.FindIndex(d => string.Equals(d.Name, own, StringComparison.OrdinalIgnoreCase));
      if (at < 0 && own.Length > 0 && !own.Equals("none", StringComparison.OrdinalIgnoreCase)) {
        asioBox.Items.Add(new ChoiceBox.Entry { Value = 1000, Text = own + L.T("  (não instalada)", "  (not installed)") });
        asioBox.Select(1000, 0);
      } else asioBox.Select(at >= 0 ? at + 1 : own.Length == 0 && scopeDir != null ? -1 : 0, 0);
      asioBox.Invalidate();
      loading = was;
      ProbeAsio();
    }
    asioBox.SelectedIndexChanged += (o, e) => {
      if (loading || asioBox.Selected == null || asioBox.Selected.Value == 1000) return;
      int v = asioBox.Selected.Value;
      AsioSettings.Put("driver", v == -1 ? "" : v == 0 ? (scopeDir != null ? "none" : "") : asioDrivers[v - 1].Name, scopeDir);
      ProbeAsio();
    };
    asioPanel.Click += (o, e) => {
      var d = AsioDriver();
      if (d == null) return;
      asioPanel.Enabled = false;
      Task.Run(() => AsioDrivers.ControlPanel(d)).ContinueWith(t => {
        try { BeginInvoke(new Action(() => { if (content.IsDisposed) return; asioPanel.Enabled = true; ProbeAsio(); })); } catch (Exception) { }
      });
    };
    loaders.Add(LoadAsio);
    AddRow(L.T("Placa de áudio", "Audio interface"),
        L.T("Pelo driver ASIO da placa.", "Through the interface's ASIO driver."), asioBox);
    card.Controls.Add(asioState);
    void AsioRow(string title, string help, Control editor) => asioRows.Add(AddRow(title, help, editor));
    void AsioChannelRow(string key, string title, string help) {
      var box = new ChoiceBox { Width = 360 };
      box.SelectedIndexChanged += (o, e) => { if (!loading && box.Selected != null) AsioSettings.Put(key, box.Selected.Value, scopeDir); };
      asioChannel[key] = box;
      AsioRow(title, help, box);
    }
    AsioChannelRow("instrument1", L.T("Instrumento 1", "Instrument 1"),
        L.T("A entrada onde está a guitarra, o baixo ou o teclado (a de instrumento: \"Inst\" ou \"Hi-Z\").",
            "The input the guitar, bass or keyboard is plugged into (the instrument one: \"Inst\" or \"Hi-Z\")."));
    AsioChannelRow("instrument2", L.T("Instrumento 2", "Instrument 2"),
        L.T("Um segundo instrumento, nos jogos para dois.", "A second instrument, in games for two."));
    AsioChannelRow("mic", L.T("Microfone", "Microphone"),
        L.T("A entrada do microfone na placa, no lugar do microfone acima.", "The microphone's input on the interface, instead of the microphone above."));
    asioOut.CheckedChanged += (o, e) => { if (loading) return; AsioSettings.Put("output", asioOut.Checked ? 1 : 0, scopeDir); asioPair.Enabled = asioOut.Checked; };
    AsioRow(L.T("Som do jogo", "Game sound"),
        L.T("Pela placa: no fone ou nos monitores ligados nela, junto com o instrumento.", "Through the interface: in the headphones or monitors plugged into it, with the instrument."), asioOut);
    asioPair.SelectedIndexChanged += (o, e) => { if (!loading && asioPair.Selected != null) AsioSettings.Put("output_channel", asioPair.Selected.Value, scopeDir); };
    AsioRow(L.T("Saídas da placa", "Interface outputs"), null, asioPair);
    asioBuffer.SelectedIndexChanged += (o, e) => { if (!loading && asioBuffer.Selected != null) AsioSettings.Put("buffer", asioBuffer.Selected.Value, scopeDir); };
    AsioRow(L.T("Buffer", "Buffer"),
        L.T("Menor: o instrumento soa mais rápido. Se estalar, aumente.", "Smaller: the instrument is heard sooner. If it crackles, make it larger."), asioBuffer);
    AsioRow(L.T("Ajustes da placa", "Interface settings"),
        L.T("O painel do fabricante: ganho, monitoração direta, buffer.", "The maker's panel: gain, direct monitoring, buffer."), asioPanel);

    // Live reading ------------------------------------------------------------------------------------------------
    var lives = new Dictionary<int, Sdl.Live>();
    var states = new Dictionary<int, PadState>();
    var views = new List<PadView>();
    int selectedId = int.TryParse(Environment.GetEnvironmentVariable("PORT_PAD_DEMO_SELECT"), out int demoPick) ? demoPick : -1;
    string signature = "";
    int ticks = 0;
    var live = new Timer { Interval = 16 };
    PadState StateOf(Controller c) {
      if (!states.TryGetValue(c.Id, out var st)) { states[c.Id] = st = new PadState(); lives[c.Id] = new Sdl.Live(c); }
      return st;
    }
    void CloseLives() { foreach (var l in lives.Values) l.Dispose(); lives.Clear(); states.Clear(); }

    // Capture: the next input pressed on a controller ----------------------------------------------------------------
    Sdl.Capture capture = null;
    var timer = new Timer { Interval = 30 };
    DateTime deadline = DateTime.MinValue;
    Action<RawInput> captured = null;
    PadView bigView = null;
    void StopCapture() { timer.Stop(); capture?.Dispose(); capture = null; if (bigView != null) bigView.Waiting = null; }
    void StartCapture(Controller c, string waitingTarget, Label shows, Action<RawInput> done) {
      if (capture != null) StopCapture();
      capture = new Sdl.Capture(c);
      if (!capture.Ok) { StopCapture(); return; }
      if (shows != null) { shows.Text = L.T("aperte...", "press..."); shows.ForeColor = Theme.Accent; }
      if (bigView != null) bigView.Waiting = waitingTarget;
      captured = done;
      deadline = DateTime.Now.AddSeconds(6);
      timer.Start();
    }
    timer.Tick += (o, e) => {
      var got = capture?.Poll();
      if (got == null && DateTime.Now < deadline) return;
      var done = captured;
      StopCapture();
      done?.Invoke(got);   // null: nothing came in time (the list is drawn again)
    };

    // Rebuild the big drawing and the settings of the controller set up.
    Controller Selected() => connected.FirstOrDefault(c => c.Id == selectedId);
    void FillSetup() {
      StopCapture();
      setupHost.SuspendLayout();
      foreach (Control old in setupHost.Controls.Cast<Control>().ToList()) { setupHost.Controls.Remove(old); old.Dispose(); }
      views.RemoveAll(v => !v.Mini);
      bigView = null;
      var c = Selected();
      if (c != null) BuildSetup(c);
      setupHost.ResumeLayout();
    }

    void BuildSetup(Controller c) {
      int playerNo = Players().IndexOf(c) + 1;
      NewCard(L.T("Jogador ", "Player ") + playerNo + "  ·  " + c.Name, setupHost);
      var view = bigView = new PadView { Pad = c, State = StateOf(c), Height = 330, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 8, 0, 4) };
      views.Add(view);
      card.Controls.Add(view);
      string hint = c.Wheel
          ? L.T("Gire o volante e pise nos pedais para ver ao vivo. Clique no volante, num pedal ou num botão do desenho para mudar o que ele faz.",
                "Turn the wheel and press the pedals to see them live. Click the wheel, a pedal or a button in the picture to change what it does.")
          : c.Gamepad
          ? L.T("Mexa no controle para ver ao vivo. Para mapear, clique numa parte do desenho (ou em Mudar) e aperte o botão do controle que deve fazer essa função.",
                "Use the controller to see it live. To map, click a part of the picture (or Change) and press the controller button that should do it.")
          : L.T("O SDL não conhece este controle. Clique num botão ou num eixo do desenho e escolha o que ele é nos jogos.",
                "SDL does not know this controller. Click a button or an axis in the picture and choose what it is in the games.");
      card.Controls.Add(Words(hint, Theme.UI(9f), Theme.Text3, new Padding(0, 2, 0, 6)));
      if (c.Wheel) WheelSetup(c, view); else PadSetup(c, view);
    }

    // Gamepads and unknown pads: SDL mapping strings per controller model ----------------------------------------
    string MappingKey(Controller c) => "mapping." + c.Guid;
    void SaveRemap(Controller c, Remap remap) {
      string m = remap.ToMapping(c);
      InputSettings.Put(MappingKey(c), m, scopeDir);
      Sdl.AddMapping(m);
    }

    void PadSetup(Controller c, PadView view) {
      firstRow = true;
      string saved = InputSettings.Get(MappingKey(c), scopeDir, "");
      var remap = Remap.Parse(string.IsNullOrEmpty(saved) ? Sdl.MappingFor(c) : saved);
      var shows = new Dictionary<string, Label>();
      var rows = new Dictionary<string, Control>();
      var list = Stack(Theme.Surface);
      list.Dock = DockStyle.None; list.Anchor = AnchorStyles.Left | AnchorStyles.Right; list.Margin = Padding.Empty;
      void Capture(string t) {
        if (!shows.TryGetValue(t, out var now)) return;
        StartCapture(c, t, now, got => {
          if (got != null) {
            remap.Set(t, got);
            SaveRemap(c, remap);
            if (!c.Gamepad) { ReadPads(); return; }   // known now: drawn as a pad
          }
          now.Text = remap.Fields.TryGetValue(t, out var src) ? src : L.T("(nenhum)", "(none)");
          now.ForeColor = Theme.Text2;
        });
      }
      foreach (string t in Remap.Targets) {
        var row = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.Surface, Margin = Padding.Empty, Padding = new Padding(6, 3, 0, 3) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        row.Controls.Add(Words(Pads.Label(t, c.Style), Theme.UI(10f), Theme.Text, new Padding(0, 6, 0, 0)), 0, 0);
        var now = Words(remap.Fields.TryGetValue(t, out var src) ? src : L.T("(nenhum)", "(none)"), Theme.UI(10f), Theme.Text2, new Padding(0, 6, 0, 0));
        shows[t] = now;
        row.Controls.Add(now, 1, 0);
        var change = new FlatButton(L.T("Mudar", "Change"), ButtonKind.Secondary, 100, 30) { Margin = Padding.Empty };
        change.Click += (o, e) => Capture(t);
        row.Controls.Add(change, 2, 0);
        // pointing at a row outlines its part in the picture
        string target = t;
        void Enter(object o, EventArgs e) { view.Highlight = target; row.BackColor = Theme.Hover; foreach (Control x in row.Controls) if (!(x is FlatButton)) x.BackColor = Theme.Hover; }
        void Exit(object o, EventArgs e) {
          if (row.ClientRectangle.Contains(row.PointToClient(Cursor.Position))) return;
          if (view.Highlight == target) view.Highlight = null;
          row.BackColor = Theme.Surface; foreach (Control x in row.Controls) if (!(x is FlatButton)) x.BackColor = Theme.Surface;
        }
        row.MouseEnter += Enter; row.MouseLeave += Exit;
        foreach (Control x in row.Controls) { x.MouseEnter += Enter; x.MouseLeave += Exit; }
        rows[t] = row;
        list.Controls.Add(row);
      }
      if (c.Gamepad) card.Controls.Add(list);
      // a part pointed at in the picture lights its row
      view.PartHover += h => {
        foreach (var kv in rows) {
          bool on = h != null && (kv.Key == h || h == "@left" && kv.Key.StartsWith("left") && kv.Key != "leftshoulder" && kv.Key != "lefttrigger" ||
                                  h == "@right" && kv.Key.StartsWith("right") && kv.Key != "rightshoulder" && kv.Key != "righttrigger");
          var bg = on ? Theme.Hover : Theme.Surface;
          kv.Value.BackColor = bg;
          foreach (Control x in kv.Value.Controls) if (!(x is FlatButton)) x.BackColor = bg;
        }
      };
      view.PartClick += (t, at) => {
        if (t.StartsWith("@")) {
          string side = t == "@left" ? "left" : "right";
          var m = PadMenu();
          foreach (var (target, text) in new[] { (side + "x", L.T("Horizontal (mexa o analógico para o lado)", "Horizontal (move the stick sideways)")),
                                                  (side + "y", L.T("Vertical (mexa o analógico para cima ou baixo)", "Vertical (move the stick up or down)")),
                                                  (side + "stick", L.T("Apertar o analógico", "Stick press")) }) {
            var it = new ToolStripMenuItem(text) { ForeColor = Theme.Text };
            it.Click += (o, e) => Capture(target);
            m.Items.Add(it);
          }
          m.Show(at);
        } else if (t.StartsWith("b") || t.StartsWith("ax")) {
          // an unknown pad: the input clicked is what the game function chosen
          bool isAxis = t.StartsWith("ax");
          string source = isAxis ? "a" + t.Substring(2) : t;
          var m = PadMenu();
          m.Items.Add(new ToolStripLabel(PadView.PartName(t, c) + L.T(" é:", " is:")) { ForeColor = Theme.Text3 });
          foreach (string target in Remap.Targets.Where(x => isAxis == (x.EndsWith("x") || x.EndsWith("y") || x.EndsWith("trigger")) || !isAxis && x.EndsWith("trigger"))) {
            if (target == "x" || target == "y") { if (isAxis) continue; }
            var it = new ToolStripMenuItem(Pads.Label(target, PadStyle.Standard)) { ForeColor = Theme.Text, Checked = remap.Fields.TryGetValue(target, out var cur) && cur == source };
            it.Click += (o, e) => { remap.Fields[target] = source; SaveRemap(c, remap); ReadPads(); };
            m.Items.Add(it);
          }
          m.Show(at);
        } else if (t != "touchpad" && t != "misc" && Remap.Targets.Contains(t)) Capture(t);
      };
      var reset = new FlatButton(L.T("Restaurar padrão", "Restore default"), ButtonKind.Secondary, 160, 34);
      reset.Click += (o, e) => { InputSettings.Put(MappingKey(c), "", scopeDir); ReadPads(); };
      firstRow = true;
      AddRow(L.T("Mapeamento deste controle", "This controller's mapping"),
          L.T("Fica salvo para este modelo de controle.", "It is kept for this controller model."), reset);
    }

    // Wheels: each one its own feel, axes and buttons (wheel_<name>.<GUID>) ---------------------------------------------
    void WheelSetup(Controller c, PadView view) {
      firstRow = true;
      int Get(string name, int def) => Pads.WheelInt(name, c, scopeDir, def);
      void Put(string name, int v) { InputSettings.Put(Pads.WheelKey(name, c), v, scopeDir); }
      void Sync() {
        view.Deadzone = Get("wheel_deadzone", 2); view.Sensitivity = Get("wheel_sensitivity", 100); view.Linearity = Get("wheel_linearity", 100);
        view.SteerAxis = Get("wheel_steering_axis", 0); view.ThrottleAxis = Get("wheel_throttle_axis", 2); view.BrakeAxis = Get("wheel_brake_axis", 3);
        view.PedalsAtMin = Get("wheel_pedals_full_at_min", 1) != 0; view.Degrees = Pads.WheelDegrees(c);
        view.WheelWords = Pads.WheelButtons(Pads.WheelText("wheel_buttons", c, scopeDir, Pads.WheelDefault));
      }
      Sync();
      int degrees = Pads.WheelDegrees(c);
      var sens = PercentSlider(10, 300, 5, () => Get("wheel_sensitivity", 100), v => { Put("wheel_sensitivity", v); Sync(); });
      var turn = Words("", Theme.UI(9f), Theme.Text3, Padding.Empty);
      void Turn() {
        int s = Math.Max(10, view.Sensitivity);
        turn.Text = L.T("Giro do volante: ", "Wheel rotation: ") + degrees + "°. " +
                    (s == 100 ? L.T("O jogo esterça tudo no fim do giro.", "The game steers fully at the end of the rotation.")
                              : s > 100 ? L.T("O jogo esterça tudo com ", "The game steers fully at ") + (int)Math.Round(degrees * 100.0 / s) + L.T("° de giro.", "° of rotation.")
                                        : L.T("O jogo nunca esterça tudo (chega a ", "The game never steers fully (it reaches ") + s + "%).");
      }
      Turn();
      sens.ValueChanged += (o, e) => Turn();
      var sensRow = AddRow(L.T("Sensibilidade da direção", "Steering sensitivity"),
          L.T("Acima de 100% o jogo esterça tudo com menos giro.", "Above 100% the game steers fully with less rotation."), sens);
      ((TableLayoutPanel)sensRow.GetControlFromPosition(0, 0)).Controls.Add(turn);
      AddRow(L.T("Curva da direção", "Steering curve"),
          L.T("100% é reta. Mais deixa o centro mais suave (precisão nas retas); menos deixa o começo do giro mais rápido.",
              "100% is straight. More makes the centre gentler (precision on straights); less makes the start of the turn quicker."),
          PercentSlider(50, 300, 5, () => Get("wheel_linearity", 100), v => { Put("wheel_linearity", v); Sync(); }));
      AddRow(L.T("Zona morta da direção", "Steering dead zone"), null,
          PercentSlider(0, 30, 1, () => Get("wheel_deadzone", 2), v => { Put("wheel_deadzone", v); Sync(); }));

      // the axes: captured by turning the wheel or pressing the pedal
      var axisShows = new Dictionary<string, Label>();
      void CaptureAxis(string key, string target) {
        StartCapture(c, target, axisShows[key], got => {
          var m = got == null ? null : Regex.Match(got.Source, @"a(\d+)$");
          if (m != null && m.Success) Put(key, int.Parse(m.Groups[1].Value));
          Sync();
          axisShows[key].Text = L.T("Eixo ", "Axis ") + Get(key, 0);
          axisShows[key].ForeColor = Theme.Text2;
        });
      }
      foreach (var (key, target, title, def, help) in new[] {
          ("wheel_steering_axis", "steer", L.T("Eixo da direção", "Steering axis"), 0, L.T("Clique em Mudar e gire o volante.", "Click Change and turn the wheel.")),
          ("wheel_throttle_axis", "throttle", L.T("Eixo do acelerador", "Throttle axis"), 2, L.T("Clique em Mudar e pise no acelerador.", "Click Change and press the throttle.")),
          ("wheel_brake_axis", "brake", L.T("Eixo do freio", "Brake axis"), 3, L.T("Clique em Mudar e pise no freio.", "Click Change and press the brake.")) }) {
        var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface };
        var shows = Words(L.T("Eixo ", "Axis ") + Get(key, def), Theme.UI(10f), Theme.Text2, new Padding(0, 7, 16, 0));
        shows.AutoSize = true;
        axisShows[key] = shows;
        var change = new FlatButton(L.T("Mudar", "Change"), ButtonKind.Secondary, 100, 30) { Margin = Padding.Empty };
        string k2 = key, t2 = target;
        change.Click += (o, e) => CaptureAxis(k2, t2);
        line.Controls.Add(shows); line.Controls.Add(change);
        AddRow(title, help, line);
      }
      var pedals = new ToggleSwitch { Width = 360, OnText = L.T("Mínimo = pisado", "Minimum = pressed"), OffText = L.T("Máximo = pisado", "Maximum = pressed") };
      loading = true; pedals.Checked = Get("wheel_pedals_full_at_min", 1) != 0; loading = false;
      pedals.CheckedChanged += (o, e) => { if (!loading) { Put("wheel_pedals_full_at_min", pedals.Checked ? 1 : 0); Sync(); } };
      AddRow(L.T("Pedais", "Pedals"),
          L.T("A maioria dos volantes informa o pedal pisado no valor mínimo. Se o desenho mostra o pedal cheio solto, troque.",
              "Most wheels report a pressed pedal at the minimum value. If the picture shows the pedal full when released, switch it."), pedals);

      // the buttons: what each one does in the games
      var words = Pads.WheelButtons(Pads.WheelText("wheel_buttons", c, scopeDir, Pads.WheelDefault));
      var wordShows = new Dictionary<string, Label>();
      string ButtonsOf(string w) {
        var idx = Enumerable.Range(0, words.Length).Where(i => words[i] == w).ToList();
        return idx.Count == 0 ? L.T("(nenhum)", "(none)") : string.Join(", ", idx.Select(i => L.T("botão ", "button ") + i));
      }
      void SaveWords() {
        InputSettings.Put(Pads.WheelKey("wheel_buttons", c), Pads.WheelButtonsText(words), scopeDir);
        Sync();
        foreach (var kv in wordShows) { kv.Value.Text = ButtonsOf(kv.Key); kv.Value.ForeColor = Theme.Text2; }
      }
      void Assign(int button, string w) {
        for (int i = 0; i < words.Length; ++i) if (words[i] == w) words[i] = "none";
        if (button >= 0 && button < words.Length) words[button] = w;
        SaveWords();
      }
      var buttonsCard = Stack(Theme.Surface);
      buttonsCard.Dock = DockStyle.None; buttonsCard.Anchor = AnchorStyles.Left | AnchorStyles.Right; buttonsCard.Margin = new Padding(0, 10, 0, 0);
      buttonsCard.Controls.Add(Words(L.T("BOTÕES DO VOLANTE", "WHEEL BUTTONS"), Theme.Semi(8.5f), Theme.Text3, new Padding(0, 6, 0, 4)));
      foreach (string w in Pads.WheelWords) {
        var row = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.Surface, Margin = Padding.Empty, Padding = new Padding(6, 3, 0, 3) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        row.Controls.Add(Words(Pads.WheelWordLabel(w), Theme.UI(10f), Theme.Text, new Padding(0, 6, 0, 0)), 0, 0);
        var now = Words(ButtonsOf(w), Theme.UI(10f), Theme.Text2, new Padding(0, 6, 0, 0));
        wordShows[w] = now;
        row.Controls.Add(now, 1, 0);
        var change = new FlatButton(L.T("Mudar", "Change"), ButtonKind.Secondary, 100, 30) { Margin = Padding.Empty };
        string word = w;
        change.Click += (o, e) => StartCapture(c, null, now, got => {
          var m = got == null ? null : Regex.Match(got.Source, @"^b(\d+)$");
          if (m != null && m.Success) Assign(int.Parse(m.Groups[1].Value), word); else SaveWords();
        });
        row.Controls.Add(change, 2, 0);
        buttonsCard.Controls.Add(row);
      }
      var reset = new FlatButton(L.T("Restaurar padrão", "Restore default"), ButtonKind.Secondary, 160, 34);
      reset.Click += (o, e) => {
        foreach (string k in new[] { "wheel_sensitivity", "wheel_deadzone", "wheel_linearity", "wheel_steering_axis", "wheel_throttle_axis", "wheel_brake_axis", "wheel_pedals_full_at_min", "wheel_buttons" })
          InputSettings.Put(Pads.WheelKey(k, c), "", scopeDir);
        FillSetup();
      };
      card.Controls.Add(buttonsCard);
      firstRow = true;
      AddRow(L.T("Configurações deste volante", "This wheel's settings"),
          L.T("Cada volante guarda as suas; sem elas, valem as gerais.", "Each wheel keeps its own; without them the general ones apply."), reset);

      view.PartClick += (t, at) => {
        if (t == "steer") CaptureAxis("wheel_steering_axis", "steer");
        else if (t == "throttle") CaptureAxis("wheel_throttle_axis", "throttle");
        else if (t == "brake") CaptureAxis("wheel_brake_axis", "brake");
        else if (t.StartsWith("b") && int.TryParse(t.Substring(1), out int b)) {
          var m = PadMenu();
          m.Items.Add(new ToolStripLabel(L.T("O botão ", "Button ") + b + L.T(" faz:", " does:")) { ForeColor = Theme.Text3 });
          foreach (string w in Pads.WheelWords) {
            var it = new ToolStripMenuItem(Pads.WheelWordLabel(w)) { ForeColor = Theme.Text, Checked = b < words.Length && words[b] == w };
            string word = w;
            it.Click += (o, e) => Assign(b, word);
            m.Items.Add(it);
          }
          var none = new ToolStripMenuItem(L.T("Nada", "Nothing")) { ForeColor = Theme.Text, Checked = b < words.Length && words[b] == "none" };
          none.Click += (o, e) => { if (b < words.Length) { words[b] = "none"; SaveWords(); } };
          m.Items.Add(none);
          m.Show(at);
        }
      };
    }

    // Loading ---------------------------------------------------------------------------------------------------
    // Player order as the games give it (port_input): the chosen one first, then the others as connected.
    List<Controller> Players() {
      var list = connected.ToList();
      int pick = list.FindIndex(c => string.Equals(c.Guid, chosenGuid, StringComparison.OrdinalIgnoreCase));
      if (pick > 0) { var first = list[pick]; list.RemoveAt(pick); list.Insert(0, first); }
      return list;
    }

    void FillStrip() {
      strip.SuspendLayout();
      foreach (Control old in strip.Controls.Cast<Control>().ToList()) { strip.Controls.Remove(old); old.Dispose(); }
      views.RemoveAll(v => v.Mini);
      var players = Players();
      for (int i = 0; i < players.Count; ++i) {
        var c = players[i];
        var pc = new PlayerCard(c, StateOf(c), i + 1) { Selected = c.Id == selectedId };
        views.Add(pc.View);
        pc.Click += (o, e) => {
          if (selectedId == c.Id) return;
          selectedId = c.Id;
          foreach (var x in strip.Controls.OfType<PlayerCard>()) { x.Selected = x == pc; x.Invalidate(); }
          FillSetup();
        };
        strip.Controls.Add(pc);
      }
      strip.Visible = players.Count > 0;
      strip.ResumeLayout();
    }

    refreshStrip = () => { FillStrip(); FillSetup(); };
    void FillPads() {
      loading = true;
      player.Items.Clear();
      player.Items.Add(new ChoiceBox.Entry { Value = -1, Text = L.T("Automático", "Automatic") });
      for (int i = 0; i < connected.Count; ++i) player.Items.Add(new ChoiceBox.Entry { Value = i, Text = connected[i].ToString() });
      chosenGuid = InputSettings.Get("controller", scopeDir, "auto");
      int pick = connected.FindIndex(c => string.Equals(c.Guid, chosenGuid, StringComparison.OrdinalIgnoreCase));
      if (pick < 0 && chosenGuid != "auto")   // chosen before, not connected now: keep it listed
        player.Items.Add(new ChoiceBox.Entry { Value = -2, Text = L.T("Escolhido antes (desconectado)", "Chosen before (disconnected)") });
      player.Select(pick >= 0 ? pick : chosenGuid == "auto" ? -1 : -2, -1);
      loading = false;
      if (connected.Count > 0 && connected.All(c => c.Id != selectedId)) selectedId = Players()[0].Id;
      status.Text = connected.Count == 0
          ? L.T("Nenhum controle conectado. Conecte um e ele aparece aqui.", "No controller connected. Connect one and it shows up here.")
          : L.T("Clique num controle para configurar. Mexa nele para ver ao vivo.", "Click a controller to set it up. Use it to see it live.");
      FillStrip();
      FillSetup();
    }
    void ReadPads() {
      // The player's remaps, global then this game's, so the pictures show what the games will see.
      foreach (var c in Sdl.List()) {
        Sdl.AddMapping(Ini.GetText(InputSettings.GlobalFile, InputSettings.Section, "mapping." + c.Guid));
        if (gameDir != null) Sdl.AddMapping(Ini.GetText(InputSettings.GameFile(gameDir), InputSettings.Section, "mapping." + c.Guid));
      }
      CloseLives();
      connected = Sdl.List();
      signature = string.Join("|", connected.Select(x => x.Id + ":" + x.Gamepad));
      FillPads();
    }
    void LoadScope() {
      loading = true;
      foreach (var l in loaders) l();
      loading = false;
      FillPads();
    }

    // ~60 times a second: read every controller and redraw; once a second: a controller plugged in or out.
    live.Tick += (o, e) => {
      if (content.IsDisposed) return;
      Sdl.Update();
      foreach (var kv in lives) kv.Value.Read(states[kv.Key]);
      foreach (var v in views) v.Invalidate();
      if (++ticks % 60 == 0) {
        var now = Sdl.List();
        string sig = string.Join("|", now.Select(x => x.Id + ":" + x.Gamepad));
        if (sig != signature) ReadPads();
      }
    };

    scope.SelectedIndexChanged += (o, e) => { if (scope.Selected == null) return; StopCapture(); scopeDir = scope.Selected.Value == 1 ? gameDir : null; LoadScope(); };

    content.Controls.Add(Scroller(stack));
    ShowPage(new AppPage {
      Key = "pads", Title = L.T("Controles", "Controllers"), Sub = gameDir != null ? cfg.Game : null, Content = content, Tool = navPads,
      Left = () => { StopCapture(); timer.Dispose(); live.Stop(); live.Dispose(); CloseLives(); },
    });
    loading = true;
    scope.SelectedIndex = 0;
    loading = false;
    LoadScope();
    // Test aid (PORT_ASIO_DEMO=1 with PORT_ASIO_DEMO_SCROLL): the audio interface card in view.
    if (Environment.GetEnvironmentVariable("PORT_ASIO_DEMO_SCROLL") != null) {
      var later = new Timer { Interval = 1500 };
      later.Tick += (o, e) => { later.Dispose(); if (!content.IsDisposed) ((ScrollableControl)stack.Parent).AutoScrollPosition = new Point(0, asioCard.Parent.Top - 10); };
      later.Start();
    }
    Task.Run(() => Sdl.Start()).ContinueWith(t => {
      if (content.IsDisposed) return;
      try {
        BeginInvoke(new Action(() => {
          if (content.IsDisposed) return;
          if (t.Result) {
            ReadPads(); live.Start();
            loading = true; foreach (var a in audioLoaders) a(); loading = false;
            // Test aid (with PORT_PAD_DEMO): the controller set up in view.
            if (Sdl.Demo && Environment.GetEnvironmentVariable("PORT_PAD_DEMO_SELECT") != null) {
              var scroller = (ScrollableControl)stack.Parent;
              int y = setupHost.Top + int.Parse(Environment.GetEnvironmentVariable("PORT_PAD_DEMO_SCROLL") ?? "0");
              scroller.AutoScrollPosition = new Point(0, y);
            }
          }
          else status.Text = L.T("Não foi possível listar os controles: ", "Could not list the controllers: ") + Sdl.Error;
        }));
      } catch (Exception) { }
    });
  }
}

}
