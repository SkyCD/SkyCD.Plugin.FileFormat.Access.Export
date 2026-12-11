using System;

namespace SkyCD.Plugin.FileFormat.Access.Export.Exceptions;

public sealed class AccessExportInvalidColumnCountException()
    : ArgumentOutOfRangeException("columns", "Access export requires between 1 and 255 columns.");
