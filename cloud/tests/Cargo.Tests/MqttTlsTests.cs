using System;
using System.IO;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Cargo.Ingest;

namespace Cargo.Tests;

/// <summary>Client-certificate TLS options for the broker login (no broker needed).</summary>
public sealed class MqttTlsTests
{
    private static X509Certificate2 MakeCa(string name)
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest req = new($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    private static X509Certificate2 Issue(X509Certificate2 ca, string cn, RSA key)
    {
        CertificateRequest req = new($"CN={cn}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        return req.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10), new byte[] { 1, 2, 3, 4 });
    }

    [Fact]
    public void Broker_certificate_signed_by_our_ca_is_accepted()
    {
        using X509Certificate2 ca = MakeCa("test-ca");
        using RSA key = RSA.Create(2048);
        using X509Certificate2 server = Issue(ca, "mosquitto", key);

        Assert.True(MqttTls.IsSignedBy(server, SslPolicyErrors.RemoteCertificateChainErrors, ca));
    }

    [Fact]
    public void Broker_certificate_from_another_ca_is_rejected()
    {
        using X509Certificate2 ours = MakeCa("test-ca");
        using X509Certificate2 theirs = MakeCa("other-ca");
        using RSA key = RSA.Create(2048);
        using X509Certificate2 server = Issue(theirs, "mosquitto", key);

        Assert.False(MqttTls.IsSignedBy(server, SslPolicyErrors.RemoteCertificateChainErrors, ours));
    }

    [Fact]
    public void Host_name_mismatch_is_rejected_even_with_our_ca()
    {
        using X509Certificate2 ca = MakeCa("test-ca");
        using RSA key = RSA.Create(2048);
        using X509Certificate2 server = Issue(ca, "mosquitto", key);

        Assert.False(MqttTls.IsSignedBy(server, SslPolicyErrors.RemoteCertificateNameMismatch, ca));
    }

    [Fact]
    public void Pem_client_certificate_loads_with_its_private_key()
    {
        using X509Certificate2 ca = MakeCa("test-ca");
        using RSA key = RSA.Create(2048);
        using X509Certificate2 client = Issue(ca, "cargo-ingest", key);
        string dir = Directory.CreateTempSubdirectory().FullName;
        string certFile = Path.Combine(dir, "cargo-ingest.crt");
        string keyFile = Path.Combine(dir, "cargo-ingest.key");
        File.WriteAllText(certFile, client.ExportCertificatePem());
        File.WriteAllText(keyFile, key.ExportPkcs8PrivateKeyPem());

        MqttOptions options = new() { CertFile = certFile, KeyFile = keyFile, CaFile = "" };
        using X509Certificate2 loaded = MqttTls.LoadClientCertificate(certFile, keyFile);
        MQTTnet.MqttClientTlsOptions tls = MqttTls.ClientCertificateOptions(options);

        Assert.True(loaded.HasPrivateKey);
        Assert.Equal("CN=cargo-ingest", loaded.Subject);
        Assert.True(tls.UseTls);
        Directory.Delete(dir, true);
    }
}
