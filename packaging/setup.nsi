Unicode true
RequestExecutionLevel user
!include "MUI2.nsh"
Name "AoE4 HUD"
OutFile "${DEST}\AoE4-HUD-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\Aoe4Hud"
SetCompressor zlib
!define REGKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Aoe4Hud"
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Section
    SetOutPath "$INSTDIR"
    File /r "${BUNDLE}\*"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateShortcut "$SMPROGRAMS\AoE4 HUD.lnk" "$INSTDIR\Aoe4Hud.App.exe"
    WriteRegStr HKCU "${REGKEY}" "DisplayName" "AoE4 HUD"
    WriteRegStr HKCU "${REGKEY}" "DisplayIcon" "$INSTDIR\Aoe4Hud.App.exe"
    WriteRegStr HKCU "${REGKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
SectionEnd

Section "Uninstall"
    Delete "$SMPROGRAMS\AoE4 HUD.lnk"
    !include "${DEST}\uninstall-files.nsh"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
    DeleteRegKey HKCU "${REGKEY}"
SectionEnd
