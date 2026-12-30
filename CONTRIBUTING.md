# Contributing to LeanSQL

Thank you for your help. Bug reports, ideas, better documentation and code are all welcome.

- [Report a bug](#report-a-bug)
- [Report a security problem](#report-a-security-problem)
- [Suggest a change](#suggest-a-change)
- [Set up the project](#set-up-the-project)
- [Find your way in the code](#find-your-way-in-the-code)
- [Code rules](#code-rules)
- [Tests](#tests)
- [Texts and documentation](#texts-and-documentation)
- [Open a pull request](#open-a-pull-request)

## Keep real data out

This repository is public. Do not put real names of companies, servers, databases, tables or logins into code, tests, issues or screenshots. The same applies to data from real tables, and to connection strings.

Use names from an invented web shop, as the tests do: `sqlserver01`, `SalesDb`, `dbo.Orders`, `dbo.Parcels`.

## Report a bug

First, look at [Limitations](https://itstailormate.github.io/LeanSQL/#limits), [Messages and what they mean](https://itstailormate.github.io/LeanSQL/#messages) and the [existing issues](https://github.com/itstailormate/LeanSQL/issues?q=is%3Aissue). Then [open an issue](https://github.com/itstailormate/LeanSQL/issues/new) with:

- the version of LeanSQL, of Windows and of SQL Server (or Azure SQL)
- the steps, and the shortest SQL that shows the problem
- what you expected, and what happened, with the exact text of the message

## Report a security problem

Do not describe the problem in a public issue or pull request. Use the private form: [SECURITY.md](SECURITY.md) tells you how.

## Suggest a change

For a typo or a small, clear bug, open a pull request directly.

For a new feature, a change in behaviour or a new NuGet package, open an issue first. Some behaviour that looks strange is intended, and it is better to know that before you write the code.

## Set up the project

You need 64-bit Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). LeanSQL uses WPF, thus it does not run on Linux or macOS.

```powershell
git clone https://github.com/itstailormate/LeanSQL.git
cd LeanSQL
dotnet build
dotnet run -- --test-data C:\Temp\LeanSQL
```

**Use `--test-data` when you try a change.** It needs the full path of a folder. LeanSQL then keeps its favourites, settings, history and passwords apart from your own. It does not protect the server that you connect to, thus use a test server, for example [SQL Server Express LocalDB](https://learn.microsoft.com/sql/database-engine/configure-windows/sql-server-express-localdb).

## Find your way in the code

The [README](README.md#build-and-run) has the list of the folders, under *Project layout*. Good places to start:

| Topic | Start here |
|---|---|
| Main window and tabs | `Views/MainWindow.xaml.cs`, `Views/QueryTab.xaml.cs` |
| Connections | `Services/ServerSession.cs`, `Models/ConnectionProfile.cs` |
| Running a script | `Services/QueryRunner.cs`, `Services/BatchSplitter.cs` |
| Object explorer | `Explorer/ExplorerBuilder.cs`, `Services/Metadata.cs` |
| Editor | `Views/SqlEditor.cs`, `Views/Editing/` |
| Visual Query | `Builder/Query.cs` (model), `Builder/SqlGenerator.cs` (model to SQL), `Builder/Import/` (SQL to model) |
| Performance Analyzer | `Services/Plans/`, `Views/Performance/` |
| Documentation | `Resources/Documentation/` |

## Code rules

**Structure**

- Put logic in its own class, not in a window. Views only draw. Rules for comparing, layout and texts are pure functions with tests.
- No file over 1,000 lines. Lines of about 150 characters at most.
- Keep the line endings that a file has.

**Behaviour that must stay**

- A run always ends. *Cancel* and closing a tab never fail.
- Passwords go only to Windows Credential Manager, never to a file.
- LeanSQL validates server certificates by default.
- Names from the catalog are always quoted in SQL, or are parameters.
- Visual Query never changes the meaning of a query silently. If it cannot show a part exactly, it keeps the SQL as written.
- Numbers that the user reads have the number format of Windows. SQL, values of the data and exported files do not.

**Use the existing helper**

| For | Use |
|---|---|
| A query that reads one list | `ServerSession.QueryAsync` |
| The T-SQL parser | `ScriptParser`, and nothing else. It prevents a crash with very deep queries |
| SQL that is not parsed: step over texts, names and comments | `SqlParts` |
| Comparing names, or a typed value as SQL | `NameText`, `TypedValue` |
| A file of the user | `JsonFile` or `EncryptedFile`, in `Services/AppFile.cs` |
| JSON from the data | `CellJson`, not `JsonDocument.Parse` |
| Dialogs, clipboard, saving a file | `ThemedDialog` (not `MessageBox`), `ClipboardText`, `FileExport` |
| A name on a button, checkbox or menu item | `AccessKeys`. If not, its underscore does not show |
| App-wide events | `Subscriptions`. If not, a closed tab stays in memory |

**Packages**

- The three `Microsoft.Data.SqlClient*` packages always have the same version.

## Tests

The tests need no SQL Server and open no window:

```powershell
cd Tests
dotnet test
```

- For a bug, write a test that fails first, then the fix.
- The name of a test is a sentence: `Go_in_a_nested_comment_does_not_split`.
- A test never touches the real settings or passwords of the user. For real files, use `TempFolderTests`.
- `ImportCheck` helps with tests that import SQL into Visual Query.

The tests do not cover the windows themselves. If you change something visible, try it in the app too, in dark and light mode.

This command finds unused usings and casts. Run it in the main folder, and again in `Tests` without `LeanSQL.csproj`:

```powershell
dotnet format style LeanSQL.csproj --verify-no-changes --severity warn --diagnostics IDE0005 IDE0004
```

## Texts and documentation

All text is in English.

| Where | Style |
|---|---|
| Comments in code | Short sentences, no contractions. Say why, not what |
| Texts in the app | Plain and short, with contractions ("can't") |
| Documentation | Simple technical English, no contractions, for junior to medior SQL users |

The pages in `Resources/Documentation/Pages` are the source of both the website and the help in the app (`F1`). If your change is visible to users, update the page of the feature. New messages also go into `messages.html`, and new limits into `limits.html`.

Do not rename an `id` in these pages: other pages and the README link to them.

## Open a pull request

1. Fork the repository, and make a branch from `main`.
2. Keep it small: one topic for each pull request.
3. Run the tests, and look at your own `git diff` for changes that you did not want.
4. Open the pull request against `main`. Say what changed and why, and what you tested. For a visible change, add a screenshot with invented data.
5. If it closes an issue, write `Fixes #12` in the description.

GitHub runs the tests for each pull request. Do not change the version number: that is a part of the release.

LeanSQL has the [MIT License](LICENSE). Your contribution is released under the same license.
