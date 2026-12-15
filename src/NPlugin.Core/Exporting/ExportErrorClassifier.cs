using System;
using System.IO;

namespace NPlugin.Core.Exporting;

public static class ExportErrorClassifier
{
    public static ExportErrorCode Classify(Exception ex)
    {
        switch (ex)
        {
            case null:
                return ExportErrorCode.None;
            case OperationCanceledException:
                return ExportErrorCode.Canceled;
            case FileNotFoundException:
            case DirectoryNotFoundException:
                return ExportErrorCode.FileNotFound;
            case UnauthorizedAccessException:
                return ExportErrorCode.OutputPathUnavailable;
            case InvalidDataException:
                return ExportErrorCode.InvalidFormat;
            case IOException io:
                return IsPathOrLockError(io) ? ExportErrorCode.OutputPathUnavailable : ExportErrorCode.ExportFailed;
            default:
                return ExportErrorCode.ExportFailed;
        }
    }

    private static bool IsPathOrLockError(IOException ex)
    {
        var message = ex.Message ?? "";
        return message.IndexOf("доступ", StringComparison.OrdinalIgnoreCase) >= 0
               || message.IndexOf("access", StringComparison.OrdinalIgnoreCase) >= 0
               || message.IndexOf("занят", StringComparison.OrdinalIgnoreCase) >= 0
               || message.IndexOf("being used", StringComparison.OrdinalIgnoreCase) >= 0
               || message.IndexOf("путь", StringComparison.OrdinalIgnoreCase) >= 0
               || message.IndexOf("path", StringComparison.OrdinalIgnoreCase) >= 0
               || message.IndexOf("каталог", StringComparison.OrdinalIgnoreCase) >= 0
               || message.IndexOf("directory", StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
