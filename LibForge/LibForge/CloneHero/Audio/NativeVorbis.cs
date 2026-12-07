using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LibForge.CloneHero.Audio
{
  /// <summary>
  /// P/Invoke wrapper for LibForgeVorbis.dll (native libvorbis, see Dependencies/LibForgeVorbis).
  /// The DLL for the current process architecture is loaded from an x64\ or x86\ folder
  /// next to the program. If it can't be loaded, <see cref="IsAvailable"/> is false and
  /// callers fall back to the managed encoder.
  /// </summary>
  static class NativeVorbis
  {
    const string Dll = "LibForgeVorbis.dll";

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibrary(string path);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int lfv_version();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr lfv_create(int channels, int rate, float quality, int serial);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int lfv_write(IntPtr enc, float[] interleaved, int frames);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int lfv_page(IntPtr enc, int force,
      out IntPtr header, out int headerLen, out IntPtr body, out int bodyLen, out long granule);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void lfv_destroy(IntPtr enc);

    static readonly object loadLock = new object();
    static bool? available;
    static string loadError;

    public static string LoadError => loadError;

    public static bool IsAvailable
    {
      get
      {
        lock (loadLock)
        {
          if (available.HasValue) return available.Value;
          try
          {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var arch = Environment.Is64BitProcess ? "x64" : "x86";
            var path = Path.Combine(Path.Combine(baseDir, arch), Dll);
            // Preload the right architecture; [DllImport] then binds to the already-loaded module.
            if (File.Exists(path) && LoadLibrary(path) == IntPtr.Zero)
              throw new DllNotFoundException($"{path} could not be loaded (error {Marshal.GetLastWin32Error()})");
            available = lfv_version() == 1;
            if (!available.Value) loadError = "unexpected LibForgeVorbis.dll version";
          }
          catch (Exception e) when (e is DllNotFoundException || e is BadImageFormatException || e is EntryPointNotFoundException)
          {
            available = false;
            loadError = e.Message;
          }
          return available.Value;
        }
      }
    }
  }
}
