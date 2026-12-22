Unicode true
RequestExecutionLevel user
ManifestDPIAware true
SetCompressor /SOLID lzma
SetCompressorDictSize 32
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "Sections.nsh"
!include "WinVer.nsh"
!include "x64.nsh"

!define APP "SteamBackdrop"
!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\SteamBackdrop"
!define HOME "https://github.com/GuYuan-V/SteamBackdrop"
Name "${APP} ${VERSION}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\SteamBackdrop"
ShowInstDetails nevershow
ShowUninstDetails nevershow
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductName" "${APP}"
VIAddVersionKey /LANG=2052 "CompanyName" "GuYuan-V"
VIAddVersionKey /LANG=2052 "FileDescription" "SteamBackdrop 美化包制作器安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "${VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "GuYuan-V"

!define MUI_ICON "..\ConfigToolWpf\Assets\SteamBackdrop.ico"
!define MUI_UNICON "..\ConfigToolWpf\Assets\SteamBackdrop.ico"
!define MUI_ABORTWARNING
!define MUI_DIRECTORYPAGE_TEXT_TOP "请选择制作器的安装位置。安装仅对当前用户生效，无需选择 Steam 目录。"
!insertmacro MUI_PAGE_DIRECTORY
!define MUI_COMPONENTSPAGE_TEXT_TOP "开始菜单会添加 SteamBackdrop。你还可以选择是否在桌面创建快捷方式。"
!define MUI_COMPONENTSPAGE_NODESC
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\SteamBackdrop.exe"
!define MUI_FINISHPAGE_RUN_TEXT "启动 SteamBackdrop"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "准备卸载 SteamBackdrop 制作器。下一步你可以选择是否一并卸载 Steam 中的美化包，以及是否删除本地草稿、备份与日志。"
!insertmacro MUI_UNPAGE_CONFIRM
!define MUI_COMPONENTSPAGE_TEXT_TOP "默认仅卸载制作器程序并保留你的美化包与草稿数据；如需一并清理，请勾选下方选项。"
!insertmacro MUI_UNPAGE_COMPONENTS
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Section "!SteamBackdrop 美化包制作器" Main
  SectionIn RO
  ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
  ${If} $0 != ""
  ${AndIf} $0 != $INSTDIR
  ${AndIf} ${FileExists} "$0\Uninstall-SteamBackdrop.exe"
    MessageBox MB_ICONSTOP|MB_OK "已在 $0 安装。要更换安装目录，请先卸载原版本，草稿会保留。" /SD IDOK
    Abort
  ${EndIf}
  ${If} $0 != $INSTDIR
    ${If} ${FileExists} "$INSTDIR\SteamBackdrop.exe"
    ${OrIf} ${FileExists} "$INSTDIR\Uninstall-SteamBackdrop.exe"
      MessageBox MB_ICONSTOP|MB_OK "所选目录已有同名程序，请选择其他目录。" /SD IDOK
      Abort
    ${EndIf}
  ${EndIf}
  ${If} ${FileExists} "$INSTDIR\SteamBackdrop.exe"
    ClearErrors
    FileOpen $1 "$INSTDIR\SteamBackdrop.exe" a
    ${If} ${Errors}
      MessageBox MB_ICONSTOP|MB_OK "检测到 SteamBackdrop 正在运行，无法覆盖更新。$\r$\n请先完全关闭正在运行的 SteamBackdrop，再重新运行安装程序。" /SD IDOK
      Abort
    ${EndIf}
    FileClose $1
  ${EndIf}
  SetOutPath "$INSTDIR"
  ClearErrors
  File /oname=SteamBackdrop.exe "${PAYLOAD}"
  ${If} ${Errors}
    MessageBox MB_ICONSTOP|MB_OK "无法覆盖 $INSTDIR\SteamBackdrop.exe。$\r$\n请先完全关闭正在运行的 SteamBackdrop 后再重试。" /SD IDOK
    Abort
  ${EndIf}
  WriteUninstaller "$INSTDIR\Uninstall-SteamBackdrop.exe"
  WriteRegStr HKCU "${ARP}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${ARP}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${ARP}" "Publisher" "GuYuan-V"
  WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${ARP}" "DisplayIcon" '"$INSTDIR\SteamBackdrop.exe",0'
  WriteRegStr HKCU "${ARP}" "URLInfoAbout" "${HOME}"
  WriteRegStr HKCU "${ARP}" "UninstallString" '"$INSTDIR\Uninstall-SteamBackdrop.exe"'
  WriteRegStr HKCU "${ARP}" "QuietUninstallString" '"$INSTDIR\Uninstall-SteamBackdrop.exe" /S'
  WriteRegDWORD HKCU "${ARP}" "NoModify" 1
  WriteRegDWORD HKCU "${ARP}" "NoRepair" 1
  WriteRegStr HKCU "Software\Classes\steambackdrop" "" "URL:SteamBackdrop Protocol"
  WriteRegStr HKCU "Software\Classes\steambackdrop" "URL Protocol" ""
  WriteRegStr HKCU "Software\Classes\steambackdrop\DefaultIcon" "" '"$INSTDIR\SteamBackdrop.exe",0'
  WriteRegStr HKCU "Software\Classes\steambackdrop\shell\open\command" "" '"$INSTDIR\SteamBackdrop.exe" "%1"'
  ${IfNot} ${FileExists} "$SMPROGRAMS\SteamBackdrop.lnk"
    CreateShortcut "$SMPROGRAMS\SteamBackdrop.lnk" "$INSTDIR\SteamBackdrop.exe"
    WriteRegDWORD HKCU "${ARP}" "StartShortcut" 1
  ${EndIf}
SectionEnd

Section "创建桌面快捷方式" Desktop
  ${IfNot} ${FileExists} "$DESKTOP\SteamBackdrop.lnk"
    CreateShortcut "$DESKTOP\SteamBackdrop.lnk" "$INSTDIR\SteamBackdrop.exe"
    WriteRegDWORD HKCU "${ARP}" "DesktopShortcut" 1
  ${EndIf}
SectionEnd

Section "-Finish"
  ReadRegDWORD $0 HKCU "${ARP}" "DesktopShortcut"
  ${IfNot} ${SectionIsSelected} ${Desktop}
  ${AndIf} $0 == 1
    Delete "$DESKTOP\SteamBackdrop.lnk"
    WriteRegDWORD HKCU "${ARP}" "DesktopShortcut" 0
  ${EndIf}
  SectionGetSize ${Main} $0
  WriteRegDWORD HKCU "${ARP}" "EstimatedSize" $0
SectionEnd

Function .onInit
  ${IfNot} ${AtLeastWin10}
  ${OrIfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "请使用 Windows 10 或更高版本的 64 位系统。" /SD IDOK
    Abort
  ${EndIf}
  SetRegView 64
  SetShellVarContext current
  ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
  ${If} $0 != ""
  ${AndIf} ${FileExists} "$0\Uninstall-SteamBackdrop.exe"
    StrCpy $INSTDIR "$0"
  ${EndIf}
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} "$0" "/NODESKTOP" $1
  ${IfNot} ${Errors}
    !insertmacro UnselectSection ${Desktop}
  ${EndIf}
FunctionEnd

Section "un.SteamBackdrop 美化包制作器（程序与快捷方式）" un.Main
  SectionIn RO
SectionEnd

Section /o "un.同时卸载 Steam 中的美化包与加载器（含 version.dll，会关闭 Steam）" un.RemoveSteamThemes
SectionEnd

Section /o "un.同时删除本地草稿、备份、配置与日志数据" un.RemoveUserData
SectionEnd

Section "-un.Execute"
  SetRegView 64
  SetShellVarContext current
  ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
  ${If} $0 != $INSTDIR
    MessageBox MB_ICONSTOP|MB_OK "卸载目录与已注册的安装目录不一致。" /SD IDOK
    Abort
  ${EndIf}
  ${If} ${FileExists} "$INSTDIR\SteamBackdrop.exe"
    ClearErrors
    FileOpen $1 "$INSTDIR\SteamBackdrop.exe" a
    ${If} ${Errors}
      MessageBox MB_ICONSTOP|MB_OK "无法移除制作器。请关闭 SteamBackdrop 后重试。" /SD IDOK
      Abort
    ${EndIf}
    FileClose $1
  ${EndIf}
  ${If} ${SectionIsSelected} ${un.RemoveSteamThemes}
    ExecWait '"$INSTDIR\SteamBackdrop.exe" --uninstall-steam-all' $2
    ${If} $2 != 0
      MessageBox MB_ICONEXCLAMATION|MB_OK "未能完全清理 Steam 中的美化包（请确认 Steam 已完全退出）。制作器将继续卸载。" /SD IDOK
    ${EndIf}
  ${EndIf}
  ClearErrors
  Delete "$INSTDIR\SteamBackdrop.exe"
  ${If} ${Errors}
    MessageBox MB_ICONSTOP|MB_OK "无法移除制作器。请关闭 SteamBackdrop 后重试。" /SD IDOK
    Abort
  ${EndIf}
  ReadRegDWORD $0 HKCU "${ARP}" "StartShortcut"
  ${If} $0 == 1
    Delete "$SMPROGRAMS\SteamBackdrop.lnk"
  ${EndIf}
  ReadRegDWORD $0 HKCU "${ARP}" "DesktopShortcut"
  ${If} $0 == 1
    Delete "$DESKTOP\SteamBackdrop.lnk"
  ${EndIf}
  DeleteRegKey HKCU "${ARP}"
  DeleteRegKey HKCU "Software\Classes\steambackdrop"
  Delete "$INSTDIR\Uninstall-SteamBackdrop.exe"
  RMDir "$INSTDIR"
  ${If} ${SectionIsSelected} ${un.RemoveUserData}
    RMDir /r "$LOCALAPPDATA\SteamBackdrop"
  ${EndIf}
SectionEnd
