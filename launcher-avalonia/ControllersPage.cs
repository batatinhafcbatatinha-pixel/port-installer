// The Controllers page (as launcher/ControllersPage.cs): every controller connected, each drawn live as its model
// (PadView), in player order; the one clicked is shown large with its mapping (a click on a part of the drawing maps
// it) and, for a wheel, that wheel's own settings. Then the dead zones and sensitivities of the sticks, the mouse,
// vibration and the sound devices, for every game or for the selected one. It writes input.ini, which port_input (the
// input layer every recompiler's runtime shares) reads when the game starts.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace PortLauncher {

// A connected controller on the page: a small live drawing, its player number and name; lit when it is the one set up.
sealed class PlayerCard : Panel {
  bool selected;
  public readonly PadView View;
  readonly Painter frame;
  public event EventHandler Click;
  public bool Selected { get => selected; set { selected = value; frame.InvalidateVisual(); } }

  public PlayerCard(Controller c, PadState state, int player) {
    Width = 206; Height = 176;
    Margin = new Thickness(0, 0, 12, 12);
    Cursor = new Cursor(StandardCursorType.Hand);
    Background = Brushes.Transparent;
    frame = new Painter((g, size) => {
      var r = new Rect(1, 1, size.Width - 2, size.Height - 2);
      Look.FillRound(g, Look.Surface2, r, 10);
      Look.StrokeRound(g, selected ? Look.Accent : Look.Border, r, 10, selected ? 2 : 1);
    });
    View = new PadView { Pad = c, State = state, Mini = true, Back = Look.Surface2, Width = 186, Height = 112, IsHitTestVisible = false };
    var playerText = StyledWindow.Words(L.T("JOGADOR ", "PLAYER ") + player + "  ·  " + Pads.StyleName(c.Style).ToUpperInvariant(), Look.Semi, 7.75, Look.Accent, new Thickness(0), false);
    var nameText = StyledWindow.Words(c.Name, Look.UI(), 9, Look.Text2, new Thickness(0), false);
    playerText.Width = nameText.Width = 182;
    var canvas = new Canvas();
    Canvas.SetLeft(View, 10); Canvas.SetTop(View, 8);
    Canvas.SetLeft(playerText, 12); Canvas.SetTop(playerText, 124);
    Canvas.SetLeft(nameText, 12); Canvas.SetTop(nameText, 144);
    canvas.Children.Add(View); canvas.Children.Add(playerText); canvas.Children.Add(nameText);
    Children.Add(frame);
    Children.Add(canvas);
    PointerReleased += (s, e) => { if (e.InitialPressMouseButton == MouseButton.Left) Click?.Invoke(this, EventArgs.Empty); };
  }
}

sealed partial class MainWindow {
  // A menu for a part of the controller picture.
  static ContextMenu PadMenu() => new ContextMenu();
  static MenuItem PadMenuItem(string text, Action click, bool? check = null) {
    var it = new MenuItem { Header = text };
    if (check != null) { it.ToggleType = MenuItemToggleType.CheckBox; it.IsChecked = check.Value; }
    if (click != null) it.Click += (s, e) => click();
    return it;
  }
  static MenuItem PadMenuLabel(string text) => new MenuItem { Header = text, IsEnabled = false };
  static void ShowPadMenu(ContextMenu m, Control at) {
    m.PlacementTarget = at;
    m.Placement = PlacementMode.Pointer;
    m.Open(at);
  }

  public void ShowControllers() {
    if (page?.Key == "pads") return;
    LeavePage();
    string gameDir = root;
    string scopeDir = null;           // null: every game (the global file)
    bool loading = false, gone = false;
    var stack = new StackPanel();
    var loaders = new List<Action>();  // re-read every editor for the current scope

    stack.Children.Add(Words(L.T(
        "Valem para os jogos de todos os recompiladores (PS2, PSP, Xbox, Xbox 360) na próxima vez que abrirem. " +
        "Controles de Xbox, PlayStation, Nintendo, genéricos e volantes são reconhecidos pelo SDL3.",
        "They apply to the games of every recompiler (PS2, PSP, Xbox, Xbox 360) the next time they start. " +
        "Xbox, PlayStation, Nintendo, generic controllers and wheels are recognized through SDL3."),
        Look.UI(), 9.5, Look.Text3, new Thickness(4, 0, 4, 14)));

    // Rows ------------------------------------------------------------------------------------------------------
    StackPanel card = null;
    bool firstRow = true;
    void NewCard(string title, Panel into = null) {
      card = new StackPanel();
      card.Children.Add(Words(title.ToUpperInvariant(), Look.Semi, 9.5, Look.Accent, new Thickness(0, 0, 0, 4)));
      (into ?? stack).Children.Add(new Card { Margin = new Thickness(0, 0, 0, 16), Child = card });
      firstRow = true;
    }
    StackPanel AddRow(string title, string help, Control editor, Panel into = null) {
      into = into ?? card;
      var left = new StackPanel { Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
      left.Children.Add(Words(title, Look.Semi, 10.5, Look.Text, new Thickness(0, 0, 0, 2)));
      if (!string.IsNullOrEmpty(help)) left.Children.Add(Words(help, Look.UI(), 9, Look.Text3, new Thickness(0)));
      editor.VerticalAlignment = VerticalAlignment.Center;
      editor.HorizontalAlignment = HorizontalAlignment.Right;
      var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,380"), Margin = new Thickness(0, 10) };
      Grid.SetColumn(editor, 1);
      row.Children.Add(left); row.Children.Add(editor);
      if (!firstRow) into.Children.Add(StyledWindow.Line());
      firstRow = false;
      into.Children.Add(row);
      return left;
    }
    SliderBox PercentSlider(int min, int max, int step, Func<int> get, Action<int> put) {
      var s = new SliderBox();
      s.Range(min, max, step);
      s.ValueChanged += (o, e) => { if (!loading) put(s.Value); };
      loading = true; s.Value = get(); loading = false;
      return s;
    }
    void Percent(string key, int def, int min, int max, int step, string title, string help) {
      var s = new SliderBox();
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
    // A row of a list (label, what it is now, Mudar) that lights while the mouse is over it.
    Grid ListRow(string label, TextBlock now, FlatButton change) {
      var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,220,110"), Background = Look.B(Look.Surface) };
      var name = Words(label, Look.UI(), 10, Look.Text, new Thickness(6, 9, 0, 0));
      now.Margin = new Thickness(0, 9, 0, 0);
      change.Margin = new Thickness(0, 3);
      Grid.SetColumn(now, 1); Grid.SetColumn(change, 2);
      row.Children.Add(name); row.Children.Add(now); row.Children.Add(change);
      return row;
    }

    // Scope -----------------------------------------------------------------------------------------------------
    NewCard(L.T("Onde salvar", "Where to save"));
    var scope = new ChoiceBox();
    scope.Items.Add(new ChoiceBox.Entry { Value = 0, Text = L.T("Todos os jogos", "Every game") });
    if (gameDir != null) scope.Items.Add(new ChoiceBox.Entry { Value = 1, Text = L.T("Só este jogo: ", "This game only: ") + cfg.Game });
    AddRow(L.T("Configurações de", "Settings for"),
        L.T("As do jogo valem por cima das gerais, opção por opção.", "A game's own settings apply over the general ones, option by option."), scope);

    // Connected controllers, as players ---------------------------------------------------------------------------
    NewCard(L.T("Controles conectados", "Connected controllers"));
    var status = Words(L.T("Procurando controles...", "Looking for controllers..."), Look.UI(), 9.5, Look.Text2, new Thickness(0, 6));
    card.Children.Add(status);
    var strip = new WrapPanel { Margin = new Thickness(0, 8, 0, 4), IsVisible = false };
    card.Children.Add(strip);
    var player = new ChoiceBox();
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
    var setupHost = new StackPanel();
    stack.Children.Add(setupHost);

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
      var box = new ChoiceBox();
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
        box.InvalidateVisual();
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

    // Live reading ------------------------------------------------------------------------------------------------
    var lives = new Dictionary<int, Sdl.Live>();
    var states = new Dictionary<int, PadState>();
    var views = new List<PadView>();
    int selectedId = int.TryParse(Environment.GetEnvironmentVariable("PORT_PAD_DEMO_SELECT"), out int demoPick) ? demoPick : -1;
    string signature = "";
    int ticks = 0;
    var live = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
    PadState StateOf(Controller c) {
      if (!states.TryGetValue(c.Id, out var st)) { states[c.Id] = st = new PadState(); lives[c.Id] = new Sdl.Live(c); }
      return st;
    }
    void CloseLives() { foreach (var l in lives.Values) l.Dispose(); lives.Clear(); states.Clear(); }

    // Capture: the next input pressed on a controller ----------------------------------------------------------------
    Sdl.Capture capture = null;
    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
    DateTime deadline = DateTime.MinValue;
    Action<RawInput> captured = null;
    PadView bigView = null;
    void StopCapture() { timer.Stop(); capture?.Dispose(); capture = null; if (bigView != null) bigView.Waiting = null; }
    void StartCapture(Controller c, string waitingTarget, TextBlock shows, Action<RawInput> done) {
      if (capture != null) StopCapture();
      capture = new Sdl.Capture(c);
      if (!capture.Ok) { StopCapture(); return; }
      if (shows != null) { shows.Text = L.T("aperte...", "press..."); shows.Foreground = Look.B(Look.Accent); }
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

    // Player order as the games give it (port_input): the chosen one first, then the others as connected.
    List<Controller> Players() {
      var list = connected.ToList();
      int pick = list.FindIndex(c => string.Equals(c.Guid, chosenGuid, StringComparison.OrdinalIgnoreCase));
      if (pick > 0) { var first = list[pick]; list.RemoveAt(pick); list.Insert(0, first); }
      return list;
    }

    Action readPads = null;

    // Rebuild the big drawing and the settings of the controller set up.
    Controller Selected() => connected.FirstOrDefault(c => c.Id == selectedId);
    void FillSetup() {
      StopCapture();
      setupHost.Children.Clear();
      views.RemoveAll(v => !v.Mini);
      bigView = null;
      var c = Selected();
      if (c != null) BuildSetup(c);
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
      var shows = new Dictionary<string, TextBlock>();
      var rows = new Dictionary<string, Grid>();
      var list = new StackPanel();
      void Capture(string t) {
        if (!shows.TryGetValue(t, out var now)) return;
        StartCapture(c, t, now, got => {
          if (got != null) {
            remap.Set(t, got);
            SaveRemap(c, remap);
            if (!c.Gamepad) { readPads(); return; }   // known now: drawn as a pad
          }
          now.Text = remap.Fields.TryGetValue(t, out var src) ? src : L.T("(nenhum)", "(none)");
          now.Foreground = Look.B(Look.Text2);
        });
      }
      foreach (string t in Remap.Targets) {
        var now = Words(remap.Fields.TryGetValue(t, out var src) ? src : L.T("(nenhum)", "(none)"), Look.UI(), 10, Look.Text2, new Thickness(0), false);
        shows[t] = now;
        var change = new FlatButton(L.T("Mudar", "Change"), ButtonKind.Secondary, 100, 30);
        string target = t;
        change.Click += (o, e) => Capture(target);
        var row = ListRow(Pads.Label(t, c.Style), now, change);
        // pointing at a row outlines its part in the picture
        row.PointerEntered += (o, e) => { view.Highlight = target; row.Background = Look.B(Look.Hover); };
        row.PointerExited += (o, e) => { if (view.Highlight == target) view.Highlight = null; row.Background = Look.B(Look.Surface); };
        rows[t] = row;
        list.Children.Add(row);
      }
      if (c.Gamepad) card.Children.Add(list);
      // a part pointed at in the picture lights its row
      view.PartHover += h => {
        foreach (var kv in rows) {
          bool on = h != null && (kv.Key == h || h == "@left" && kv.Key.StartsWith("left") && kv.Key != "leftshoulder" && kv.Key != "lefttrigger" ||
                                  h == "@right" && kv.Key.StartsWith("right") && kv.Key != "rightshoulder" && kv.Key != "righttrigger");
          kv.Value.Background = Look.B(on ? Look.Hover : Look.Surface);
        }
      };
      view.PartClick += (t, at) => {
        if (t.StartsWith("@")) {
          string side = t == "@left" ? "left" : "right";
          var m = PadMenu();
          foreach (var (target, text) in new[] { (side + "x", L.T("Horizontal (mexa o analógico para o lado)", "Horizontal (move the stick sideways)")),
                                                  (side + "y", L.T("Vertical (mexa o analógico para cima ou baixo)", "Vertical (move the stick up or down)")),
                                                  (side + "stick", L.T("Apertar o analógico", "Stick press")) }) {
            string tg = target;
            m.Items.Add(PadMenuItem(text, () => Capture(tg)));
          }
          ShowPadMenu(m, view);
        } else if (t.StartsWith("b") || t.StartsWith("ax")) {
          // an unknown pad: the input clicked is what the game function chosen
          bool isAxis = t.StartsWith("ax");
          string source = isAxis ? "a" + t.Substring(2) : t;
          var m = PadMenu();
          m.Items.Add(PadMenuLabel(PadView.PartName(t, c) + L.T(" é:", " is:")));
          foreach (string target in Remap.Targets.Where(x => isAxis == (x.EndsWith("x") || x.EndsWith("y") || x.EndsWith("trigger")) || !isAxis && x.EndsWith("trigger"))) {
            if (target == "x" || target == "y") { if (isAxis) continue; }
            string tg = target;
            m.Items.Add(PadMenuItem(Pads.Label(target, PadStyle.Standard), () => { remap.Fields[tg] = source; SaveRemap(c, remap); readPads(); },
                                    remap.Fields.TryGetValue(target, out var cur) && cur == source));
          }
          ShowPadMenu(m, view);
        } else if (t != "touchpad" && t != "misc" && Remap.Targets.Contains(t)) Capture(t);
      };
      var reset = new FlatButton(L.T("Restaurar padrão", "Restore default"), ButtonKind.Secondary, 160, 34);
      reset.Click += (o, e) => { InputSettings.Put(MappingKey(c), "", scopeDir); readPads(); };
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
      var turn = Words("", Look.UI(), 9, Look.Text3, new Thickness(0));
      void Turn() {
        int s = Math.Max(10, view.Sensitivity);
        turn.Text = L.T("Giro do volante: ", "Wheel rotation: ") + degrees + "°. " +
                    (s == 100 ? L.T("O jogo esterça tudo no fim do giro.", "The game steers fully at the end of the rotation.")
                              : s > 100 ? L.T("O jogo esterça tudo com ", "The game steers fully at ") + (int)Math.Round(degrees * 100.0 / s) + L.T("° de giro.", "° of rotation.")
                                        : L.T("O jogo nunca esterça tudo (chega a ", "The game never steers fully (it reaches ") + s + "%).");
      }
      Turn();
      sens.ValueChanged += (o, e) => Turn();
      AddRow(L.T("Sensibilidade da direção", "Steering sensitivity"),
          L.T("Acima de 100% o jogo esterça tudo com menos giro.", "Above 100% the game steers fully with less rotation."), sens).Children.Add(turn);
      AddRow(L.T("Curva da direção", "Steering curve"),
          L.T("100% é reta. Mais deixa o centro mais suave (precisão nas retas); menos deixa o começo do giro mais rápido.",
              "100% is straight. More makes the centre gentler (precision on straights); less makes the start of the turn quicker."),
          PercentSlider(50, 300, 5, () => Get("wheel_linearity", 100), v => { Put("wheel_linearity", v); Sync(); }));
      AddRow(L.T("Zona morta da direção", "Steering dead zone"), null,
          PercentSlider(0, 30, 1, () => Get("wheel_deadzone", 2), v => { Put("wheel_deadzone", v); Sync(); }));

      // the axes: captured by turning the wheel or pressing the pedal
      var axisShows = new Dictionary<string, TextBlock>();
      void CaptureAxis(string key, string target) {
        StartCapture(c, target, axisShows[key], got => {
          var m = got == null ? null : Regex.Match(got.Source, @"a(\d+)$");
          if (m != null && m.Success) Put(key, int.Parse(m.Groups[1].Value));
          Sync();
          axisShows[key].Text = L.T("Eixo ", "Axis ") + Get(key, 0);
          axisShows[key].Foreground = Look.B(Look.Text2);
        });
      }
      foreach (var (key, target, title, def, help) in new[] {
          ("wheel_steering_axis", "steer", L.T("Eixo da direção", "Steering axis"), 0, L.T("Clique em Mudar e gire o volante.", "Click Change and turn the wheel.")),
          ("wheel_throttle_axis", "throttle", L.T("Eixo do acelerador", "Throttle axis"), 2, L.T("Clique em Mudar e pise no acelerador.", "Click Change and press the throttle.")),
          ("wheel_brake_axis", "brake", L.T("Eixo do freio", "Brake axis"), 3, L.T("Clique em Mudar e pise no freio.", "Click Change and press the brake.")) }) {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        var shows = Words(L.T("Eixo ", "Axis ") + Get(key, def), Look.UI(), 10, Look.Text2, new Thickness(0, 0, 16, 0), false);
        shows.VerticalAlignment = VerticalAlignment.Center;
        axisShows[key] = shows;
        var change = new FlatButton(L.T("Mudar", "Change"), ButtonKind.Secondary, 100, 30);
        string k2 = key, t2 = target;
        change.Click += (o, e) => CaptureAxis(k2, t2);
        line.Children.Add(shows); line.Children.Add(change);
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
      var wordShows = new Dictionary<string, TextBlock>();
      string ButtonsOf(string w) {
        var idx = Enumerable.Range(0, words.Length).Where(i => words[i] == w).ToList();
        return idx.Count == 0 ? L.T("(nenhum)", "(none)") : string.Join(", ", idx.Select(i => L.T("botão ", "button ") + i));
      }
      void SaveWords() {
        InputSettings.Put(Pads.WheelKey("wheel_buttons", c), Pads.WheelButtonsText(words), scopeDir);
        Sync();
        foreach (var kv in wordShows) { kv.Value.Text = ButtonsOf(kv.Key); kv.Value.Foreground = Look.B(Look.Text2); }
      }
      void Assign(int button, string w) {
        for (int i = 0; i < words.Length; ++i) if (words[i] == w) words[i] = "none";
        if (button >= 0 && button < words.Length) words[button] = w;
        SaveWords();
      }
      var buttonsCard = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
      buttonsCard.Children.Add(Words(L.T("BOTÕES DO VOLANTE", "WHEEL BUTTONS"), Look.Semi, 8.5, Look.Text3, new Thickness(0, 6, 0, 4)));
      foreach (string w in Pads.WheelWords) {
        var now = Words(ButtonsOf(w), Look.UI(), 10, Look.Text2, new Thickness(0), false);
        wordShows[w] = now;
        var change = new FlatButton(L.T("Mudar", "Change"), ButtonKind.Secondary, 100, 30);
        string word = w;
        change.Click += (o, e) => StartCapture(c, null, now, got => {
          var m = got == null ? null : Regex.Match(got.Source, @"^b(\d+)$");
          if (m != null && m.Success) Assign(int.Parse(m.Groups[1].Value), word); else SaveWords();
        });
        var row = ListRow(Pads.WheelWordLabel(w), now, change);
        row.PointerEntered += (o, e) => row.Background = Look.B(Look.Hover);
        row.PointerExited += (o, e) => row.Background = Look.B(Look.Surface);
        buttonsCard.Children.Add(row);
      }
      var reset = new FlatButton(L.T("Restaurar padrão", "Restore default"), ButtonKind.Secondary, 160, 34);
      reset.Click += (o, e) => {
        foreach (string k in new[] { "wheel_sensitivity", "wheel_deadzone", "wheel_linearity", "wheel_steering_axis", "wheel_throttle_axis", "wheel_brake_axis", "wheel_pedals_full_at_min", "wheel_buttons" })
          InputSettings.Put(Pads.WheelKey(k, c), "", scopeDir);
        FillSetup();
      };
      card.Children.Add(buttonsCard);
      firstRow = true;
      AddRow(L.T("Configurações deste volante", "This wheel's settings"),
          L.T("Cada volante guarda as suas; sem elas, valem as gerais.", "Each wheel keeps its own; without them the general ones apply."), reset);

      view.PartClick += (t, at) => {
        if (t == "steer") CaptureAxis("wheel_steering_axis", "steer");
        else if (t == "throttle") CaptureAxis("wheel_throttle_axis", "throttle");
        else if (t == "brake") CaptureAxis("wheel_brake_axis", "brake");
        else if (t.StartsWith("b") && int.TryParse(t.Substring(1), out int b)) {
          var m = PadMenu();
          m.Items.Add(PadMenuLabel(L.T("O botão ", "Button ") + b + L.T(" faz:", " does:")));
          foreach (string w in Pads.WheelWords) {
            string word = w;
            m.Items.Add(PadMenuItem(Pads.WheelWordLabel(w), () => Assign(b, word), b < words.Length && words[b] == w));
          }
          m.Items.Add(PadMenuItem(L.T("Nada", "Nothing"), () => { if (b < words.Length) { words[b] = "none"; SaveWords(); } }, b < words.Length && words[b] == "none"));
          ShowPadMenu(m, view);
        }
      };
    }

    void BuildSetup(Controller c) {
      int playerNo = Players().IndexOf(c) + 1;
      NewCard(L.T("Jogador ", "Player ") + playerNo + "  ·  " + c.Name, setupHost);
      var view = bigView = new PadView { Pad = c, State = StateOf(c), Height = 330, Margin = new Thickness(0, 8, 0, 4) };
      views.Add(view);
      card.Children.Add(view);
      string hint = c.Wheel
          ? L.T("Gire o volante e pise nos pedais para ver ao vivo. Clique no volante, num pedal ou num botão do desenho para mudar o que ele faz.",
                "Turn the wheel and press the pedals to see them live. Click the wheel, a pedal or a button in the picture to change what it does.")
          : c.Gamepad
          ? L.T("Mexa no controle para ver ao vivo. Para mapear, clique numa parte do desenho (ou em Mudar) e aperte o botão do controle que deve fazer essa função.",
                "Use the controller to see it live. To map, click a part of the picture (or Change) and press the controller button that should do it.")
          : L.T("O SDL não conhece este controle. Clique num botão ou num eixo do desenho e escolha o que ele é nos jogos.",
                "SDL does not know this controller. Click a button or an axis in the picture and choose what it is in the games.");
      card.Children.Add(Words(hint, Look.UI(), 9, Look.Text3, new Thickness(0, 2, 0, 6)));
      if (c.Wheel) WheelSetup(c, view); else PadSetup(c, view);
    }

    // Loading ---------------------------------------------------------------------------------------------------
    void FillStrip() {
      strip.Children.Clear();
      views.RemoveAll(v => v.Mini);
      var players = Players();
      for (int i = 0; i < players.Count; ++i) {
        var c = players[i];
        var pc = new PlayerCard(c, StateOf(c), i + 1) { Selected = c.Id == selectedId };
        views.Add(pc.View);
        pc.Click += (o, e) => {
          if (selectedId == c.Id) return;
          selectedId = c.Id;
          foreach (var x in strip.Children.OfType<PlayerCard>()) x.Selected = x == pc;
          FillSetup();
        };
        strip.Children.Add(pc);
      }
      strip.IsVisible = players.Count > 0;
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
      player.InvalidateVisual();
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
    readPads = ReadPads;
    void LoadScope() {
      loading = true;
      foreach (var l in loaders) l();
      loading = false;
      FillPads();
    }

    // ~60 times a second: read every controller and redraw; once a second: a controller plugged in or out.
    live.Tick += (o, e) => {
      if (gone) return;
      Sdl.Update();
      foreach (var kv in lives) kv.Value.Read(states[kv.Key]);
      foreach (var v in views) v.InvalidateVisual();
      if (++ticks % 60 == 0) {
        var now = Sdl.List();
        string sig = string.Join("|", now.Select(x => x.Id + ":" + x.Gamepad));
        if (sig != signature) ReadPads();
      }
    };

    scope.SelectedIndexChanged += (o, e) => { if (scope.Selected == null) return; StopCapture(); scopeDir = scope.Selected.Value == 1 ? gameDir : null; LoadScope(); };

    var scroller = StyledWindow.Scroller(stack);
    ShowPage(new AppPage {
      Key = "pads", Title = L.T("Controles", "Controllers"), Sub = gameDir != null ? cfg.Game : null, Content = PageFrame(scroller), Tool = navPads,
      Left = () => { gone = true; StopCapture(); live.Stop(); CloseLives(); },
    });
    loading = true;
    scope.SelectedIndex = 0;
    loading = false;
    LoadScope();
    Task.Run(() => Sdl.Start()).ContinueWith(t => Dispatcher.UIThread.Post(() => {
      if (gone) return;
      if (t.Result) {
        ReadPads(); live.Start();
        loading = true; foreach (var a in audioLoaders) a(); loading = false;
        // Test aid (with PORT_PAD_DEMO): the controller set up in view.
        if (Sdl.Demo && Environment.GetEnvironmentVariable("PORT_PAD_DEMO_SELECT") != null)
          Dispatcher.UIThread.Post(() => {
            var top = setupHost.TranslatePoint(new Point(0, 0), stack) ?? new Point(0, 0);
            int extra = int.TryParse(Environment.GetEnvironmentVariable("PORT_PAD_DEMO_SCROLL"), out int px) ? px : 0;
            scroller.Offset = new Vector(0, top.Y + extra);
          }, DispatcherPriority.Background);
      }
      else status.Text = L.T("Não foi possível listar os controles: ", "Could not list the controllers: ") + Sdl.Error;
    }));
  }
}

}
