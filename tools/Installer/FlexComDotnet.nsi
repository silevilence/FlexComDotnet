Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\FlexComDotnet"
Name "FlexComDotnet ${VERSION}"
OutFile "${ROOT}\FlexComDotnet_${VERSION}_Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\FlexComDotnet"
RequestExecutionLevel user
SetCompressor zlib
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "FlexComDotnet"
VIAddVersionKey "FileDescription" "FlexComDotnet Setup"
VIAddVersionKey "FileVersion" "${VERSION}.0"
VIAddVersionKey "LegalCopyright" "FlexComDotnet contributors"
!define MUI_ICON "..\..\src\FlexComDotnet\app_icon.ico"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\FlexComDotnet.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"

Function .onInit
  ${IfNot} ${RunningX64}
    Abort
  ${EndIf}
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\FlexComDotnet"
FunctionEnd

Section
  SetRegView 64
  SetOutPath "$INSTDIR"
  File /r "${ROOT}\portable\*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\FlexComDotnet.lnk" "$INSTDIR\FlexComDotnet.exe"
  WriteRegStr HKCU "${KEY}" "DisplayName" "FlexComDotnet"
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\FlexComDotnet.exe"
  WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  ${GetParameters} $0
  ${GetOptions} $0 "/MIGRATEFROM=" $1
  ${If} $1 != ""
    WriteRegStr HKCU "${KEY}" "MigrationSource" "$1"
  ${EndIf}
  WriteRegDWORD HKCU "${KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${KEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  SetRegView 64
  Delete "$INSTDIR\FlexComDotnet.exe"
  IfFileExists "$INSTDIR\FlexComDotnet.exe" 0 +3
    MessageBox MB_ICONSTOP|MB_OK "请先关闭 FlexComDotnet。" /SD IDOK
    Abort
  !include "${ROOT}\uninstall.nsh"
  Delete "$SMPROGRAMS\FlexComDotnet.lnk"
  DeleteRegKey HKCU "${KEY}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
