using System.IO;

namespace LeanSQL.Services;

/// <summary>
/// The location of the data of the app. With the start option <c>--test-data folder</c>, the app uses that folder and its own names in
/// Windows Credential Manager. Thus, a test never reads or changes the real favourites, settings, history and passwords.
/// </summary>
internal sealed record DataLocation(string Folder, string DocumentationFolder, string PasswordPrefix)
{
    private const string Option = "--test-data";

    public static DataLocation Current { get; } = From(Environment.GetCommandLineArgs());

    /// <exception cref="ArgumentException">The option has no full path. The app must not start with the real data then.</exception>
    public static DataLocation From(IReadOnlyList<string> args)
    {
        var i = args.ToList().IndexOf(Option);
        if (i < 0)
            return new DataLocation(Real(Environment.SpecialFolder.ApplicationData), Real(Environment.SpecialFolder.LocalApplicationData), "LeanSQL:");
        var folder = i + 1 < args.Count ? args[i + 1] : "";
        if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException($"{Option} needs the full path of a folder.");
        return new DataLocation(folder, folder, "LeanSQL-Test:");
    }

    private static string Real(Environment.SpecialFolder parent) => Path.Combine(Environment.GetFolderPath(parent), "LeanSQL");
}
