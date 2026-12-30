param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Benchmark)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore
$t=[Reflection.Assembly]::LoadFrom("$AppPath\TideDock.Panels.dll").GetType('TideDock.Panels.DesktopPanel',$true)
$token=[Threading.CancellationToken]::None
$noop=[Action[long]]{param($n)}
function Check($ok,$msg){if(!$ok){throw $msg}}
$dir=[IO.Directory]::CreateTempSubdirectory("TideFileQA-")
$docs=$dir.CreateSubdirectory('docs')
$index="$dir\file-names.v2"
$paths=@()
function Office($name,$parts,$expected){
    $path="$docs\$name"
    $script:paths+=$path
    $z=[IO.Compression.ZipFile]::Open($path,'Create')
    try{
        foreach($key in $parts.Keys){
            $out=[IO.StreamWriter]::new($z.CreateEntry($key).Open())
            try{$out.Write($parts[$key])}finally{$out.Dispose()}
        }
    }finally{$z.Dispose()}
    $body=$t.GetMethod('ReadDocument',40).Invoke($null,@($path,$token))
    Check ($body.Contains($expected)) "preview $name"
}
try{
    foreach($bad in ' ','..','report.','资料 '){Check (!$t.GetMethod('OrdinaryName',40).Invoke($null,@($bad))) 'Win32 normalization alias'}
    Check ($t.GetMethod('OrdinaryName',40).Invoke($null,@('资料 01'))) 'valid name'
    'PASS alias prevention'
    Office '潮汐测试.docx' @{'word/document.xml'='<w:document xmlns:w="urn:test"><w:p><w:r><w:t>潮汐</w:t><w:t>文档</w:t></w:r></w:p></w:document>'} '潮汐文档'
    Office '试算.xlsx' @{'xl/sharedStrings.xml'='<sst><si><t>海岸</t></si></sst>'; 'xl/worksheets/sheet1.xml'='<worksheet><row><c r="A1" t="s"><v>0</v></c><c r="B1"><v>42</v></c></row></worksheet>'} 'A1: 海岸    B1: 42'
    Office 'slides.pptx' @{'ppt/slides/slide2.xml'='<a><p><t>幻灯片</t></p></a>'} '幻灯片'
    Office 'sample.odt' @{'content.xml'='<office><p>文档段落</p></office>'} '文档段落'
    Office 'book.epub' @{'book/ch1.xhtml'='<html><body><p>第一章</p></body></html>'} '第一章'
    'PASS Open XML Word, shared cell + number, slides, ODT, EPUB'
    $sum=$t.GetMethod('MeasureSpace',40).Invoke($null,@($docs.FullName,$noop,$token))
    Check ($sum.Item2 -eq ($docs.GetFiles()|measure Length -Sum).Sum -and $sum.Item3 -eq 5) 'logical size'
    $build=$t.GetMethod('BuildNames',40)
    $query=$t.GetMethod('QueryNames',40)
    $roots=[string[]]@($docs.FullName)
    $count=$build.Invoke($null,@($dir.FullName,$roots,$noop,$token))
    $hit=[Func[IO.FileSystemInfo,bool]]{param($f) $true}
    foreach($q in '潮汐测试','SLIDES','book.epub'){
        Check ($query.Invoke($null,@($dir.FullName,$q,32,$token,$hit)) -eq 1) "search $q"
    }
    $cancel=[Threading.CancellationToken]::new($true)
    try{$build.Invoke($null,@($dir.FullName,$roots,$noop,$cancel));throw 'not cancelled'}catch{if($_.Exception.GetBaseException() -isnot [OperationCanceledException]){throw}}
    Check ((Test-Path $index) -and !(Test-Path "$index.building")) 'cancelled rebuild keeps index'
    'PASS sizes, unicode and case, cancellation and retention'
    if($Benchmark){
        $block=[IO.File]::ReadAllBytes($index)
        $w=[IO.File]::Open($index,'Create')
        try{for($i=0;$i -lt 1024;$i++){$w.Write($block)}}finally{$w.Dispose()}
        $before=[GC]::GetTotalAllocatedBytes($true)
        $sw=[Diagnostics.Stopwatch]::StartNew()
        $f=$query.Invoke($null,@($dir.FullName,'not-in-snapshot',32,$token,$hit))
        $sw.Stop()
        Check ($f -eq 0) 'unexpected result'
        "Synthetic 1024 blocks, no match: $($sw.ElapsedMilliseconds) ms; allocated $([math]::Round(([GC]::GetTotalAllocatedBytes($true)-$before)/1MB,2)) MiB"
    }
}finally{
    foreach($path in $paths){[IO.File]::Delete($path)}
    [IO.File]::Delete($index)
    $docs.Delete();$dir.Delete()
}
