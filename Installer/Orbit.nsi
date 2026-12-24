Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"
Name "OrbitDPS"
OutFile "..\out\v${ORBIT_VERSION}\Orbit-Setup-v${ORBIT_VERSION}-win-x64.exe"
RequestExecutionLevel user
InstallDir "$LOCALAPPDATA\Programs\OrbitDPS"
SetCompressor /SOLID lzma
SetCompressorDictSize 16
BrandingText "OrbitDPS   /   ${ORBIT_VERSION}"
VIProductVersion "${ORBIT_VERSION}.0"
VIAddVersionKey "FileDescription" "OrbitDPS Windows 客户端安装程序"
VIAddVersionKey "ProductName" "OrbitDPS"
VIAddVersionKey "FileVersion" "${ORBIT_VERSION}"
VIAddVersionKey "LegalCopyright" "OrbitDPS contributors"
!define MUI_ICON "..\Branding\Orbit.ico"
!define MUI_UNICON "..\Branding\Orbit.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "安装 OrbitDPS ${ORBIT_VERSION}"
!define MUI_WELCOMEPAGE_TEXT "EVE Online 舰队伤害与远程维修排行榜。$\r$\n$\r$\n本程序只为当前用户安装公网客户端。无需管理员权限。请先退出已安装的 OrbitDPS，设置和战绩会继续保留。$\r$\n$\r$\n打开客户端后，填写房主提供的服务器域名。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "..\LICENSE"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_FUNCTION Launch
!define MUI_FINISHPAGE_RUN_TEXT "启动 OrbitDPS 公网版"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
!define UnKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\OrbitDPS"
Var TestOnly

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "需要 64 位 Windows。" /SD IDOK
    Abort
  ${EndIf}
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/ISOLATED" $1
  IfErrors +2
    StrCpy $TestOnly "yes"
FunctionEnd

Function Launch
  SetOutPath "$INSTDIR"
  Exec '"$INSTDIR\Client\Orbit.exe" --public'
FunctionEnd

Section "OrbitDPS 公网客户端（必需）" Core
  SectionIn RO
  SetShellVarContext current
  IfFileExists "$INSTDIR\OrbitDPS.install" ready
  IfFileExists "$INSTDIR\*.*" occupied ready
  occupied:
    MessageBox MB_ICONSTOP "安装目录已存在其他文件，请先检查 $INSTDIR。" /SD IDOK
    Abort
  ready:
  SetOutPath "$INSTDIR"
  FileOpen $0 "$INSTDIR\OrbitDPS.install" w
  FileWrite $0 "OrbitDPS-${ORBIT_VERSION}"
  FileClose $0
  SetOverwrite on
  File /r /x server.txt "..\out\v${ORBIT_VERSION}\Package\Client\Orbit-${ORBIT_VERSION}\*.*"
  SetOutPath "$INSTDIR\Client"
  SetOverwrite off
  File "..\out\v${ORBIT_VERSION}\Package\Client\Orbit-${ORBIT_VERSION}\Client\server.txt"
  SetOverwrite on
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  ${If} $TestOnly == "yes"
    FileOpen $0 "$INSTDIR\Isolated.test" w
    FileClose $0
    CreateShortcut "$INSTDIR\OrbitDPS.lnk" "$INSTDIR\Client\Orbit.exe" "--public"
  ${Else}
    CreateDirectory "$SMPROGRAMS\OrbitDPS"
    CreateShortcut "$SMPROGRAMS\OrbitDPS\OrbitDPS.lnk" "$INSTDIR\Client\Orbit.exe" "--public"
    CreateShortcut "$SMPROGRAMS\OrbitDPS\使用手册.lnk" "$INSTDIR\Manual.html"
    CreateShortcut "$SMPROGRAMS\OrbitDPS\卸载 OrbitDPS.lnk" "$INSTDIR\Uninstall.exe"
    WriteRegStr HKCU "${UnKey}" "DisplayName" "OrbitDPS"
    WriteRegStr HKCU "${UnKey}" "Publisher" "OrbitDPS contributors"
    WriteRegStr HKCU "${UnKey}" "DisplayVersion" "${ORBIT_VERSION}"
    WriteRegStr HKCU "${UnKey}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UnKey}" "DisplayIcon" "$INSTDIR\Client\Orbit.exe"
    WriteRegStr HKCU "${UnKey}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegDWORD HKCU "${UnKey}" "NoModify" 1
    WriteRegDWORD HKCU "${UnKey}" "NoRepair" 1
  ${EndIf}
SectionEnd
Section "创建桌面快捷方式" Desktop
  ${If} $TestOnly != "yes"
    CreateShortcut "$DESKTOP\OrbitDPS.lnk" "$INSTDIR\Client\Orbit.exe" "--public"
  ${EndIf}
SectionEnd
Section "Uninstall"
  SetShellVarContext current
  IfFileExists "$INSTDIR\OrbitDPS.install" +2
    Abort
  IfFileExists "$INSTDIR\Client\OrbitUpdates\*.*" 0 cleanDone
  IfFileExists "$INSTDIR\Client\Orbit.exe" 0 cleanDone
  ClearErrors
  ExecWait '"$INSTDIR\Client\Orbit.exe" --uninstall-updates' $0
  IfErrors inUse
  StrCmp $0 "0" cleanDone
  inUse:
    MessageBox MB_ICONSTOP "请先关闭使用此安装目录的客户端，检查文件权限后重试。" /SD IDOK
    SetErrorLevel 1
    Abort
  cleanDone:
  Delete "$INSTDIR\Client\OrbitUpdates\install.lock"
  RMDir "$INSTDIR\Client\OrbitUpdates"
  IfFileExists "$INSTDIR\Isolated.test" isolated
  Delete "$DESKTOP\OrbitDPS.lnk"
  Delete "$SMPROGRAMS\OrbitDPS\OrbitDPS.lnk"
  Delete "$SMPROGRAMS\OrbitDPS\使用手册.lnk"
  Delete "$SMPROGRAMS\OrbitDPS\卸载 OrbitDPS.lnk"
  RMDir "$SMPROGRAMS\OrbitDPS"
  DeleteRegKey HKCU "${UnKey}"
  Goto files
  isolated:
  Delete "$INSTDIR\OrbitDPS.lnk"
  Delete "$INSTDIR\Isolated.test"
  files:
  FileOpen $0 "$INSTDIR\Client\server.txt" r
  FileRead $0 $1
  FileClose $0
  StrCmp $1 "" 0 +2
    Delete "$INSTDIR\Client\server.txt"
  !include "..\out\v${ORBIT_VERSION}\Package\remove.nsh"
  Delete "$INSTDIR\Uninstall.exe"
  Delete "$INSTDIR\OrbitDPS.install"
  RMDir "$INSTDIR"
SectionEnd
