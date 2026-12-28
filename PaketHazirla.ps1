param(
    [Parameter(Mandatory)][string]$TemelPaket,
    [Parameter(Mandatory)][string]$Antet,
    [Parameter(Mandatory)][string]$CecilAssembly,
    [Parameter(Mandatory)][ValidateSet('2020','2023','2026')][string]$SolidWorks,
    [string]$Hedef = (Join-Path $PSScriptRoot 'build')
)
$Years=@($SolidWorks)
$version='2026.12.24.1'
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot 'src'
$installer=Join-Path $PSScriptRoot 'install/Kurulum.ps1'
$build=(New-Item -ItemType Directory -Force $Hedef).FullName
$output=$build
$template=(Resolve-Path -LiteralPath $Antet).Path
foreach($library in 'Microsoft.CodeAnalysis','Microsoft.CodeAnalysis.CSharp'){
    $null=[Reflection.Assembly]::LoadFrom((Join-Path $PSHOME "$library.dll"))
}
$project=[xml](Get-Content -LiteralPath (Join-Path $source 'Pronom.Copilot.Odoo.csproj') -Raw)
$framework=Join-Path $env:windir 'Microsoft.NET/Framework64/v4.0.30319'
$frameworkNames=@('mscorlib','System','System.Core','Microsoft.CSharp','System.Xml','System.Data')+
    @($project.Project.ItemGroup.Reference | ForEach-Object Include | Where-Object {$_ -like 'System.*'})
function Compile($name,$paths,$outputPath,$references,$kind,$assemblyIdentity){
    $trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
    foreach($path in $paths){
        $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($path),$null,$path))
    }
    if($assemblyIdentity){
        $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText(@"
[assembly: System.Reflection.AssemblyVersion("$assemblyIdentity")]
[assembly: System.Reflection.AssemblyFileVersion("$version")]
[assembly: System.Reflection.AssemblyInformationalVersion("$version")]
"@))
    }
    $options=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new($kind)
    $options=$options.WithPlatform([Microsoft.CodeAnalysis.Platform]::X64).WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release)
    $compilation=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create($name,$trees,$references,$options)
    $stream=[IO.File]::Create($outputPath)
    try{$result=$compilation.Emit($stream)}finally{$stream.Dispose()}
    $result.Diagnostics | Where-Object Severity -ge Warning | ForEach-Object { $_.ToString() }
    if(!$result.Success){throw "Derleme basarisiz: $name"}
}
foreach($year in $Years){
    $base=(Resolve-Path -LiteralPath $TemelPaket).Path
    if (Test-Path -LiteralPath (Join-Path $build "SolidWorks$year")) { throw "Yeni bir hedef secin." }
    $package=(New-Item -ItemType Directory -Force (Join-Path $build "SolidWorks$year")).FullName
    $bin=(New-Item -ItemType Directory -Force (Join-Path $package 'dist/addin-v24')).FullName
    foreach ($name in 'SolidWorksCopilot.Addin.dll','Pronom.Copilot.ProductCard.dll','SolidWorks.Interop.sldworks.dll','SolidWorks.Interop.swconst.dll','SolidWorks.Interop.swpublished.dll') {
        Copy-Item -LiteralPath (Join-Path $base "dist/addin-v24/$name") -Destination $bin
    }
    $apiVersion=[Reflection.AssemblyName]::GetAssemblyName((Join-Path $bin "SolidWorks.Interop.sldworks.dll")).Version.Major
    if ($apiVersion -ne [int]$year - 1992) { throw "SolidWorks API surumu uyusmuyor." }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install/KURULUM.cmd') -Destination $package -Force
    @'
@echo off
"%~dp0dist\addin-v24\AntetTest.exe" --manufacturing
pause
'@ | Set-Content -LiteralPath (Join-Path $package 'PDF_TEST.cmd') -Encoding ascii
    Copy-Item -LiteralPath $template -Destination (Join-Path $bin 'A4 Teknik Resim.DRWDOT') -Force
    $references=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
    foreach($name in $frameworkNames | Select-Object -Unique){
        $references.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile((Join-Path $framework "$name.dll")))
    }
    foreach($name in 'SolidWorks.Interop.sldworks','SolidWorks.Interop.swconst'){
        $references.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile((Join-Path $bin "$name.dll")))
    }
    $inputs=@($project.Project.ItemGroup.Compile | ForEach-Object {Join-Path $source $_.Include})
    $library=Join-Path $bin 'Pronom.Copilot.Odoo.dll'
    $identity=[Reflection.AssemblyName]::GetAssemblyName((Join-Path $base "dist/addin-v24/Pronom.Copilot.Odoo.dll")).Version
    Compile 'Pronom.Copilot.Odoo' $inputs $library $references 'DynamicallyLinkedLibrary' $identity
    & (Join-Path $PSScriptRoot 'CoPilot-Teknik-Resim-Bagla.ps1') -Addin (Join-Path $bin 'SolidWorksCopilot.Addin.dll') -DrawingLibrary $library -CecilAssembly $CecilAssembly
    Compile 'AntetTest' @((Join-Path $source 'AntetTest.cs')) (Join-Path $bin 'AntetTest.exe') $references 'ConsoleApplication' $null
    $files=@(Get-ChildItem -LiteralPath $bin -File | Where-Object Name -ne 'AntetTest.exe' | ForEach-Object {
        @{File=('dist/addin-v24/'+$_.Name); SHA256=(Get-FileHash -LiteralPath $_.FullName).Hash}
    })
    $manifest=Join-Path $package 'paket.json'
    $release="$version-SolidWorks$year"
    @{Version=$release; Files=$files} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifest -Encoding utf8
    $script=Get-Content -LiteralPath $installer -Raw
    $script=$script.Replace('17E1645F50B6B5A9BFDC544E06855DE43698F0A09C0612B0283A810551DA2ABF',(Get-FileHash -LiteralPath $manifest).Hash)
    $script=$script.Replace('2026.12.10.2-SolidWorks2023',$release).Replace('ait 2023 paket','ait paket')
    $script=$script.Replace('''SolidWorksCopilot.Addin.dll'')','''SolidWorksCopilot.Addin.dll'',''A4 Teknik Resim.DRWDOT'')')
    $script=$script.Replace('@($m.Files).Count -ne 6','@($m.Files).Count -ne 7').Replace('6 dosya.','7 dosya.')
    $script=$script.Replace('BCFB39677C123A74B0E88C0DD5CC8A41618E7B5E73B863282B18CD73D553FFA3',(Get-FileHash -LiteralPath (Join-Path $bin 'SolidWorksCopilot.Addin.dll')).Hash)
    $script=$script.Replace('AB0554B861DBFC711B66640081BC4932AE9EDB40564673C189E4BC9B97250623',(Get-FileHash -LiteralPath (Join-Path $bin 'Pronom.Copilot.ProductCard.dll')).Hash)
    [IO.File]::WriteAllText((Join-Path $package 'Kurulum.ps1'),$script,[Text.Encoding]::ASCII)
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination (Join-Path $package 'README-KURULUM.md')
    & pwsh -NoProfile -File (Join-Path $package 'Kurulum.ps1') -Dogrula
    if($LASTEXITCODE){throw "Paket kontrolu gecmedi: $year"}
    & (Join-Path $bin 'AntetTest.exe') --self-test
    if($LASTEXITCODE){throw "Olcek testi basarisiz: $year"}
    Compress-Archive -Path (Join-Path $package '*') -DestinationPath (Join-Path $output "CoPilot-$release-A4-Antet.zip") -Force
}
