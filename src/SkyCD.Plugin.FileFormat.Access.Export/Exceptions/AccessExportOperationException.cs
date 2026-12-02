using System;

namespace SkyCD.Plugin.FileFormat.Access.Export.Exceptions;

public sealed class AccessExportOperationException(string operation, Exception innerException)
    : InvalidOperationException($"Access export failed while {operation}: {innerException.Message}", innerException);
