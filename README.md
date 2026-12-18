[![License](https://img.shields.io/github/license/SkyCD/SkyCD.Plugin.FileFormat.Access.Export?style=flat-square)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/SkyCD/SkyCD.Plugin.FileFormat.Access.Export?style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.Access.Export/releases)
[![Build status](https://img.shields.io/github/actions/workflow/status/SkyCD/SkyCD.Plugin.FileFormat.Access.Export/plugin-tests.yml?branch=main&style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.Access.Export/actions/workflows/plugin-tests.yml?branch=main)
[![Downloads](https://img.shields.io/github/downloads/SkyCD/SkyCD.Plugin.FileFormat.Access.Export/total?style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.Access.Export/releases)
[![SkyCD v3.0+](https://img.shields.io/badge/SkyCD-v3.0%2B-blue?style=flat-square)](https://github.com/SkyCD/SkyCD/releases)

# Microsoft Access List Export

This plugin adds an export format that saves your SkyCD catalog as a
[Microsoft Access](https://www.microsoft.com/en-us/microsoft-365/access) database file (`.mdb`).
Access is the Microsoft program that keeps data in tables, so the export leaves you with one table
you can open, sort, filter and print in Access, and share with people who use Access rather than
SkyCD. Every entry of the open catalog becomes one row. The format is one-way: SkyCD writes these
files and never reads them back. Requires SkyCD 3.0.3 or later.

## Installation

### From the SkyCD marketplace (recommended)

1. Open SkyCD and go to **Options → Plugins**.
2. Search for "Microsoft Access List Export" in the marketplace and choose **Install**.
3. SkyCD activates the plugin; restart is not required.

### Manual installation

1. Download the latest `SkyCD.Plugin.FileFormat.Access.Export.<version>.nupkg` from the
   [releases page](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.Access.Export/releases).
2. A `.nupkg` file is a ZIP archive: extract it and copy the files from `lib/net10.0/` (the plugin
   assembly, its `.deps.json`, and the Access writing library `UCanAccess.File.dll` that it needs)
   into a new folder under your SkyCD plugin folder (set under **Options → Plugins → Plugin
   folder**). The package carries no copy of the SkyCD SDK assembly, because SkyCD supplies that one
   itself.
3. In **Options → Plugins**, rescan the plugin folder if SkyCD does not pick the plugin up.

## Exporting a catalog

1. Open the catalog you want to export.
2. Choose **File → Export...** in the main menu.
3. In the "Export catalog" save dialog, set the file type to **Access list export (\*.mdb)** and
   choose a name and a folder, for example `my-collection.mdb`.
4. SkyCD writes the file and reports "Exported catalog to my-collection.mdb." in the status bar.
   It remembers this format for your next export.

The plugin adds no settings page and no window of its own, and SkyCD always writes the default
columns described below.

## What this export produces

The file is an Access database in the 2003 format, and it holds a single table named `ItemList`.
Every entry of the open catalog becomes one row, folders and discs included. The table has six
columns:

| Column | Content |
| --- | --- |
| `Name` | The entry name, for example `concert.mp3`. |
| `Path` | The full path SkyCD recorded, when it knows one. |
| `Kind` | `file`, `folder`, `media`, `networkfolder` or `networkresource`. |
| `SizeBytes` | The entry size in bytes. |
| `Modified` | The last write time, when the catalog recorded one. |
| `Description` | The description you wrote on the entry. |

Values go in as text. Sizes carry no thousands separators and dates are written as ISO-8601 values
such as `2026-01-02T03:04:05Z`, so the same number appears whatever language your Windows uses. A
field the entry does not have stays an empty cell. Two rows of a small catalog look like this:

| Name | Path | Kind | SizeBytes | Modified | Description |
| --- | --- | --- | --- | --- | --- |
| `concert.mp3` | `/Music/2026/concert.mp3` | `file` | `8421376` | `2026-01-02T03:04:05Z` | live recording |
| `Notes.pdf` | `/Documents/Notes.pdf` | `file` | `120432` | `2025-11-03T18:22:10Z` | |

Because every column is a text field, Access does not treat sizes as numbers or dates as dates.
Convert a column inside Access when you need to sort or filter by it.

The export does not include:

- **Entry identifiers**: the internal SkyCD id of each entry, and the parent folder it sits in, so
  the file is a flat list and does not carry the folder structure of the catalog.
- **Status values**: the status you assigned to entries.
- **Your other fields**: only the six columns above are written, so custom properties you keep on
  entries stay out of the file.
- **Long text**: a value over 255 characters stops the export and names the column that exceeded the
  limit. Nothing is shortened to fit.
- **Replacing an existing file**: SkyCD refuses to overwrite a file that is already there, so pick a
  name that does not exist yet.
- **Reading back**: the plugin only writes. SkyCD cannot open an exported `.mdb` as a catalog, and
  the table layout is not one any other catalog program expects.

## API

Code that references the plugin can choose its own columns. `AccessListExportPlugin` has a
`WriteAsync` overload that takes `AccessListExportOptions`:

- `Columns`: the columns to write, in order, between 1 and 255 of them. Each `AccessListColumn`
  pairs a key with the header text Access should show.
- The key selects the value. `name`, `path`, `kind`, `type`, `id`, `nodeid`, `parentid`, `size`,
  `sizebytes`, `childrencount`, `contentsstate`, `status` and `modified` read the entry itself, and
  any other key is looked up among the entry properties, ignoring letter case.
- Headers are adjusted for Access: an empty one, one over 64 characters, or one holding a character
  Access rejects becomes `Column1`, `Column2`, and a repeated name gets a `_2`, `_3` suffix.

SkyCD itself always uses the six default columns, so this overload is for code that embeds the
plugin.

## License

[MIT](LICENSE). Bundled dependencies retain their own licenses:

- [JustyBase.UCanAccess.File](third-party-licenses/JustyBase.UCanAccess.File) (Apache-2.0)

## Contributing

- Report bugs and request features through [GitHub Issues](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.Access.Export/issues).
- To fix a bug or add a feature, fork the repository and open a pull request against `main`.
- Development setup: the current .NET SDK, at the version `global.json` starts from. The plugin and
  its tests build from the published `SkyCD.SDK` package, so no SkyCD checkout is needed. Restore
  needs access to the SkyCD GitHub Packages feed configured in `NuGet.Config`.
- Build and test. The repository has no solution file, so build the projects directly:

      dotnet build src/SkyCD.Plugin.FileFormat.Access.Export/SkyCD.Plugin.FileFormat.Access.Export.csproj -c Release
      dotnet test tests/SkyCD.Plugin.FileFormat.Access.Export.Tests/SkyCD.Plugin.FileFormat.Access.Export.Tests.csproj -c Release

  The tests write their own `.mdb` files, so running them needs no Microsoft Access installation. One
  test that reopens the generated file through the Access database engine skips itself on systems
  without it.