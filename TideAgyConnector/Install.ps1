$ErrorActionPreference='Stop'
$g=Join-Path $HOME ".gemini"
$folder=Join-Path $g "config\sidecars\tide-link"
$exe=Join-Path $folder "TideAgyConnector.exe"
$manifest=Join-Path $folder "sidecar.json"
foreach($item in @($Home,$g,"$g\config","$g\config\sidecars")){
  $d=Get-Item -LiteralPath $item
  if(!$d.PSIsContainer -or $d.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'unexpected configuration directory'}
}
if(Test-Path -LiteralPath $folder){throw "Tide connector directory already exists"}
$config=Join-Path $g "config\config.json"
if(Test-Path -LiteralPath $config){
  $f=Get-Item -LiteralPath $config
  if($f.Length -gt 8MB -or $f.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'unexpected application config'}
  try{$settings=[IO.File]::ReadAllText($config)|ConvertFrom-Json -AsHashtable -ErrorAction Stop}catch{throw 'could not confirm disabled configuration'}
  if($settings.sidecars -and $settings.sidecars.Contains('tide-link')){throw 'existing preference; not changing'}
  $settings=$null
}
$dest=Join-Path $env:TEMP ("TideAgyConnector-"+[Guid]::NewGuid().ToString('N')+".exe")
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ "/out:$dest" (Join-Path $PSScriptRoot 'Connector.cs')
if($LASTEXITCODE -ne 0){throw 'compilation failed'}
$sha=(Get-FileHash -LiteralPath $dest).Hash
[void](New-Item -ItemType Directory -Path $folder -ErrorAction Stop)
[IO.File]::Copy($dest,$exe,$false)
if((Get-FileHash -LiteralPath $exe).Hash -ne $sha){throw 'file mismatch'}
$entry=[ordered]@{display_name="潮汐互联 · 桌面续聊";description="仅接收本机潮汐互联的原会话续聊请求。仅向现有会话发送文字，不新建对话。";command=$exe;args=@();restart_policy="on-failure"}
$bytes=[Text.Encoding]::UTF8.GetBytes(($entry|ConvertTo-Json))
$stream=[IO.File]::Open($manifest,'CreateNew','Write','None')
try{$stream.Write($bytes,0,$bytes.Length)}finally{$stream.Dispose()}
if((Get-Content $manifest -Raw|ConvertFrom-Json).command -ne $exe){throw 'invalid manifest'}
[PSCustomObject]@{installed=$true;noActivationWritten=$true;sha=$sha}|ConvertTo-Json -Compress
