using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SarjTray.Phone;

/// <summary>
/// Telefon sayfasının HTTPS'i için kendinden imzalı sertifika: %APPDATA%\SarjTray\phone-cert.pfx.
/// Tarayıcının pil API'si yalnızca HTTPS sayfada çalışır; telefon ilk açılışta bir kez "bağlantı gizli değil"
/// uyarısı gösterir (Gelişmiş → devam et). Sertifika ~1 yıl geçerlidir, süresi dolmadan yenilenir.
/// </summary>
static class LocalCertificate
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SarjTray", "phone-cert.pfx");

    public static X509Certificate2 Get()
    {
        if (File.Exists(FilePath))
        {
            try
            {
                var c = X509CertificateLoader.LoadPkcs12FromFile(FilePath, null);
                if (c.HasPrivateKey && c.NotAfter > DateTime.Now.AddDays(14)) return c;
                c.Dispose();
            }
            catch (Exception ex) { App.Log(ex); }
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest($"CN=Sarj Durumu ({Environment.MachineName})", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        foreach (var ip in PhoneServer.LocalAddresses()) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());

        using var cert = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(397));
        var pfx = cert.Export(X509ContentType.Pfx);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllBytes(FilePath, pfx);
        return X509CertificateLoader.LoadPkcs12(pfx, null);
    }
}
