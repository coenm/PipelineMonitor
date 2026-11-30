namespace PipelineMonitor.Desktop.ViewModels;

using System;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using PipelineMonitor.Core;

internal static class UiOperation
{
    public static bool IsExpectedError(Exception exception) =>
        exception is ProviderException or IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or CryptographicException or Win32Exception;
}
