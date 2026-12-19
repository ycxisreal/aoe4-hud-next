param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\artifacts'),
    [string]$MakeNsis
)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$Destination = [IO.Path]::GetFullPath($Destination)
$bundle = Join-Path $Destination ('stage-' + [Guid]::NewGuid().ToString('N'))
New-Item -Path $bundle -ItemType Directory -Force | Out-Null

# 使用独立输出目录，避免将上次构建的残留文件带入发布包。
dotnet publish (Join-Path $project 'src\Aoe4Hud.App') -c Release -r win-x64 --self-contained true -o $bundle -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None --nologo
if ($LASTEXITCODE) { throw '发布失败' }
# 开发文档只保存在本地，干净检出的仓库也应能打包。
foreach ($item in 'README.md','docs') {
    $path = Join-Path $project $item
    if (Test-Path -LiteralPath $path) {
        Copy-Item -LiteralPath $path -Destination $bundle -Recurse
    }
}
$runtime = Split-Path -Parent (Get-Command dotnet.exe).Source
Copy-Item -LiteralPath (Join-Path $runtime 'LICENSE.txt') -Destination (Join-Path $bundle 'notices\dotnet-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $runtime 'ThirdPartyNotices.txt') -Destination (Join-Path $bundle 'notices\dotnet-ThirdPartyNotices.txt')
foreach ($file in 'Aoe4Hud.App.exe','ocr\tesseract50.dll','ocr\leptonica-1.82.0.dll','ocr\tessdata\eng.traineddata',
    'Novolis.Audio.Voice.EdgeTts.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $bundle $file))) { throw "缺少 $file" }
}
# 独立发布可替换的语音库和对应源码，不含 obj、bin 等构建文件。
$edge = Join-Path $project 'third_party\Novolis.Audio.Voice.EdgeTts'
$source = Get-ChildItem -LiteralPath $edge -File | Where-Object Extension -in '.cs','.csproj'
Compress-Archive -LiteralPath $source.FullName -DestinationPath (Join-Path $bundle 'notices\Novolis.EdgeTts-source.zip')
# 按提醒原文检查预生成的音频，避免发布过期的预设。
$presets = Get-Content -LiteralPath (Join-Path $project 'src\Aoe4Hud.Core\Presets.json') -Raw -Encoding utf8 | ConvertFrom-Json
foreach ($rule in $presets) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($rule.Message)
    $key = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).Substring(0,24)
    if (!(Test-Path -LiteralPath (Join-Path $bundle "voice\clips\$key.mp3"))) { throw "缺少内置语音 $($rule.Message)" }
}
$zip = Join-Path $Destination 'AoE4-HUD-win-x64.zip'
Compress-Archive -Path "$bundle\*" -DestinationPath $zip -Force
Write-Output $zip

# 可选生成仅安装到当前用户目录的安装器，卸载清单只包含本次发布文件。
if ($MakeNsis) {
    $manifest = Join-Path $Destination 'uninstall-files.nsh'
    $entries = foreach ($file in Get-ChildItem -LiteralPath $bundle -File -Recurse) {
        'Delete "$INSTDIR\' + $file.FullName.Substring($bundle.Length + 1) + '"'
    }
    $entries += foreach ($folder in Get-ChildItem -LiteralPath $bundle -Directory -Recurse | Sort-Object FullName -Descending) {
        'RMDir "$INSTDIR\' + $folder.FullName.Substring($bundle.Length + 1) + '"'
    }
    Set-Content -LiteralPath $manifest -Value $entries -Encoding utf8BOM
    & $MakeNsis /V2 /INPUTCHARSET UTF8 "/DBUNDLE=$bundle" "/DDEST=$Destination" (Join-Path $PSScriptRoot 'setup.nsi')
    if ($LASTEXITCODE) { throw '安装器生成失败' }
    Write-Output (Join-Path $Destination 'AoE4-HUD-Setup.exe')
}
