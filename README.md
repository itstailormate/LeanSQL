<h1 align="center"><img src="Resources/LeanSQL.svg" width="48" height="48" align="absmiddle" alt=""> LeanSQL</h1>

<p align="center">
  <a href="https://github.com/itstailormate/LeanSQL/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/itstailormate/LeanSQL?label=Release&amp;labelColor=22262E&amp;color=1F3A5F"></a>
  <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-1F3A5F?labelColor=22262E">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-1F3A5F?labelColor=22262E">
  <img alt="UI: WPF" src="https://img.shields.io/badge/UI-WPF-1F3A5F?labelColor=22262E">
  <a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/License-MIT-1F3A5F?labelColor=22262E"></a>
</p>

<p align="center">
  <strong>A light Windows client for SQL Server and Azure SQL</strong>
</p>

<p align="center">Browse databases, write T-SQL and compare execution plans.</p>

<p align="center">
  <a href="https://github.com/itstailormate/LeanSQL/releases/latest"><img src=".github/readme/download.svg" alt="Download for Windows"></a>
  <a href="https://itstailormate.github.io/LeanSQL/"><img src=".github/readme/documentation.svg" alt="Read the documentation"></a>
</p>

<p align="center">
  <a href="https://itstailormate.github.io/LeanSQL/#first-steps">First steps</a> ·
  <a href="#features">Features</a> ·
  <a href="#install">Install</a> ·
  <a href="#build-and-run">Build and run</a>
</p>

[![LeanSQL tour showing Table Organizer, Visual Query, database and table analysis, execution plans and JSON](.github/readme/tour.webp)](https://raw.githubusercontent.com/itstailormate/LeanSQL/main/.github/readme/LeanSQL.mp4)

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

Current version: **1.20.0**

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

Before a release, update the SDK: the folder contains its .NET runtime, and Windows Update does not repair that copy. The version is in `publish\LeanSQL.runtimeconfig.json`.

With `--self-contained false`, the folder is much smaller, but the PC then needs the .NET 10 Desktop Runtime.

The documentation is in `Resources/Documentation`: `Shell.html`, and one file for each page. A push to `main` also updates the website.

<details>
<summary><b>Project layout</b></summary>

```
App.xaml(.cs)     styles and startup
Themes/           every colour the app uses, dark and light
Models/           ConnectionProfile: the settings of a connection
Explorer/         the object explorer tree
Services/         connections, running scripts, results, catalog queries, files. Start with ServerSession and QueryRunner
  Analysis/       Database Analyzer
  History/        the last runs
  Organizer/      Table Organizer
  Plans/          Performance Analyzer
Builder/          the model of Visual Query. SqlGenerator writes its SQL
  Import/         SQL to the model
  Merge/          a query in another one
  JsonWriter/     the SQL that reads JSON
Views/            windows and tabs. Start with MainWindow, QueryTab, ResultsPanel and QueryBuilderTab
Native/           calls to Windows
Resources/        icon, syntax colours, and Documentation/ (Shell.html and one file for each page)
Tests/            xUnit tests, no server needed
```

</details>

## License

LeanSQL is released under the [MIT License](LICENSE).

The NuGet packages it uses keep their own licenses: Microsoft.Data.SqlClient (and its Azure / Always Encrypted extensions), Azure.Identity, AvalonEdit and Microsoft.SqlServer.TransactSql.ScriptDom are all MIT-licensed.
