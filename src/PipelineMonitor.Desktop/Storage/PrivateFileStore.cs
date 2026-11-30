namespace PipelineMonitor.Desktop.Storage;

using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

public sealed class PrivateFileStore(string directory)
{
    public string DirectoryPath { get; } = Path.GetFullPath(directory);

    public async Task WriteAsync(string name, byte[] bytes, CancellationToken cancellationToken)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = identity.User
            ?? throw new UnauthorizedAccessException("The current Windows user could not be identified.");
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var directoryInfo = new DirectoryInfo(DirectoryPath);
        directoryInfo.Create();
        directoryInfo.SetAccessControl(security);
        string destination = Path.Combine(DirectoryPath, name);
        string temporary = Path.Combine(DirectoryPath, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
