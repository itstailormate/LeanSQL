# LeanSQL

A lightweight SQL Server query client (dark by default, with a light mode) for Windows. It covers what you use SSMS for every day (connect, browse objects, write and run T-SQL, read results) and leaves the rest out.

## Build and run

Requirements: Windows 10 (20H1+) or 11, and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
cd LeanSQL
dotnet run                     # debug run
```

Release build (fast start-up, one folder to copy anywhere):

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish
.\publish\LeanSQL.exe
```

Add `--self-contained true` if the target PC doesn't have the .NET 10 Desktop Runtime installed. The folder is larger, but nothing needs to be installed.

## Features

| Area | What you get |
|---|---|
| Connect | Windows auth, SQL login, Microsoft Entra MFA (interactive), Microsoft Entra password. Encryption **Optional / Mandatory / Strict**, *Trust server certificate*, and **Always Encrypted** (decrypts protected columns; keys from the Windows certificate store or Azure Key Vault). All of these are saved with favourites. |
| Favourites | Save any connection under a name. Double-click or **Connect** to reconnect in one click. Passwords (SQL login / Entra password) are optional and stored in **Windows Credential Manager**, not in any file. |
| Object explorer | Multiple servers → databases (system ones grouped) → tables, views, procedures, functions → columns with type, PK/FK and nullability. Loads lazily on expand. Filter box. Right-click: *Select top 1000 rows*, *New query*, *Insert name into query*, *Copy name*, *Refresh*, *Disconnect*. |
| Table Organizer | The explorer's **Servers \| Table Organizer** switch shows your own folders of the tables you use most. **+ New folder**, then add tables (or single columns) from the Servers view: right-click › **Add to Table Organizer ▸** a folder, or drag them onto the *Table Organizer* button (it switches over) and drop them on a folder; folders nest and can be dragged around. Right-click a folder: **Open in Visual Query** (its own tables; one Visual Query per connected server, tables on servers that aren't connected are left out after asking), **Expand all / Collapse all** (that folder and everything inside; on empty space, the whole organizer), New folder inside, Rename, **Colour** (10 presets or any `#RRGGBB`; only the folder icon is coloured), Remove. Right-click a table: *Select top 1000 rows* (just the picked columns), *Add to Visual Query*, *Show in Servers view* (also a double-click), *Insert name into query*, *Copy name*, *Remove*. Drag a table from here onto Visual Query or a query editor. Drag a folder or table onto the top or bottom edge of a row to put it above or below (a line shows where), or onto a folder to put it inside (the folder is highlighted); Ctrl+click several tables to drag them together, or right-click them: *Add N tables to Visual Query*, *Move N tables to ▸*, *Remove N tables*; moving a folder into another asks first, and a strip at the bottom takes a folder back to the top level. Settings › Table Organizer can hide the filter box while the organizer shows. In the Servers view, **Ctrl+click** several tables of one database, then right-click one: *Add N tables to Visual Query* or *Add N tables to Table Organizer ▸*. Tables on a server that isn't connected are dimmed and offer to connect first; tables that no longer exist are marked ⚠ *not found*. Dropping a table or column from either view onto a query editor inserts its name. |
| Table analyzer | Right-click a table → **Analyze table**: row count, space used (data / indexes), created and schema-changed dates, partitions, temporal type; every column with type, nullability, PK/FK (with target), identity, default or computed definition; all indexes (key and included columns, filters) and foreign keys in both directions. **Profile columns** adds null count / %, distinct count, min and max for every column in one pass, over the first 100k or 1M rows or the whole table; select a column for its 10 most common values. |
| Database Analyzer | Right-click a database → **Analyze database…** or **Database schema map…**: one window per database, filled from one catalog read (no table scans, no extra permissions; Cancel any time). **Overview:** tiles (schemas, app prefixes, tables, columns, rows, data size, tables without a key), a data volume treemap by schema or app prefix, the largest tables by size / rows / width, a breakdown, column types and findings (no key, empty, rows over 8,060 bytes, (max) columns); click anything to filter the tables list. **Schema map:** read-only boxes with crow's-foot foreign-key lines, grouped and laid out automatically; *Whole database* or *Around a table* (1–3 steps, each direction counted on its own); the selected table's references flagged indexed / no index / cascade / self / not trusted; **Guess links from names** (grey dashed, scored, ≥ 75%; history keys like (EndDate, ID) count as ID; options in Settings › Database Analyzer) with *Check this link*. **Leave out** schemas (remembered per database); **Open query** shows the column query; **Export** CSV (column rows, table summary, relationships) or the map as PNG / SVG. |
| Result grid | **Right-click** a cell: Copy, Copy with headers, **Copy value** (the whole value, untruncated and as-is) and Copy column name; right-clicking outside the selection selects that cell first. **JSON viewer**: text columns holding JSON get a { } mark; double-click a cell, right-click › Open JSON viewer or Ctrl+J opens the full value in a panel beside the results: tree (types coloured, find, expand all, *Parse inner* for JSON stored in a string) or indented text, ◂ ▸ rows or *Follow the grid*, and for the selected value its JSON path, *Copy JSON_VALUE/JSON_QUERY(…)* and an array of objects as a table. |
| SmartAssist | Half a second after you stop typing, mistakes get a wavy underline: **red** for a table or column that doesn't exist in the tab's database, **yellow** for a syntax error. Hover one for the reason and a fix (*Did you mean dbo.Samples?* → **Use dbo.Samples**) or **Ignore** that name. Never flags CTEs, #temp tables, table variables, tables the script creates itself, system views, linked servers, or anything when the database's object list can't be read. Settings › Editor turns SmartAssist (and each kind of check), autocomplete and function help on or off. |
| Security | The explorer has **Security** at server level (Logins, Server roles) and in every database (Users, Roles). Double-click one (or right-click › Open): its roles as checkboxes, a role's members (add / remove), a login's enabled state, and its **effective permissions**: direct, through roles and nested roles, public, and what fixed roles such as db_datareader imply. Changes build a **change script** (ALTER ROLE … ADD / DROP MEMBER, ALTER LOGIN … ENABLE / DISABLE) you can open in a query tab or run in one transaction; nothing changes before that. |
| Shortcuts | **Settings › Keyboard shortcuts**: every app command can have up to two shortcuts (built-in: Execute F5 / Ctrl+E, with Performance Analyzer Ctrl+F5, detailed Ctrl+Shift+F5, estimated plan Ctrl+L, Cancel Alt+Pause / Ctrl+Break, results Ctrl+R, new query Ctrl+N, new connection Ctrl+Shift+N, new Visual Query Ctrl+Shift+Q, open in Visual Query Ctrl+Shift+B, open Ctrl+O, save Ctrl+S, save as Ctrl+Shift+S, close tab Ctrl+W, comment out Ctrl+K, remove comment Ctrl+Shift+K, beautify Ctrl+Shift+F, find Ctrl+F, replace Ctrl+H, find next F3 / previous Shift+F3, autocomplete Ctrl+Space, copy with headers Ctrl+Shift+C, JSON viewer Ctrl+J). Click a box and press keys; a shortcut another command has moves after you confirm; editing keys (Ctrl+C / X / V / Z / Y / A, Esc, Enter, Tab, arrows) stay fixed. Menus and tooltips show the current shortcuts. |
| Performance Analyzer | **Execute ▾** (main toolbar and Visual Query): *Execute with Performance Analyzer* (Ctrl+F5: actual plan + client statistics), *Execute with Detailed Performance Analyzer* (Ctrl+Shift+F5: also reads per table and CPU / time from STATISTICS IO / TIME) and *Show estimated plan* (Ctrl+L: the query isn't run). Plain Execute (F5) always runs normally. The **Execution plan** tab draws the plan right to left (arrow width = rows, cost bar per operator, warnings such as spills, implicit conversions and estimates off by ×N), shows the selected operator's details and a *worth a look* list, offers a missing index as CREATE INDEX, and saves `.sqlplan` files. Detailed runs add a **Reads & time** tab (reads per table, sortable, with each one's share; server CPU / elapsed / compile time and each statement's own time). The **Client statistics** tab is one board for the whole app: Performance Analyzer runs from every tab, grouped by query (*Query 5 · this tab* first), each run labelled ⚡ Analyzer or ⚡ Detailed, with ▲ / ▼ against the same query's previous run, a per-query average, and server CPU / elapsed / logical reads for Detailed runs. Edited SQL is marked *SQL changed* and still compared (Settings › Performance Analyzer › *Compare runs across SQL changes*). Closed tabs' runs stay until Reset; the board keeps the last 20 runs for the session. Plans need the SHOWPLAN permission; without it the query runs normally and Messages says why there's no plan. |
| Running | Execute buttons get a moving dashed yellow frame while a query runs, then solid green (red after errors) for 5 seconds. A **Windows notification** says when a query finished (Settings: when you're not looking at it, always, or never); click it to go back to the query. |
| Editor | **Autocomplete** opens once per word: after two letters, after `alias.` (that table's columns) or `schema.` (its tables), or with Ctrl+Space. It lists the query's **table aliases** (`oi → dbo.OrderItems`), its **CTEs and FROM subselects** with the columns they return (also through aliases and `*`), the columns of the tables the query uses, tables and views, functions, types and keywords (names starting with what you typed first), filters as you type and closes at a space or punctuation; Esc closes it for that word. ↑ ↓ PgUp PgDn move, Tab / Enter inserts; a side panel shows a function's syntax or where a column comes from. A function is inserted as `NAME()` with the caret inside. **Function help**: inside a call, the parameters show above the line with the current one in bold (Esc hides them); hover a function name for its syntax and what it does. **Right-click**: Cut, Copy, Paste, **Comment out** (wraps the selection in `/* … */`), **Remove comment** (a `/* … */` around or at the selection, or `--` lines), **Beautify** (clauses, joins, ON / AND / OR and CASE legs on their own lines, list items one per line, subselects indented, keywords and built-in functions uppercased; comments and names kept). **Ctrl+F** find (orange highlights, ↑ / ↓, Enter / Shift+Enter, F3, match case) and **Ctrl+H** replace (To replace / Replace with, Replace, Replace all). |
| Visual Query | **⧉ Visual Query** in the toolbar, or right-click a table → **Add to Visual Query**, or drag tables from the explorer onto the canvas. Each source is a box of columns: tick columns for the SELECT, **drag a column onto a column of another source to join**. The join dialog sets Inner / Left / Right / Full and any number of conditions (column-to-column, optionally with **COLLATE**, or column-to-value, AND / OR). Real foreign keys become joins automatically. **Query options**: DISTINCT, TOP (n / PERCENT / WITH TIES). Right panel, **Customizing**: sections (click a heading to hide or show it; a section with more than 5 items starts hidden when you open a block) for output columns (order, aliases, **COUNT / SUM / AVG / MIN / MAX**, which group the query by the other columns, **calculated columns** with any SQL expression, and **CASE columns** built leg by leg in their own dialog: WHEN conditions with AND / OR, THEN, ELSE, AS), WHERE filters (incl. IN / EXISTS with a subquery, and **+ SQL condition** for anything typed as SQL, like `1 = 1`), **HAVING** (same) and **ORDER BY**. The toolbar's **Database** dropdown moves a Visual Query to another database. **Formatting**: steps per output column, applied in order before any aggregate: **CONVERT / TRY_CONVERT** (type and style), **CAST / TRY_CAST**, **COALESCE** (fallbacks), **time** (SECOND, MINUTE, HOUR, DAY, WEEK (ISO), MONTH, QUARTER, YEAR as numbers; SO… / EO… DAY, WEEK (Monday / Sunday), MONTH, QUARTER, YEAR as the first / last date of the period) and **COLLATE** (the server's collations); formatted columns show ƒ on the canvas, and opening SQL in Visual Query reads these wrappers back as steps. The **strip** above the canvas holds **CTEs** (WITH; drag a CTE chip onto a canvas to use it) and the **parts of the result** combined with UNION ALL / UNION / EXCEPT / INTERSECT, and every **subselect** (**+ Subselect** adds an inline SELECT as a source; right-click a chip to rename or remove). **Pan** with the middle mouse button anywhere, or by dragging the empty canvas with the left button; the canvas grows as you move boxes outward. **⇢ Flow** shows the whole statement step by step (CTEs → sources & joins → filter → group → columns → combine → sort → result); click a step to see its SQL or *Preview top 100 up to this step*, double-click to edit it. The generated SQL updates live below; **▶ Execute** (or F5) runs it right in Visual Query (Execute and the previews wait while a query runs), with the results under the SQL. The SQL and Results panes fold to their heading (click it; Ctrl+R for the results) and resize by dragging their top edge; the right panel folds to a strip at the edge (› in its top bar), and *Preview top 100* / *Preview top 100 up to this step* run there too; *Copy* or *Open in new query* take the SQL elsewhere. Values are quoted for you from the column type; start a value with `=` to type SQL (e.g. `=GETDATE()`). |
| Open SQL in Visual Query | **⇢ Open in Visual Query** in the toolbar opens the SELECT in the active query tab (the selection, or the statement at the cursor) in a new Visual Query: CTEs, UNION parts, subselects, joins, columns, aggregates, CASE, WHERE, GROUP BY / HAVING, ORDER BY, TOP and DISTINCT become editable. Whatever Visual Query can't show is **kept as written**: a single condition, sort or column (as a calculated column), a whole SELECT (APPLY, a CTE with UNION, GROUP BY ROLLUP …; edited as SQL, marked ≡ in the strip), or OFFSET / FOR / OPTION after the ORDER BY. Table hints such as `WITH (NOLOCK)` are kept. A summary lists what was kept. SQL written by Visual Query starts with `/*Created with LeanSQL*/` and a `-- LeanSQL layout:` line (turn it off in Settings), so opening it in Visual Query again puts every box back where it was; without a layout line, tables are arranged by their joins. |
| Editor | T-SQL highlighting, line numbers, current-line highlight. One connection per tab that stays open, so temp tables and `SET` options persist between runs (like SSMS). |
| Running | Runs the selection, or the whole script if nothing is selected. Splits on `GO` (incl. `GO n`). Runs in the background and can be cancelled. **Results stream in**: a result's tab appears with its first rows within moments and counts up while the rest arrive (live rows/s in the status bar). Cancelling keeps the rows already received. |
| Results | One tab per result set + Messages (PRINT output, row counts, errors with the line number in your script; double-click an error to jump to it). Virtualised grid, NULLs in grey italics, row numbers. |
| Copy / export | `Ctrl+C` copies selected cells; `Ctrl+Shift+C` or *Copy with headers* adds column names (no selection = whole result). *Export CSV* (UTF-8, Excel-friendly). |
| Menu (☰) | **Settings** (rows kept in memory per result set) and **About**. |
| Look | Dark and light themes, switched with the pill toggle in the toolbar (remembered between runs). Result grids have solid row lines and dotted column lines. The object explorer scrolls smoothly, 40 px per wheel notch. |
| Dialogs | Confirmations and errors use LeanSQL's own themed dialog (e.g. *Save / Don't save / Cancel*), never the plain Windows message box. |
| Files | Open / save `.sql` files. Unsaved tabs are marked with `•`, and you're asked before closing. |

## Keyboard shortcuts

| Keys | Action |
|---|---|
| `F5` / `Ctrl+E` | Execute selection or whole query |
| `Ctrl+F5` / `Ctrl+Shift+F5` | Execute with Performance Analyzer / Detailed Performance Analyzer |
| `Ctrl+L` | Show the estimated plan (doesn't run the query) |
| `Alt+Break` | Cancel running query |
| `Ctrl+N` | New query (same server and database as the current tab) |
| `Ctrl+O` / `Ctrl+S` / `Ctrl+Shift+S` | Open / Save / Save as |
| `Ctrl+W` | Close tab |
| `Ctrl+R` | Show / hide results pane |
| `Ctrl+Shift+C` | Copy with headers (in the grid) |

## Where things are stored

* Settings (theme, row limit): `%APPDATA%\LeanSQL\settings.json`.
* Overflow rows of big results: `%TEMP%\LeanSQL\*.rows`, deleted automatically when the result is closed or the app exits.
* Table Organizer folders: `%APPDATA%\LeanSQL\organizer.json` (folder names and colours, table and column names; **no data, no passwords**). A damaged file is kept as `organizer.json.bad`.
* Favourites: `%APPDATA%\LeanSQL\favourites.json` (server, auth type, username, database, options; **no passwords**).
* Saved passwords: Windows Credential Manager → *Windows Credentials* → generic entries named `LeanSQL:<id>`.

## Limits worth knowing

* Each result set keeps the first **100,000 rows** in memory for the grid (☰ → Settings, 1,000 to 1,000,000). Rows beyond that go to a temporary file that deletes itself, so **Export CSV and copying a whole result always include every row**. The tab header says e.g. *Results 1 (100,000 of 1,284,113)*.
* Memory: roughly 0.6–1.2 KB per row for a 12-column text table (≈ 80 MB per 100,000 rows), less when values repeat, since repeated values within a column are stored once. Copying a whole result is capped at Excel's 1,048,575 rows; use Export CSV beyond that.
* Cell values longer than 1,000 characters show a shortened preview (ending in "…") in the grid; **copy and Export CSV always use the full value**. Long values are kept in a self-deleting temp file, so they don't fill memory. Binary values are shown as full hex.
* While a result is still loading, selected cells can be copied; copying the whole result and Export CSV become available once every row has arrived, so they are always complete.
* *Network packet size* (connect dialog, saved with favourites): Default 8 KB, 16 KB or 32 KB. Bigger packets can help large results over VPN or slow links.
* Spatial / `hierarchyid` columns show as hex (no extra assemblies are loaded).
* Always Encrypted decrypts for **reading**. Writing to encrypted columns needs parameterised queries, which SSMS builds for you from `DECLARE`d variables; LeanSQL doesn't do that yet. For Key Vault keys, your Entra account needs *unwrap key* rights on the vault; the sign-in from your last Entra connection is reused.
* Entra MFA signs in through your **web browser** (like `az login`), not the Windows account broker, which fails on many corporate networks. You sign in once per account per app run; tokens are kept in memory only. If your organisation blocks the Azure CLI sign-in app through Conditional Access, this mode won't work and IT would need to register an app for LeanSQL.
* Not included (on purpose, for now): IntelliSense, execution plans, designers, Agent jobs, Security node.

## Project layout

```
App.xaml(.cs)              styles, startup (settings → theme → Entra sign-in)
Themes/Dark.xaml, Light.xaml  every colour the app uses, same keys in both
Models/ConnectionProfile   connection settings + connection-string builder
Services/
  Theme                    switches Fluent + palette dictionaries, title bar, syntax colours
  ServerSession            a connected server, pooled connections per database
  QueryRunner              batch execution, result capture, messages
  ResultSet                streaming hand-off queue, rows in memory, overflow + long values on disk, value sharing
  TempStore                self-deleting append-only temp file (thread-safe)
  BatchSplitter            GO splitting (ignores GO inside strings/comments)
  ResultText               tab-separated / CSV formatting (pure)
  Metadata                 catalog queries for the explorer
  TableAnalysis            analyzer: catalog facts, column profiling, top values
  ValueFormat              how database values become text (invariant, like SSMS)
  FavouritesStore          favourites.json + saved passwords
  CredentialStore          Windows Credential Manager (P/Invoke)
  AppData                  JSON files in %APPDATA%\LeanSQL (atomic writes), AppSettings
  EntraAuth                browser-based Entra MFA sign-in → access token for the driver
  AlwaysEncryptedKeys      registers the Azure Key Vault key store for Always Encrypted
Builder/                   Visual Query model (Query → CTEs, parts, subqueries; QueryBlock = one SELECT) + SqlGenerator, Formatting (pure)
Views/Json/                JSON viewer panel (JsonPanel) and its lazy tree (JsonNode)
Views/Editing/             editor: SmartAssist (+ SmartAssistCheck), SqlCatalog (shared table/column cache), SqlWords (one list for highlighting, Beautify, autocomplete), SqlBeautifier, EditorMenu, FindBar,
                           SqlCompletion (+ CompletionSource, CompletionPopup), FunctionCatalog, SignatureHelp
Builder/Import/            SqlImport + QueryImporter: SQL → builder model with ScriptDom (pure; catalog lookup passed in)
Tests/                     import / generator round trips, formatting, Beautify, autocomplete and call detection (cd Tests; dotnet test)
Explorer/                  tree node model (no UI types) + builder
Services/Analysis/         database analysis (pure, tested): CatalogSql + CatalogReader + PictureBuilder (one catalog read), LeaveOut,
                           OverviewStats, Treemap, SchemaGraph, LinkGuesser, RelationshipFlags, AnalysisExport, CheckLink
Views/Analysis/            AnalysisWindow, OverviewView (+ TreemapView), SchemaMapView (+ MapPlan, MapScene, MapCanvas, MapSidePanel)
Views/                     MainWindow, QueryTab, AnalyzerTab (both IDocumentTab), ConnectWindow, SettingsWindow,
                           AboutWindow, ThemedDialog, ResultGrid, SmoothScroll, SqlEditor,
                           ResultsPanel (running SQL + result tabs, used by query tabs and Visual Query),
                           QueryBuilderTab + Builder/TableBox, Builder/JoinDialog, Builder/ConditionRows,
                           Builder/PanelRows, Builder/BlockStrip, Builder/FlowDiagram, Builder/CaseDialog, DragPan,
                           Builder/SidePanel (+ FormatRows)
Resources/TSQL.xshd        syntax rules (colours filled in by Theme)
Resources/LeanSQL.ico/.svg app icon ("cylinder prompt"), 16–256 px
```

Packages: `Microsoft.SqlServer.TransactSql.ScriptDom` 180.154.0 (T-SQL parser for opening SQL in Visual Query), `Microsoft.Data.SqlClient` 7.1.2, `Microsoft.Data.SqlClient.Extensions.Azure` 7.1.2 (Entra password sign-in), `Microsoft.Data.SqlClient.AlwaysEncrypted.AzureKeyVaultProvider` 7.1.2, `Azure.Identity` 1.21.0 (Entra MFA browser sign-in), `AvalonEdit` 6.3.1.120.

## License

LeanSQL is released under the [MIT License](LICENSE).

The NuGet packages it uses keep their own licenses: Microsoft.Data.SqlClient (and its Azure / Always Encrypted extensions), Azure.Identity, AvalonEdit and Microsoft.SqlServer.TransactSql.ScriptDom are all MIT-licensed.
