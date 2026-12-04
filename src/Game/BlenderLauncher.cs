using System.Diagnostics;

namespace ModCloset2.Game;

/// <summary>
/// Finds Blender and starts it with a script (plan phase 4): the path set with "/closet2 blender", else the usual
/// places it is installed to (blender.org's installer, the Microsoft Store's, Steam's), the newest version first.
/// </summary>
public static class BlenderLauncher
{
    /// <summary> blender.exe, or null when it is not found. </summary>
    public static string? Find(string configured)
    {
        if (configured.Length > 0)
            return File.Exists(configured) ? configured : null;

        var places = new List<string>();
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            if (root.Length == 0)
                continue;
            var foundation = Path.Combine(root, "Blender Foundation");
            if (Directory.Exists(foundation))
                places.AddRange(Directory.EnumerateDirectories(foundation).OrderByDescending(VersionOf).Select(d => Path.Combine(d, "blender.exe")));
            places.Add(Path.Combine(root, "Steam", "steamapps", "common", "Blender", "blender.exe"));
        }

        var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "blender.exe");
        places.Add(apps);
        return places.FirstOrDefault(File.Exists);
    }

    private static Version VersionOf(string dir)
    {
        var digits = new string(Path.GetFileName(dir).Where(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        return Version.TryParse(digits.Contains('.') ? digits : digits + ".0", out var v) ? v : new Version(0, 0);
    }

    /// <summary> Starts Blender with the script; "" when it started, else a sentence for the user. </summary>
    public static string Launch(string configured, string script)
    {
        if (Find(configured) is not { } exe)
            return configured.Length > 0
                ? Loc.T("Blender was not found where you set it. Type /closet2 blender followed by the path of blender.exe to set it again.")
                : Loc.T("Blender was not found. Install it from blender.org, or type /closet2 blender followed by the path of blender.exe.");
        try
        {
            var info = new ProcessStartInfo(exe)
            {
                UseShellExecute  = false,
                WorkingDirectory = Path.GetDirectoryName(script) ?? string.Empty,
            };
            info.ArgumentList.Add("--python");
            info.ArgumentList.Add(script);
            using var p = Process.Start(info);
            return p is null ? Loc.T("Blender could not be started.") : string.Empty;
        }
        catch (Exception)
        {
            return Loc.T("Blender could not be started.");
        }
    }
}
