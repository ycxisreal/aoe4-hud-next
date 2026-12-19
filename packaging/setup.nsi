Unicode true
RequestExecutionLevel user
!include "MUI2.nsh"
Name "AoE4 HUD v${HUD_VERSION}"
OutFile "${DEST}\${SETUP_NAME}"
InstallDir "$LOCALAPPDATA\Programs\Aoe4Hud"
SetCompressor zlib
!define REGKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Aoe4Hud"
!define MUI_COMPONENTSPAGE_NODESC
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

; 使用主程序的产品版本，Windows 文件版本补齐四段。
VIProductVersion "${HUD_VERSION}.0"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "ProductName" "AoE4 HUD"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "FileDescription" "AoE4 HUD 安装程序"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "ProductVersion" "${HUD_VERSION}"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "FileVersion" "${HUD_VERSION}.0"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "LegalCopyright" ""

Section "AoE4 HUD 主程序"
    SectionIn RO
    SetOutPath "$INSTDIR"
    File /r "${BUNDLE}\*"
    ; 覆盖安装只清理旧版随包发布的模型、短句和声明，保留用户文件。
    IfFileExists "$INSTDIR\voice\model.int8.onnx" 0 migrationDone
    Delete "$INSTDIR\voice\clips\0F2C3A671B72F7005790C03F.wav"
    Delete "$INSTDIR\voice\clips\197ED0C42B46EC59D2AB51DD.wav"
    Delete "$INSTDIR\voice\clips\26FDCB8613C88C835926B6AF.wav"
    Delete "$INSTDIR\voice\clips\2CE3827548E28C064245178D.wav"
    Delete "$INSTDIR\voice\clips\3E608DDE3391777262DCBC8F.wav"
    Delete "$INSTDIR\voice\clips\4C9C5D1D543ACDE9C4BEC9B4.wav"
    Delete "$INSTDIR\voice\clips\5796E15A188CDC9666BD189C.wav"
    Delete "$INSTDIR\voice\clips\6C4567B956DED80B68B79EAB.wav"
    Delete "$INSTDIR\voice\clips\7AED5D0C09B82AE38F4AF425.wav"
    Delete "$INSTDIR\voice\clips\90CAA938F5FB1BB6734665C5.wav"
    Delete "$INSTDIR\voice\clips\9644DF0A8AF3323B8F61851D.wav"
    Delete "$INSTDIR\voice\clips\9B1E88612DCFB71F9FFDA677.wav"
    Delete "$INSTDIR\voice\clips\BC978A9564607BEA649EA220.wav"
    Delete "$INSTDIR\voice\clips\C8083BEA77063AD93D6CA6CE.wav"
    Delete "$INSTDIR\voice\clips\D7FDADFA7E32868895C56F01.wav"
    Delete "$INSTDIR\voice\clips\E1EAE3153278A0E0E83FAA5B.wav"
    Delete "$INSTDIR\voice\clips\F3329F7561E3EEEE021D5DBA.wav"
    Delete "$INSTDIR\voice\date.fst"
    Delete "$INSTDIR\voice\lexicon.txt"
    Delete "$INSTDIR\voice\model.int8.onnx"
    Delete "$INSTDIR\voice\new_heteronym.fst"
    Delete "$INSTDIR\voice\number.fst"
    Delete "$INSTDIR\voice\tokens.txt"
    Delete "$INSTDIR\notices\MeloTTS.txt"
    Delete "$INSTDIR\notices\onnxruntime-ThirdPartyNotices.txt"
    Delete "$INSTDIR\notices\onnxruntime.txt"
    Delete "$INSTDIR\notices\sherpa-onnx.txt"
    migrationDone:
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateShortcut "$SMPROGRAMS\AoE4 HUD.lnk" "$INSTDIR\Aoe4Hud.App.exe"
    WriteRegStr HKCU "${REGKEY}" "DisplayName" "AoE4 HUD"
    WriteRegStr HKCU "${REGKEY}" "DisplayVersion" "${HUD_VERSION}"
    WriteRegStr HKCU "${REGKEY}" "DisplayIcon" "$INSTDIR\Aoe4Hud.App.exe"
    WriteRegStr HKCU "${REGKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
SectionEnd

Section "创建桌面快捷方式"
    ClearErrors
    CreateShortcut "$DESKTOP\AoE4 HUD.lnk" "$INSTDIR\Aoe4Hud.App.exe"
    IfErrors +2
    WriteRegDWORD HKCU "${REGKEY}" "DesktopShortcut" 1
SectionEnd

Section "Uninstall"
    ReadRegDWORD $0 HKCU "${REGKEY}" "DesktopShortcut"
    StrCmp $0 1 0 +2
    Delete "$DESKTOP\AoE4 HUD.lnk"
    Delete "$SMPROGRAMS\AoE4 HUD.lnk"
    !include "${DEST}\uninstall-files.nsh"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
    DeleteRegKey HKCU "${REGKEY}"
SectionEnd
