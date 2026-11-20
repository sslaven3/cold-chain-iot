using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using MQTTnet;

namespace Cargo.Ingest;

/// <summary>TLS settings for logging in to the broker with an X.509 client certificate.</summary>
public static class MqttTls
{
    public static MqttClientTlsOptions ClientCertificateOptions(MqttOptions options)
    {
        X509Certificate2 clientCertificate = LoadClientCertificate(options.CertFile, options.KeyFile);
        MqttClientTlsOptionsBuilder tls = new MqttClientTlsOptionsBuilder()
            .UseTls()
            .WithSslProtocols(SslProtocols.Tls12 | SslProtocols.Tls13)
            .WithClientCertificates(new X509Certificate2Collection(clientCertificate));

        // With a CA file, trust only that CA (our own, from make-mqtt-certs.sh). Without
        // one, the system trust store applies (e.g. Event Grid's public server certificate).
        if (!string.IsNullOrEmpty(options.CaFile))
        {
            X509Certificate2 ca = X509CertificateLoader.LoadCertificateFromFile(options.CaFile);
            tls.WithCertificateValidationHandler(args => IsSignedBy(args.Certificate, args.SslPolicyErrors, ca));
        }
        return tls.Build();
    }

    /// <summary>
    /// PEM certificate + key. Re-imported through PKCS#12 because a PEM key is ephemeral,
    /// and SslStream on Windows can't use an ephemeral key for client authentication.
    /// </summary>
    public static X509Certificate2 LoadClientCertificate(string certFile, string keyFile)
    {
        using X509Certificate2 pem = X509Certificate2.CreateFromPemFile(certFile, keyFile);
        return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>
    /// The broker's certificate must chain to <paramref name="ca"/> and match the host name.
    /// Chain errors from the system store are expected (our CA isn't in it); name errors are not.
    /// </summary>
    public static bool IsSignedBy(X509Certificate? serverCertificate, SslPolicyErrors errors, X509Certificate2 ca)
    {
        if (serverCertificate is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return false;
        }
        using X509Chain chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        X509Certificate2 server = serverCertificate as X509Certificate2
            ?? X509CertificateLoader.LoadCertificate(serverCertificate.GetRawCertData());
        return chain.Build(server);
    }
}
