// Controllers: the launcher's view of input.ini (port_input, the recompilers' shared input layer) and of the
// controllers connected now, through SDL3 (Windows: SDL3.dll fetched once into the launcher's folder, the same
// pinned build the games use).
//
// input.ini, section [input]: %APPDATA%\port-launcher\input.ini for every game, input.ini in a game's folder for
// that game only (key by key over the first). Remaps are SDL mapping strings per controller GUID (mapping.<GUID>).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PortLauncher {

// Which drawing a controller gets: found from SDL's gamepad type and the maker (never chosen by the player).
enum PadStyle { Standard, Xbox360, XboxOne, XboxSeries, PS3, PS4, PS5, SwitchPro, JoyConPair, JoyCon, Joystick, Wheel }

// What a connected controller is.
sealed class Controller {
  public int Id;           // SDL joystick instance id (valid while connected)
  public string Name, Guid;
  public bool Gamepad;     // SDL knows its buttons (or the player remapped it)
  public bool Wheel;
  public int Vendor, Product, PadType;   // USB ids; SDL_GamepadType
  public PadStyle Style => Pads.StyleOf(this);
  public override string ToString() => Name + (Wheel ? L.T("  (volante)", "  (wheel)") : Gamepad ? "" : L.T("  (genérico)", "  (generic)"));
}

// What a controller is doing now. Gamepad: SDL's buttons (Buttons, PadButton order) and axes (-1..1, triggers 0..1)
// after the mapping, as the games read them. Raw: the joystick's own axes, buttons and hats (wheels, unknown pads).
sealed class PadState {
  public float[] Axes = new float[6];
  public bool[] Buttons = new bool[21];
  public float[] Raw = new float[0];
  public bool[] RawButtons = new bool[0];
  public int[] Hats = new int[0];
}

// SDL_GamepadButton numbers.
static class PadButton {
  public const int South = 0, East = 1, West = 2, North = 3, Back = 4, Guide = 5, Start = 6, LeftStick = 7, RightStick = 8,
                   LeftShoulder = 9, RightShoulder = 10, Up = 11, Down = 12, Left = 13, Right = 14, Misc = 15, Touchpad = 20;
  // A remap target (SDL mapping field) as the button it is; -1 for the axes.
  public static int Of(string target) {
    switch (target) {
      case "a": return South; case "b": return East; case "x": return West; case "y": return North;
      case "back": return Back; case "guide": return Guide; case "start": return Start;
      case "leftstick": return LeftStick; case "rightstick": return RightStick;
      case "leftshoulder": return LeftShoulder; case "rightshoulder": return RightShoulder;
      case "dpup": return Up; case "dpdown": return Down; case "dpleft": return Left; case "dpright": return Right;
    }
    return -1;
  }
}

// Controller models: the drawing, the wheels' rotation, the names of the buttons, a wheel's own settings.
static class Pads {
  public static PadStyle StyleOf(Controller c) {
    if (c.Wheel) return PadStyle.Wheel;
    if (!c.Gamepad) return PadStyle.Joystick;
    switch (c.PadType) {
      case 2: return PadStyle.Xbox360;
      case 3: return c.Vendor == 0x045e && (c.Product == 0x0b12 || c.Product == 0x0b13 || c.Product == 0x0b20 || c.Product == 0x0b21 || c.Product == 0x0b22)
                     ? PadStyle.XboxSeries : PadStyle.XboxOne;
      case 4: return PadStyle.PS3;
      case 5: return PadStyle.PS4;
      case 6: return PadStyle.PS5;
      case 7: return PadStyle.SwitchPro;
      case 8: case 9: return PadStyle.JoyCon;
      case 10: return PadStyle.JoyConPair;
    }
    return PadStyle.Standard;
  }

  public static bool PlayStation(PadStyle s) => s == PadStyle.PS3 || s == PadStyle.PS4 || s == PadStyle.PS5;
  public static bool Nintendo(PadStyle s) => s == PadStyle.SwitchPro || s == PadStyle.JoyConPair || s == PadStyle.JoyCon;

  public static string StyleName(PadStyle s) {
    switch (s) {
      case PadStyle.Xbox360: return "Xbox 360";
      case PadStyle.XboxOne: return "Xbox One";
      case PadStyle.XboxSeries: return "Xbox Series";
      case PadStyle.PS3: return "DualShock 3";
      case PadStyle.PS4: return "DualShock 4";
      case PadStyle.PS5: return "DualSense";
      case PadStyle.SwitchPro: return "Switch Pro";
      case PadStyle.JoyConPair: return "Joy-Con";
      case PadStyle.JoyCon: return "Joy-Con";
      case PadStyle.Wheel: return L.T("Volante", "Wheel");
      case PadStyle.Joystick: return L.T("Genérico", "Generic");
    }
    return L.T("Controle", "Controller");
  }

  // How far a wheel turns, end to end, in degrees (the model's default; 900 when unknown).
  public static int WheelDegrees(Controller c) {
    if (c.Vendor == 0x046d) {   // Logitech
      switch (c.Product) {
        case 0xc294: return 270;                                                     // Driving Force / Formula EX
        case 0xc293: case 0xc295: return 270;                                         // Formula Force GP, MOMO
        case 0xc298: case 0xc29a: case 0xc29b: case 0xc299: return 900;              // DFP, DFGT, G27, G25
        case 0xc24f: case 0xc262: case 0xc266: case 0xc267: case 0xc26d: case 0xc26e: return 900;   // G29, G920, G923
        case 0xc272: return 1080;                                                    // G PRO
      }
      return 900;
    }
    if (c.Vendor == 0x044f) {   // Thrustmaster
      switch (c.Product) {
        case 0xb66e: case 0xb66f: case 0xb677: case 0xb689: case 0xb68e: case 0xb692: case 0xb69b: return 1080;  // T300, T150, TS-PC, T-GT, TS-XW
        case 0xb67f: case 0xb696: case 0xb69c: case 0xb664: case 0xb65d: case 0xb651: return 900;               // TMX, T248, T128, TX, T500, F1
      }
      return 900;
    }
    if (c.Vendor == 0x0eb7) return 1080;   // Fanatec
    if (c.Vendor == 0x346e) return 1080;   // Moza
    if (c.Vendor == 0x3416) return 1080;   // Cammus
    if (c.Vendor == 0x0483) return 900;    // Simagic, VRS (STM)
    return 900;
  }

  // A remap target's name on this model (Cross, B, LB, L1, ZL...).
  public static string Label(string target, PadStyle s) {
    bool ps = PlayStation(s), nin = Nintendo(s);
    switch (target) {
      case "a": return ps ? L.T("Cruz (✕)", "Cross (✕)") : nin ? "B" : "A";
      case "b": return ps ? L.T("Círculo (○)", "Circle (○)") : nin ? "A" : "B";
      case "x": return ps ? L.T("Quadrado (□)", "Square (□)") : nin ? "Y" : "X";
      case "y": return ps ? L.T("Triângulo (△)", "Triangle (△)") : nin ? "X" : "Y";
      case "leftshoulder": return ps ? "L1" : nin ? "L" : "LB";
      case "rightshoulder": return ps ? "R1" : nin ? "R" : "RB";
      case "lefttrigger": return ps ? "L2" : nin ? "ZL" : "LT";
      case "righttrigger": return ps ? "R2" : nin ? "ZR" : "RT";
      case "back": return s == PadStyle.PS5 ? "Create" : s == PadStyle.PS4 ? "Share" : s == PadStyle.PS3 ? "Select" : nin ? "−" :
                          s == PadStyle.Xbox360 ? "Back" : s == PadStyle.Standard ? "Back / Select" : "View";
      case "start": return s == PadStyle.PS5 || s == PadStyle.PS4 ? "Options" : s == PadStyle.PS3 ? "Start" : nin ? "+" :
                           s == PadStyle.Xbox360 ? "Start" : s == PadStyle.Standard ? "Start" : "Menu";
      case "guide": return ps ? L.T("Botão PS", "PS button") : nin ? "Home" : L.T("Botão Xbox", "Xbox button");
      case "leftstick": return ps ? L.T("L3 (apertar o analógico esq.)", "L3 (left stick press)") : L.T("Apertar o analógico esq.", "Left stick press");
      case "rightstick": return ps ? L.T("R3 (apertar o analógico dir.)", "R3 (right stick press)") : L.T("Apertar o analógico dir.", "Right stick press");
    }
    return Remap.Label(target);
  }

  // The functions a wheel's buttons can have (port_input's words) and their names.
  public static readonly string[] WheelWords = { "a", "b", "x", "y", "lb", "rb", "lt", "rt", "back", "start", "ls", "rs", "up", "down", "left", "right", "guide" };
  public const string WheelDefault = "a,b,x,y,lb,rb,back,start,ls,rs";
  public static string WheelWordLabel(string w) {
    switch (w) {
      case "a": return L.T("A (Cruz)", "A (Cross)");
      case "b": return L.T("B (Círculo)", "B (Circle)");
      case "x": return L.T("X (Quadrado)", "X (Square)");
      case "y": return L.T("Y (Triângulo)", "Y (Triangle)");
      case "lb": return "LB / L1"; case "rb": return "RB / R1"; case "lt": return "LT / L2"; case "rt": return "RT / R2";
      case "back": return "Back / Select"; case "start": return "Start"; case "ls": return "L3"; case "rs": return "R3";
      case "up": return L.T("Direcional cima", "D-pad up"); case "down": return L.T("Direcional baixo", "D-pad down");
      case "left": return L.T("Direcional esquerda", "D-pad left"); case "right": return L.T("Direcional direita", "D-pad right");
      case "guide": return "Guide / Home";
    }
    return w;
  }

  // A wheel's buttons as words by number (32; "none" when the button does nothing).
  public static string[] WheelButtons(string list) {
    var words = Enumerable.Repeat("none", 32).ToArray();
    var parts = (list ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
    for (int i = 0; i < parts.Length && i < 32; ++i) words[i] = parts[i].Trim().ToLowerInvariant();
    return words;
  }
  public static string WheelButtonsText(string[] words) {
    int last = Array.FindLastIndex(words, w => w != "none");
    return string.Join(",", words.Take(last + 1));
  }

  // The same steering a game sees (port_input_shape_wheel): dead zone, curve, then sensitivity.
  public static float ShapeWheel(float steer, int deadzone, int sensitivity, int linearity) {
    float dz = deadzone / 100f, mag = Math.Abs(steer);
    if (mag <= dz) return 0f;
    float t = Math.Min(1f, (mag - dz) / (1f - dz));
    if (linearity != 100) t = (float)Math.Pow(t, linearity / 100.0);
    t = Math.Min(1f, t * sensitivity / 100f);
    return steer > 0 ? t : -t;
  }

  // One wheel's own setting (wheel_<name>.<GUID>), else the general one, else def; this game's file over the global.
  public static string WheelKey(string name, Controller c) => name + "." + c.Guid;
  public static int WheelInt(string name, Controller c, string gameDir, int def) =>
      InputSettings.GetInt(WheelKey(name, c), gameDir, InputSettings.GetInt(name, gameDir, def));
  public static string WheelText(string name, Controller c, string gameDir, string def) =>
      InputSettings.Get(WheelKey(name, c), gameDir, InputSettings.Get(name, gameDir, def));
}

// One input the player pressed: its SDL mapping source ("b3", "h0.4", "a2", "+a5", "-a1") and a description.
sealed class RawInput {
  public string Source, Text;
}

static class InputSettings {
  public static string GlobalFile => Path.Combine(Prefs.Dir, "input.ini");
  public static string GameFile(string gameDir) => Path.Combine(gameDir, "input.ini");
  public const string Section = "input";

  // The value a game sees: its own file over the global one; def when neither has it.
  public static string Get(string key, string gameDir, string def) {
    string v = gameDir != null ? Ini.GetText(GameFile(gameDir), Section, key) : "";
    if (string.IsNullOrEmpty(v)) v = Ini.GetText(GlobalFile, Section, key);
    return string.IsNullOrEmpty(v) ? def : v;
  }
  public static int GetInt(string key, string gameDir, int def) =>
      int.TryParse(Get(key, gameDir, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : def;

  public static void Put(string key, string value, string gameDir) {
    string file = gameDir != null ? GameFile(gameDir) : GlobalFile;
    Directory.CreateDirectory(Path.GetDirectoryName(file));
    Ini.PutText(file, Section, key, value);
  }
  public static void Put(string key, int value, string gameDir) => Put(key, value.ToString(CultureInfo.InvariantCulture), gameDir);

  // [audio] output= / input=: the sound output and microphone the games open (port_input_audio_output / _input), by
  // the name the system gives the device; "" = the system default (in a game's file: the general choice).
  public const string AudioSection = "audio";
  public static string Audio(string key, string gameDir) =>
      Ini.GetText(gameDir != null ? GameFile(gameDir) : GlobalFile, AudioSection, key);
  public static void PutAudio(string key, string name, string gameDir) {
    string file = gameDir != null ? GameFile(gameDir) : GlobalFile;
    Directory.CreateDirectory(Path.GetDirectoryName(file));
    Ini.PutText(file, AudioSection, key, name ?? "");
  }
}

// SDL3 for the Controllers page. Windows: the pinned SDL3.dll, fetched once. Linux and macOS: the system's SDL3
// (libsdl3 / sdl3 package), as the games use there.
static class Sdl {
  [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string path);
  [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);

  static IntPtr Open(string path) {
#if NETFRAMEWORK
    return LoadLibraryW(path);
#else
    return System.Runtime.InteropServices.NativeLibrary.TryLoad(path, out IntPtr h) ? h : IntPtr.Zero;
#endif
  }
  static IntPtr Symbol(IntPtr lib, string name) {
#if NETFRAMEWORK
    return GetProcAddress(lib, name);
#else
    return System.Runtime.InteropServices.NativeLibrary.TryGetExport(lib, name, out IntPtr p) ? p : IntPtr.Zero;
#endif
  }

  [StructLayout(LayoutKind.Sequential)] struct Guid16 { public long A, B; }
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte InitFn(uint flags);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte SetHintFn(string name, string value);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int AddMappingsFn(string path);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int AddMappingFn(string mapping);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr GetJoysticksFn(out int count);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr NameForIdFn(uint id);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate Guid16 GuidForIdFn(uint id);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void GuidToStringFn(Guid16 guid, StringBuilder text, int size);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int TypeForIdFn(uint id);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte IsGamepadFn(uint id);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr OpenFn(uint id);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void CloseFn(IntPtr stick);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CountFn(IntPtr stick);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate short AxisFn(IntPtr stick, int axis);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte ButtonFn(IntPtr stick, int button);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte HatFn(IntPtr stick, int hat);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void UpdateFn();
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void FreeFn(IntPtr p);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr MappingForGuidFn(Guid16 guid);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate ushort IdNumberFn(uint id);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate short PadAxisFn(IntPtr pad, int axis);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte PadButtonFn(IntPtr pad, int button);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void FlushFn(uint min, uint max);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr AudioDevicesFn(out int count);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr AudioNameFn(uint id);

  static InitFn init; static SetHintFn setHint; static AddMappingsFn addMappings; static AddMappingFn addMapping;
  static GetJoysticksFn getJoysticks; static NameForIdFn nameForId; static GuidForIdFn guidForId;
  static GuidToStringFn guidToString; static TypeForIdFn typeForId; static IsGamepadFn isGamepad;
  static OpenFn open; static CloseFn close; static CountFn axes, buttons, hats;
  static AxisFn axis; static ButtonFn button; static HatFn hat; static UpdateFn update; static FreeFn free;
  static MappingForGuidFn mappingForGuid;
  static IdNumberFn vendorForId, productForId; static TypeForIdFn padTypeForId;
  static OpenFn openPad; static CloseFn closePad; static PadAxisFn padAxis; static PadButtonFn padButton; static FlushFn flush;
  static InitFn initSub; static AudioDevicesFn playbackDevices, recordingDevices; static AudioNameFn audioName;
  static bool audioReady;
  static bool ready;
  public static string Error;

  // The same SDL3 build and controller database the games stage next to themselves (port_input.cmake).
  const string SdlZip = "https://github.com/libsdl-org/SDL/releases/download/release-3.2.26/SDL3-3.2.26-win32-x64.zip";
  const string SdlZipSha = "866bd702f16cc767420ed401e8c5663679833a0de56892f03e4ef3e9c0a5a333";
  const string Db = "https://raw.githubusercontent.com/mdqinc/SDL_GameControllerDB/22a98f6339abf4b6ca6cb061443a70e4f7ab252d/gamecontrollerdb.txt";
  const string DbSha = "0f17831b6a9e0e9fc2f52bf8ab1bef1d30ffd307d966c2118e556db345ea7e96";
  static string Dir => Path.Combine(Prefs.Dir, "sdl3");

  static byte[] Download(string url, string sha) {
    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
    using (var web = new WebClient()) {
      web.Headers.Add("User-Agent", "port-launcher");
      byte[] data = web.DownloadData(url);
      using (var h = SHA256.Create())
        if (BitConverter.ToString(h.ComputeHash(data)).Replace("-", "").ToLowerInvariant() != sha)
          throw new InvalidDataException(L.T("Arquivo baixado diferente do esperado: ", "Downloaded file differs from the expected one: ") + url);
      return data;
    }
  }

  // Fetches SDL3.dll and the database once (a few MB). False with Error set when it cannot.
  public static bool Start() {
    if (Demo) return true;
    if (ready) return true;
    try {
      Directory.CreateDirectory(Dir);
      string dll = Path.Combine(Dir, "SDL3.dll"), db = Path.Combine(Dir, "gamecontrollerdb.txt");
      if (OS.Windows && !File.Exists(dll)) {
        using (var zip = new ZipArchive(new MemoryStream(Download(SdlZip, SdlZipSha))))
          zip.Entries.First(e => e.Name == "SDL3.dll").ExtractToFile(dll, true);
      }
      if (!File.Exists(db)) File.WriteAllBytes(db, Download(Db, DbSha));
      IntPtr lib = IntPtr.Zero;
      foreach (string name in OS.Windows ? new[] { dll } : new[] { "libSDL3.so.0", "libSDL3.so", "libSDL3.0.dylib", "libSDL3.dylib" })
        if ((lib = Open(name)) != IntPtr.Zero) break;
      if (lib == IntPtr.Zero) {
        Error = OS.Windows ? "SDL3.dll" : L.T("SDL3 não encontrado; instale o pacote libsdl3 (ou sdl3).", "SDL3 not found; install the libsdl3 (or sdl3) package.");
        return false;
      }
      T Bind<T>(string name) where T : class {
        IntPtr p = Symbol(lib, name);
        if (p == IntPtr.Zero) throw new MissingMethodException(name);
        return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
      }
      init = Bind<InitFn>("SDL_Init"); setHint = Bind<SetHintFn>("SDL_SetHint");
      addMappings = Bind<AddMappingsFn>("SDL_AddGamepadMappingsFromFile"); addMapping = Bind<AddMappingFn>("SDL_AddGamepadMapping");
      getJoysticks = Bind<GetJoysticksFn>("SDL_GetJoysticks"); nameForId = Bind<NameForIdFn>("SDL_GetJoystickNameForID");
      guidForId = Bind<GuidForIdFn>("SDL_GetJoystickGUIDForID"); guidToString = Bind<GuidToStringFn>("SDL_GUIDToString");
      typeForId = Bind<TypeForIdFn>("SDL_GetJoystickTypeForID"); isGamepad = Bind<IsGamepadFn>("SDL_IsGamepad");
      open = Bind<OpenFn>("SDL_OpenJoystick"); close = Bind<CloseFn>("SDL_CloseJoystick");
      axes = Bind<CountFn>("SDL_GetNumJoystickAxes"); buttons = Bind<CountFn>("SDL_GetNumJoystickButtons");
      hats = Bind<CountFn>("SDL_GetNumJoystickHats"); axis = Bind<AxisFn>("SDL_GetJoystickAxis");
      button = Bind<ButtonFn>("SDL_GetJoystickButton"); hat = Bind<HatFn>("SDL_GetJoystickHat");
      update = Bind<UpdateFn>("SDL_UpdateJoysticks"); free = Bind<FreeFn>("SDL_free");
      mappingForGuid = Bind<MappingForGuidFn>("SDL_GetGamepadMappingForGUID");
      vendorForId = Bind<IdNumberFn>("SDL_GetJoystickVendorForID"); productForId = Bind<IdNumberFn>("SDL_GetJoystickProductForID");
      padTypeForId = Bind<TypeForIdFn>("SDL_GetGamepadTypeForID");
      openPad = Bind<OpenFn>("SDL_OpenGamepad"); closePad = Bind<CloseFn>("SDL_CloseGamepad");
      padAxis = Bind<PadAxisFn>("SDL_GetGamepadAxis"); padButton = Bind<PadButtonFn>("SDL_GetGamepadButton");
      flush = Bind<FlushFn>("SDL_FlushEvents");
      initSub = Bind<InitFn>("SDL_InitSubSystem");
      playbackDevices = Bind<AudioDevicesFn>("SDL_GetAudioPlaybackDevices"); recordingDevices = Bind<AudioDevicesFn>("SDL_GetAudioRecordingDevices");
      audioName = Bind<AudioNameFn>("SDL_GetAudioDeviceName");
      setHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
      if (init(0x2000u | 0x200u) == 0) { Error = "SDL_Init"; return false; }   // gamepad + joystick
      addMappings(db);
      ready = true;
      return true;
    } catch (Exception e) {
      Error = e.Message;
      return false;
    }
  }

  // The player's remaps, so the list shows what the games will see.
  public static void AddMapping(string mapping) { if (ready && !string.IsNullOrEmpty(mapping)) addMapping(mapping); }

  // SDL's current mapping of a controller (its database entry or the player's remap); "" when SDL has none.
  public static string MappingFor(Controller c) {
    if (!ready) return "";
    IntPtr p = mappingForGuid(guidForId((uint)c.Id));
    if (p == IntPtr.Zero) return "";
    string m = Marshal.PtrToStringAnsi(p);
    free(p);
    return m ?? "";
  }

  public static List<Controller> List() {
    if (Demo) return DemoPads();
    var list = new List<Controller>();
    if (!ready) return list;
    update();
    IntPtr ids = getJoysticks(out int count);
    for (int i = 0; i < count; ++i) {
      uint id = (uint)Marshal.ReadInt32(ids, i * 4);
      var guid = new StringBuilder(40);
      guidToString(guidForId(id), guid, guid.Capacity);
      list.Add(new Controller {
        Id = (int)id, Name = (Marshal.PtrToStringAnsi(nameForId(id)) ?? "Controller").Replace(",", " "),
        Guid = guid.ToString(), Gamepad = isGamepad(id) != 0, Wheel = typeForId(id) == 2,
        Vendor = vendorForId(id), Product = productForId(id), PadType = padTypeForId(id),
      });
    }
    if (ids != IntPtr.Zero) free(ids);
    return list;
  }

  // The sound outputs (recording: microphones) connected now, by the name the system gives them: the same names the
  // games' audio backends list (WASAPI / PulseAudio / Core Audio), which port_input_audio_is compares.
  public static List<string> AudioDevices(bool recording) {
    var list = new List<string>();
    if (Demo) {
      list.AddRange(recording ? new[] { "Microfone (Realtek(R) Audio)", "Headset Microphone (Xbox Wireless Headset)" }
                              : new[] { "Alto-falantes (Realtek(R) Audio)", "Headset Earphone (Xbox Wireless Headset)", "LG HDR 4K (NVIDIA High Definition Audio)" });
      return list;
    }
    if (!ready) return list;
    if (!audioReady) audioReady = initSub(0x10u) != 0;   // SDL_INIT_AUDIO, only now: it opens no device
    if (!audioReady) return list;
    IntPtr ids = (recording ? recordingDevices : playbackDevices)(out int count);
    for (int i = 0; i < count; ++i) {
      string name = Utf8(audioName((uint)Marshal.ReadInt32(ids, i * 4)));
      if (!string.IsNullOrEmpty(name) && !list.Contains(name)) list.Add(name);
    }
    if (ids != IntPtr.Zero) free(ids);
    return list;
  }

  static string Utf8(IntPtr p) {
    if (p == IntPtr.Zero) return null;
    int n = 0;
    while (Marshal.ReadByte(p, n) != 0) ++n;
    var bytes = new byte[n];
    Marshal.Copy(p, bytes, 0, n);
    return Encoding.UTF8.GetString(bytes);
  }

  // Once per frame before reading the Live controllers (nothing here reads SDL's event queue: it is emptied).
  public static void Update() {
    if (Demo || !ready) return;
    update();
    flush(0u, 0xFFFFFFFFu);
  }

  // One controller read live: its gamepad state (when SDL knows it) and its raw joystick.
  public sealed class Live : IDisposable {
    readonly IntPtr pad, stick;
    readonly Controller c;
    readonly DateTime born = DateTime.Now;
    public Live(Controller c) {
      this.c = c;
      if (Demo || !ready) return;
      if (c.Gamepad && !c.Wheel) pad = openPad((uint)c.Id);
      stick = open((uint)c.Id);
    }
    public PadState Read(PadState st) {
      if (Demo) { DemoState(c, (DateTime.Now - born).TotalSeconds, st); return st; }
      if (pad != IntPtr.Zero) {
        for (int a = 0; a < 6; ++a) st.Axes[a] = Math.Max(-1f, padAxis(pad, a) / 32767f);
        for (int b = 0; b < st.Buttons.Length; ++b) st.Buttons[b] = padButton(pad, b) != 0;
      }
      if (stick != IntPtr.Zero) {
        int na = Math.Min(16, axes(stick)), nb = Math.Min(32, buttons(stick)), nh = Math.Min(4, hats(stick));
        if (st.Raw.Length != na) st.Raw = new float[na];
        if (st.RawButtons.Length != nb) st.RawButtons = new bool[nb];
        if (st.Hats.Length != nh) st.Hats = new int[nh];
        for (int a = 0; a < na; ++a) st.Raw[a] = Math.Max(-1f, axis(stick, a) / 32767f);
        for (int b = 0; b < nb; ++b) st.RawButtons[b] = button(stick, b) != 0;
        for (int h = 0; h < nh; ++h) st.Hats[h] = hat(stick, h);
      }
      return st;
    }
    public void Dispose() {
      if (pad != IntPtr.Zero) closePad(pad);
      if (stick != IntPtr.Zero) close(stick);
    }
  }

  // Demo (PORT_PAD_DEMO=1): made-up controllers that move by themselves, to see and test the drawings without any.
  public static bool Demo = Environment.GetEnvironmentVariable("PORT_PAD_DEMO") == "1";

  static List<Controller> DemoPads() => new List<Controller> {
    new Controller { Id = 1, Name = "Xbox Series X Controller", Guid = "030000005e040000120b000000000000", Gamepad = true, Vendor = 0x045e, Product = 0x0b12, PadType = 3 },
    new Controller { Id = 2, Name = "DualSense Wireless Controller", Guid = "030000004c050000e60c000000000000", Gamepad = true, Vendor = 0x054c, Product = 0x0ce6, PadType = 6 },
    new Controller { Id = 3, Name = "Logitech G29 Driving Force Racing Wheel", Guid = "030000006d0400004fc2000000000000", Wheel = true, Vendor = 0x046d, Product = 0xc24f },
    new Controller { Id = 4, Name = "Nintendo Switch Pro Controller", Guid = "030000007e0500000920000000000000", Gamepad = true, Vendor = 0x057e, Product = 0x2009, PadType = 7 },
    new Controller { Id = 5, Name = "USB Joystick", Guid = "03000000790000000600000000000000", Vendor = 0x0079, Product = 0x0006 },
  };

  static void DemoState(Controller c, double t, PadState st) {
    float s1 = (float)Math.Sin(t * 1.3), c1 = (float)Math.Cos(t * 1.3), s2 = (float)Math.Sin(t * 0.8 + 1);
    int beat = (int)(t * 1.5);
    if (c.Wheel) {
      if (st.Raw.Length != 4) { st.Raw = new float[4]; st.RawButtons = new bool[25]; st.Hats = new int[1]; }
      st.Raw[0] = 0.55f * s2; st.Raw[1] = 1f; st.Raw[2] = 1f - 1.4f * Math.Max(0, (float)Math.Sin(t * 1.1)); st.Raw[3] = 1f - 1.2f * Math.Max(0, -(float)Math.Sin(t * 1.1));
      for (int b = 0; b < st.RawButtons.Length; ++b) st.RawButtons[b] = b == beat % 12;
      st.Hats[0] = beat % 5 == 2 ? 1 : 0;
      return;
    }
    if (!c.Gamepad) {
      if (st.Raw.Length != 4) { st.Raw = new float[4]; st.RawButtons = new bool[12]; st.Hats = new int[1]; }
      st.Raw[0] = s1; st.Raw[1] = c1; st.Raw[2] = s2 * 0.5f; st.Raw[3] = -1f;
      for (int b = 0; b < st.RawButtons.Length; ++b) st.RawButtons[b] = b == beat % 12;
      st.Hats[0] = beat % 3 == 0 ? 2 : 0;
      return;
    }
    st.Axes[0] = 0.8f * s1; st.Axes[1] = 0.8f * c1; st.Axes[2] = 0.6f * s2; st.Axes[3] = 0;
    st.Axes[4] = Math.Max(0, (float)Math.Sin(t * 0.9)); st.Axes[5] = 0.35f;
    for (int b = 0; b < st.Buttons.Length; ++b) st.Buttons[b] = false;
    int[] cycle = { PadButton.South, PadButton.East, PadButton.RightShoulder, PadButton.Up, PadButton.North, PadButton.Start, PadButton.West };
    st.Buttons[cycle[(beat + c.Id) % cycle.Length]] = true;
  }

  // Watches one controller for the next input pressed (Poll repeatedly; null until one comes).
  public sealed class Capture : IDisposable {
    readonly IntPtr stick;
    readonly short[] rest;
    public Capture(Controller c) {
      stick = ready ? open((uint)c.Id) : IntPtr.Zero;
      rest = new short[stick == IntPtr.Zero ? 0 : axes(stick)];
      if (stick != IntPtr.Zero) { update(); for (int a = 0; a < rest.Length; ++a) rest[a] = axis(stick, a); }
    }
    public bool Ok => stick != IntPtr.Zero;
    public RawInput Poll() {
      if (stick == IntPtr.Zero) return null;
      update();
      for (int b = 0; b < buttons(stick); ++b)
        if (button(stick, b) != 0) return new RawInput { Source = "b" + b, Text = L.T("botão ", "button ") + b };
      for (int h = 0; h < hats(stick); ++h) {
        int v = hat(stick, h);
        foreach (int bit in new[] { 1, 2, 4, 8 })
          if ((v & bit) != 0) return new RawInput { Source = "h" + h + "." + bit, Text = L.T("direcional ", "hat ") + h + "." + bit };
      }
      for (int a = 0; a < rest.Length; ++a) {
        int now = axis(stick, a), delta = now - rest[a];
        if (Math.Abs(delta) < 16000) continue;
        // An axis resting at an end (a trigger, a pedal) moves the whole range one way: the full axis. One resting in
        // the middle (a stick) is taken by the half that moved.
        bool atEnd = Math.Abs((int)rest[a]) > 24000;
        string src = atEnd ? "a" + a : (delta > 0 ? "+a" : "-a") + a;
        return new RawInput { Source = src, Text = L.T("eixo ", "axis ") + (atEnd ? "" : delta > 0 ? "+" : "-") + a };
      }
      return null;
    }
    public void Dispose() { if (stick != IntPtr.Zero) close(stick); }
  }
}

// A remap of one controller: SDL mapping fields (target:source), read from and written to its mapping string.
sealed class Remap {
  // SDL's names for the pad's inputs, in the order the page lists them.
  public static readonly string[] Targets = {
    "a", "b", "x", "y", "leftshoulder", "rightshoulder", "lefttrigger", "righttrigger", "back", "start", "guide",
    "leftstick", "rightstick", "dpup", "dpdown", "dpleft", "dpright", "leftx", "lefty", "rightx", "righty" };
  public static string Label(string target) {
    switch (target) {
      case "a": return L.T("A (Cruz)", "A (Cross)");
      case "b": return L.T("B (Círculo)", "B (Circle)");
      case "x": return L.T("X (Quadrado)", "X (Square)");
      case "y": return L.T("Y (Triângulo)", "Y (Triangle)");
      case "leftshoulder": return "LB / L1";
      case "rightshoulder": return "RB / R1";
      case "lefttrigger": return "LT / L2";
      case "righttrigger": return "RT / R2";
      case "back": return "Back / Select";
      case "start": return "Start";
      case "guide": return "Guide / Home";
      case "leftstick": return L.T("Clique analógico esq. (L3)", "Left stick click (L3)");
      case "rightstick": return L.T("Clique analógico dir. (R3)", "Right stick click (R3)");
      case "dpup": return L.T("Direcional cima", "D-pad up");
      case "dpdown": return L.T("Direcional baixo", "D-pad down");
      case "dpleft": return L.T("Direcional esquerda", "D-pad left");
      case "dpright": return L.T("Direcional direita", "D-pad right");
      case "leftx": return L.T("Analógico esq. horizontal", "Left stick horizontal");
      case "lefty": return L.T("Analógico esq. vertical", "Left stick vertical");
      case "rightx": return L.T("Analógico dir. horizontal", "Right stick horizontal");
      case "righty": return L.T("Analógico dir. vertical", "Right stick vertical");
    }
    return target;
  }

  public readonly Dictionary<string, string> Fields = new Dictionary<string, string>();

  public static Remap Parse(string mapping) {
    var r = new Remap();
    if (string.IsNullOrEmpty(mapping)) return r;
    var parts = mapping.Split(',');
    for (int i = 2; i < parts.Length; ++i) {
      int colon = parts[i].IndexOf(':');
      if (colon > 0) r.Fields[parts[i].Substring(0, colon)] = parts[i].Substring(colon + 1);
    }
    r.Fields.Remove("platform");
    return r;
  }

  // An axis target taken from a half axis keeps the whole axis (a stick moved one way is that axis).
  public void Set(string target, RawInput input) {
    string source = input.Source;
    if ((target.EndsWith("x") || target.EndsWith("y")) && target.Length > 1 && (source.StartsWith("+") || source.StartsWith("-")))
      source = source.Substring(1);
    Fields[target] = source;
  }

  public string ToMapping(Controller c) =>
      c.Guid + "," + c.Name + "," + string.Join(",", Targets.Where(t => Fields.ContainsKey(t)).Select(t => t + ":" + Fields[t])) +
      ",platform:" + (OS.Windows ? "Windows" : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "Mac OS X" : "Linux") + ",";
}

}
