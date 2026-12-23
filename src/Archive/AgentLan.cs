using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Alexish.Archive;

internal sealed record AgentLanConfig(string Address,int Port,string ProtectedCertificate);
internal sealed record AgentLanChange(bool Enabled,string? Address,int Port,bool Renew=false);

internal sealed class AgentLan(IPAddress address,int port,int prefix,X509Certificate2 certificate) : IDisposable
{
    public IPAddress Address { get; } = address;
    public int Port { get; } = port;
    public string Url => $"https://{Address}:{Port}";
    public string CertificatePem => certificate.ExportCertificatePem();
    public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(certificate.RawData));

    private static IEnumerable<UnicastIPAddressInformation> Interfaces() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(adapter => adapter.OperationalStatus==OperationalStatus.Up && adapter.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
        .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
        .Where(item => Private(item.Address) && item.PrefixLength is >=8 and <32);

    public static string[] Addresses() => Interfaces().Select(item => item.Address.ToString()).Distinct().Order().ToArray();

    internal static bool Private(IPAddress ip)
    {
        var bytes=ip.GetAddressBytes();
        return bytes.Length==4 && (bytes[0]==10 || bytes[0]==172 && bytes[1] is >=16 and <=31 || bytes[0]==192 && bytes[1]==168);
    }

    private static UnicastIPAddressInformation Interface(string? value)
    {
        if (!IPAddress.TryParse(value,out var ip) || ip.ToString()!=value || Interfaces().FirstOrDefault(item=>item.Address.Equals(ip)) is not { } entry)
            throw new ArgumentException("Выбери локальный IPv4-адрес этого компьютера.");
        return entry;
    }

    public static AgentLanConfig Create(AgentLanChange change,AgentLanConfig? current)
    {
        if (change.Port is <1024 or >65535) throw new ArgumentException("Укажи порт от 1024 до 65535.");
        var ip=Interface(change.Address).Address;
        if (!change.Renew && current is not null && current.Address==ip.ToString())
        {
            using var existing=Open(current);
            return current with { Port=change.Port };
        }
        return CreateIdentity(ip,change.Port);
    }

    internal static AgentLanConfig CreateIdentity(IPAddress ip,int port)
    {
        using var key=RSA.Create(3072);
        var request=new CertificateRequest("CN=Alexish Archive",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder(); san.AddIpAddress(ip);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") },true));
        using var identity=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddYears(2));
        var export=identity.Export(X509ContentType.Pkcs12);
        try { return new(ip.ToString(),port,Convert.ToBase64String(ProtectedData.Protect(export,null,DataProtectionScope.CurrentUser))); }
        finally { CryptographicOperations.ZeroMemory(export); }
    }

    public static AgentLan Open(AgentLanConfig config)
    {
        var adapter=Interface(config.Address);
        if (config.Port is <1024 or >65535) throw new ArgumentException("Неверный порт локального доступа.");
        return LoadIdentity(config,adapter.Address,adapter.PrefixLength);
    }

    internal static AgentLan LoadIdentity(AgentLanConfig config,IPAddress address,int prefix)
    {
        var bytes=ProtectedData.Unprotect(Convert.FromBase64String(config.ProtectedCertificate),null,DataProtectionScope.CurrentUser);
        try
        {
            // Windows Schannel needs a usable key container for the TLS handshake.
            var identity=X509CertificateLoader.LoadPkcs12(bytes,null,X509KeyStorageFlags.UserKeySet);
            if (identity.NotAfter.ToUniversalTime()>DateTime.UtcNow && identity.HasPrivateKey)
                return new(address,config.Port,prefix,identity);
            identity.Dispose();
            throw new ArgumentException("Срок сертификата истёк. Выключи и настрой доступ повторно.");
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Listen(KestrelServerOptions options) => options.Listen(Address,Port,endpoint=>endpoint.UseHttps(certificate));

    public bool Permits(HttpContext context)
    {
        var request=context.Request;
        var client=context.Connection.RemoteIpAddress;
        if (!request.IsHttps || request.Host.Host!=Address.ToString() || request.Host.Port!=Port ||
            client is null || !Private(client) || !request.Path.StartsWithSegments("/api/agent") ||
            request.Headers.ContainsKey("Origin")) return false;
        var mask=uint.MaxValue << (32-prefix);
        if ((System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(Address.GetAddressBytes()) & mask)!=
            (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(client.GetAddressBytes()) & mask)) return false;
        return HttpMethods.IsGet(request.Method) || HttpMethods.IsPost(request.Method) &&
            request.Path.Value?.Split('/') is ["","api","agent","archive",_,"read"];
    }

    public void Dispose() => certificate.Dispose();
}
