#requires -Version 7.6
$ErrorActionPreference='Stop'
$json=(& "$PSScriptRoot\..\release\Sync-Updates.ps1" -OfflineTest).ToString()
$code=(gc "$PSScriptRoot\..\src\Services\ReleaseFeed.cs" -Raw).Split('    internal static ProcessStartInfo',[StringSplitOptions]::None)[0]
$code=$code.Replace('new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}','new Simulation()').Replace('Version.Parse(typeof(ReleaseFeed).Assembly.GetName().Version!.ToString(3))','new Version(1,0,0)')
$code="using System;using System.Collections.Generic;using System.IO;using System.Linq;using System.Threading;using System.Threading.Tasks;"+[Environment]::NewLine+$code+@'
}
public class Simulation:HttpMessageHandler{
 static string valid="",bad="",fail="";
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken t){
  var cn=r.RequestUri.Host=="cnb.cool";
  var v=(cn?"cn":"github")==fail?bad:valid;
  return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(v)});
 }
 public static async Task Run(string data){
  valid=data;bad=data.Replace("eyJ","ayJ");
  foreach(var src in new[]{"cn","github","auto"}){
   foreach(var offline in new[]{"cn","github"}){
    fail=offline;
    var result=await ReleaseFeed.CheckChannel(src,CancellationToken.None);
    if(result==null || result.Domestic!=(fail=="github"))throw new Exception("fallback");
   }
  }
  try{ReleaseFeed.Signed(bad,new Version(1,0,0));throw new Exception("accepted");}catch(InvalidDataException){}
 }
}
#endif
'@
Add-Type -TypeDefinition $code -CompilerOptions '/nullable:enable' -IgnoreWarnings -WarningAction SilentlyContinue
[TideDock.Services.Simulation]::Run($json).GetAwaiter().GetResult()
'PASS: 6 source fallback cases and altered signature'
