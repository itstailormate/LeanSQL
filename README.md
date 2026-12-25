# LeanSQL

A lightweight SQL Server query client for Windows, mostly focused around Microsoft SQL Server and Azure SQL. It utilizes SQL Server's querying parameters and tooling, but completely replaces the frontend UI, introduces custom parameters, views and tooling for a more modern look and feel. The application's focus is on every day (connect, browse objects, write and run T-SQL, read results, analyze performance) tasks, trying to create a simplified, milder learning curve app compared to alternatives like SSMS.

**[📖 Documentation](https://itstailormate.github.io/LeanSQL/)** · **[⬇ Download the latest version](https://github.com/itstailormate/LeanSQL/releases/latest)**

Current version: **1.19.19**

## Features

| | |
|---|---|
| **[Connecting](https://itstailormate.github.io/LeanSQL/#connect)** | Windows, SQL login and Microsoft Entra sign-in, Always Encrypted, and favourites that connect in one click |
| **[Object explorer](https://itstailormate.github.io/LeanSQL/#explorer)** | All servers and databases in one tree, with a filter |
| **[Table Organizer](https://itstailormate.github.io/LeanSQL/#organizer)** | Your own coloured folders for the tables you use most |
| **[Editor](https://itstailormate.github.io/LeanSQL/#editor)** | Autocomplete, function help, Beautify, and SmartAssist, which underlines mistakes and suggests a fix |
| **[Results](https://itstailormate.github.io/LeanSQL/#results)** | Rows show while the rest still arrives. Copy and Export CSV always include every row |
| **[History](https://itstailormate.github.io/LeanSQL/#history)** | The queries that are running and the last ones you ran, encrypted on your PC and one double-click away |
| **[JSON](https://itstailormate.github.io/LeanSQL/#json)** | Read JSON values as a tree or a table, and turn them into columns with a generated query |
| **[Visual Query](https://itstailormate.github.io/LeanSQL/#visual-query-basics)** | Build a SELECT with boxes and joins, open existing SQL, or [use a finished query in another one](https://itstailormate.github.io/LeanSQL/#visual-query-reuse) |
| **[Performance Analyzer](https://itstailormate.github.io/LeanSQL/#performance)** | Execution plans, reads per table, and a board that compares your runs |
| **[Database Analyzer](https://itstailormate.github.io/LeanSQL/#database-analyzer)** | An overview and a schema map of a whole database, without reading its tables |
| **[Security](https://itstailormate.github.io/LeanSQL/#security)** | Logins, users, roles and effective permissions. Changes become a script first |


## Install

1. Download the `.zip` from the [latest release](https://github.com/itstailormate/LeanSQL/releases/latest) and extract it.
2. Start `LeanSQL.exe`. You don't need to install anything else.

LeanSQL needs Windows 10 (20H1 or later) or Windows 11, 64-bit. It isn't signed, so Windows can show *Windows protected your PC* at the first start: click **More info**, then **Run anyway**.

## Documentation

The **[documentation](https://itstailormate.github.io/LeanSQL/)** explains every feature, with pictures and a search. The app has the same pages offline: press `F1`.

Good places to start: [First steps](https://itstailormate.github.io/LeanSQL/#first-steps) · [How do I…](https://itstailormate.github.io/LeanSQL/#how-to) · [Keyboard shortcuts](https://itstailormate.github.io/LeanSQL/#shortcuts) · [Settings](https://itstailormate.github.io/LeanSQL/#settings) · [Messages and what they mean](https://itstailormate.github.io/LeanSQL/#messages) · [Limitations](https://itstailormate.github.io/LeanSQL/#limits) · [Files that LeanSQL writes](https://itstailormate.github.io/LeanSQL/#install-files)

Passwords are only saved if you ask for it, and only in Windows Credential Manager, never in a file.

## Build and run

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet run                     # debug run
dotnet run -- --test-data C:\Temp\LeanSQL    # the same, but it does not use your own favourites, settings, history and passwords

cd Tests                       # tests
dotnet test
```

Release build, one folder to copy anywhere:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o publish
.\publish\LeanSQL.exe
```

With `--self-contained false`, the folder is much smaller, but the PC then needs the .NET 10 Desktop Runtime.

The documentation is in `Resources/Documentation`: `Shell.html`, and one file for each page. A push to `main` also updates the website.

<details>
<summary><b>Project layout</b></summary>

```
App.xaml(.cs)              styles, startup (settings → theme → Entra sign-in)
Themes/Dark.xaml, Light.xaml  every colour the app uses, same keys in both
Models/ConnectionProfile   connection settings + connection-string builder
Explorer/                  tree node model (no UI types), builder, ExplorerPath
Services/
  ServerSession            a connected server, pooled connections per database
  RunConnection            the connection of one results panel, kept open between runs
  QueryRunner, ResultSet   batch execution, streaming results, overflow to disk
  BatchSplitter            GO splitting (ignores GO inside strings/comments)
  Metadata, SqlCatalog     catalog queries and the shared table/column cache
  TableAnalysis            Analyze table: catalog facts, column profiling
  Organizer/               Table Organizer (pure, tested): OrganizerModel, OrganizerStore,
                           OrganizerRules, OrganizerDrop
  Analysis/                Database Analyzer (pure, tested): CatalogReader, PictureBuilder,
                           OverviewStats, Treemap, SchemaGraph, LinkGuesser, AnalysisExport, CheckLink
  Plans/                   Performance Analyzer: ShowPlan parser, PlanModel, PlanFindings,
                           IoStatistics, ClientStatistics, RunBoard
  History/                 the last runs (tested): RunRecord, RunHistory (one encrypted file), SqlSecrets
  Security                 logins, roles, effective permissions, change scripts
  SavedData                Settings › Your Data: what goes, and the delete itself
  AppFile                  the files of the user: read, atomic write, encryption (AppSettings, FavouritesStore …)
  ScriptParser             the only user of the T-SQL parser, on a large stack (LargeStack)
  AppSettings, FavouritesStore, CredentialStore, EntraAuth, AlwaysEncryptedKeys, Theme, Documentation
Builder/                   Visual Query model + SqlGenerator, Formatting, Variables, Isolation, QueryCopy; Import/ (SQL → model with ScriptDom), Merge/ (a query in another one), JsonWriter/ (keys, types and SQL of the JSON writer: OPENJSON and JSON_VALUE)
Views/
  MainWindow (+ .Organizer, .Analysis, .History, .Selection)
  Organizer/               OrganizerPanel (+ DragDrop), OrganizerItems, ColourPicker, FolderMenu
  Analysis/                AnalysisWindow, OverviewView, TreemapView, SchemaMapView, MapCanvas …
  Builder/                 Visual Query boxes, join lines, dialogs, side panel, strip, flow diagram
  Editing/                 SmartAssist, autocomplete, function help, Beautify, find bar
  Performance/             PlanView, ReadsTimeView, ClientStatsView
  Json/                    JSON viewer, JSON writer window
  History/                 the history window
  QueryTab, ResultsPanel (+ .Performance, .Alone, .History), ResultGridTabs, ResultGrid, SecurityTab, SettingsWindow, ThemedDialog …
Resources/                 TSQL.xshd syntax rules, app icon, Documentation/ (the user documentation: Shell.html and one file for each page)
Tests/                     xUnit tests (cd Tests; dotnet test)
```

Packages: `Microsoft.Data.SqlClient` 7.1.2 (+ `Extensions.Azure` and `AlwaysEncrypted.AzureKeyVaultProvider` 7.1.2), `Azure.Identity` 1.21.0, `AvalonEdit` 6.3.1.120, `Microsoft.SqlServer.TransactSql.ScriptDom` 180.154.0.

</details>

## License

LeanSQL is released under the [MIT License](LICENSE).

The NuGet packages it uses keep their own licenses: Microsoft.Data.SqlClient (and its Azure / Always Encrypted extensions), Azure.Identity, AvalonEdit and Microsoft.SqlServer.TransactSql.ScriptDom are all MIT-licensed.
