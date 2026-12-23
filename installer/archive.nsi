Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "x64.nsh"
!ifndef PAYLOAD
!error "Specify /DPAYLOAD=path-to-published-app"
!endif
!ifndef ARCHIVE_VERSION
!define ARCHIVE_VERSION "0.6.0"
!endif
!ifndef ARCHIVE_RELEASE
!define ARCHIVE_RELEASE "0.6.0"
!endif
!ifndef DESTINATION
!define DESTINATION "Alexish-Archive-${ARCHIVE_RELEASE}-setup.exe"
!endif
Name "$(ArchiveName)"
OutFile "${DESTINATION}"
InstallDir "$LOCALAPPDATA\Programs\Alexish AI\Archive"
RequestExecutionLevel user
SetCompressor /SOLID zlib
ManifestDPIAware true
VIProductVersion "${ARCHIVE_VERSION}.0"
VIAddVersionKey /LANG=1049 "ProductName" "Alexish AI Archive"
VIAddVersionKey /LANG=1049 "FileDescription" "Установщик локального архива чатов"
VIAddVersionKey /LANG=1049 "LegalCopyright" "Copyright (c) 2026 Alexish AI"
VIAddVersionKey /LANG=1049 "FileVersion" "${ARCHIVE_VERSION}"
VIAddVersionKey /LANG=1033 "ProductName" "Alexish AI Archive"
VIAddVersionKey /LANG=1033 "FileDescription" "Local chat archive installer"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Copyright (c) 2026 Alexish AI"
VIAddVersionKey /LANG=1033 "FileVersion" "${ARCHIVE_VERSION}"
Var Portable
Var Options
Var Rollback
Var CommandLine
!define MUI_ICON "installer.ico"
!define MUI_UNICON "installer.ico"
!define MUI_LANGDLL_ALWAYSSHOW
!define MUI_LANGDLL_REGISTRY_ROOT "HKCU"
!define MUI_LANGDLL_REGISTRY_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive"
!define MUI_LANGDLL_REGISTRY_VALUENAME "InstallerLanguage"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "..\LICENSE"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "$(FinishTitle)"
!define MUI_FINISHPAGE_TEXT "$(FinishText)"
!define MUI_FINISHPAGE_RUN "$INSTDIR\Alexish.Archive.exe"
!define MUI_FINISHPAGE_RUN_PARAMETERS "--open"
!define MUI_FINISHPAGE_RUN_TEXT "$(FinishRun)"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Russian"
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SpanishInternational"
!insertmacro MUI_LANGUAGE "German"
!insertmacro MUI_LANGUAGE "French"
!insertmacro MUI_LANGUAGE "PortugueseBR"
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "Japanese"
!insertmacro MUI_LANGUAGE "Korean"
!insertmacro MUI_LANGUAGE "Arabic"

LangString ArchiveName ${LANG_RUSSIAN} "Alexish Archive"
LangString ArchiveName ${LANG_ENGLISH} "Alexish Archive"
LangString ArchiveSection ${LANG_RUSSIAN} "Архив и PostgreSQL"
LangString ArchiveSection ${LANG_ENGLISH} "Archive and PostgreSQL"
LangString FinishTitle ${LANG_RUSSIAN} "Установка завершена"
LangString FinishTitle ${LANG_ENGLISH} "Installation complete"
LangString FinishText ${LANG_RUSSIAN} "Нажми «Готово», чтобы закрыть установщик."
LangString FinishText ${LANG_ENGLISH} "Select Finish to close Setup."
LangString FinishRun ${LANG_RUSSIAN} "Открыть архив"
LangString FinishRun ${LANG_ENGLISH} "Open the archive"
LangString NeedX64 ${LANG_RUSSIAN} "Эта сборка предназначена для Windows x64."
LangString NeedX64 ${LANG_ENGLISH} "This build requires Windows x64."
LangString ChooseEmpty ${LANG_RUSSIAN} "Выбери пустую папку для установки. Существующие файлы сохранятся."
LangString ChooseEmpty ${LANG_ENGLISH} "Choose an empty installation folder to preserve existing files."
LangString UnexpectedMarker ${LANG_RUSSIAN} "Метка установки не совпадает. Выбери другую пустую папку."
LangString UnexpectedMarker ${LANG_ENGLISH} "The installation marker does not match. Choose another empty folder."
LangString NeedRuntime ${LANG_RUSSIAN} "Для PostgreSQL нужен компонент Microsoft Visual C++. Сейчас откроется официальный установщик Microsoft с его условиями. PostgreSQL отдельно устанавливать не требуется."
LangString NeedRuntime ${LANG_ENGLISH} "PostgreSQL requires Microsoft Visual C++. Setup will open the official Microsoft installer and its license terms."
LangString RuntimeFailed ${LANG_RUSSIAN} "Установи официальный Microsoft Visual C++ x64 отдельно и повтори установку архива. Существующие данные сохранены."
LangString RuntimeFailed ${LANG_ENGLISH} "Install the official Microsoft Visual C++ x64 runtime separately, then run Setup again. Your data are safe."
LangString UnsafeUninstall ${LANG_RUSSIAN} "Удаление из системной или корневой папки запрещено."
LangString UnsafeUninstall ${LANG_ENGLISH} "Uninstall cannot run from a system or root folder."
LangString UnownedFolder ${LANG_RUSSIAN} "Папка не принадлежит этой установке. Удаление отменено."
LangString UnownedFolder ${LANG_ENGLISH} "This folder does not belong to this installation. Uninstall canceled."
LangString UninstallMarker ${LANG_RUSSIAN} "Метка установки не совпадает. Удаление отменено."
LangString UninstallMarker ${LANG_ENGLISH} "The installation marker does not match. Uninstall canceled."

LangString Failed ${LANG_RUSSIAN} "Установка остановлена. Проверь папку программы и хранилище. После прерывания запусти установщик повторно."
LangString Failed ${LANG_ENGLISH} "Setup stopped. Check the application and storage folders. If interrupted, run Setup again."
LangString Kept ${LANG_RUSSIAN} "Удаляется только программа. Архив и резервные копии останутся на диске."
LangString Kept ${LANG_ENGLISH} "Only the application will be removed. Archives and backups will be kept."

!include "languages\es.nsh"
!include "languages\de.nsh"
!include "languages\fr.nsh"
!include "languages\pt-BR.nsh"
!include "languages\zh-CN.nsh"
!include "languages\ja.nsh"
!include "languages\ko.nsh"
!include "languages\ar.nsh"

Function .onInit
  ${GetParameters} $CommandLine
  ClearErrors
  ${GetOptions} $CommandLine "/PORTABLE" $0
  ${IfNot} ${Errors}
    StrCpy $Portable "1"
    StrCpy $Options "--portable"
  ${Else}
    ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "InstallLocation"
    ${If} $0 != ""
      StrCpy $INSTDIR "$0"
    ${EndIf}
  ${EndIf}
  IfSilent quiet
  !insertmacro MUI_LANGDLL_DISPLAY
  Goto languageReady
  quiet:
  StrCpy $Options "$Options --quiet"
  ClearErrors
  ${GetOptions} $CommandLine "/LANG=" $0
  IfErrors languageReady
  StrCpy $LANGUAGE 1033
  StrCmp $0 1033 0 +2
    StrCpy $LANGUAGE 1033
  StrCmp $0 1049 0 +2
    StrCpy $LANGUAGE 1049
  StrCmp $0 3082 0 +2
    StrCpy $LANGUAGE 3082
  StrCmp $0 1031 0 +2
    StrCpy $LANGUAGE 1031
  StrCmp $0 1036 0 +2
    StrCpy $LANGUAGE 1036
  StrCmp $0 1046 0 +2
    StrCpy $LANGUAGE 1046
  StrCmp $0 2052 0 +2
    StrCpy $LANGUAGE 2052
  StrCmp $0 1041 0 +2
    StrCpy $LANGUAGE 1041
  StrCmp $0 1042 0 +2
    StrCpy $LANGUAGE 1042
  StrCmp $0 1025 0 +2
    StrCpy $LANGUAGE 1025
  languageReady:
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "$(NeedX64)" /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  ClearErrors
  ${GetOptions} $CommandLine "/ROLLBACK" $0
  ${IfNot} ${Errors}
    StrCpy $Rollback "1"
    StrCpy $Options "$Options --rollback"
  ${EndIf}
  ClearErrors
  ${GetOptions} $CommandLine "/DATA=" $0
  ${IfNot} ${Errors}
    StrCpy $Options '$Options --data "$0"'
  ${EndIf}
FunctionEnd

Function un.onInit
  !insertmacro MUI_UNGETLANGUAGE
FunctionEnd

Section "$(ArchiveSection)"
  SetShellVarContext current
  InitPluginsDir
  IfFileExists "$WINDIR\Sysnative\vcruntime140.dll" 0 prerequisites
  IfFileExists "$WINDIR\Sysnative\vcruntime140_1.dll" 0 prerequisites
  IfFileExists "$WINDIR\Sysnative\msvcp140.dll" runtimeReady
  prerequisites:
    MessageBox MB_OKCANCEL|MB_ICONINFORMATION "$(NeedRuntime)" /SD IDCANCEL IDOK installRuntime
    Goto installationFailed
  installRuntime:
    SetOutPath "$PLUGINSDIR"
    File /oname=windows-prerequisite.ps1 "${PAYLOAD}\runtime\windows-prerequisite.ps1"
    ExecWait '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File "$PLUGINSDIR\windows-prerequisite.ps1" -DownloadDirectory "$PLUGINSDIR" -LocalInstaller "$EXEDIR\vc_redist.x64.exe"' $0
    StrCmp $0 "0" runtimeReady
    MessageBox MB_ICONSTOP "$(RuntimeFailed)" /SD IDOK
    Goto installationFailed
  runtimeReady:
  SetOutPath "$PLUGINSDIR\app"
  File /r "${PAYLOAD}\*"
  WriteUninstaller "$PLUGINSDIR\app\Uninstall.exe"
  SetOutPath "$PLUGINSDIR"
  ClearErrors
  ExecWait '"$PLUGINSDIR\app\Alexish.Archive.exe" --deploy "$INSTDIR" --language $LANGUAGE $Options' $0
  IfErrors installationFailed
  StrCmp $0 0 0 installationFailed
  StrCmp $Portable "1" done
  SetOutPath "$INSTDIR"
  StrCmp $Rollback "1" rolledBack
  CreateDirectory "$SMPROGRAMS\Alexish AI"
  ; Keep custom launchers. A new default link uses the persisted storage anchor.
  IfFileExists "$SMPROGRAMS\Alexish AI\Alexish Archive.lnk" shortcutDone
  IfFileExists "$SMPROGRAMS\Alexish AI\Архив чатов.lnk" shortcutDone
  CreateShortCut "$SMPROGRAMS\Alexish AI\Alexish Archive.lnk" "$INSTDIR\Alexish.Archive.exe" "--open" "$INSTDIR\Alexish.Archive.exe" 0
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "OwnedShortcut" "1"
  shortcutDone:
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "DisplayName" "$(ArchiveName)"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "DisplayVersion" "${ARCHIVE_RELEASE}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "Publisher" "Alexish AI"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "DisplayIcon" "$INSTDIR\Uninstall.exe,0"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "NoRepair" 1
  Goto done
  rolledBack:
  GetDLLVersion "$INSTDIR\Alexish.Archive.dll" $0 $1
  IntOp $2 $0 >> 16
  IntOp $3 $0 & 0xFFFF
  IntOp $4 $1 >> 16
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "DisplayVersion" "$2.$3.$4"
  SetErrorLevel 0
  Quit
  installationFailed:
    MessageBox MB_ICONSTOP "$(Failed)" /SD IDOK
    SetErrorLevel 1
    Abort
  done:
  SetErrorLevel 0
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  IfFileExists "$INSTDIR\.alexish-installation" +2
    Goto refuse
  StrCpy $Options ""
  IfSilent 0 +2
    StrCpy $Options "--quiet"
  ClearErrors
  ExecWait '"$INSTDIR\Alexish.Archive.exe" --check-remove --language $LANGUAGE $Options' $0
  IfErrors refuse
  StrCmp $0 0 0 refuse
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "InstallLocation"
  StrCmp $0 $INSTDIR 0 preserveRegistry
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive" "OwnedShortcut"
  StrCmp $0 "1" 0 +2
    Delete "$SMPROGRAMS\Alexish AI\Alexish Archive.lnk"
  RMDir "$SMPROGRAMS\Alexish AI"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive"
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "AlexishArchive"
  StrCpy $1 '$\"$INSTDIR\Alexish.Archive.exe$\"'
  StrLen $2 $1
  StrCpy $3 $0 $2
  StrCmp $3 $1 0 +2
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "AlexishArchive"
  preserveRegistry:
  SetOutPath "$TEMP"
  ; Generated at build time from the public payload, never from a runtime path.
  !include "${REMOVE_LIST}"
  Delete "$INSTDIR\build-manifest.json"
  Delete "$INSTDIR\.alexish-mode"
  Delete "$INSTDIR\.alexish-installation"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DetailPrint "$(Kept)"
  SetErrorLevel 0
  Goto removed
  refuse:
    MessageBox MB_ICONSTOP "$(UnownedFolder)" /SD IDOK
    SetErrorLevel 1
    Abort
  removed:
SectionEnd
