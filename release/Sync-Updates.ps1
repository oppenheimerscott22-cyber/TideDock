#requires -Version 7.4
param([switch]$OfflineTest)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$repo='oppenheimerscott22-cyber/TideDock'
$cnb='oppen-lab/TideDock'
$api="https://api.cnb.cool/$cnb/-/releases"
$key=[Security.Cryptography.ECDsa]::Create()
$n=0
if($OfflineTest){
 $bytes=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes("$env:LOCALAPPDATA\TideDock-ReleaseKeys\manifest-v1.dpapi"),$null,'CurrentUser')
}else{
 if(!$env:CNB_TOKEN -or !$env:GH_TOKEN -or !$env:TIDE_SIGNING_KEY){throw 'Missing publishing secrets'}
 $bytes=[Convert]::FromBase64String($env:TIDE_SIGNING_KEY)
}
$key.ImportPkcs8PrivateKey($bytes,[ref]$n)
[Array]::Clear($bytes)
if([Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) -cne 'MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAExlA/Fc1YQjibYdI8RmTkT6k59NLCBQkYd7DqLQfxXZUwg82PYkv60/an6fxM+V/XzCPep8pTyquzJZKqGVnPVA=='){throw 'Wrong signer'}
function Sign($meta){
 $payload=[Text.Encoding]::UTF8.GetBytes(($meta|ConvertTo-Json -Depth 8 -Compress))
 $sig=$key.SignData($payload,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.DSASignatureFormat]::Rfc3279DerSequence)
 return (@{payload=[Convert]::ToBase64String($payload);signature=[Convert]::ToBase64String($sig)}|ConvertTo-Json -Compress)
}
if($OfflineTest){
 try{return Sign @{draft=$false;prerelease=$false;tag_name='v1.0.1';body='QA';assets=@(@{name='TideDesktop-Setup-1.0.1-win-x64.exe';state='uploaded';size=1048576;digest='sha256:'+('0'*64);browser_download_url="https://github.com/$repo/releases/download/v1.0.1/TideDesktop-Setup-1.0.1-win-x64.exe"})}}finally{$key.Dispose()}
}
$gh=@{Authorization="Bearer $env:GH_TOKEN";Accept='application/vnd.github+json'}
$cn=@{Authorization="Bearer $env:CNB_TOKEN";Accept='application/json'}
$latest="https://api.github.com/repos/$repo/releases/latest"
$r=Invoke-RestMethod $latest -Headers $gh
$tag=$r.tag_name
if($r.draft -or $r.prerelease -or $tag -cnotmatch '^v\d{1,5}\.\d{1,5}\.\d{1,5}$'){throw 'Not a stable release'}
$name="TideDesktop-Setup-$($tag.Substring(1))-win-x64.exe"
$a=@($r.assets|Where-Object name -CEQ $name)
if($a.Count -ne 1){throw 'Expected one installer'}
$a=$a[0]
if($a.state -ne 'uploaded' -or $a.browser_download_url -cne "https://github.com/$repo/releases/download/$tag/$name" -or $a.digest -notmatch '^sha256:[a-fA-F0-9]{64}$' -or $a.size -lt 1MB -or $a.size -gt 512MB){throw 'Invalid installer metadata'}
$dir=New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
function CheckFile($path){
 if((Get-Item $path).Length -ne $a.size -or "sha256:$((Get-FileHash $path).Hash)" -ne $a.digest){throw 'Installer mismatch'}
}
function PushFeed($url,$user,$token,$id){
 $path=Join-Path $dir $id
 $env:GIT_CONFIG_COUNT='1'
 $env:GIT_CONFIG_KEY_0='http.extraHeader'
 $env:GIT_CONFIG_VALUE_0='Authorization: Basic '+[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("$user"+':'+$token))
 try{
  $PSNativeCommandUseErrorActionPreference=$true
  git init -q -b tide-updates $path
  if(git -C $path ls-remote $url refs/heads/tide-updates){
   git -C $path fetch -q --depth=1 $url refs/heads/tide-updates
   git -C $path reset --hard -q FETCH_HEAD
   $old=Get-Content "$path/latest.json" -Raw|ConvertFrom-Json
   $prev=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($old.payload))|ConvertFrom-Json
   if([version]$prev.tag_name.Substring(1) -gt [version]$tag.Substring(1)){throw 'Rollback blocked'}
   if($prev.tag_name -eq $tag -and $prev.assets[0].digest -ne $a.digest){throw 'Same version changed'}
  }
  Set-Content "$path/latest.json" -Value $manifest -Encoding utf8NoBOM
  git -C $path add latest.json
  git -C $path -c user.name=TideDock -c user.email=release@users.noreply.github.com commit -qm "Release $tag"
  git -C $path push -q $url HEAD:refs/heads/tide-updates
 }finally{Remove-Item Env:GIT_CONFIG_VALUE_0,Env:GIT_CONFIG_KEY_0,Env:GIT_CONFIG_COUNT -ErrorAction SilentlyContinue}
}
try{
 $file=Join-Path $dir $name
 Invoke-WebRequest $a.browser_download_url -OutFile $file
 CheckFile $file
 $meta=@{draft=$false;prerelease=$false;tag_name=$tag;body=([string]$r.body);assets=@(($a|Select-Object name,size,state,digest,browser_download_url))}
 $manifest=Sign $meta
 $key.Dispose()
 if((Invoke-RestMethod $latest -Headers $gh).tag_name -ne $tag){throw 'Latest changed'}
 PushFeed "https://github.com/$repo.git" 'x-access-token' $env:GH_TOKEN 'github'
 try{$rel=Invoke-RestMethod "$api/tags/$tag" -Headers $cn}catch{
  if([int]$_.Exception.Response.StatusCode -ne 404){throw}
  $form=@{tag_name=$tag;name="潮汐桌面 $tag";target_commitish='main';body=$meta.body;draft=$false;prerelease=$false}|ConvertTo-Json
  $rel=Invoke-RestMethod $api -Headers $cn -Method Post -ContentType 'application/json; charset=utf-8' -Body $form
 }
 if(!$rel.id){throw 'No CNB release ID'}
 if($name -notin $rel.assets.name){
  $form=@{asset_name=$name;size=$a.size;overwrite=$false}|ConvertTo-Json
  $up=Invoke-RestMethod "$api/$($rel.id)/asset-upload-url" -Headers $cn -Method Post -ContentType application/json -Body $form
  $verify=[uri]$up.verify_url
  if($verify.Scheme -ne 'https' -or $verify.Authority -ne 'api.cnb.cool' -or ([uri]$up.upload_url).Scheme -ne 'https'){throw 'Invalid CNB endpoint'}
  Invoke-WebRequest $up.upload_url -Method Put -InFile $file -ContentType application/octet-stream -MaximumRedirection 0|Out-Null
  Invoke-RestMethod $verify -Headers $cn -Method Post -MaximumRedirection 0|Out-Null
 }
 Invoke-WebRequest "https://cnb.cool/$cnb/-/releases/download/$tag/$name" -OutFile "$file.cn" -MaximumRedirection 0
 CheckFile "$file.cn"
 PushFeed "https://cnb.cool/$cnb.git" 'cnb' $env:CNB_TOKEN 'cnb'
}finally{
 $key.Dispose()
 if($dir.FullName -and $dir.Parent.FullName -eq ([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) -and $dir.Name -match '^[0-9a-f-]{36}$'){Remove-Item -LiteralPath $dir.FullName -Recurse -Force}
}
