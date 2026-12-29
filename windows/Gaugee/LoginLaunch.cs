using Microsoft.Win32;

namespace Gaugee;

/// <summary>Lancement à l'ouverture de session, via la clé Run de l'utilisateur.</summary>
static class LoginLaunch
{
    public const string TrayArgument = "--tray"; // démarre sans ouvrir la fenêtre
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // shortcut: ignore une désactivation faite dans le Gestionnaire des tâches, à lire dans StartupApproved si cela prête à confusion
    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Gaugee") is not null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("Gaugee", $"\"{Environment.ProcessPath}\" {TrayArgument}");
            else key.DeleteValue("Gaugee", false);
        }
    }
}
