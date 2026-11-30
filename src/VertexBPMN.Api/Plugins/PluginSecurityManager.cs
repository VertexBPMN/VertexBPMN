using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using VertexBPMN.Application.Configuration;

namespace VertexBPMN.Api.Plugins;

internal sealed class PluginSecurityManager(IConfiguration configuration)
{
    private static readonly HashSet<string> AllowedMethods = new(StringComparer.Ordinal)
    {
        "ExecuteAsync", "ProcessAsync", "ValidateAsync", "InitializeAsync", "ShutdownAsync"
    };

    internal static bool CanExecuteMethod(string methodName) => AllowedMethods.Contains(methodName);

    internal async Task<VerifiedPlugin> VerifyAsync(string pluginPath)
    {
        var options = configuration.GetSection("Dependencies:Plugins").Get<PluginDependencyOptions>();
        if (!configuration.GetValue("Modules:Plugins", true) || options is not { Enabled: true } ||
            options.Files.Count == 0 || options.TrustedPublisherSha256.Count == 0)
        {
            throw new InvalidDataException("Plugin activation requires an enabled module, an explicit file allowlist and trusted publisher fingerprints.");
        }

        var directory = Path.GetFullPath(options.Directory, AppContext.BaseDirectory);
        var path = Path.GetFullPath(pluginPath, directory);
        var relativePath = Path.GetRelativePath(directory, path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (Path.IsPathRooted(relativePath) || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(path), ".dll", comparison) ||
            !options.Files.Any(file => string.Equals(Path.GetFullPath(file, directory), path, comparison)) ||
            !options.Sha256.TryGetValue(Path.GetFileName(path), out var pinnedDigest))
        {
            throw new InvalidDataException("Plugin file and SHA-256 digest must be explicitly allowlisted.");
        }

        var signedManifest = await ReadBoundedAsync(path + ".p7m", 128 * 1024);
        var metadata = VerifyManifest(signedManifest, options.TrustedPublisherSha256);
        var bytes = await ReadBoundedAsync(path, 50 * 1024 * 1024);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        if (!string.Equals(digest, pinnedDigest, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(digest, metadata.AssemblySha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Plugin SHA-256 differs from the signed manifest or the operator allowlist.");
        }
        return new VerifiedPlugin(metadata, bytes);
    }

    private static PluginMetadata VerifyManifest(byte[] bytes, List<string> trustedPublishers)
    {
        var cms = new SignedCms();
        cms.Decode(bytes);
        if (cms.Detached || cms.SignerInfos.Count != 1 || cms.ContentInfo.ContentType.Value != "1.2.840.113549.1.7.1")
        {
            throw new InvalidDataException("An encapsulated CMS data manifest with one signer is required.");
        }
        var signer = cms.SignerInfos[0];
        using var certificate = signer.Certificate;
        if (certificate is null || signer.DigestAlgorithm.Value is not ("2.16.840.1.101.3.4.2.1" or "2.16.840.1.101.3.4.2.2" or "2.16.840.1.101.3.4.2.3") ||
            !trustedPublishers.Contains(certificate.GetCertHashString(HashAlgorithmName.SHA256), StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Plugin publisher or digest algorithm is not trusted.");
        }
        var now = DateTime.UtcNow;
        if (now < certificate.NotBefore.ToUniversalTime() || now > certificate.NotAfter.ToUniversalTime() ||
            !certificate.Extensions.OfType<X509KeyUsageExtension>().Any(usage => usage.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature)) ||
            !certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(usage => usage.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.3")))
        {
            throw new InvalidDataException("Publisher certificate must be currently valid and authorized for digital signatures and code signing.");
        }
        // Trust is the explicitly pinned leaf, independent of machine certificate stores.
        cms.CheckSignature(verifySignatureOnly: true);
        var metadata = JsonSerializer.Deserialize<PluginMetadata>(cms.ContentInfo.Content);
        if (metadata is null || string.IsNullOrWhiteSpace(metadata.Id) || string.IsNullOrWhiteSpace(metadata.Version))
        {
            throw new InvalidDataException("Signed plugin metadata must contain an ID and version.");
        }
        return metadata;
    }

    private static async Task<byte[]> ReadBoundedAsync(string path, int limit)
    {
        await using var stream = File.OpenRead(path);
        var length = stream.Length;
        if (length <= 0 || length > limit)
        {
            throw new InvalidDataException($"Plugin file must contain between 1 and {limit} bytes.");
        }
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes);
        return bytes;
    }

    internal sealed record VerifiedPlugin(PluginMetadata Metadata, byte[] AssemblyBytes);
}
