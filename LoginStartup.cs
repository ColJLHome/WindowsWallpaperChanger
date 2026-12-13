using Microsoft.Win32;

namespace WallpaperChanger;

// This entry belongs to the signed-in user and never requires administrator access.
internal sealed class LoginStartup
{
    internal const string ValueName = "WallpaperChanger";
    private readonly string registryPath;
    private readonly string command;

    public LoginStartup(string registryPath = @"Software\Microsoft\Windows\CurrentVersion\Run", string? command = null)
    {
        this.registryPath = registryPath;
        this.command = command ?? BuildCommand(Environment.ProcessPath
            ?? throw new InvalidOperationException("Windows could not find this application's executable."),
            Environment.GetCommandLineArgs().FirstOrDefault());
    }

    internal static string BuildCommand(string executable, string? assembly)
    {
        var command = $"\"{executable}\"";
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(assembly)) throw new InvalidOperationException("Could not find the application DLL for startup.");
            // When launched through dotnet, the first managed argument names the
            // DLL. A single-file executable needs only its process path.
            command += $" \"{Path.GetFullPath(assembly)}\"";
        }
        return command + " --startup";
    }

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(registryPath);
            return string.Equals(key?.GetValue(ValueName) as string, command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            // Windows documents a 260-character limit for Run command lines.
            if (command.Length > 260)
                throw new InvalidOperationException("The application path is too long for Windows login startup. Move the app to a shorter path, then enable it again.");
            using var key = Registry.CurrentUser.CreateSubKey(registryPath, writable: true);
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(registryPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
