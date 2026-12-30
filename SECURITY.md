# Security

## Report a security problem

**Do not open a public issue or pull request for a security problem.** Use the private form: [Report a vulnerability](https://github.com/itstailormate/LeanSQL/security/advisories/new). You need a GitHub account. Only you and the maintainer can read the report.

Please include:

- the version of LeanSQL (☰ › *About LeanSQL*), of Windows and of SQL Server (or Azure SQL)
- the steps, or the shortest SQL or file that shows the problem
- what an attacker can do with it, and what access is necessary for that

Do not send real passwords, server names or data from real tables. Use invented names, for example `sqlserver01` and `SalesDb`.

One person maintains LeanSQL, thus an answer can take some days. Please keep the problem private until a version with the fix is available.

## Supported versions

Only the [latest version](https://github.com/itstailormate/LeanSQL/releases/latest) gets security fixes. LeanSQL does not update itself. To hear about new versions, select *Watch › Custom › Releases* on GitHub.

The download contains its own .NET runtime, and Windows Update does not repair that copy. A new version of LeanSQL brings a newer one.

## What is a security problem

Examples:

- A password goes into a file, or into the history although it is in one of the [places that LeanSQL recognizes](https://itstailormate.github.io/LeanSQL/#history-passwords).
- LeanSQL accepts a wrong server certificate although *Trust server certificate* is off and the encryption is *Mandatory* or *Strict*.
- The name of an object in the database, a value in a result or an opened file makes LeanSQL run SQL or a program that the user did not start.

These are not security problems of LeanSQL:

- A user runs SQL that their login is allowed to run. The server decides about permissions, not LeanSQL.
- A program that runs with your Windows account reads your LeanSQL data. Windows does not separate programs of the same account.
- Windows shows *Windows protected your PC* at the first start. LeanSQL is not signed.

If you are not sure, use the private form.

## How LeanSQL protects your data

| | |
|---|---|
| **Passwords** | Saved only if you ask for it, and only in Windows Credential Manager |
| **Connections** | Encrypted by default (*Mandatory*), and LeanSQL examines the certificate of the server. You can change both for each connection |
| **History, and the copy of unsaved queries** | Windows encrypts the files for your Windows account. LeanSQL does not keep SQL in which it recognizes a password, but [it cannot recognize all of them](https://itstailormate.github.io/LeanSQL/#history-passwords) |
| **Favourites and settings** | Not encrypted. Favourites contain names of servers and logins, but no passwords |
| **Rows of large results** | Not encrypted, in `%TEMP%\LeanSQL`. Windows deletes them when you close the result, also after a crash of LeanSQL |

The documentation lists [all files that LeanSQL writes](https://itstailormate.github.io/LeanSQL/#install-files), and [how to delete them](https://itstailormate.github.io/LeanSQL/#install-remove).
