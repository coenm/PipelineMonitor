namespace PipelineMonitor.Desktop.Storage;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PipelineMonitor.AzureDevOps;
using PipelineMonitor.Core;

public sealed class DpapiCredentialStore(PrivateFileStore files) : ICredentialStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PipelineMonitor.PAT.v1");

    public async Task<string> ReadAsync(string organization, CancellationToken cancellationToken)
    {
        try
        {
            byte[] ciphertext = await File.ReadAllBytesAsync(Path.Combine(files.DirectoryPath, FileName(organization)), cancellationToken);
            byte[] plaintext = ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                return Encoding.UTF8.GetString(plaintext);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
        catch (FileNotFoundException)
        {
            throw new ProviderException($"No PAT is configured for '{organization}'. Open Preferences to add a connection.");
        }
        catch (DirectoryNotFoundException)
        {
            throw new ProviderException($"No PAT is configured for '{organization}'. Open Preferences to add a connection.");
        }
        catch (CryptographicException)
        {
            throw new ProviderException("The stored PAT cannot be decrypted by this Windows user. Replace it in Preferences.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ProviderException("The stored PAT could not be read. Check access to the PipelineMonitor data directory.");
        }
    }

    public async Task SaveAsync(string organization, string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Contains('\r') || token.Contains('\n'))
        {
            throw new ArgumentException("Enter a valid personal access token.");
        }
        byte[] plaintext = Encoding.UTF8.GetBytes(token);
        try
        {
            byte[] ciphertext = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
            await files.WriteAsync(FileName(organization), ciphertext, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public Task DeleteAsync(string organization, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        File.Delete(Path.Combine(files.DirectoryPath, FileName(organization)));
        return Task.CompletedTask;
    }

    private static string FileName(string organization) =>
        $"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AzureDevOpsLink.NormalizeOrganization(organization))))}.pat";
}
