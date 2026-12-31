using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using TidePanel;

internal sealed partial class LinkRecovery {
    sealed record LanOffer(PrivateLan Binding,string Pin,string Device);
    volatile LanOffer? direct;
    string lanState="";
    long lanStateDue;
    internal string PathOffer(string id){
        try{
            var lan=direct;
            string alternate=PathOptions.Read(home);
            string primary=FixedLink.Read(home);
            if(alternate==primary)alternate="";
            bool usable=lan!=null&&lan.Device==id&&PathOptions.Lan(home);
            string local=usable?lan!.Binding.Address.ToString():"";
            string pin=usable?lan!.Pin:"";
            // Only delivered within the authenticated state body, never in
            // DNS, the public landing page, a link URL or a rendezvous feed.
            return Locator.Seal(id,"paths-v1:"+local+"|"+pin+"|"+alternate+"|"+primary);
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException){return "";}
    }
    static readonly byte[] lanPurpose="Tide/direct/server/v1"u8.ToArray();
    internal static X509Certificate2 Certificate(string root,IPAddress address,out string pin){
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        var dest=PathOptions.Safe(root,"lan.identity");
        using var signer=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if(File.Exists(dest)){
            if(new FileInfo(dest).Length is <32 or >8192)throw new InvalidDataException();
            var encoded=ProtectedData.Unprotect(File.ReadAllBytes(dest),lanPurpose,DataProtectionScope.CurrentUser);
            try{signer.ImportPkcs8PrivateKey(encoded,out var used);if(used!=encoded.Length)throw new InvalidDataException();}
            finally{CryptographicOperations.ZeroMemory(encoded);}
        }else{
            var encoded=signer.ExportPkcs8PrivateKey();
            var stage=PathOptions.Safe(root,"lan."+Guid.NewGuid().ToString("N")+".stage");
            try{
                using(var f=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    f.Write(ProtectedData.Protect(encoded,lanPurpose,DataProtectionScope.CurrentUser));f.Flush(true);
                }
                File.Move(stage,dest);
            }finally{CryptographicOperations.ZeroMemory(encoded);File.Delete(stage);}
        }
        pin=Convert.ToHexString(SHA256.HashData(signer.ExportSubjectPublicKeyInfo()));
        var req=new CertificateRequest("CN=Tide Local Link",signer,HashAlgorithmName.SHA256);
        var names=new SubjectAlternativeNameBuilder();names.AddIpAddress(address);
        req.CertificateExtensions.Add(names.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},false));
        var now=DateTimeOffset.UtcNow;
        using var leaf=req.CreateSelfSigned(now.AddMinutes(-10),now.AddDays(90));
        // Schannel cannot serve an ephemeral EC handle directly. Import an
        // in-memory PKCS#12 into a temporary user key container, without
        // PersistKeySet or modifying any trust store. Dispose removes the key.
        var package=leaf.Export(X509ContentType.Pkcs12);
        try{return X509CertificateLoader.LoadPkcs12(package,(string?)null,X509KeyStorageFlags.UserKeySet);}
        finally{CryptographicOperations.ZeroMemory(package);}
    }
    void LanState(string value){
        long now=Environment.TickCount64;
        if(value==lanState&&now<lanStateDue)return;
        SaveSmall("direct.state",instance+"|"+value+"|"+DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        lanState=value;lanStateDue=now+90000;
    }
    internal static bool LanPath(PathString path)=>path.StartsWithSegments("/link")||path.StartsWithSegments("/locator")||
        path.StartsWithSegments("/start")||path=="/status";
    internal async Task RunDirect(Action<WebApplication> configure,CancellationToken stop){
        WebApplication? server=null;
        X509Certificate2? cert=null;
        async Task Close(){
            direct=null;
            var old=server;server=null;
            if(old!=null){
                try{await old.StopAsync(TimeSpan.FromSeconds(2));}catch{}
                finally{await old.DisposeAsync();}
            }
            cert?.Dispose();cert=null;
        }
        try{
            while(!stop.IsCancellationRequested){
                var change=networkChanged.Task;
                try{
                    bool on=PathOptions.Lan(home);
                    string id=on?FixedDevice(home,out _):"";
                    var net=id==""?null:PrivateLan.Select();
                    if(net!=direct?.Binding||direct?.Device!=id||cert!=null&&cert.NotAfter.ToUniversalTime()<DateTime.UtcNow.AddDays(1))
                        await Close();
                    if(net==null)LanState(!on?"off":id==""?"unpaired":"private-only");
                    else{
                        if(server==null){
                            cert=Certificate(home,net.Address,out var pin);
                            var offer=new LanOffer(net,pin,id);
                            var b=WebApplication.CreateSlimBuilder();
                            b.Logging.ClearProviders();
                            b.WebHost.ConfigureKestrel(o=>{
                                o.Limits.MaxConcurrentConnections=12;
                                o.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(6);
                                o.Limits.MaxRequestBodySize=1024;
                                o.Listen(net.Address,PathOptions.Port,j=>j.UseHttps(cert));
                            });
                            server=b.Build();
                            server.Use(async (ctx,next)=>{
                                bool ok=false;
                                try{
                                    ok=ReferenceEquals(direct,offer)&&ctx.Request.IsHttps&&LanPath(ctx.Request.Path)&&
                                        ctx.Request.Host.Value==net.Address+":"+PathOptions.Port&&
                                        net.Inside(ctx.Connection.RemoteIpAddress)&&PathOptions.Lan(home)&&
                                        FixedDevice(home,out _)==id&&PrivateLan.Select()==net;
                                }catch(Exception e)when(e is not OutOfMemoryException){}
                                if(!ok){ctx.Response.StatusCode=404;return;}
                                ctx.Items["lan"]=true;
                                await next();
                            });
                            configure(server);
                            await server.StartAsync(stop);
                            direct=offer;
                        }
                        LanState("listening");
                    }
                }catch(Exception e)when(!stop.IsCancellationRequested&&e is not OutOfMemoryException){
                    await Close();
                    try{LanState("unavailable");}catch(IOException){}
                }
                // A lost/replaced adapter never keeps its former listener;
                // the request guard also rechecks the private category.
                var delay=Task.Delay(TimeSpan.FromSeconds(direct==null?15:20),stop);
                if(!change.IsCompleted)await Task.WhenAny(delay,change);
                else await Task.Delay(1000,stop);
            }
        }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        finally{await Close();}
    }
}
