using System.IO;
using System.Reflection;
using System.Text;
using MaiDeck.Services;

namespace MaiDeck.Helpers;

/// <summary>
/// Resources used only by the optional single-file build: all JP 1.71 official jackets,
/// the default custom-chart cover and the bundled MuConvert converter (extracted into the
/// program data dir on first run because it is a separate LGPL executable).
/// </summary>
public static class Embedded
{
    private static readonly Assembly Asm = Assembly.GetExecutingAssembly();
    private static readonly Dictionary<string, string> ByFullName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> ByFileName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Lock = new();
    private static byte[]? _defaultCover;

    static Embedded()
    {
        foreach (var n in Asm.GetManifestResourceNames())
        {
            var norm = n.Replace('\\', '/');
            ByFullName[norm] = n;
            var fn = norm.Contains('/') ? norm[(norm.LastIndexOf('/') + 1)..] : norm;
            ByFileName.TryAdd(fn, n);
        }
    }

    private static byte[]? Read(string fullName)
    {
        if (!ByFullName.TryGetValue(fullName, out var actual) && !ByFileName.TryGetValue(fullName, out actual)) return null;
        try
        {
            using var s = Asm.GetManifestResourceStream(actual);
            if (s is null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    public static byte[]? Jacket(int musicId)
    {
        return Read($"jackets/{musicId:000000}.jpg");
    }

    public static byte[] DefaultCover
    {
        get
        {
            if (_defaultCover is { Length: > 0 }) return _defaultCover;
            var data = Read("default_cover.png");
            if (data is null || data.Length == 0)
            {
                try { data = ImportAssets.FallbackCoverPng(); }
                catch { data = Array.Empty<byte>(); }
            }
            _defaultCover = data;
            return data;
        }
    }

    /// <summary>Extract the bundled MuConvert.exe (and license) to &lt;program data&gt;\tools (single-file build only).</summary>
    public static string EnsureConverter(GamePaths paths)
    {
        lock (Lock)
        {
            var target = Path.Combine(paths.DataDir, "tools", "MuConvert.exe");
            try
            {
                var embeddedExe = Read("MuConvert.exe");
                if (embeddedExe is { Length: > 1000 })
                {
                    var needWrite = true;
                    try
                    {
                        if (File.Exists(target) && new FileInfo(target).Length == embeddedExe.Length) needWrite = false;
                    }
                    catch
                    {
                        needWrite = true;
                    }
                    if (needWrite)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        var tmp = target + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
                        File.WriteAllBytes(tmp, embeddedExe);
                        File.Move(tmp, target, overwrite: true);
                    }
                    try
                    {
                        var lic = Read("MuConvert.LICENSE");
                        if (lic is not null) File.WriteAllBytes(Path.Combine(paths.DataDir, "tools", "MuConvert.LICENSE"), lic);
                        var notice = Read("MuConvert.NOTICE.txt");
                        if (notice is not null) File.WriteAllBytes(Path.Combine(paths.DataDir, "tools", "MuConvert.NOTICE.txt"), notice);
                    }
                    catch
                    {
                        // optional
                    }
                    return target;
                }
            }
            catch
            {
                // fall through to the external copy (if present next to the exe / in the source tree)
            }
            return paths.ConverterPath;
        }
    }
}
