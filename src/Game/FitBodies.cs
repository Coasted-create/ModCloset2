using Dalamud.Plugin.Services;
using ModCloset2.Core;

namespace ModCloset2.Game;

/// <summary>
/// The body the player wears, for the fit check: Penumbra says which file the player's collection uses for each model of
/// the bare body (a body mod's, or the game's own), and that file is read. Asked from the checker's thread; Penumbra is
/// asked on the framework thread. Never throws.
/// </summary>
public sealed class FitBodies : IDisposable
{
    private readonly Ipc _ipc;
    private readonly IFramework _framework;
    private readonly IGameFiles _game;
    private readonly Func<string, string?> _modName;
    private int _stamp;

    /// <param name="modName"> A mod's directory name → its name in the library, or null. </param>
    public FitBodies(Ipc ipc, IFramework framework, IGameFiles game, Func<string, string?> modName)
    {
        _ipc       = ipc;
        _framework = framework;
        _game      = game;
        _modName   = modName;
        _ipc.Redrawn     += OnRedrawn;
        _ipc.ModsChanged += OnModsChanged;
    }

    /// <summary> Changes when the body the player wears may have changed (the player redrawn, mods added or removed). </summary>
    public int Stamp
        => Volatile.Read(ref _stamp);

    private void OnRedrawn(int index)
    {
        if (index == 0)
            Interlocked.Increment(ref _stamp);
    }

    private void OnModsChanged()
        => Interlocked.Increment(ref _stamp);

    /// <summary> The bytes of the file the player uses for a game path, and the name of the mod it comes from ("" for the game's). </summary>
    public (byte[] Bytes, string Mod)? Read(string gamePath)
    {
        try
        {
            // Penumbra and the library are asked on the framework thread
            var task = _framework.RunOnFrameworkThread(() =>
            {
                var r = _ipc.ResolvePlayerPath(gamePath);
                return (Resolved: r, Mod: r is { Length: > 0 } && Path.IsPathRooted(r) ? ModOf(r, _ipc.ModDirectory()) : string.Empty);
            });
            if (!task.Wait(TimeSpan.FromSeconds(5)))
                return null;
            var (resolved, mod) = task.Result;
            if (resolved is { Length: > 0 } && Path.IsPathRooted(resolved) && File.Exists(resolved))
            {
                using var stream = new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > 64L << 20)
                    return null;
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return (bytes, mod);
            }

            // the game's own file (Penumbra answers with the game path itself), or a swap to another game path
            var path = resolved is { Length: > 0 } && !Path.IsPathRooted(resolved) ? resolved : gamePath;
            return _game.Read(path) is { } own ? (own, string.Empty) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string ModOf(string file, string root)
    {
        if (root.Length == 0)
            return string.Empty;
        var full = Path.GetFullPath(file);
        var top  = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(top, StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        var rest = full[top.Length..];
        var cut  = rest.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
        var dir  = cut > 0 ? rest[..cut] : rest;
        return _modName(dir) ?? dir;
    }

    public void Dispose()
    {
        _ipc.Redrawn     -= OnRedrawn;
        _ipc.ModsChanged -= OnModsChanged;
    }
}
