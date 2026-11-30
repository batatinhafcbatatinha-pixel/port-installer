// Audio interfaces (ASIO) for the Controllers page: the drivers installed (HKLM\SOFTWARE\ASIO, both widths) and, for
// one, its input and output channels by name, its rate and buffer sizes, and its own control panel. Read the way
// port_input opens them in a game (port_input.h, "audio interfaces"): the driver's COM object by its CLSID, called
// through IASIO's table, on a thread of its own, and released at once so the game finds the interface free.
// [asio] in input.ini holds the choice (AsioSettings).
#pragma warning disable CA1416   // the registry and the STA thread are reached only when OS.Windows
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PortLauncher {

static class AsioDrivers {
  public sealed class Driver {
    public string Name;
    public Guid Clsid;
    public bool Has64, Has32;   // a 64-bit game needs the 64-bit driver, a 32-bit one the 32-bit driver
  }

  public sealed class Info {
    public string Error;                       // null when it opened
    public List<string> Inputs = new List<string>(), Outputs = new List<string>();
    public int Rate, MinBuffer, MaxBuffer, PreferredBuffer, Granularity;
  }

  // Test aid: PORT_ASIO_DEMO=1 shows two made-up interfaces (screenshots on a PC without one).
  static readonly bool Demo = Environment.GetEnvironmentVariable("PORT_ASIO_DEMO") == "1";

  public static List<Driver> List() {
    var found = new Dictionary<string, Driver>(StringComparer.OrdinalIgnoreCase);
    if (Demo) return new List<Driver> { new Driver { Name = "Focusrite USB ASIO", Has64 = true, Has32 = true }, new Driver { Name = "ASIO4ALL v2", Has64 = true } };
    if (!OS.Windows) return new List<Driver>();
    foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 }) {
      try {
        using (var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, view))
        using (var root = hklm.OpenSubKey(@"SOFTWARE\ASIO")) {
          if (root == null) continue;
          foreach (string name in root.GetSubKeyNames()) {
            using (var k = root.OpenSubKey(name)) {
              if (!(k?.GetValue("CLSID") is string s) || !Guid.TryParse(s.Trim(), out Guid g)) continue;
              if (!found.TryGetValue(name, out var d)) found[name] = d = new Driver { Name = name, Clsid = g };
              if (view == Microsoft.Win32.RegistryView.Registry64) d.Has64 = true; else d.Has32 = true;
            }
          }
        }
      } catch (Exception) { }
    }
    return found.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
  }

  // ---- IASIO through its table (the launcher is 64-bit: one calling convention; ThisCall covers a 32-bit build)
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint ReleaseFn(IntPtr self);
  [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int InitFn(IntPtr self, IntPtr sys);
  [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate void TextFn(IntPtr self, byte[] text);
  [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int ChannelsFn(IntPtr self, out int ins, out int outs);
  [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int BufferSizeFn(IntPtr self, out int min, out int max, out int pref, out int gran);
  [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int RateFn(IntPtr self, out double rate);
  [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int ChannelInfoFn(IntPtr self, ref ChannelInfo info);
  [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int NoArgFn(IntPtr self);

  [StructLayout(LayoutKind.Sequential)]
  struct ChannelInfo {
    public int Channel, IsInput, IsActive, Group, Type;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Name;
  }

  [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr obj);
  [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();

  static T Slot<T>(IntPtr obj, int index) where T : class {
    IntPtr table = Marshal.ReadIntPtr(obj);
    return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, index * IntPtr.Size), typeof(T)) as T;
  }

  static string CText(byte[] b) {
    int n = Array.IndexOf(b, (byte)0);
    return Encoding.Default.GetString(b, 0, n < 0 ? b.Length : n).Trim();
  }

  // Runs work on a single-threaded-apartment thread with the driver created and started (init); null on failure.
  static string WithDriver(Driver d, Action<IntPtr> work, int timeoutMs = 8000) {
    string error = null;
    var t = new Thread(() => {
      IntPtr obj = IntPtr.Zero;
      try {
        Guid clsid = d.Clsid;
        if (CoCreateInstance(ref clsid, IntPtr.Zero, 1 /* CLSCTX_INPROC_SERVER */, ref clsid, out obj) != 0 || obj == IntPtr.Zero) {
          error = Environment.Is64BitProcess && !d.Has64 ? "32-bit" : "load";
          return;
        }
        if (Slot<InitFn>(obj, 3)(obj, GetDesktopWindow()) == 0) {
          var why = new byte[128];
          Slot<TextFn>(obj, 6)(obj, why);
          error = "init:" + CText(why);
          return;
        }
        work(obj);
      } catch (Exception e) {
        error = "crash:" + e.Message;
      } finally {
        if (obj != IntPtr.Zero) try { Slot<ReleaseFn>(obj, 2)(obj); } catch (Exception) { }
      }
    }) { IsBackground = true, Name = "ASIO probe" };
    if (OS.Windows) t.SetApartmentState(ApartmentState.STA);
    t.Start();
    if (!t.Join(timeoutMs)) return "timeout";
    return error;
  }

  // The driver's channels and sizes; Info.Error says why when it did not open ("32-bit", "load", "init:...",
  // "timeout" — another program may hold it).
  public static Info Probe(Driver d) {
    var info = new Info();
    if (Demo && d != null) {
      Thread.Sleep(300);
      info.Rate = 48000; info.MinBuffer = 16; info.MaxBuffer = 1024; info.PreferredBuffer = 128; info.Granularity = -1;
      info.Inputs.AddRange(new[] { "Analogue 1", "Analogue 2" });
      info.Outputs.AddRange(new[] { "Output 1", "Output 2", "Output 3", "Output 4" });
      return info;
    }
    if (d == null || !OS.Windows) { info.Error = "none"; return info; }
    info.Error = WithDriver(d, obj => {
      Slot<ChannelsFn>(obj, 9)(obj, out int ins, out int outs);
      Slot<BufferSizeFn>(obj, 11)(obj, out info.MinBuffer, out info.MaxBuffer, out info.PreferredBuffer, out info.Granularity);
      Slot<RateFn>(obj, 13)(obj, out double rate);
      info.Rate = (int)Math.Round(rate);
      var chInfo = Slot<ChannelInfoFn>(obj, 18);
      for (int k = 0; k < 2; k++) {
        int n = Math.Min(k == 0 ? ins : outs, 64);
        for (int c = 0; c < n; c++) {
          var ci = new ChannelInfo { Channel = c, IsInput = k == 0 ? 1 : 0, Name = new byte[32] };
          string name = chInfo(obj, ref ci) == 0 ? CText(ci.Name) : "";
          (k == 0 ? info.Inputs : info.Outputs).Add(name);
        }
      }
    });
    return info;
  }

  // The interface's own settings window (its maker's buffer size, input gain, direct monitoring...).
  public static string ControlPanel(Driver d) =>
      d == null ? "none" : WithDriver(d, obj => Slot<NoArgFn>(obj, 21)(obj), 600000);

  // Buffer sizes the driver takes, for a list: its granularity, from min to max (at most a dozen).
  public static List<int> BufferSizes(Info i) {
    var list = new List<int>();
    if (i == null || i.MinBuffer <= 0 || i.MaxBuffer < i.MinBuffer) return list;
    if (i.Granularity == -1) { for (int s = i.MinBuffer; s <= i.MaxBuffer && list.Count < 12; s *= 2) list.Add(s); }
    else if (i.Granularity > 0) {
      foreach (int s in new[] { 16, 32, 48, 64, 96, 128, 192, 256, 384, 512, 768, 1024, 2048 })
        if (s >= i.MinBuffer && s <= i.MaxBuffer && (s - i.MinBuffer) % i.Granularity == 0) list.Add(s);
      if (!list.Contains(i.PreferredBuffer) && i.PreferredBuffer > 0) list.Add(i.PreferredBuffer);
      list.Sort();
    } else if (i.PreferredBuffer > 0) list.Add(i.PreferredBuffer);
    return list;
  }
}

// [asio] of input.ini: the interface the games open, its channels and buffer (port_input_asio_start reads it, the game's
// own file over the global one, key by key).
static class AsioSettings {
  public const string Section = "asio";
  public static string Get(string key, string gameDir, string def) {
    string v = gameDir != null ? Ini.GetText(InputSettings.GameFile(gameDir), Section, key) : "";
    if (string.IsNullOrEmpty(v)) v = Ini.GetText(InputSettings.GlobalFile, Section, key);
    return string.IsNullOrEmpty(v) ? def : v;
  }
  public static int GetInt(string key, string gameDir, int def) =>
      int.TryParse(Get(key, gameDir, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : def;
  // Only the scope's own value (a game's file: "" when it follows the general one).
  public static string Own(string key, string gameDir) =>
      Ini.GetText(gameDir != null ? InputSettings.GameFile(gameDir) : InputSettings.GlobalFile, Section, key);
  public static void Put(string key, string value, string gameDir) {
    string file = gameDir != null ? InputSettings.GameFile(gameDir) : InputSettings.GlobalFile;
    Directory.CreateDirectory(Path.GetDirectoryName(file));
    Ini.PutText(file, Section, key, value ?? "");
  }
  public static void Put(string key, int value, string gameDir) => Put(key, value.ToString(CultureInfo.InvariantCulture), gameDir);
}
}
