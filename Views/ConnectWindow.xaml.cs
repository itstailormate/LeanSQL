using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeanSQL.Models;
using LeanSQL.Services;
using LeanSQL.Services.Organizer;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Views;

public partial class ConnectWindow : Window
{
    private readonly FavouritesStore _store;
    private Guid? _editingId;          // set if the form contains a favourite
    private ConnectionProfile? _replacement; // the user agreed that it replaces the favourite in the form
    private CancellationTokenSource? _cts;
    private string _typedUser = "";

    /// <summary>The connected server, if the dialog closes with OK.</summary>
    public ServerSession? Session { get; private set; }

    /// <summary>The server is already connected with that login. <see cref="Session"/> is the open session. The app did not open a new one.</summary>
    public bool Reused { get; private set; }

    /// <summary>The database of the favourite or the form. It has a value only if <see cref="Reused"/> is true.</summary>
    public string RequestedDatabase { get; private set; } = "";

    private readonly IReadOnlyCollection<ServerSession> _open;

    /// <param name="open">The connections that are already open. A new connection to one of them uses it again.</param>
    /// <param name="server">From the Table Organizer: selects the first favourite for this server, or fills in the server box.</param>
    public ConnectWindow(FavouritesStore store, IReadOnlyCollection<ServerSession> open, string? server = null)
    {
        InitializeComponent();
        Theme.Attach(this);
        _store = store;
        _open = open;
        RefreshFavourites();
        UpdateAuthFields();
        if (server != null)
        {
            var favourite = _store.Items.FirstOrDefault(p => OrganizerRules.SameServer(p.Server, server));
            if (favourite != null) FavouritesList.SelectedItem = favourite; // loads it into the form
            else ServerBox.Text = server;
        }
        Loaded += (_, _) =>
        {
            if (FavouritesList.Items.Count > 0) FavouritesList.Focus();
            else ServerBox.Focus();
        };
    }

    private bool Busy => _cts != null;

    // ───────────────────────────── favourites ─────────────────────────────

    private void RefreshFavourites()
    {
        FavouritesList.ItemsSource = _store.Items.ToList();
        var any = _store.Items.Count > 0;
        FavouritesList.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        NoFavouritesText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Favourites_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FavouritesList.SelectedItem is ConnectionProfile p && !Busy) LoadIntoForm(p);
    }

    private async void Favourites_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(FavouritesList, d) is ListBoxItem { DataContext: ConnectionProfile p })
            await ConnectFavouriteAsync(p);
    }

    private async void FavConnect_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ConnectionProfile p)
            await ConnectFavouriteAsync(p);
    }

    private void FavRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ConnectionProfile p) return;
        if (!ThemedDialog.Confirm(this, DialogKind.Question, $"Remove “{p.DisplayName}” from favourites?",
                "Its saved password is deleted from Windows Credential Manager too.", "Remove"))
            return;

        try
        {
            _store.Remove(p);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ThemedDialog.Notify(this, DialogKind.Warning, "The favourite wasn't removed", ex.Message);
            return;
        }
        if (_editingId == p.Id) ClearForm();
        RefreshFavourites();
    }

    private async Task ConnectFavouriteAsync(ConnectionProfile favourite)
    {
        if (Busy) return;
        var p = favourite.Clone();
        string? password = null;

        if (p.NeedsPassword)
        {
            password = FavouritesStore.SavedPassword(p);
            if (password == null)
            {
                LoadIntoForm(p);
                ShowError("Enter the password for this favourite, then press Connect.");
                PasswordBox.Focus();
                return;
            }
        }

        if (!await TryConnectAsync(p, password, saveFavourite: false))
            LoadIntoForm(p, keepError: true);
    }

    // ───────────────────────────── form ─────────────────────────────

    private AuthKind SelectedAuth =>
        AuthSql.IsChecked == true ? AuthKind.SqlLogin :
        AuthMfa.IsChecked == true ? AuthKind.EntraMfa :
        AuthEntraPassword.IsChecked == true ? AuthKind.EntraPassword :
        AuthKind.Windows;

    private EncryptMode SelectedEncryption =>
        EncryptOptional.IsChecked == true ? EncryptMode.Optional :
        EncryptStrict.IsChecked == true ? EncryptMode.Strict :
        EncryptMode.Mandatory;

    private void SetEncryption(EncryptMode mode) =>
        (mode switch
        {
            EncryptMode.Optional => EncryptOptional,
            EncryptMode.Strict => EncryptStrict,
            _ => EncryptMandatory
        }).IsChecked = true;

    private int SelectedPacketSize =>
        PacketSizeBox.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out var size) ? size : 0;

    /// <summary>Selects the nearest size in the list (favourites can contain any value).</summary>
    private void SetPacketSize(int size) =>
        PacketSizeBox.SelectedItem = PacketSizeBox.Items.OfType<ComboBoxItem>()
            .OrderBy(i => Math.Abs(int.Parse((string)i.Tag) - size)).First();

    private void SetAuth(AuthKind kind)
    {
        var radio = kind switch
        {
            AuthKind.SqlLogin => AuthSql,
            AuthKind.EntraMfa => AuthMfa,
            AuthKind.EntraPassword => AuthEntraPassword,
            _ => AuthWindows
        };
        radio.IsChecked = true;
        UpdateAuthFields();
    }

    private void Auth_Checked(object sender, RoutedEventArgs e)
    {
        if (UserBox == null) return; // occurs during InitializeComponent
        UpdateAuthFields();
    }

    private void UpdateAuthFields()
    {
        var auth = SelectedAuth;
        var userEditable = auth != AuthKind.Windows;

        if (!userEditable)
        {
            if (UserBox.IsEnabled) _typedUser = UserBox.Text;
            UserBox.Text = $"{Environment.UserDomainName}\\{Environment.UserName}";
        }
        else if (!UserBox.IsEnabled)
        {
            UserBox.Text = _typedUser;
        }
        UserBox.IsEnabled = userEditable;
        UserLabel.Text = auth == AuthKind.EntraMfa ? "Account (optional)" : "Username";

        var needsPassword = auth is AuthKind.SqlLogin or AuthKind.EntraPassword;
        PasswordBox.IsEnabled = needsPassword;
        if (!needsPassword) PasswordBox.Clear();
        RememberBox.Visibility = needsPassword ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadIntoForm(ConnectionProfile p, bool keepError = false)
    {
        _editingId = p.Id;
        _replacement = null;
        FormTitle.Text = $"Editing favourite: {p.DisplayName}";
        ServerBox.Text = p.Server;
        _typedUser = p.UserName;
        SetAuth(p.Auth);
        if (p.Auth != AuthKind.Windows) UserBox.Text = p.UserName;
        DatabaseBox.Text = p.Database;
        SetEncryption(p.Encryption);
        TrustBox.IsChecked = p.TrustServerCertificate;
        AlwaysEncryptedBox.IsChecked = p.AlwaysEncrypted;
        SetPacketSize(p.PacketSize);
        AddFavouriteBox.IsChecked = true;
        FavNameBox.Text = p.Name;
        RememberBox.IsChecked = p.RememberPassword;
        PasswordBox.Password = FavouritesStore.SavedPassword(p) ?? "";
        if (!keepError) HideError();
    }

    private void ClearForm()
    {
        _editingId = null;
        FormTitle.Text = "New connection";
        FavouritesList.SelectedItem = null;
        ServerBox.Text = DatabaseBox.Text = FavNameBox.Text = _typedUser = "";
        SetAuth(AuthKind.Windows);
        PasswordBox.Clear();
        SetEncryption(EncryptMode.Mandatory);
        TrustBox.IsChecked = false;
        AlwaysEncryptedBox.IsChecked = false;
        SetPacketSize(0);
        AddFavouriteBox.IsChecked = false;
        RememberBox.IsChecked = true;
        HideError();
        ServerBox.Focus();
    }

    private void ClearForm_Click(object sender, RoutedEventArgs e) => ClearForm();

    private ConnectionProfile FormProfile()
    {
        var auth = SelectedAuth;
        var p = new ConnectionProfile
        {
            Id = _editingId ?? Guid.NewGuid(),
            Server = ServerBox.Text.Trim(),
            Auth = auth,
            UserName = auth == AuthKind.Windows ? "" : UserBox.Text.Trim(),
            Database = DatabaseBox.Text.Trim(),
            Encryption = SelectedEncryption,
            TrustServerCertificate = TrustBox.IsChecked == true,
            AlwaysEncrypted = AlwaysEncryptedBox.IsChecked == true,
            PacketSize = SelectedPacketSize
        };
        p.Name = string.IsNullOrWhiteSpace(FavNameBox.Text) ? p.Server : FavNameBox.Text.Trim();
        p.RememberPassword = p.NeedsPassword && AddFavouriteBox.IsChecked == true && RememberBox.IsChecked == true;
        return p;
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var p = FormProfile();

        if (p.Server.Length == 0) { ShowError("Enter a server name."); ServerBox.Focus(); return; }
        if (p.NeedsPassword && p.UserName.Length == 0) { ShowError("Enter a username."); UserBox.Focus(); return; }

        var save = AddFavouriteBox.IsChecked == true;
        if (save && !ConfirmReplace(p)) return;
        await TryConnectAsync(p, p.NeedsPassword ? PasswordBox.Password : null, save);
    }

    /// <summary>
    /// The form has a favourite, but the server or the login is different now. The user possibly used it only as a pattern, thus the app asks
    /// before it replaces the favourite and its password. "Add new" gives <paramref name="p"/> its own id and name.
    /// </summary>
    /// <returns>False if the user cancelled.</returns>
    private bool ConfirmReplace(ConnectionProfile p)
    {
        if (_store.Items.FirstOrDefault(f => f.Id == p.Id) is not { } favourite || favourite.SameConnectionAs(p)) return true;
        if (_replacement?.SameConnectionAs(p) == true) return true; // the connection failed after the first answer

        var name = p.NameBeside(favourite);
        var answer = ThemedDialog.Ask(this, DialogKind.Question, $"Replace the favourite “{favourite.DisplayName}”?",
            $"Now: {favourite.Description}\nNew: {p.Description}\n\n“Add new” keeps it, and adds “{name}”.", "Add new", "Replace");
        if (answer == DialogChoice.Secondary) _replacement = p;
        if (answer == DialogChoice.Primary)
        {
            _editingId = p.Id = Guid.NewGuid();
            p.Name = name;
            FavNameBox.Text = name == p.Server ? "" : name; // empty: the name follows the server, also if the user corrects it
            FormTitle.Text = "New connection";
            FavouritesList.SelectedItem = null;
        }
        return answer != DialogChoice.Cancel;
    }

    private const int LoginFailed = 18456;

    private async Task<bool> TryConnectAsync(ConnectionProfile p, string? password, bool saveFavourite)
    {
        // One connection for each server and login: return the open connection (the main window refreshes it).
        if (_open.FirstOrDefault(s => s.Profile.SameConnectionAs(p)) is { } existing)
        {
            if (existing.DifferencesFrom(p, password) is { } different)
            {
                ShowError($"You're already connected to {existing.Server} with this login, but with a different value for: {different}. " +
                          "Nothing was changed or saved. To use the new values, disconnect the server first, then connect again.");
                return false;
            }
            if (saveFavourite) SaveFavourite(p, password);
            Session = existing;
            Reused = true;
            RequestedDatabase = p.Database;
            DialogResult = true;
            return true;
        }

        _cts = new CancellationTokenSource();
        SetBusy(true, p.Auth == AuthKind.EntraMfa
            ? $"Signing in to {p.Server}… finish the sign-in in your browser"
            : $"Connecting to {p.Server}…");
        HideError();

        var session = new ServerSession(p, password);
        try
        {
            await session.ConnectAsync(_cts.Token);
        }
        catch (Exception ex)
        {
            var cancelled = _cts.IsCancellationRequested;
            if (p.Auth == AuthKind.EntraMfa && ex is SqlException { Number: LoginFailed }) EntraAuth.Forget(p.UserName);
            EndBusy();
            ShowError(cancelled ? "Connection cancelled." : ex.Message);
            return false;
        }

        if (saveFavourite) SaveFavourite(p, password);

        EndBusy();
        if (!IsVisible) return false; // the window was closed during the connection
        Session = session;
        DialogResult = true;
        return true;
    }

    private void SaveFavourite(ConnectionProfile p, string? password)
    {
        try
        {
            _store.Upsert(p, password);
        }
        catch (Exception ex)
        {
            ThemedDialog.Notify(this, DialogKind.Warning, "Connected, but the favourite wasn't saved", ex.Message);
        }
    }

    private void SetBusy(bool busy, string text)
    {
        FormPanel.IsEnabled = !busy;
        FavouritesList.IsEnabled = !busy;
        ConnectButton.IsEnabled = !busy;
        BusyText.Text = text;
    }

    private void EndBusy()
    {
        _cts?.Dispose();
        _cts = null;
        SetBusy(false, "");
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void HideError() => ErrorText.Visibility = Visibility.Collapsed;

    // ───────────────────────────── closing ─────────────────────────────

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) { _cts!.Cancel(); return; }
        DialogResult = false;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        Cancel_Click(this, e);
        e.Handled = true;
    }

    private void Window_Closing(object? sender, CancelEventArgs e) => _cts?.Cancel();
}
