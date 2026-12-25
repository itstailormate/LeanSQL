using System.IO;
using LeanSQL.Models;

namespace LeanSQL.Services;

/// <summary>
/// Favourite connections (favourites.json, without passwords). <see cref="CredentialStore"/> keeps the passwords. Each change reads the
/// file again first. Thus, two windows of LeanSQL keep the favourites of each other, and a file that the app cannot read stays safe.
/// </summary>
public sealed class FavouritesStore
{
    private const string FileName = "favourites.json";

    private readonly JsonFile<List<ConnectionProfile>> _file;
    private readonly Action<Guid, string, string> _savePassword;
    private readonly Action<Guid> _deletePassword;
    private List<ConnectionProfile> _items = new();

    public FavouritesStore() : this(null, CredentialStore.Save, CredentialStore.Delete) { }

    /// <summary>For tests: the folder of the file, and the location of the passwords.</summary>
    internal FavouritesStore(string? folder, Action<Guid, string, string> savePassword, Action<Guid> deletePassword)
    {
        (_file, _savePassword, _deletePassword) = (new(FileName, folder), savePassword, deletePassword);
        try
        {
            _items = _file.Load().Value;
        }
        catch (Exception ex) when (AppFile.IsProblem(ex))
        {
            // The main window must open. The next change reads the file again, so this empty list never replaces the file.
        }
    }

    public IReadOnlyList<ConnectionProfile> Items => _items;

    /// <summary>Saves a favourite and its password (or removes an old password) in one step.</summary>
    /// <exception cref="IOException">The app cannot read or write the file. Then nothing changes, also not the password.</exception>
    public void Upsert(ConnectionProfile profile, string? password)
    {
        var before = _file.Load().Value;
        var items = before.ToList();
        var i = items.FindIndex(p => p.Id == profile.Id);
        if (i >= 0) items[i] = profile; else items.Add(profile);
        _file.Save(items); // before the password: this step can fail, and then the old password must stay

        if (profile.RememberPassword && password != null)
        {
            try
            {
                _savePassword(profile.Id, profile.UserName, password);
            }
            catch
            {
                _file.Save(before); // the caller tells the user that the favourite was not saved
                throw;
            }
        }
        else
        {
            _deletePassword(profile.Id);
        }
        _items = items;
    }

    /// <exception cref="IOException">The app cannot read or write the file. Then nothing changes, also not the password.</exception>
    public void Remove(ConnectionProfile profile)
    {
        var items = _file.Load().Value;
        items.RemoveAll(p => p.Id == profile.Id);
        _file.Save(items);
        _deletePassword(profile.Id);
        _items = items;
    }

    /// <summary>Deletes all favourites. <see cref="CredentialStore.DeleteAll"/> deletes their passwords.</summary>
    public void Clear()
    {
        _file.Delete();
        _items.Clear();
    }

    /// <summary>The saved password of a favourite, if it has one.</summary>
    public static string? SavedPassword(ConnectionProfile profile) =>
        profile.NeedsPassword && profile.RememberPassword ? CredentialStore.Load(profile.Id) : null;
}
