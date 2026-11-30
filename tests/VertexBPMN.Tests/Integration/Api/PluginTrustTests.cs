using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using VertexBPMN.Api.Plugins;

namespace VertexBPMN.Tests.Integration.Api;

public sealed class PluginTrustTests
{
    [Fact]
    public async Task MissingTrustConfigurationRefusesActivationBeforeOpeningTheFile()
    {
        var verifier = new PluginSecurityManager(new ConfigurationBuilder().Build());
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => verifier.VerifyAsync("unconfigured.dll"));
        Assert.Contains("explicit file allowlist", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifiedBytesAndMetadataRemainBoundWhenTheFileIsReplaced()
    {
        var directory = Directory.CreateTempSubdirectory("vertex-plugin-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var plugin = Path.Combine(directory.FullName, "allowed.dll");
            byte[] original = [7, 8, 9];
            await File.WriteAllBytesAsync(plugin, original, ct);
            var digest = Convert.ToHexString(SHA256.HashData(original));
            using var key = RSA.Create(2048);
            using var publisher = CreatePublisher(key);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { Id = "signed-id", Version = "1.0", AssemblySha256 = digest });
            var signature = new SignedCms(new ContentInfo(bytes));
            signature.ComputeSignature(new CmsSigner(publisher) { IncludeOption = X509IncludeOption.EndCertOnly });
            await File.WriteAllBytesAsync(plugin + ".p7m", signature.Encode(), ct);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Dependencies:Plugins:Directory"] = directory.FullName,
                ["Dependencies:Plugins:Files:0"] = "allowed.dll",
                ["Dependencies:Plugins:Sha256:allowed.dll"] = digest,
                ["Dependencies:Plugins:TrustedPublisherSha256:0"] = publisher.GetCertHashString(HashAlgorithmName.SHA256)
            }).Build();

            var verified = await new PluginSecurityManager(config).VerifyAsync(plugin);
            await File.WriteAllBytesAsync(plugin, new byte[] { 1, 2, 3 }, ct);
            Assert.Equal("signed-id", verified.Metadata.Id);
            Assert.Equal(original, verified.AssemblyBytes);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static X509Certificate2 CreatePublisher(RSA key)
    {
        var request = new CertificateRequest("CN=Test publisher", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.3") }, critical: true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
    }
}
