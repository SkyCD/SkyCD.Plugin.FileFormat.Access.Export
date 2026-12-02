# Microsoft Access List Export for SkyCD

Exports SkyCD catalog data using the Microsoft Access List Export plugin.

## Install and use

In SkyCD 3, open **Options → Plugins → Browse**, search for **Microsoft Access List Export**, and install the plugin. Restart SkyCD to load it.

## Build

Use the .NET 10 SDK and read access to SkyCD GitHub Packages.

    dotnet build src/SkyCD.Plugin.FileFormat.Access.Export/SkyCD.Plugin.FileFormat.Access.Export.csproj -c Release

## License

[MIT](LICENSE).
