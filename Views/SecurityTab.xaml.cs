using System.Data;
using System.Windows;
using System.Windows.Controls;
using LeanSQL.Explorer;
using LeanSQL.Services;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Views;

/// <summary>
/// One login, user or role: the roles that it is in, the members (for a role), and its actual permissions.
/// A tick or an untick builds a change script. Nothing changes on the server until that script runs.
/// </summary>
public partial class SecurityTab : UserControl, IDocumentTab
{
    private readonly NodeKind _kind;
    private readonly string _name;
    private readonly string? _database;
    private readonly SecurityScope _scope;

    // The values from the server, and the current ticks.
    private HashSet<string> _memberOf = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _members = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _memberOfNow = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _membersNow = new(StringComparer.OrdinalIgnoreCase);
    private bool? _enabled;

    /// <summary>
    /// The change script went to a query tab. The user can run it there. Thus, the tab reads the server again when the user comes back.
    /// If not, the same script could run a second time.
    /// </summary>
    private bool _scriptOpened;

    public SecurityTab(ExplorerNode principal)
    {
        InitializeComponent();
        SqlEditor.Configure(ScriptView);
        Session = principal.Session;
        _kind = principal.Kind;
        _name = principal.Name;
        _database = principal.Kind is NodeKind.User or NodeKind.DatabaseRole ? principal.Database : null;
        _scope = _database == null ? SecurityScope.Server : SecurityScope.Database;
        _events.OnThemeChanged(OnThemeChanged);
        Loaded += async (_, _) => // occurs again each time that the user selects the tab again
        {
            var scriptOpened = _scriptOpened;
            _scriptOpened = false;
            if (scriptOpened || !HasUnsavedWork) await LoadAsync(keepTicks: !scriptOpened);
        };
    }

    public ServerSession Session { get; }
    private bool IsRole => _kind is NodeKind.ServerRole or NodeKind.DatabaseRole;
    private string KindText => _kind switch
    {
        NodeKind.Login => "Login",
        NodeKind.ServerRole => "Server role",
        NodeKind.User => "User",
        _ => "Database role"
    };

    public string Header => $"{(IsRole ? "Role" : KindText)}: {_name}";
    public string HeaderToolTip => $"{Session.Server}{(_database != null ? " · " + _database : "")}";

    /// <summary>The header never changes. There is nothing to raise.</summary>
    public event EventHandler? StateChanged { add { } remove { } }

    /// <summary>"Open in query tab": the main window opens the change script in a query tab.</summary>
    public event EventHandler<string>? QueryRequested;

    private void OnThemeChanged(object? sender, EventArgs e) => SqlEditor.ApplyTheme(ScriptView);

    // ───────────────────────────── loading ─────────────────────────────

    /// <param name="keepTicks">True: if the user ticks something during the load, the ticks stay and the new data does not show.</param>
    private async Task LoadAsync(bool keepTicks = false)
    {
        LoadError.Visibility = Visibility.Collapsed;
        TitleText.Text = _name;
        DetailText.Text = $"{KindText} · {HeaderToolTip}";
        try
        {
            // Four independent lookups: start all of them, then wait one time (the wait of one round trip, not of four).
            var server = _scope == SecurityScope.Server;
            var people = server ? SecurityCatalog.GetLoginsAsync(Session) : SecurityCatalog.GetUsersAsync(Session, _database!);
            var roles = server ? SecurityCatalog.GetServerRolesAsync(Session) : SecurityCatalog.GetDatabaseRolesAsync(Session, _database!);
            var membershipsTask = SecurityCatalog.GetMembershipsAsync(Session, _scope, _database);
            var permissionsTask = server
                ? SecurityCatalog.GetServerPermissionsAsync(Session, _name)
                : SecurityCatalog.GetDatabasePermissionsAsync(Session, _database!, _name);
            await Task.WhenAll(people, roles, membershipsTask, permissionsTask);
            if (keepTicks && HasUnsavedWork) return;
            var principals = people.Result.Concat(roles.Result).ToList();
            var memberships = membershipsTask.Result;
            var permissions = permissionsTask.Result;

            var me = principals.FirstOrDefault(p => string.Equals(p.Name, _name, StringComparison.OrdinalIgnoreCase));
            if (me != null)
                DetailText.Text = string.Join(" · ", new[]
                {
                    me.IsFixedRole ? "fixed role" : me.Type,
                    me.Default is { Length: > 0 } d ? (_scope == SecurityScope.Server ? $"default database {d}" : $"default schema {d}") : null,
                    me.Created is { } created ? $"created {created:yyyy-MM-dd}" : null,
                    HeaderToolTip
                }.Where(t => t != null));

            _memberOf = memberships.Where(m => Same(m.Member, _name)).Select(m => m.Role).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _members = memberships.Where(m => Same(m.Role, _name)).Select(m => m.Member).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Reset(_memberOfNow, _memberOf);
            Reset(_membersNow, _members);
            _enabled = _kind == NodeKind.Login ? me is { IsDisabled: false } : null;

            BuildRoles(principals.Where(p => p.IsRole && !Same(p.Name, _name) && !Same(p.Name, "public")).Select(p => p.Name));
            BuildMembers(principals.Where(p => !Same(p.Name, _name)).Select(p => p.Name));
            EnabledBox.Visibility = _enabled == null ? Visibility.Collapsed : Visibility.Visible;
            EnabledBox.IsChecked = _enabled;

            PermissionsGrid.ItemsSource = permissions;
            PermissionsNote.Text = _scope == SecurityScope.Server
                ? "Only what is granted or denied directly. The rights that come from server roles, for example sysadmin, aren't in this list."
                : permissions.Count == 0
                    ? "No permissions are granted or denied here beyond what SQL Server gives everyone."
                    : "Includes what comes through roles (and nested roles), public, and what fixed roles such as db_datareader imply. DENY wins over GRANT.";
            UpdateScript();
        }
        catch (SqlException ex)
        {
            LoadError.Text = $"Couldn't read the security information: {ex.Message}";
            LoadError.Visibility = Visibility.Visible;
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static void Reset(HashSet<string> target, IEnumerable<string> source)
    {
        target.Clear();
        target.UnionWith(source);
    }

    private void BuildRoles(IEnumerable<string> roles)
    {
        RolesPanel.Children.Clear();
        foreach (var role in roles)
            RolesPanel.Children.Add(Toggle(role, _memberOfNow));
        var any = RolesPanel.Children.Count > 0;
        MemberOfHeading.Visibility = RolesPanel.Visibility = RolesNote.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BuildMembers(IEnumerable<string> candidates)
    {
        MembersSection.Visibility = IsRole ? Visibility.Visible : Visibility.Collapsed;
        if (!IsRole) return;
        MembersPanel.Children.Clear();
        foreach (var member in _membersNow.OrderBy(m => m, StringComparer.OrdinalIgnoreCase))
            MembersPanel.Children.Add(Toggle(member, _membersNow));
        AddMemberBox.ItemsSource = candidates.Where(c => !_membersNow.Contains(c)).ToList();
        MembersHeading.Text = $"MEMBERS ({_membersNow.Count})";
    }

    /// <summary>A checkbox that adds or removes a name from a set, and updates the script.</summary>
    private CheckBox Toggle(string name, HashSet<string> set)
    {
        var box = new CheckBox { Content = AccessKeys.Literal(name), IsChecked = set.Contains(name), MinWidth = 0, Margin = new Thickness(0, 0, 18, 8) };
        box.Click += (_, _) =>
        {
            if (box.IsChecked == true) set.Add(name);
            else set.Remove(name);
            UpdateScript();
        };
        return box;
    }

    private void AddMember_Click(object sender, RoutedEventArgs e)
    {
        var name = AddMemberBox.Text.Trim();
        if (name.Length == 0 || !_membersNow.Add(name)) return;
        MembersPanel.Children.Add(Toggle(name, _membersNow));
        MembersHeading.Text = $"MEMBERS ({_membersNow.Count})";
        AddMemberBox.Text = "";
        UpdateScript();
    }

    private void Enabled_Click(object sender, RoutedEventArgs e) => UpdateScript();

    // ───────────────────────────── the change script ─────────────────────────────

    private List<string> Changes()
    {
        var changes = new List<string>();
        foreach (var role in _memberOfNow.Except(_memberOf, StringComparer.OrdinalIgnoreCase)) changes.Add(SecurityScript.AddMember(_scope, role, _name));
        foreach (var role in _memberOf.Except(_memberOfNow, StringComparer.OrdinalIgnoreCase)) changes.Add(SecurityScript.DropMember(_scope, role, _name));
        foreach (var member in _membersNow.Except(_members, StringComparer.OrdinalIgnoreCase)) changes.Add(SecurityScript.AddMember(_scope, _name, member));
        foreach (var member in _members.Except(_membersNow, StringComparer.OrdinalIgnoreCase)) changes.Add(SecurityScript.DropMember(_scope, _name, member));
        if (_enabled is { } was && EnabledBox.IsChecked is { } now && now != was) changes.Add(SecurityScript.EnableLogin(_name, now));
        return changes;
    }

    private string Script() => SecurityScript.Transaction(Changes(), _database);

    private void UpdateScript()
    {
        var changes = Changes();
        ChangePane.Visibility = changes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyError.Visibility = Visibility.Collapsed;
        ScriptView.Text = changes.Count > 0 ? Script() : "";
    }

    private async void Discard_Click(object sender, RoutedEventArgs e) => await LoadAsync();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private void OpenScript_Click(object sender, RoutedEventArgs e)
    {
        _scriptOpened = true;
        QueryRequested?.Invoke(this, Script());
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var script = Script();
        ApplyButton.IsEnabled = false;
        await using var conn = Session.CreateConnection(_database);
        var sent = false;
        try
        {
            await conn.OpenAsync();
            sent = true;
            await using var cmd = new SqlCommand(script, conn);
            await cmd.ExecuteNonQueryAsync();
            await LoadAsync();
        }
        catch (SqlException ex)
        {
            const int timeout = -2;
            ApplyError.Text = SecurityScript.Failure(ex.Message, answered: !sent || (conn.State == ConnectionState.Open && ex.Number != timeout));
            ApplyError.Visibility = Visibility.Visible;
        }
        finally
        {
            ApplyButton.IsEnabled = true;
        }
    }

    public bool HasUnsavedWork => Changes().Count > 0;

    public bool ConfirmClose() =>
        !HasUnsavedWork ||
        ThemedDialog.Confirm(Window.GetWindow(this), DialogKind.Question, $"Close {_name}?",
            "The change script hasn't been run; closing discards it.", "Close", "Keep open");

    private readonly Subscriptions _events = new();

    public void Dispose() => _events.Dispose();
}
