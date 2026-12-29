using System.Security.Cryptography;
using System.Text;

namespace XtremeAgentDeck.Core.Settings;

/// <summary>
/// The app's own data folder: settings, scopes, the archive, paired devices. One per user by default; a second
/// copy of the app on the same machine (a companion beside its host, for a demo) can be given a folder of its own.
/// </summary>
public static class AppData
{
    private static string? _folder;

    /// <summary>The folder; created on first use.</summary>
    public static string Folder
    {
        get
        {
            var folder = _folder ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
                "XtremeAgentDeck");
            return folder;
        }
    }

    /// <summary>True when the folder was set with <see cref="UseFolder"/>.</summary>
    public static bool IsCustom => _folder is not null;

    /// <summary>Uses another folder for everything the app keeps.</summary>
    public static void UseFolder(string folder) => _folder = Path.GetFullPath(folder);

    /// <summary>A file in the folder.</summary>
    public static string PathOf(string fileName) => Path.Combine(Folder, fileName);

    /// <summary>
    /// A name for a secret that belongs to this data folder, so two copies of the app on one machine keep their keys
    /// apart. The default folder keeps the plain name.
    /// </summary>
    public static string SecretName(string name) => IsCustom ? SecretName(name, Folder) : name;

    /// <summary>The name a copy with this data folder gives the secret.</summary>
    public static string SecretName(string name, string folder) =>
        $"{name}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToLowerInvariant())))[..8].ToLowerInvariant()}";
}
