using LeanSQL.Models;

namespace LeanSQL.Services;

/// <summary>Favourite connections (favourites.json, without passwords). <see cref="CredentialStore"/> keeps the passwords.</summary>
public sealed class FavouritesStore
{
    private const string FileName = "favourites.json";

    private readonly List<ConnectionProfile> _items = AppData.Load<List<ConnectionProfile>>(FileName);

    public IReadOnlyList<ConnectionProfile> Items => _items;

    /// <summary>Saves a favourite and its password (or removes an old password) in one step.</summary>
    public void Upsert(ConnectionProfile profile, string? password)
    {
        if (profile.RememberPassword && password != null) CredentialStore.Save(profile.Id, profile.UserName, password);
        else CredentialStore.Delete(profile.Id);

        var i = _items.FindIndex(p => p.Id == profile.Id);
        if (i >= 0) _items[i] = profile; else _items.Add(profile);
        AppData.Save(FileName, _items);
    }

    public void Remove(ConnectionProfile profile)
    {
        _items.RemoveAll(p => p.Id == profile.Id);
        CredentialStore.Delete(profile.Id);
        AppData.Save(FileName, _items);
    }

    /// <summary>Deletes all favourites. <see cref="CredentialStore.DeleteAll"/> deletes their passwords.</summary>
    public void Clear()
    {
        AppData.Delete(FileName);
        _items.Clear();
    }

    /// <summary>The saved password of a favourite, if it has one.</summary>
    public static string? SavedPassword(ConnectionProfile profile) =>
        profile.NeedsPassword && profile.RememberPassword ? CredentialStore.Load(profile.Id) : null;
}
