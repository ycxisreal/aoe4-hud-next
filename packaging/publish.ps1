param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\artifacts'),
    [string]$MakeNsis
)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$Destination = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Destination))
[IO.Directory]::CreateDirectory($Destination) | Out-Null

# 所有中间文件放入本次独占的目录，安装器和便携包均生成成功后再替换成品。
$stageName = 'stage-' + [Guid]::NewGuid().ToString('N')
$stage = (New-Item -ItemType Directory -Path (Join-Path $Destination $stageName)).FullName
$bundle = Join-Path $stage 'app'

try {
    # 使用独立输出目录，避免将上次构建的残留文件带入发布包。
    dotnet publish (Join-Path $project 'src\Aoe4Hud.App') -c Release -r win-x64 --self-contained true -o $bundle -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None --nologo
    if ($LASTEXITCODE) { throw '发布失败' }
    # 本机版本操作说明不随包分发，缺少本地文档时也能打包。
    foreach ($item in 'README.md','docs','assets') {
        $path = Join-Path $project $item
        if (Test-Path -LiteralPath $path) {
            Copy-Item -LiteralPath $path -Destination $bundle -Recurse -Exclude '版本与打包.md'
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
    # 使用成品中的版本命名，校验主程序和安装器的文件属性，避免错发。
    $info = (Get-Item -LiteralPath (Join-Path $bundle 'Aoe4Hud.App.exe')).VersionInfo
    $version = $info.ProductVersion
    if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$' -or $info.FileVersion -ne "$version.0") {
        throw "请检查 Directory.Build.props 中的三段数字版本号，当前为 $version"
    }
    $products = @("AoE4-HUD-v$version-win-x64.zip")
    Compress-Archive -Path "$bundle\*" -DestinationPath (Join-Path $stage $products[0])

    # 可选生成仅安装到当前用户目录的安装器，卸载清单只包含本次发布文件。
    if ($MakeNsis) {
        $manifest = Join-Path $stage 'uninstall-files.nsh'
        $entries = foreach ($file in Get-ChildItem -LiteralPath $bundle -File -Recurse) {
            'Delete "$INSTDIR\' + $file.FullName.Substring($bundle.Length + 1) + '"'
        }
        $entries += foreach ($folder in Get-ChildItem -LiteralPath $bundle -Directory -Recurse | Sort-Object FullName -Descending) {
            'RMDir "$INSTDIR\' + $folder.FullName.Substring($bundle.Length + 1) + '"'
        }
        Set-Content -LiteralPath $manifest -Value $entries -Encoding utf8BOM
        $setupName = "AoE4-HUD-v$version-Setup.exe"
        & $MakeNsis /V2 /INPUTCHARSET UTF8 "/DBUNDLE=$bundle" "/DDEST=$stage" "/DHUD_VERSION=$version" "/DSETUP_NAME=$setupName" (Join-Path $PSScriptRoot 'setup.nsi')
        if ($LASTEXITCODE) { throw '安装器生成失败' }
        $setupInfo = (Get-Item -LiteralPath (Join-Path $stage $setupName)).VersionInfo
        if ($setupInfo.ProductVersion -ne $version -or $setupInfo.FileVersion -ne $info.FileVersion) {
            throw '安装包与主程序版本不一致'
        }
        $products += $setupName
    }

    foreach ($name in $products) {
        $target = Join-Path $Destination $name
        [IO.File]::Move((Join-Path $stage $name), $target, $true)
        Write-Output $target
    }
}
finally {
    # 只清理本次新建的临时目录，禁止匹配旧目录或沿链接进入其他位置。
    $scratch = Get-Item -LiteralPath $stage -Force -ErrorAction SilentlyContinue
    if ($scratch) {
        if ($scratch.Parent.FullName -ne $Destination -or $scratch.Name -ne $stageName -or
            ($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-ChildItem -LiteralPath $stage -Recurse -Force -Attributes ReparsePoint)) {
            Write-Warning "临时目录路径或链接异常，已跳过清理 $stage"
        } else {
            Remove-Item -LiteralPath $scratch.FullName -Recurse -Force
        }
    }
}
