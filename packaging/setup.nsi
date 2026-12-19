Unicode true
RequestExecutionLevel user
!include "MUI2.nsh"
Name "AoE4 HUD"
OutFile "${DEST}\AoE4-HUD-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\Aoe4Hud"
SetCompressor zlib
!define REGKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Aoe4Hud"
!define MUI_COMPONENTSPAGE_NODESC
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Section "AoE4 HUD 主程序"
    SectionIn RO
    SetOutPath "$INSTDIR"
    File /r "${BUNDLE}\*"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateShortcut "$SMPROGRAMS\AoE4 HUD.lnk" "$INSTDIR\Aoe4Hud.App.exe"
    WriteRegStr HKCU "${REGKEY}" "DisplayName" "AoE4 HUD"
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
