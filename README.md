# LeanSQL

A lightweight SQL Server query client for Windows, dark by default with a light mode. It covers what you use SSMS for every day (connect, browse objects, write and run T-SQL, read results) and leaves the rest out.

**Highlights**

- **Fast start-up and streaming results:** rows appear within moments and keep counting up while the rest arrive.
- **Table Organizer:** your own coloured folders of the tables you use most, next to the server tree.
- **Visual Query:** build SELECTs by dragging tables and columns, or open existing SQL as boxes and joins.
- **Performance Analyzer:** execution plans, reads per table and a run-by-run comparison board.
- **Database Analyzer:** an overview and an automatic schema map of a whole database, from one catalog read.
- **SmartAssist, autocomplete and function help** in the editor.
- **Dark and light themes** everywhere, including dialogs and the title bar.

Current version: **1.14.0**

## Contents

- [Build and run](#build-and-run)
- [Features](#features)
  - [Connecting](#connecting) · [Object explorer](#object-explorer) · [Table Organizer](#table-organizer) · [Table analyzer](#table-analyzer) · [Database Analyzer](#database-analyzer)
  - [Editor](#editor) · [Running and results](#running-and-results) · [Performance Analyzer](#performance-analyzer) · [Visual Query](#visual-query) · [Security](#security) · [Look, files and settings](#look-files-and-settings)
- [Keyboard shortcuts](#keyboard-shortcuts)
- [Where things are stored](#where-things-are-stored)
- [Limits worth knowing](#limits-worth-knowing)
- [Project layout](#project-layout)
- [License](#license)

## Build and run

Requirements: Windows 10 (20H1+) or 11, and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet run                     # debug run
```

Release build (fast start-up, one folder to copy anywhere):

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish
.\publish\LeanSQL.exe
```

Add `--self-contained true` if the target PC doesn't have the .NET 10 Desktop Runtime installed. The folder is larger, but nothing needs to be installed.

Tests:# LeanSQL

A lightweight SQL Server query client for Windows, mostly foused around Microsoft SQL Server and Azure SQL.  It utilizes SQL Server's querying parameters and tooling, but completely replaces the frontend UI, introduces custom parameters, views and tooling for a more modern look and feel. The application's focus is on every day (connect, browse objects, write and run T-SQL, read results, analyze performance) tasks, trying to create a simplified, milder learning curve app compared to alternatives like SSMS.

**Highlights**

- **Fast start-up and streaming results:** rows appear within moments and keep counting up while the rest arrive.
- **Table Organizer:** your own coloured folders of the tables you use most, next to the server tree.
- **Visual Query:** build SELECTs by dragging tables and columns, or open existing SQL as boxes and joins.
- **Performance Analyzer:** execution plans, reads per table and a run-by-run comparison board utilizing client statistics.
- **Database Analyzer:** an overview and an automatic schema map of a whole database, from one catalog read.
- **SmartAssist, autocomplete and function help** in the editor.
- **JSON parsing:** Automatic JSON parsing for JSON elements, with clear beautification and indentation. JSON elements are also extractable.
- **Dark and light themes** everywhere, including dialogs and editor canvases.

Current version: **1.14.0**

## Contents

- [Build and run](#build-and-run)
- [Features](#features)
  - [Connecting](#connecting) · [Object explorer](#object-explorer) · [Table Organizer](#table-organizer) · [Table analyzer](#table-analyzer) · [Database Analyzer](#database-analyzer)
  - [Editor](#editor) · [Running and results](#running-and-results) · [Performance Analyzer](#performance-analyzer) · [Visual Query](#visual-query) · [Security](#security) · [Look, files and settings](#look-files-and-settings)
- [Keyboard shortcuts](#keyboard-shortcuts)
- [Where things are stored](#where-things-are-stored)
- [Limits worth knowing](#limits-worth-knowing)
- [Project layout](#project-layout)
- [License](#license)

## Build and run

Requirements: Windows 10 (20H1+) or 11, and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet run                     # debug run
```

Release build (fast start-up, one folder to copy anywhere):

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish
.\publish\LeanSQL.exe
```

Add `--self-contained true` if the target PC doesn't have the .NET 10 Desktop Runtime installed. The folder is larger, but nothing needs to be installed.

Tests:

```powershell
cd Tests
dotnet test
```


# Features

## **Connecting**

#### Sign-in types
- **Windows authentication** and **SQL login**.
- **Microsoft Entra MFA (interactive):** you sign in through your web browser, like `az login`, not through the Windows account broker. You sign in once per account per app run, and tokens are kept in memory only.
- **Microsoft Entra password.**

#### Connection options
- **Encryption:** Optional / Mandatory / Strict.
- **Trust server certificate.**
- **Always Encrypted:** decrypts protected columns for reading. Keys come from the Windows certificate store or Azure Key Vault. For Key Vault, the sign-in from your last Entra connection is reused. Since decrpytion only happens on the client side, your query is evaluated first, then it will prompt you to authenticate, eliminating cases where an incorrectly written query will have to authenticated either if it can be run or not.
- **Network packet size:** Default 8 KB, 16 KB or 32 KB. Bigger packets can help large results over VPN or slow links, changeable in [Settings](#look-files-and-settings).
#### One connection per server and login
Connecting again to a server with the same login refreshes the open session instead of opening a second one, and LeanSQL tells you it did.

All of these options are saved with favourites.

#### Favourites
- Save any connection under a name.
- Double-click a favourite, or pick it and click **Connect**, to reconnect in one click.
- Passwords (SQL login / Entra password) are optional. They are stored in **Windows Credential Manager**, never in a file.
- When wanting to update a connection already saved, left click anywhere on the favourited connection's card in the top pane, edit whatever you may need to, then press save again on the bottom.


## **Object explorer**

#### The tree
- Multiple servers → databases (system databases grouped) → tables, views, procedures, functions → columns with type, PK / FK and nullability.
- **Security** folders at server and database level (see [Security](#security)).
- Loads lazily as you expand, with a **filter box** at the top.
- Smooth scrolling, 40 px per wheel notch.

#### Two views
The switch at the top of the explorer flips between **Servers** (the tree) and **Table Organizer** (your own folders, see [Table Organizer](#table-organizer)).

#### Right-click a table
- **Select top 1000 rows**
- **Analyze table** (see [Table analyzer](#table-analyzer))
- **Add to Visual Query** (see [Visual Query](#visual-query))
- **Add to Table Organizer ▸** a folder, or New folder… (also on a table's columns)
- **Insert name into query**, **Copy name**, **Refresh**

#### Right-click a database
- **New query**
- **Analyze database…** and **Database schema map…** (online databases only, see [Database Analyzer](#database-analyzer))
- **Refresh**

The server node also has **Disconnect**.

#### Picking several tables
**Ctrl+click** several tables of one database. The picked rows are shaded like the hover. Right-click one of them for:
- **Add N tables to Visual Query** (see [Visual Query](#visual-query))
- **Add N tables to Table Organizer** (see [Table Organizer](#table-organizer))

#### Dragging
- Tables and views onto a **Visual Query** canvas, or onto a **query editor**, which inserts the quoted name.
- Tables and table columns into the **Table Organizer**. Dragging onto its button switches the view.

## **Table Organizer**

Most databases have hundreds of tables, and you use a handful of them every day. The Table Organizer keeps those tables in your own folders, so you don't have to dig through the server tree each time.

Switch to it at the top of the object explorer: **Servers | Table Organizer**.
#### Folders
- **+ New folder** creates a folder at the top level. Right-click a folder › **New folder inside** to nest one.
- Right-click a folder for **Rename**, **Colour** and **Remove…**.
- **Colour:** 10 presets or any `#RRGGBB` value. Only the folder icon is coloured, and subfolders don't inherit it. The presets have a dark-theme and a light-theme shade; a custom colour is used as typed in both themes.
- **Expand all / Collapse all** works on a folder and everything inside it. On empty space, it works on the whole organizer.
#### Adding tables
- In the **Servers** view, right-click a table (or a single column of a table) › **Add to Table Organizer ▸** and pick a folder, or **New folder…**.
- Or drag tables and columns onto the **Table Organizer** button. The view switches over, and you drop them on a folder.
- **Ctrl+click** several tables of one database in the Servers view, then right-click one of them › **Add N tables to Table Organizer ▸**.
#### Arranging
- Drag a folder or table onto the **top or bottom edge** of a row to put it above or below that row. A line shows where it will go.
- Drag it **onto a folder** to put it inside. The folder is highlighted.
- Moving a folder into another folder asks first.
- A strip at the bottom takes a folder back to the top level.
- **Ctrl+click** several tables to drag them together, or right-click them › **Move N tables to ▸** / **Remove N tables**.
#### Using tables from the organizer
Right-click a table:

- **Select top 1000 rows** (only the picked columns, if you added single columns)
- **Add to Visual Query**
- **Show in Servers view** (also a double-click)
- **Insert name into query**
- **Copy name**
- **Remove**

Right-click a folder › **Open in Visual Query** to open all of its tables in one go. You get one Visual Query per connected server. Tables on servers that aren't connected are left out, after asking.

You can also drag a table from the organizer onto a Visual Query canvas, or onto a query editor to insert its name.

#### Table state

- Tables on a server that isn't connected are **dimmed** and offer to connect first.
- Tables that no longer exist are marked **⚠ not found**.
- The state comes from the object lists LeanSQL already reads, so the organizer runs no extra queries and needs no extra permissions.

#### Settings and storage

- **Settings › Table Organizer** can hide the explorer's filter box while the organizer is showing.
- The folders are saved in `%APPDATA%\LeanSQL\organizer.json`. The file holds only names: folder names and colours, and server, database, table and column names. **It holds no data and no passwords.** A damaged file is kept as `organizer.json.bad`.

## **Table analyzer**

Right-click a table › **Analyze table**. The analysis opens in its own tab.

#### Table facts
- Row count and space used (data / indexes).
- Created and schema-changed dates.
- Partitions and temporal type.

#### Columns
Every column with its type, nullability, PK / FK (with the target), identity, and default or computed definition.

#### Indexes and keys
- All indexes, with key and included columns and filters.
- Foreign keys in **both directions**: the ones this table has, and the ones that point at it.

#### Profiling columns
Profiling only runs when you ask for it, since it reads the table's data.
- **Profile columns** adds null count / %, distinct count, min and max for every column, in one pass.
- Choose how much to read: the first **100k** rows, the first **1M** rows, or the **whole table**.
- Select a column to see its **10 most common values**.

## **Database Analyzer**

Right-click a database › **Analyze database…** (opens on the Overview tab) or **Database schema map…** (opens on the Schema map tab).

#### How it reads
- There's one window per database. Opening it again brings the existing window back.
- Everything comes from **one catalog read**: no table scans, no DMVs and no extra permissions such as VIEW DATABASE STATE.
- You can **Cancel** at any time while it reads.
- Only online databases can be analyzed.

#### Overview tab
- **Tiles:** schemas, app prefixes, tables, columns, rows, data size, and tables without a key.
- **Data volume treemap,** by schema or by app prefix.
- **Largest tables** by size, rows or row width.
- **Breakdown** and **column types.**
- **Findings:** tables with no key, empty tables, rows over 8,060 bytes, and (max) columns.
- Click any of these to **filter the tables list** to what it counts.

#### Schema map tab
- Read-only boxes with **crow's-foot foreign-key lines**, grouped and laid out automatically. Connected tables form groups, and referenced tables sit to the right of the tables that reference them.
- **Whole database** or **Around a table:** 1–3 steps out from one table, with each direction counted on its own. So two fact tables that share a date dimension don't pull each other in.
- Tables without foreign keys to other tables are listed under **No links**.
- For the selected table, every reference is flagged: **indexed / no index / cascade / self / not trusted**.

#### Guessed links
- **Guess links from names** draws likely relationships that have no foreign key, as grey dashed lines. Each guess is scored, and only guesses at **75% or more** are drawn.
- History keys like (EndDate, ID) count as ID.
- Generic column names (`Id`, `Code`, `Name`, `Type`, `Status`, `CreatedBy`, `ModifiedBy`, `UpdatedBy`) are never guessed from.
- **Check this link** tests a guess against the data, using the first 1,000 non-NULL values. It's the only part of the Database Analyzer that reads table data.
- The options are in **Settings › Database Analyzer**.

#### Leave out, query and export
- **Leave out** hides whole schemas, such as ETL staging schemas, from the analysis. The choice is remembered per database.
- **Open query** shows the column query in a query tab.
- **Export:** CSV (column rows, table summary, relationships), or the map as PNG / SVG.

## **Editor**

#### Basics
- T-SQL highlighting, line numbers, current-line highlight.
- One connection per tab that stays open, so temp tables and `SET` options persist between runs, like SSMS.

#### Autocomplete
- Opens **once per word**: after two letters, after `alias.` (that table's columns) or `schema.` (its tables), or with **Ctrl+Space**.
- Lists the query's **table aliases** (`oi → dbo.OrderItems`), its **CTEs and FROM subselects** with the columns they return (also through aliases and `*`), the columns of the tables the query uses, tables and views, functions, types and keywords. Names that start with what you typed come first.
- Filters as you type, and closes at a space or punctuation. **Esc** closes it for that word.
- **↑ ↓ PgUp PgDn** move, **Tab / Enter** inserts. A function is inserted as `NAME()` with the caret inside.
- A side panel shows a function's syntax, or where a column comes from.

#### Function help
- Inside a call, the parameters show above the line, with the current one in bold. **Esc** hides them.
- Hover a function name for its syntax and what it does.

#### SmartAssist
- Half a second after you stop typing, mistakes get a wavy underline: **red** for a table or column that doesn't exist in the tab's database, **yellow** for a syntax error.
- Hover one for the reason and a fix (*Did you mean dbo.Samples?* → **Use dbo.Samples**), or **Ignore** that name.
- It never flags CTEs, #temp tables, table variables, tables the script creates itself, system views or linked servers. If the database's object list can't be read, it flags nothing.

#### Right-click menu
- Cut, Copy, Paste.
- **Comment out:** wraps the selection in `/* … */`.
- **Remove comment:** removes a `/* … */` around or at the selection, or `--` from the selected lines.
- **Beautify:** clauses, joins, ON / AND / OR and CASE legs on their own lines, list items one per line, subselects indented, keywords and built-in functions uppercased. Comments and names are kept.

#### Find and replace
- **Ctrl+F:** matches get orange highlights. Move with ↑ / ↓, Enter / Shift+Enter or F3. Match case is an option.
- **Ctrl+H:** To replace / Replace with, then **Replace** or **Replace all**.

#### Settings
**Settings › Editor** turns SmartAssist (and each kind of check), autocomplete and function help on or off.

## **Running and results**

#### Running
- Runs the selection, or the whole script if nothing is selected.
- Splits on `GO`, including `GO n`. `GO` inside strings and comments is ignored.
- Runs in the background and can be cancelled (Alt+Pause / Ctrl+Break).
- **Results stream in:** a result's tab appears with its first rows within moments and counts up while the rest arrive, with live rows/s in the status bar. Cancelling keeps the rows already received.

#### While it runs, and after
- The Execute buttons get a moving dashed **yellow frame** while a query runs, then turn solid **green** (or **red** after errors) for 5 seconds.
- A **Windows notification** says when a query has finished. In Settings, choose whether it shows when you're not looking at the query, always, or never. Click it to go back to the query.

#### Results
- One tab per result set, plus **Messages**: PRINT output, row counts, and errors with the line number in your script. Double-click an error to jump to that line.
- A virtualised grid with row numbers, solid row lines and dotted column lines. NULLs show in grey italics.

#### Copying and export
- **Ctrl+C** copies the selected cells. **Ctrl+Shift+C** or *Copy with headers* adds column names. With no selection, both copy the whole result.
- Right-click a cell for **Copy**, **Copy with headers**, **Copy value** (the whole value, untruncated and as-is) and **Copy column name**. Right-clicking outside the selection selects that cell first.
- **Export CSV** writes UTF-8, Excel-friendly CSV.
- Copying a whole result and Export CSV always include every row, even past the in-memory limit (see [Limits worth knowing](#limits-worth-knowing)).

#### JSON viewer
- Text columns holding JSON get a **{ }** mark.
- Double-click the cell, right-click › **Open JSON viewer**, or press **Ctrl+J** to open the full value in a panel beside the results.
- **Tree view:** types coloured, find, expand all, and **Parse inner** for JSON stored inside a string. Or switch to **indented text**.
- Step through rows with **◂ ▸**, or turn on *Follow the grid*.
- For the selected value: its **JSON path**, **Copy JSON_VALUE / JSON_QUERY(…)**, and an **array of objects as a table**.

## **Performance Analyzer**

#### Three ways to run
Under **Execute ▾**, in the main toolbar and in Visual Query:
- **Execute with Performance Analyzer** (Ctrl+F5): the actual plan and client statistics.
- **Execute with Detailed Performance Analyzer** (Ctrl+Shift+F5): also reads per table, and CPU / time from STATISTICS IO / TIME.
- **Show estimated plan** (Ctrl+L): the query isn't run.

Plain **Execute** (F5) always runs normally.

#### Execution plan tab
- Draws the plan right to left. Arrow width shows rows, and each operator has a cost bar.
- Flags warnings such as spills, implicit conversions, and estimates that are off by ×N.
- Shows the selected operator's details and a **worth a look** list.
- Offers a missing index as a ready **CREATE INDEX** statement.
- Saves plans as `.sqlplan` files.

#### Reads & time tab
Detailed runs only:
- Reads per table, sortable, with each table's share.
- Server CPU, elapsed and compile time, and each statement's own time.

#### Client statistics board
- One board for the **whole app**, collecting Performance Analyzer runs from every tab.
- Runs are grouped by query, with this tab's query first (*Query 5 · this tab*). Each run is labelled **⚡ Analyzer** or **⚡ Detailed**.
- **▲ / ▼** compares each run with the same query's previous run, and each query gets an average. Detailed runs add server CPU, elapsed time and logical reads.
- Edited SQL is marked *SQL changed* and still compared. Turn this off in **Settings › Performance Analyzer › Compare runs across SQL changes**.
- Runs from closed tabs stay until you click **Reset**. The board keeps the last 20 runs of the session.

#### Permissions
Plans need the **SHOWPLAN** permission. Without it, the query runs normally and Messages says why there's no plan.

## **Visual Query**

#### Starting one
- **⧉ Visual Query** in the toolbar (Ctrl+Shift+Q).
- Right-click a table › **Add to Visual Query**, or Ctrl+click several tables › **Add N tables to Visual Query**.
- Drag tables from the explorer or the Table Organizer onto the canvas.
- Right-click a Table Organizer folder › **Open in Visual Query**.

#### Sources and joins
- Each source is a box of columns. Tick columns to add them to the SELECT.
- **Drag a column onto a column of another source to join them.** Real foreign keys become joins automatically.
- The **join dialog** sets Inner / Left / Right / Full and any number of conditions: column-to-column (optionally with **COLLATE**) or column-to-value, combined with AND / OR.
- **Query options:** DISTINCT, and TOP (n / PERCENT / WITH TIES).
- The toolbar's **Database** dropdown moves a Visual Query to another database.

#### Customizing panel
The right panel has a section for each part of the query. Click a heading to hide or show it. A section with more than 5 items starts hidden when you open a block.
- **Output columns:** order, aliases and **COUNT / SUM / AVG / MIN / MAX** (which group the query by the other columns).
- **Calculated columns** with any SQL expression.
- **CASE columns,** built leg by leg in their own dialog: WHEN conditions with AND / OR, THEN, ELSE and AS.
- **WHERE** filters, including IN / EXISTS with a subquery. **+ SQL condition** takes anything typed as SQL, like `1 = 1`.
- **HAVING** (same options as WHERE) and **ORDER BY**.

Values are quoted for you from the column type. Start a value with `=` to type SQL instead, for example `=GETDATE()`.

#### Formatting
Formatting steps are set per output column, and run in order before any aggregate:
- **CONVERT / TRY_CONVERT** (type and style), **CAST / TRY_CAST**.
- **COALESCE** with fallbacks.
- **Time:** SECOND, MINUTE, HOUR, DAY, WEEK (ISO), MONTH, QUARTER and YEAR as numbers, or the first / last date of a DAY, WEEK (Monday / Sunday), MONTH, QUARTER or YEAR.
- **COLLATE** with the server's collations.

Formatted columns show **ƒ** on the canvas.

#### CTEs, UNION parts and subselects
The strip above the canvas holds:
- **CTEs** (WITH). Drag a CTE chip onto a canvas to use it as a source.
- The **parts of the result**, combined with UNION ALL / UNION / EXCEPT / INTERSECT.
- Every **subselect**. **+ Subselect** adds an inline SELECT as a source.

Right-click a chip to rename or remove it.

#### Canvas
- **Pan** with the middle mouse button anywhere, or by dragging the empty canvas with the left button.
- The canvas grows as you move boxes outward.

#### Flow view
**⇢ Flow** shows the whole statement step by step: CTEs → sources and joins → filter → group → columns → combine → sort → result.
- Click a step to see its SQL, or **Preview top 100 up to this step**.
- Double-click a step to edit it.

#### SQL and results
- The generated SQL updates live below the canvas.
- **▶ Execute** (or F5) runs it right in Visual Query, with the results under the SQL. Execute and the previews wait while a query is running.
- The SQL and Results panes fold to their heading (click it, or Ctrl+R for the results) and resize by dragging their top edge. The right panel folds to a strip at the edge (› in its top bar).
- **Copy** or **Open in new query** take the SQL elsewhere.

#### Opening existing SQL
**⇢ Open in Visual Query** (Ctrl+Shift+B) opens the SELECT in the active query tab (the selection, or the statement at the cursor) in a new Visual Query.
- CTEs, UNION parts, subselects, joins, columns, aggregates, CASE, WHERE, GROUP BY / HAVING, ORDER BY, TOP and DISTINCT all become editable. Formatting wrappers are read back as formatting steps.
- Whatever Visual Query can't show is **kept as written**: a single condition, sort or column (as a calculated column), a whole SELECT (APPLY, a CTE with UNION, GROUP BY ROLLUP …; edited as SQL and marked ≡ in the strip), or OFFSET / FOR / OPTION after the ORDER BY.
- Table hints such as `WITH (NOLOCK)` are kept.
- A summary lists what was kept as written.
- SQL written by Visual Query starts with `/*Created with LeanSQL*/` and a `-- LeanSQL layout:` line, so opening it again puts every box back where it was (turn this off in Settings). Without a layout line, tables are arranged by their joins.

## **Security**

#### Where to find it
**Security** folders in the object explorer:
- At server level: **Logins** and **Server roles**.
- In every database: **Users** and **Roles**.

#### Opening a login, user or role
Double-click one, or right-click › **Open**, to see:
- Its **roles**, as checkboxes.
- For a role, its **members** (add / remove).
- For a login, whether it's **enabled**.
- Its **effective permissions:** direct, through roles and nested roles, through public, and what fixed roles such as db_datareader imply.

#### Change scripts
Nothing changes on the server while you edit. Your changes build a **change script** (`ALTER ROLE … ADD / DROP MEMBER`, `ALTER LOGIN … ENABLE / DISABLE`), which you can open in a query tab to review, or run in one transaction.

## **Look, files and settings**

#### Themes
- **Dark and light** themes, switched with the pill toggle in the toolbar and remembered between runs.
- The Windows title bar follows the theme.
- Confirmations and errors use LeanSQL's own themed dialog (for example *Save / Don't save / Cancel*), never the plain Windows message box.

#### Files
- Open and save `.sql` files.
- Unsaved tabs are marked with **•**, and you're asked before closing them.

#### Settings
Open **☰ › Settings** (**☰ › About** shows the version). The sections include:
- Rows kept in memory per result set.
- **Editor:** SmartAssist, autocomplete, function help.
- **Keyboard shortcuts** (see below).
- **Table Organizer**, **Performance Analyzer** and **Database Analyzer** options.
- Query-finished notifications and the Visual Query layout line.

## Keyboard shortcuts

Every command can have up to two shortcuts: change them in **Settings › Keyboard shortcuts**. The defaults:

| Keys | Action |
|---|---|
| `F5` / `Ctrl+E` | Execute selection or whole query |
| `Ctrl+F5` | Execute with Performance Analyzer |
| `Ctrl+Shift+F5` | Execute with Detailed Performance Analyzer |
| `Ctrl+L` | Show the estimated plan (doesn't run the query) |
| `Alt+Pause` / `Ctrl+Break` | Cancel the running query |
| `Ctrl+R` | Show / hide results |
| `Ctrl+N` | New query (same server and database as the current tab) |
| `Ctrl+Shift+N` | New connection |
| `Ctrl+Shift+Q` | New Visual Query |
| `Ctrl+Shift+B` | Open in Visual Query |
| `Ctrl+O` / `Ctrl+S` / `Ctrl+Shift+S` | Open / Save / Save as |
| `Ctrl+W` | Close tab |
| `Ctrl+K` / `Ctrl+Shift+K` | Comment out / Remove comment |
| `Ctrl+Shift+F` | Beautify |
| `Ctrl+F` / `Ctrl+H` | Find / Replace |
| `F3` / `Shift+F3` | Find next / previous |
| `Ctrl+Space` | Autocomplete |
| `Ctrl+Shift+C` | Copy with headers (in the grid) |
| `Ctrl+J` | JSON viewer |

Editing keys (Ctrl+C / X / V / Z / Y / A, Esc, Enter, Tab, arrows) stay fixed.

## Where things are stored

- Settings: `%APPDATA%\LeanSQL\settings.json`.
- Table Organizer folders: `%APPDATA%\LeanSQL\organizer.json` (names only; **no data, no passwords**). A damaged file is kept as `organizer.json.bad`.
- Favourites: `%APPDATA%\LeanSQL\favourites.json` (server, auth type, username, database, options; **no passwords**).
- Saved passwords: Windows Credential Manager → *Windows Credentials* → generic entries named `LeanSQL:<id>`.
- Overflow rows of big results: `%TEMP%\LeanSQL\*.rows`, deleted automatically when the result is closed or the app exits.

## **Limits worth knowing**

- Each result set keeps the first **100,000 rows** in memory for the grid (☰ → Settings, 1,000 to 1,000,000). Rows beyond that go to a temporary file that deletes itself, so **Export CSV and copying a whole result always include every row**. The tab header says e.g. *Results 1 (100,000 of 1,284,113)*.
- Memory: roughly 0.6–1.2 KB per row for a 12-column text table (≈ 80 MB per 100,000 rows), less when values repeat. Copying a whole result is capped at Excel's 1,048,575 rows; use Export CSV beyond that.
- Cell values longer than 1,000 characters show a shortened preview in the grid; **copy and Export CSV always use the full value**. Binary values are shown as full hex.
- While a result is still loading, selected cells can be copied; copying the whole result and Export CSV become available once every row has arrived.
- *Network packet size* (connect dialog): Default 8 KB, 16 KB or 32 KB. Bigger packets can help large results over VPN or slow links.
- Spatial / `hierarchyid` columns show as hex (no extra assemblies are loaded).
- Always Encrypted decrypts for **reading** only. Writing to encrypted columns needs parameterised queries, which LeanSQL doesn't build yet. For Key Vault keys, your Entra account needs *unwrap key* rights on the vault.
- Entra MFA signs in through your **web browser** (like `az login`), not the Windows account broker. Tokens are kept in memory only. If your organisation blocks the Azure CLI sign-in app through Conditional Access, this mode won't work.
- Not included, on purpose: designers and SQL Server Agent jobs.

## Project layout

```
App.xaml(.cs)              styles, startup (settings → theme → Entra sign-in)
Themes/Dark.xaml, Light.xaml  every colour the app uses, same keys in both
Models/ConnectionProfile   connection settings + connection-string builder
Explorer/                  tree node model (no UI types), builder, ExplorerPath
Services/
  ServerSession            a connected server, pooled connections per database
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
  Security                 logins, roles, effective permissions, change scripts
  FavouritesStore, CredentialStore, AppData, EntraAuth, AlwaysEncryptedKeys, Theme
Builder/                   Visual Query model + SqlGenerator, Formatting; Import/ (SQL → model with ScriptDom)
Views/
  MainWindow (+ .Organizer, .Analysis, .Selection)
  Organizer/               OrganizerPanel (+ DragDrop), OrganizerItems, ColourPicker, FolderMenu
  Analysis/                AnalysisWindow, OverviewView, TreemapView, SchemaMapView, MapCanvas …
  Builder/                 Visual Query boxes, join lines, dialogs, side panel, strip, flow diagram
  Editing/                 SmartAssist, autocomplete, function help, Beautify, find bar
  Performance/             PlanView, ReadsTimeView, ClientStatsView
  Json/                    JSON viewer
  QueryTab, ResultsPanel, ResultGrid, SecurityTab, SettingsWindow, ThemedDialog …
Resources/                 TSQL.xshd syntax rules, app icon
Tests/                     xUnit tests (cd Tests; dotnet test)
```

Packages: `Microsoft.Data.SqlClient` 7.1.2 (+ `Extensions.Azure` and `AlwaysEncrypted.AzureKeyVaultProvider` 7.1.2), `Azure.Identity` 1.21.0, `AvalonEdit` 6.3.1.120, `Microsoft.SqlServer.TransactSql.ScriptDom` 180.154.0.

## License

LeanSQL is released under the [MIT License](LICENSE).

The NuGet packages it uses keep their own licenses: Microsoft.Data.SqlClient (and its Azure / Always Encrypted extensions), Azure.Identity, AvalonEdit and Microsoft.SqlServer.TransactSql.ScriptDom are all MIT-licensed.


```powershell
cd Tests
dotnet test
```


# Features

## **Connecting**

#### Sign-in types
- **Windows authentication** and **SQL login**.
- **Microsoft Entra MFA (interactive):** you sign in through your web browser, like `az login`, not through the Windows account broker. You sign in once per account per app run, and tokens are kept in memory only.
- **Microsoft Entra password.**

#### Connection options
- **Encryption:** Optional / Mandatory / Strict.
- **Trust server certificate.**
- **Always Encrypted:** decrypts protected columns for reading. Keys come from the Windows certificate store or Azure Key Vault. For Key Vault, the sign-in from your last Entra connection is reused.
- **Network packet size:** Default 8 KB, 16 KB or 32 KB. Bigger packets can help large results over VPN or slow links.

All of these options are saved with favourites.

#### Favourites
- Save any connection under a name.
- Double-click a favourite, or pick it and click **Connect**, to reconnect in one click.
- Passwords (SQL login / Entra password) are optional. They are stored in **Windows Credential Manager**, never in a file.

#### One connection per server and login
Connecting again to a server with the same login refreshes the open session instead of opening a second one, and LeanSQL tells you it did.

## **Object explorer**

#### The tree
- Multiple servers → databases (system databases grouped) → tables, views, procedures, functions → columns with type, PK / FK and nullability.
- **Security** folders at server and database level (see [Security](#security)).
- Loads lazily as you expand, with a **filter box** at the top.
- Smooth scrolling, 40 px per wheel notch.

#### Two views
The switch at the top of the explorer flips between **Servers** (the tree) and **Table Organizer** (your own folders, see [Table Organizer](#table-organizer)).

#### Right-click a table
- **Select top 1000 rows**
- **Analyze table** (see [Table analyzer](#table-analyzer))
- **Add to Visual Query**
- **Add to Table Organizer ▸** a folder, or New folder… (also on a table's columns)
- **Insert name into query**, **Copy name**, **Refresh**

#### Right-click a database
- **New query**
- **Analyze database…** and **Database schema map…** (online databases only, see [Database Analyzer](#database-analyzer))
- **Refresh**

The server node also has **Disconnect**.

#### Picking several tables
**Ctrl+click** several tables of one database. The picked rows are shaded like the hover. Right-click one of them for:
- **Add N tables to Visual Query**
- **Add N tables to Table Organizer ▸**

#### Dragging
- Tables and views onto a **Visual Query** canvas, or onto a **query editor**, which inserts the quoted name.
- Tables and table columns into the **Table Organizer**. Dragging onto its button switches the view.

## **Table Organizer**

Most databases have hundreds of tables, and you use a handful of them every day. The Table Organizer keeps those tables in your own folders, so you don't have to dig through the server tree each time.

Switch to it at the top of the object explorer: **Servers | Table Organizer**.
#### Folders
- **+ New folder** creates a folder at the top level. Right-click a folder › **New folder inside** to nest one.
- Right-click a folder for **Rename**, **Colour** and **Remove…**.
- **Colour:** 10 presets or any `#RRGGBB` value. Only the folder icon is coloured, and subfolders don't inherit it. The presets have a dark-theme and a light-theme shade; a custom colour is used as typed in both themes.
- **Expand all / Collapse all** works on a folder and everything inside it. On empty space, it works on the whole organizer.
#### Adding tables
- In the **Servers** view, right-click a table (or a single column of a table) › **Add to Table Organizer ▸** and pick a folder, or **New folder…**.
- Or drag tables and columns onto the **Table Organizer** button. The view switches over, and you drop them on a folder.
- **Ctrl+click** several tables of one database in the Servers view, then right-click one of them › **Add N tables to Table Organizer ▸**.
#### Arranging
- Drag a folder or table onto the **top or bottom edge** of a row to put it above or below that row. A line shows where it will go.
- Drag it **onto a folder** to put it inside. The folder is highlighted.
- Moving a folder into another folder asks first.
- A strip at the bottom takes a folder back to the top level.
- **Ctrl+click** several tables to drag them together, or right-click them › **Move N tables to ▸** / **Remove N tables**.
#### Using tables from the organizer
Right-click a table:

- **Select top 1000 rows** (only the picked columns, if you added single columns)
- **Add to Visual Query**
- **Show in Servers view** (also a double-click)
- **Insert name into query**
- **Copy name**
- **Remove**

Right-click a folder › **Open in Visual Query** to open all of its tables in one go. You get one Visual Query per connected server. Tables on servers that aren't connected are left out, after asking.

You can also drag a table from the organizer onto a Visual Query canvas, or onto a query editor to insert its name.

#### Table state

- Tables on a server that isn't connected are **dimmed** and offer to connect first.
- Tables that no longer exist are marked **⚠ not found**.
- The state comes from the object lists LeanSQL already reads, so the organizer runs no extra queries and needs no extra permissions.

#### Settings and storage

- **Settings › Table Organizer** can hide the explorer's filter box while the organizer is showing.
- The folders are saved in `%APPDATA%\LeanSQL\organizer.json`. The file holds only names: folder names and colours, and server, database, table and column names. **It holds no data and no passwords.** A damaged file is kept as `organizer.json.bad`.

## **Table analyzer**

Right-click a table › **Analyze table**. The analysis opens in its own tab.

#### Table facts
- Row count and space used (data / indexes).
- Created and schema-changed dates.
- Partitions and temporal type.

#### Columns
Every column with its type, nullability, PK / FK (with the target), identity, and default or computed definition.

#### Indexes and keys
- All indexes, with key and included columns and filters.
- Foreign keys in **both directions**: the ones this table has, and the ones that point at it.

#### Profiling columns
Profiling only runs when you ask for it, since it reads the table's data.
- **Profile columns** adds null count / %, distinct count, min and max for every column, in one pass.
- Choose how much to read: the first **100k** rows, the first **1M** rows, or the **whole table**.
- Select a column to see its **10 most common values**.

## **Database Analyzer**

Right-click a database › **Analyze database…** (opens on the Overview tab) or **Database schema map…** (opens on the Schema map tab).

#### How it reads
- There's one window per database. Opening it again brings the existing window back.
- Everything comes from **one catalog read**: no table scans, no DMVs and no extra permissions such as VIEW DATABASE STATE.
- You can **Cancel** at any time while it reads.
- Only online databases can be analyzed.

#### Overview tab
- **Tiles:** schemas, app prefixes, tables, columns, rows, data size, and tables without a key.
- **Data volume treemap,** by schema or by app prefix.
- **Largest tables** by size, rows or row width.
- **Breakdown** and **column types.**
- **Findings:** tables with no key, empty tables, rows over 8,060 bytes, and (max) columns.
- Click any of these to **filter the tables list** to what it counts.

#### Schema map tab
- Read-only boxes with **crow's-foot foreign-key lines**, grouped and laid out automatically. Connected tables form groups, and referenced tables sit to the right of the tables that reference them.
- **Whole database** or **Around a table:** 1–3 steps out from one table, with each direction counted on its own. So two fact tables that share a date dimension don't pull each other in.
- Tables without foreign keys to other tables are listed under **No links**.
- For the selected table, every reference is flagged: **indexed / no index / cascade / self / not trusted**.

#### Guessed links
- **Guess links from names** draws likely relationships that have no foreign key, as grey dashed lines. Each guess is scored, and only guesses at **75% or more** are drawn.
- History keys like (EndDate, ID) count as ID.
- Generic column names (`Id`, `Code`, `Name`, `Type`, `Status`, `CreatedBy`, `ModifiedBy`, `UpdatedBy`) are never guessed from.
- **Check this link** tests a guess against the data, using the first 1,000 non-NULL values. It's the only part of the Database Analyzer that reads table data.
- The options are in **Settings › Database Analyzer**.

#### Leave out, query and export
- **Leave out** hides whole schemas, such as ETL staging schemas, from the analysis. The choice is remembered per database.
- **Open query** shows the column query in a query tab.
- **Export:** CSV (column rows, table summary, relationships), or the map as PNG / SVG.

## **Editor**

#### Basics
- T-SQL highlighting, line numbers, current-line highlight.
- One connection per tab that stays open, so temp tables and `SET` options persist between runs, like SSMS.

#### Autocomplete
- Opens **once per word**: after two letters, after `alias.` (that table's columns) or `schema.` (its tables), or with **Ctrl+Space**.
- Lists the query's **table aliases** (`oi → dbo.OrderItems`), its **CTEs and FROM subselects** with the columns they return (also through aliases and `*`), the columns of the tables the query uses, tables and views, functions, types and keywords. Names that start with what you typed come first.
- Filters as you type, and closes at a space or punctuation. **Esc** closes it for that word.
- **↑ ↓ PgUp PgDn** move, **Tab / Enter** inserts. A function is inserted as `NAME()` with the caret inside.
- A side panel shows a function's syntax, or where a column comes from.

#### Function help
- Inside a call, the parameters show above the line, with the current one in bold. **Esc** hides them.
- Hover a function name for its syntax and what it does.

#### SmartAssist
- Half a second after you stop typing, mistakes get a wavy underline: **red** for a table or column that doesn't exist in the tab's database, **yellow** for a syntax error.
- Hover one for the reason and a fix (*Did you mean dbo.Samples?* → **Use dbo.Samples**), or **Ignore** that name.
- It never flags CTEs, #temp tables, table variables, tables the script creates itself, system views or linked servers. If the database's object list can't be read, it flags nothing.

#### Right-click menu
- Cut, Copy, Paste.
- **Comment out:** wraps the selection in `/* … */`.
- **Remove comment:** removes a `/* … */` around or at the selection, or `--` from the selected lines.
- **Beautify:** clauses, joins, ON / AND / OR and CASE legs on their own lines, list items one per line, subselects indented, keywords and built-in functions uppercased. Comments and names are kept.

#### Find and replace
- **Ctrl+F:** matches get orange highlights. Move with ↑ / ↓, Enter / Shift+Enter or F3. Match case is an option.
- **Ctrl+H:** To replace / Replace with, then **Replace** or **Replace all**.

#### Settings
**Settings › Editor** turns SmartAssist (and each kind of check), autocomplete and function help on or off.

## **Running and results**

#### Running
- Runs the selection, or the whole script if nothing is selected.
- Splits on `GO`, including `GO n`. `GO` inside strings and comments is ignored.
- Runs in the background and can be cancelled (Alt+Pause / Ctrl+Break).
- **Results stream in:** a result's tab appears with its first rows within moments and counts up while the rest arrive, with live rows/s in the status bar. Cancelling keeps the rows already received.

#### While it runs, and after
- The Execute buttons get a moving dashed **yellow frame** while a query runs, then turn solid **green** (or **red** after errors) for 5 seconds.
- A **Windows notification** says when a query has finished. In Settings, choose whether it shows when you're not looking at the query, always, or never. Click it to go back to the query.

#### Results
- One tab per result set, plus **Messages**: PRINT output, row counts, and errors with the line number in your script. Double-click an error to jump to that line.
- A virtualised grid with row numbers, solid row lines and dotted column lines. NULLs show in grey italics.

#### Copying and export
- **Ctrl+C** copies the selected cells. **Ctrl+Shift+C** or *Copy with headers* adds column names. With no selection, both copy the whole result.
- Right-click a cell for **Copy**, **Copy with headers**, **Copy value** (the whole value, untruncated and as-is) and **Copy column name**. Right-clicking outside the selection selects that cell first.
- **Export CSV** writes UTF-8, Excel-friendly CSV.
- Copying a whole result and Export CSV always include every row, even past the in-memory limit (see [Limits worth knowing](#limits-worth-knowing)).

#### JSON viewer
- Text columns holding JSON get a **{ }** mark.
- Double-click the cell, right-click › **Open JSON viewer**, or press **Ctrl+J** to open the full value in a panel beside the results.
- **Tree view:** types coloured, find, expand all, and **Parse inner** for JSON stored inside a string. Or switch to **indented text**.
- Step through rows with **◂ ▸**, or turn on *Follow the grid*.
- For the selected value: its **JSON path**, **Copy JSON_VALUE / JSON_QUERY(…)**, and an **array of objects as a table**.

## **Performance Analyzer**

#### Three ways to run
Under **Execute ▾**, in the main toolbar and in Visual Query:
- **Execute with Performance Analyzer** (Ctrl+F5): the actual plan and client statistics.
- **Execute with Detailed Performance Analyzer** (Ctrl+Shift+F5): also reads per table, and CPU / time from STATISTICS IO / TIME.
- **Show estimated plan** (Ctrl+L): the query isn't run.

Plain **Execute** (F5) always runs normally.

#### Execution plan tab
- Draws the plan right to left. Arrow width shows rows, and each operator has a cost bar.
- Flags warnings such as spills, implicit conversions, and estimates that are off by ×N.
- Shows the selected operator's details and a **worth a look** list.
- Offers a missing index as a ready **CREATE INDEX** statement.
- Saves plans as `.sqlplan` files.

#### Reads & time tab
Detailed runs only:
- Reads per table, sortable, with each table's share.
- Server CPU, elapsed and compile time, and each statement's own time.

#### Client statistics board
- One board for the **whole app**, collecting Performance Analyzer runs from every tab.
- Runs are grouped by query, with this tab's query first (*Query 5 · this tab*). Each run is labelled **⚡ Analyzer** or **⚡ Detailed**.
- **▲ / ▼** compares each run with the same query's previous run, and each query gets an average. Detailed runs add server CPU, elapsed time and logical reads.
- Edited SQL is marked *SQL changed* and still compared. Turn this off in **Settings › Performance Analyzer › Compare runs across SQL changes**.
- Runs from closed tabs stay until you click **Reset**. The board keeps the last 20 runs of the session.

#### Permissions
Plans need the **SHOWPLAN** permission. Without it, the query runs normally and Messages says why there's no plan.

## **Visual Query**

#### Starting one
- **⧉ Visual Query** in the toolbar (Ctrl+Shift+Q).
- Right-click a table › **Add to Visual Query**, or Ctrl+click several tables › **Add N tables to Visual Query**.
- Drag tables from the explorer or the Table Organizer onto the canvas.
- Right-click a Table Organizer folder › **Open in Visual Query**.

#### Sources and joins
- Each source is a box of columns. Tick columns to add them to the SELECT.
- **Drag a column onto a column of another source to join them.** Real foreign keys become joins automatically.
- The **join dialog** sets Inner / Left / Right / Full and any number of conditions: column-to-column (optionally with **COLLATE**) or column-to-value, combined with AND / OR.
- **Query options:** DISTINCT, and TOP (n / PERCENT / WITH TIES).
- The toolbar's **Database** dropdown moves a Visual Query to another database.

#### Customizing panel
The right panel has a section for each part of the query. Click a heading to hide or show it. A section with more than 5 items starts hidden when you open a block.
- **Output columns:** order, aliases and **COUNT / SUM / AVG / MIN / MAX** (which group the query by the other columns).
- **Calculated columns** with any SQL expression.
- **CASE columns,** built leg by leg in their own dialog: WHEN conditions with AND / OR, THEN, ELSE and AS.
- **WHERE** filters, including IN / EXISTS with a subquery. **+ SQL condition** takes anything typed as SQL, like `1 = 1`.
- **HAVING** (same options as WHERE) and **ORDER BY**.

Values are quoted for you from the column type. Start a value with `=` to type SQL instead, for example `=GETDATE()`.

#### Formatting
Formatting steps are set per output column, and run in order before any aggregate:
- **CONVERT / TRY_CONVERT** (type and style), **CAST / TRY_CAST**.
- **COALESCE** with fallbacks.
- **Time:** SECOND, MINUTE, HOUR, DAY, WEEK (ISO), MONTH, QUARTER and YEAR as numbers, or the first / last date of a DAY, WEEK (Monday / Sunday), MONTH, QUARTER or YEAR.
- **COLLATE** with the server's collations.

Formatted columns show **ƒ** on the canvas.

#### CTEs, UNION parts and subselects
The strip above the canvas holds:
- **CTEs** (WITH). Drag a CTE chip onto a canvas to use it as a source.
- The **parts of the result**, combined with UNION ALL / UNION / EXCEPT / INTERSECT.
- Every **subselect**. **+ Subselect** adds an inline SELECT as a source.

Right-click a chip to rename or remove it.

#### Canvas
- **Pan** with the middle mouse button anywhere, or by dragging the empty canvas with the left button.
- The canvas grows as you move boxes outward.

#### Flow view
**⇢ Flow** shows the whole statement step by step: CTEs → sources and joins → filter → group → columns → combine → sort → result.
- Click a step to see its SQL, or **Preview top 100 up to this step**.
- Double-click a step to edit it.

#### SQL and results
- The generated SQL updates live below the canvas.
- **▶ Execute** (or F5) runs it right in Visual Query, with the results under the SQL. Execute and the previews wait while a query is running.
- The SQL and Results panes fold to their heading (click it, or Ctrl+R for the results) and resize by dragging their top edge. The right panel folds to a strip at the edge (› in its top bar).
- **Copy** or **Open in new query** take the SQL elsewhere.

#### Opening existing SQL
**⇢ Open in Visual Query** (Ctrl+Shift+B) opens the SELECT in the active query tab (the selection, or the statement at the cursor) in a new Visual Query.
- CTEs, UNION parts, subselects, joins, columns, aggregates, CASE, WHERE, GROUP BY / HAVING, ORDER BY, TOP and DISTINCT all become editable. Formatting wrappers are read back as formatting steps.
- Whatever Visual Query can't show is **kept as written**: a single condition, sort or column (as a calculated column), a whole SELECT (APPLY, a CTE with UNION, GROUP BY ROLLUP …; edited as SQL and marked ≡ in the strip), or OFFSET / FOR / OPTION after the ORDER BY.
- Table hints such as `WITH (NOLOCK)` are kept.
- A summary lists what was kept as written.
- SQL written by Visual Query starts with `/*Created with LeanSQL*/` and a `-- LeanSQL layout:` line, so opening it again puts every box back where it was (turn this off in Settings). Without a layout line, tables are arranged by their joins.

## **Security**

#### Where to find it
**Security** folders in the object explorer:
- At server level: **Logins** and **Server roles**.
- In every database: **Users** and **Roles**.

#### Opening a login, user or role
Double-click one, or right-click › **Open**, to see:
- Its **roles**, as checkboxes.
- For a role, its **members** (add / remove).
- For a login, whether it's **enabled**.
- Its **effective permissions:** direct, through roles and nested roles, through public, and what fixed roles such as db_datareader imply.

#### Change scripts
Nothing changes on the server while you edit. Your changes build a **change script** (`ALTER ROLE … ADD / DROP MEMBER`, `ALTER LOGIN … ENABLE / DISABLE`), which you can open in a query tab to review, or run in one transaction.

## **Look, files and settings**

#### Themes
- **Dark and light** themes, switched with the pill toggle in the toolbar and remembered between runs.
- The Windows title bar follows the theme.
- Confirmations and errors use LeanSQL's own themed dialog (for example *Save / Don't save / Cancel*), never the plain Windows message box.

#### Files
- Open and save `.sql` files.
- Unsaved tabs are marked with **•**, and you're asked before closing them.

#### Settings
Open **☰ › Settings** (**☰ › About** shows the version). The sections include:
- Rows kept in memory per result set.
- **Editor:** SmartAssist, autocomplete, function help.
- **Keyboard shortcuts** (see below).
- **Table Organizer**, **Performance Analyzer** and **Database Analyzer** options.
- Query-finished notifications and the Visual Query layout line.

## Keyboard shortcuts

Every command can have up to two shortcuts: change them in **Settings › Keyboard shortcuts**. The defaults:

| Keys | Action |
|---|---|
| `F5` / `Ctrl+E` | Execute selection or whole query |
| `Ctrl+F5` | Execute with Performance Analyzer |
| `Ctrl+Shift+F5` | Execute with Detailed Performance Analyzer |
| `Ctrl+L` | Show the estimated plan (doesn't run the query) |
| `Alt+Pause` / `Ctrl+Break` | Cancel the running query |
| `Ctrl+R` | Show / hide results |
| `Ctrl+N` | New query (same server and database as the current tab) |
| `Ctrl+Shift+N` | New connection |
| `Ctrl+Shift+Q` | New Visual Query |
| `Ctrl+Shift+B` | Open in Visual Query |
| `Ctrl+O` / `Ctrl+S` / `Ctrl+Shift+S` | Open / Save / Save as |
| `Ctrl+W` | Close tab |
| `Ctrl+K` / `Ctrl+Shift+K` | Comment out / Remove comment |
| `Ctrl+Shift+F` | Beautify |
| `Ctrl+F` / `Ctrl+H` | Find / Replace |
| `F3` / `Shift+F3` | Find next / previous |
| `Ctrl+Space` | Autocomplete |
| `Ctrl+Shift+C` | Copy with headers (in the grid) |
| `Ctrl+J` | JSON viewer |

Editing keys (Ctrl+C / X / V / Z / Y / A, Esc, Enter, Tab, arrows) stay fixed.

## Where things are stored

- Settings: `%APPDATA%\LeanSQL\settings.json`.
- Table Organizer folders: `%APPDATA%\LeanSQL\organizer.json` (names only; **no data, no passwords**). A damaged file is kept as `organizer.json.bad`.
- Favourites: `%APPDATA%\LeanSQL\favourites.json` (server, auth type, username, database, options; **no passwords**).
- Saved passwords: Windows Credential Manager → *Windows Credentials* → generic entries named `LeanSQL:<id>`.
- Overflow rows of big results: `%TEMP%\LeanSQL\*.rows`, deleted automatically when the result is closed or the app exits.

## **Limits worth knowing**

- Each result set keeps the first **100,000 rows** in memory for the grid (☰ → Settings, 1,000 to 1,000,000). Rows beyond that go to a temporary file that deletes itself, so **Export CSV and copying a whole result always include every row**. The tab header says e.g. *Results 1 (100,000 of 1,284,113)*.
- Memory: roughly 0.6–1.2 KB per row for a 12-column text table (≈ 80 MB per 100,000 rows), less when values repeat. Copying a whole result is capped at Excel's 1,048,575 rows; use Export CSV beyond that.
- Cell values longer than 1,000 characters show a shortened preview in the grid; **copy and Export CSV always use the full value**. Binary values are shown as full hex.
- While a result is still loading, selected cells can be copied; copying the whole result and Export CSV become available once every row has arrived.
- *Network packet size* (connect dialog): Default 8 KB, 16 KB or 32 KB. Bigger packets can help large results over VPN or slow links.
- Spatial / `hierarchyid` columns show as hex (no extra assemblies are loaded).
- Always Encrypted decrypts for **reading** only. Writing to encrypted columns needs parameterised queries, which LeanSQL doesn't build yet. For Key Vault keys, your Entra account needs *unwrap key* rights on the vault.
- Entra MFA signs in through your **web browser** (like `az login`), not the Windows account broker. Tokens are kept in memory only. If your organisation blocks the Azure CLI sign-in app through Conditional Access, this mode won't work.
- Not included, on purpose: designers and SQL Server Agent jobs.

## Project layout

```
App.xaml(.cs)              styles, startup (settings → theme → Entra sign-in)
Themes/Dark.xaml, Light.xaml  every colour the app uses, same keys in both
Models/ConnectionProfile   connection settings + connection-string builder
Explorer/                  tree node model (no UI types), builder, ExplorerPath
Services/
  ServerSession            a connected server, pooled connections per database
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
  Security                 logins, roles, effective permissions, change scripts
  FavouritesStore, CredentialStore, AppData, EntraAuth, AlwaysEncryptedKeys, Theme
Builder/                   Visual Query model + SqlGenerator, Formatting; Import/ (SQL → model with ScriptDom)
Views/
  MainWindow (+ .Organizer, .Analysis, .Selection)
  Organizer/               OrganizerPanel (+ DragDrop), OrganizerItems, ColourPicker, FolderMenu
  Analysis/                AnalysisWindow, OverviewView, TreemapView, SchemaMapView, MapCanvas …
  Builder/                 Visual Query boxes, join lines, dialogs, side panel, strip, flow diagram
  Editing/                 SmartAssist, autocomplete, function help, Beautify, find bar
  Performance/             PlanView, ReadsTimeView, ClientStatsView
  Json/                    JSON viewer
  QueryTab, ResultsPanel, ResultGrid, SecurityTab, SettingsWindow, ThemedDialog …
Resources/                 TSQL.xshd syntax rules, app icon
Tests/                     xUnit tests (cd Tests; dotnet test)
```

Packages: `Microsoft.Data.SqlClient` 7.1.2 (+ `Extensions.Azure` and `AlwaysEncrypted.AzureKeyVaultProvider` 7.1.2), `Azure.Identity` 1.21.0, `AvalonEdit` 6.3.1.120, `Microsoft.SqlServer.TransactSql.ScriptDom` 180.154.0.

## License

LeanSQL is released under the [MIT License](LICENSE).

The NuGet packages it uses keep their own licenses: Microsoft.Data.SqlClient (and its Azure / Always Encrypted extensions), Azure.Identity, AvalonEdit and Microsoft.SqlServer.TransactSql.ScriptDom are all MIT-licensed.
