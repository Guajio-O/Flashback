# 在仓库根目录构建，检查程序资源，准备可独立解压的 Windows x64 发行包。
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    & '.\src\build.cmd'
    if ($LASTEXITCODE -ne 0) { throw '程序编译失败。' }

    $exe = (Resolve-Path -LiteralPath '.\src\Flashback.exe').Path
    $guide = (Resolve-Path -LiteralPath '.\使用说明.txt').Path
    # 读取程序集元数据，不启动程序、不采集桌面或音频。
    $name = [System.Reflection.AssemblyName]::GetAssemblyName($exe)
    if ($name.Name -ne 'Flashback') { throw '程序集名称与应用不符。' }
    $version = $name.Version.ToString(3)
    $base = "Flashback-$version-win-x64"
    $bytes = [System.IO.File]::ReadAllBytes($exe)
    $pe = [System.BitConverter]::ToInt32($bytes, 60)
    if ([System.BitConverter]::ToUInt32($bytes, $pe) -ne 0x4550 -or
        [System.BitConverter]::ToUInt16($bytes, $pe + 4) -ne 0x8664) {
        throw '可执行文件不是有效的 x64 PE。'
    }
    $assembly = [System.Reflection.Assembly]::Load($bytes)
    $resources = $assembly.GetManifestResourceNames()
    foreach ($item in @('Main.xaml', 'Flashback.ico')) {
        if ($resources -notcontains $item) { throw "程序缺少内嵌资源 $item" }
    }

    $dist = Join-Path $root 'dist'
    [System.IO.Directory]::CreateDirectory($dist) | Out-Null
    $archive = Join-Path $dist ($base + '.zip')
    $temp = Join-Path $dist ([System.Guid]::NewGuid().ToString('N') + '.tmp')
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    try {
        $zip = [System.IO.Compression.ZipFile]::Open($temp, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $exe, 'Flashback.exe') | Out-Null
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $guide, '使用说明.txt') | Out-Null
        } finally { $zip.Dispose() }
        $zip = [System.IO.Compression.ZipFile]::OpenRead($temp)
        try {
            if ($zip.Entries.Count -ne 2 -or $zip.GetEntry('Flashback.exe').Length -ne $bytes.Length -or
                $zip.GetEntry('使用说明.txt').Length -ne (Get-Item -LiteralPath $guide).Length) {
                throw 'ZIP 内容校验失败。'
            }
        } finally { $zip.Dispose() }
        Move-Item -LiteralPath $temp -Destination $archive -Force
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    }
    $digest = (Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash.ToLowerInvariant()
    [System.IO.File]::WriteAllText(($archive + '.sha256'), "$digest  $base.zip`n", [System.Text.Encoding]::ASCII)
    Write-Host "已生成 $archive"
    Write-Host "SHA-256  $digest"
    if ($env:GITHUB_OUTPUT) {
        Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding UTF8 -Value "name=$base"
    }
} finally {
    Pop-Location
}
