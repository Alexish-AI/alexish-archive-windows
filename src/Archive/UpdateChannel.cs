using System.Net;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Alexish.Archive;

// Trust anchors are compiled into the application, never read from a manifest
// or a downloaded file. Both values are SHA-256 hashes of PUBLIC keys:
//   BaseUri          - HTTPS directory ending with '/', serving latest.json and
//                      Alexish-Archive-<version>-setup.exe;
//   TlsSpkiSha256    - public key of the HTTPS leaf certificate;
//   SignerSpkiSha256 - public keys of allowed Authenticode signer certificates.
// No published source or production signer exists yet, so Production stays
// unconfigured and the network channel is disabled.
internal sealed record UpdateChannelPolicy(Uri? BaseUri,byte[]? TlsSpkiSha256,string[] SignerSpkiSha256)
{
    internal const long MaxInstallerBytes=768L*1024*1024;
    internal const int MaxManifestBytes=64*1024;
    internal static UpdateChannelPolicy Production { get; }=new(null,null,[]);
    internal bool Configured=>IsConfigured(BaseUri,TlsSpkiSha256,SignerSpkiSha256);

    internal static bool IsConfigured(Uri? baseUri,byte[]? tlsPin,IEnumerable<string>? signerPins)
    {
        if(baseUri is null||!baseUri.IsAbsoluteUri||baseUri.Scheme!=Uri.UriSchemeHttps||baseUri.UserInfo.Length>0||
           baseUri.Query.Length>0||baseUri.Fragment.Length>0||!baseUri.AbsolutePath.EndsWith("/",StringComparison.Ordinal))
            return false;
        if(tlsPin is not {Length:32})return false;
        var list=signerPins?.ToArray()??[];
        return list.Length>0&&list.All(IsSha256Hex)&&list.Distinct(StringComparer.OrdinalIgnoreCase).Count()==list.Length;
    }

    internal static bool IsSha256Hex(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}

internal sealed record UpdateChannelOutcome(string Status,string? Version,string? InstallerPath,long Size,string? Sha256);

// Optional HTTPS channel kept off until a trusted source and public pins are
// configured. It authenticates the manifest through pinned HTTPS, validates
// version, exact byte size and SHA-256, downloads to a temporary file, asks
// Windows to verify the Authenticode signature and only then returns an offer.
// It never runs the installer and never bypasses a failed check.
internal sealed class UpdateChannel
{
    internal const string UnavailableMessage="Сетевой канал обновлений не настроен: нет опубликованного HTTPS-источника и закреплённого сертификата подписи.";
    private static readonly Regex VersionPattern=new(@"^[0-9]+(?:\.[0-9]+){2,3}(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?$",RegexOptions.CultureInvariant);
    private readonly UpdateChannelPolicy policy;
    private readonly HttpMessageHandler? handler;
    private readonly Func<string,UpdateChannelPolicy,bool> verifier;

    internal UpdateChannel(UpdateChannelPolicy policy,HttpMessageHandler? handler=null,Func<string,UpdateChannelPolicy,bool>? verifier=null)
    {
        if(!policy.Configured)throw new InvalidOperationException(UnavailableMessage);
        this.policy=policy;this.handler=handler;this.verifier=verifier??AuthenticodeVerifier.IsTrusted;
    }

    internal async Task<UpdateChannelOutcome> CheckAsync(string currentVersion,string destinationDirectory,CancellationToken cancel)
    {
        if(!policy.Configured)throw new InvalidOperationException(UnavailableMessage);
        if(string.IsNullOrWhiteSpace(currentVersion))throw new ArgumentException("Не удалось определить версию приложения.");
        var baseUri=policy.BaseUri!;
        using var client=CreateClient();
        var manifest=await ReadManifestAsync(client,new Uri(baseUri,"latest.json"),cancel);
        bool newer;
        try{newer=ReleaseOrder.IsNewer(manifest.Version,currentVersion);}
        catch(ArgumentException){throw new InvalidDataException("Манифест обновления содержит недопустимую версию.");}
        if(!newer)return new("current",manifest.Version,null,manifest.Size,manifest.Sha256);
        var fileName="Alexish-Archive-"+manifest.Version+"-setup.exe";
        var installerUri=new Uri(baseUri,fileName);
        EnsureUnderBase(installerUri,baseUri);
        var directory=Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(directory);
        var finalPath=Path.Combine(directory,fileName);
        if(File.Exists(finalPath))throw new IOException("Проверенный установщик этой версии уже есть в папке загрузки.");
        var temporary=finalPath+".part-"+Guid.NewGuid().ToString("N");
        try
        {
            await DownloadAsync(client,installerUri,manifest,temporary,cancel);
            if(!verifier(temporary,policy))
                throw new InvalidDataException("Подпись установщика обновления не подтверждена доверенным механизмом Windows.");
            File.Move(temporary,finalPath,false);
            return new("newer",manifest.Version,finalPath,manifest.Size,manifest.Sha256);
        }
        catch
        {
            try{if(File.Exists(temporary))File.Delete(temporary);}
            catch(IOException){}catch(UnauthorizedAccessException){}
            throw;
        }
    }

    private HttpClient CreateClient()
    {
        HttpMessageHandler transport;
        if(handler is not null)transport=handler;
        else
        {
            var pin=policy.TlsSpkiSha256!;
            var sockets=new SocketsHttpHandler{AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.None,
                UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(15)};
            sockets.SslOptions.RemoteCertificateValidationCallback=(_,certificate,_,errors)=>
            {
                if(errors!=SslPolicyErrors.None||certificate is null)return false;
                X509Certificate2? loaded=null;
                try
                {
                    var leaf=certificate as X509Certificate2??
                        (loaded=X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()));
                    var hash=AuthenticodeVerifier.PublicKeyHash(leaf);
                    return hash is not null&&CryptographicOperations.FixedTimeEquals(hash,pin);
                }
                catch(CryptographicException){return false;}
                finally{loaded?.Dispose();}
            };
            transport=sockets;
        }
        return new HttpClient(transport,disposeHandler:handler is null){Timeout=Timeout.InfiniteTimeSpan};
    }

    private async Task<Manifest> ReadManifestAsync(HttpClient client,Uri uri,CancellationToken cancel)
    {
        EnsureUnderBase(uri,policy.BaseUri!);
        using var request=new HttpRequestMessage(HttpMethod.Get,uri);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);
        if(response.StatusCode!=HttpStatusCode.OK)
            throw new HttpRequestException("Источник обновлений вернул HTTP "+((int)response.StatusCode)+" вместо манифеста.");
        await using var input=await response.Content.ReadAsStreamAsync(cancel);
        using var buffer=new MemoryStream();
        var chunk=new byte[8192];long total=0;int read;
        while((read=await input.ReadAsync(chunk,cancel))>0)
        {
            total+=read;
            if(total>UpdateChannelPolicy.MaxManifestBytes)throw new InvalidDataException("Манифест обновления слишком велик.");
            buffer.Write(chunk,0,read);
        }
        if(total==0)throw new InvalidDataException("Манифест обновления пуст.");
        try
        {
            using var document=JsonDocument.Parse(buffer.ToArray(),new JsonDocumentOptions{MaxDepth=16});
            var root=document.RootElement;
            if(root.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Манифест обновления должен быть JSON-объектом.");
            var version=root.TryGetProperty("version",out var versionValue)&&versionValue.ValueKind==JsonValueKind.String
                ?versionValue.GetString():null;
            if(string.IsNullOrEmpty(version)||!VersionPattern.IsMatch(version))
                throw new InvalidDataException("Манифест обновления содержит недопустимую версию.");
            if(!root.TryGetProperty("size",out var sizeValue)||sizeValue.ValueKind!=JsonValueKind.Number||
               !sizeValue.TryGetInt64(out var size)||size<=0||size>UpdateChannelPolicy.MaxInstallerBytes)
                throw new InvalidDataException("Манифест обновления содержит недопустимый размер установщика.");
            var sha=root.TryGetProperty("sha256",out var hashValue)&&hashValue.ValueKind==JsonValueKind.String
                ?hashValue.GetString():null;
            if(!UpdateChannelPolicy.IsSha256Hex(sha))
                throw new InvalidDataException("Манифест обновления содержит недопустимую контрольную сумму SHA-256.");
            // Any other properties (for example certificate, key or URL fields)
            // are deliberately ignored: trust anchors come only from the policy
            // and the installer name and URL are derived from the version.
            return new Manifest(version,size,sha!.ToLowerInvariant());
        }
        catch(JsonException){throw new InvalidDataException("Манифест обновления повреждён.");}
    }

    private async Task DownloadAsync(HttpClient client,Uri uri,Manifest manifest,string temporary,CancellationToken cancel)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,uri);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);
        if(response.StatusCode!=HttpStatusCode.OK)
            throw new HttpRequestException("Источник обновлений вернул HTTP "+((int)response.StatusCode)+" вместо установщика.");
        if(response.Content.Headers.ContentLength is long declared&&declared!=manifest.Size)
            throw new InvalidDataException("Размер установщика в ответе не совпадает с манифестом.");
        await using var input=await response.Content.ReadAsStreamAsync(cancel);
        await using var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,useAsync:true);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunk=new byte[81920];long total=0;int read;
        while((read=await input.ReadAsync(chunk,cancel))>0)
        {
            total+=read;
            if(total>manifest.Size)throw new InvalidDataException("Установщик больше размера, указанного в манифесте.");
            hash.AppendData(chunk,0,read);
            await output.WriteAsync(chunk.AsMemory(0,read),cancel);
        }
        await output.FlushAsync(cancel);
        if(total!=manifest.Size)throw new InvalidDataException("Размер установщика не совпадает с манифестом.");
        var actual=hash.GetHashAndReset();
        if(!CryptographicOperations.FixedTimeEquals(actual,Convert.FromHexString(manifest.Sha256)))
            throw new InvalidDataException("Контрольная сумма SHA-256 установщика не совпала.");
    }

    private static void EnsureUnderBase(Uri candidate,Uri baseUri)
    {
        if(!string.Equals(candidate.Scheme,baseUri.Scheme,StringComparison.OrdinalIgnoreCase)||
           !string.Equals(candidate.Host,baseUri.Host,StringComparison.OrdinalIgnoreCase)||candidate.Port!=baseUri.Port||
           candidate.UserInfo.Length>0||candidate.Query.Length>0||candidate.Fragment.Length>0||
           !candidate.AbsolutePath.StartsWith(baseUri.AbsolutePath,StringComparison.Ordinal))
            throw new InvalidDataException("Адрес установщика выходит за доверенный HTTPS-источник.");
    }

    private sealed record Manifest(string Version,long Size,string Sha256);
}

// Standard Windows Authenticode verification (WinVerifyTrust) plus a pinned
// signer PUBLIC key hash. Only public certificate data is inspected; no
// private key is read or generated, no certificate is installed and no test
// helper can replace this production verifier.
internal static class AuthenticodeVerifier
{
    private const uint WtdUiNone=2,WtdRevokeNone=0,WtdChoiceFile=1,WtdStateActionVerify=1,WtdStateActionClose=2;
    private static readonly Guid WinTrustActionGenericVerifyV2=new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;public IntPtr pcwszFilePath;public IntPtr hFile;public IntPtr pgKnownSubject;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;public IntPtr pPolicyCallbackData;public IntPtr pSIPClientData;
        public uint dwUIChoice;public uint fdwRevocationChecks;public uint dwUnionChoice;public IntPtr pFile;
        public uint dwStateAction;public IntPtr hWVTStateData;public IntPtr pwszURLReference;
        public uint dwProvFlags;public uint dwUIContext;public IntPtr pSignatureSettings;
    }
    [DllImport("wintrust.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint WinVerifyTrust(IntPtr hwnd,[MarshalAs(UnmanagedType.LPStruct)] Guid action,IntPtr data);

    internal static bool IsTrusted(string path,UpdateChannelPolicy policy)
    {
        if(!policy.Configured||string.IsNullOrWhiteSpace(path)||!File.Exists(path))return false;
        IntPtr pathPointer=IntPtr.Zero,filePointer=IntPtr.Zero,dataPointer=IntPtr.Zero;
        try
        {
            pathPointer=Marshal.StringToHGlobalUni(Path.GetFullPath(path));
            var file=new WinTrustFileInfo{cbStruct=(uint)Marshal.SizeOf<WinTrustFileInfo>(),pcwszFilePath=pathPointer};
            filePointer=Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(file,filePointer,false);
            var data=new WinTrustData{cbStruct=(uint)Marshal.SizeOf<WinTrustData>(),dwUIChoice=WtdUiNone,
                fdwRevocationChecks=WtdRevokeNone,dwUnionChoice=WtdChoiceFile,pFile=filePointer,dwStateAction=WtdStateActionVerify};
            dataPointer=Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
            Marshal.StructureToPtr(data,dataPointer,false);
            if(WinVerifyTrust(IntPtr.Zero,WinTrustActionGenericVerifyV2,dataPointer)!=0)return false;
            // WinVerifyTrust has authenticated the PE image and its chain up to
            // a trusted Windows root. The pinned public key narrows that to the
            // approved publisher; keys supplied by a manifest are never used.
#pragma warning disable SYSLIB0057 // Only this Windows API extracts the signer certificate from a signed PE file.
            var raw=X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            using var certificate=X509CertificateLoader.LoadCertificate(raw.GetRawCertData());
            var hash=PublicKeyHash(certificate);
            if(hash is null)return false;
            foreach(var pin in policy.SignerSpkiSha256)
                if(CryptographicOperations.FixedTimeEquals(Convert.FromHexString(pin),hash))return true;
            return false;
        }
        catch(Exception error) when(error is CryptographicException or IOException or UnauthorizedAccessException or
            PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException or ArgumentException)
        {return false;}
        finally
        {
            if(dataPointer!=IntPtr.Zero)
            {
                try
                {
                    var data=Marshal.PtrToStructure<WinTrustData>(dataPointer);
                    data.dwStateAction=WtdStateActionClose;
                    Marshal.StructureToPtr(data,dataPointer,false);
                    WinVerifyTrust(IntPtr.Zero,WinTrustActionGenericVerifyV2,dataPointer);
                }
                catch{}
                Marshal.FreeHGlobal(dataPointer);
            }
            if(filePointer!=IntPtr.Zero)Marshal.FreeHGlobal(filePointer);
            if(pathPointer!=IntPtr.Zero)Marshal.FreeHGlobal(pathPointer);
        }
    }

    internal static byte[]? PublicKeyHash(X509Certificate2 certificate)
    {
        AsymmetricAlgorithm? key=null;
        try
        {
            key=certificate.GetRSAPublicKey()??(AsymmetricAlgorithm?)certificate.GetECDsaPublicKey();
            return key is null?null:SHA256.HashData(key.ExportSubjectPublicKeyInfo());
        }
        catch(CryptographicException){return null;}
        finally{key?.Dispose();}
    }
}
