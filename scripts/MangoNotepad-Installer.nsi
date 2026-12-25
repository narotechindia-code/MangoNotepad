; MangoNotepad Windows Installer Script (NSIS 3.10)
; Developer: NaroTech Studio
; Per-user install (no admin privileges or certificate import required)

Unicode true
SetCompressor /SOLID lzma
SetCompressorDictSize 32

!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"

!define APP_NAME "MangoNotepad"
!define APP_VERSION "26.12.25"
!define APP_PUBLISHER "NaroTech Studio"
!define APP_EXE "MangoNotepad.exe"
!define APP_UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\MangoNotepad"
!define APP_ICO "..\src\MangoNotepad.App\Assets\MangoNotepad.ico"

; Source directory passed via /DSOURCE_DIR=... from build-release.ps1 (or default staging)
!ifndef SOURCE_DIR
  !define SOURCE_DIR "..\Release\Portable\MangoNotepad-Portable"
!endif
!ifndef OUTPUT_EXE
  !define OUTPUT_EXE "..\Release\Installer\MangoNotepad-Setup.exe"
!endif

Name "${APP_NAME} ${APP_VERSION}"
OutFile "${OUTPUT_EXE}"
InstallDir "$LOCALAPPDATA\Programs\${APP_NAME}"
InstallDirRegKey HKCU "Software\${APP_PUBLISHER}\${APP_NAME}" "InstallDir"
RequestExecutionLevel user
BrandingText "${APP_PUBLISHER}"

VIProductVersion "26.12.25.0"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "CompanyName" "${APP_PUBLISHER}"
VIAddVersionKey "FileDescription" "${APP_NAME} Setup Installer"
VIAddVersionKey "FileVersion" "26.12.25.0"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "LegalCopyright" "© 2026 ${APP_PUBLISHER}"

; MUI2 settings
!define MUI_ICON "${APP_ICO}"
!define MUI_UNICON "${APP_ICO}"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Launch ${APP_NAME}"
!define MUI_FINISHPAGE_SHOWREADME ""
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Create a Desktop shortcut"
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION CreateDesktopShortcut

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

Function CreateDesktopShortcut
  CreateShortCut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\Assets\MangoNotepad.ico" 0
FunctionEnd

Section "${APP_NAME} (required)" SecMain
  SectionIn RO
  SetOutPath "$INSTDIR"

  ; Close any running instance cleanly so in-app updates can overwrite locked binaries (Naroupdater standard)
  nsExec::Exec 'taskkill /F /IM ${APP_EXE}'
  Sleep 500

  ; Copy all self-contained app binaries & assets EXCEPT portable markers / portable Data folder
  File /r /x "portable.marker" /x "Data" "${SOURCE_DIR}\*.*"

  ; Write install directory and uninstall registry entries (HKCU - no admin required)
  WriteRegStr HKCU "Software\${APP_PUBLISHER}\${APP_NAME}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\${APP_PUBLISHER}\${APP_NAME}" "Version" "${APP_VERSION}"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0

  WriteRegStr HKCU "${APP_UNINST_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKCU "${APP_UNINST_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${APP_UNINST_KEY}" "Publisher" "${APP_PUBLISHER}"
  WriteRegStr HKCU "${APP_UNINST_KEY}" "DisplayIcon" "$INSTDIR\Assets\MangoNotepad.ico"
  WriteRegStr HKCU "${APP_UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${APP_UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${APP_UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${APP_UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${APP_UNINST_KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${APP_UNINST_KEY}" "EstimatedSize" "$0"

  ; Start Menu shortcut
  CreateDirectory "$SMPROGRAMS\${APP_NAME}"
  CreateShortCut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\Assets\MangoNotepad.ico" 0
  CreateShortCut "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\Assets\MangoNotepad.ico" 0
SectionEnd

Section "Associate .mnote files" SecAssocMnote
  WriteRegStr HKCU "Software\Classes\.mnote" "" "MangoNotepad.Document"
  WriteRegStr HKCU "Software\Classes\MangoNotepad.Document" "" "MangoNotepad Document"
  WriteRegStr HKCU "Software\Classes\MangoNotepad.Document\DefaultIcon" "" "$INSTDIR\Assets\MangoNotepad.ico,0"
  WriteRegStr HKCU "Software\Classes\MangoNotepad.Document\shell\open\command" "" '"$INSTDIR\${APP_EXE}" "%1"'

  ; Register MangoNotepad as an optional "Open with" app for .txt without overwriting Windows Notepad default
  WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\shell\open\command" "" '"$INSTDIR\${APP_EXE}" "%1"'
  WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\DefaultIcon" "" "$INSTDIR\Assets\MangoNotepad.ico,0"
  WriteRegStr HKCU "Software\Classes\.txt\OpenWithProgids" "MangoNotepad.TextDocument" ""
  WriteRegStr HKCU "Software\Classes\MangoNotepad.TextDocument" "" "Text Document"
  WriteRegStr HKCU "Software\Classes\MangoNotepad.TextDocument\DefaultIcon" "" "$INSTDIR\Assets\MangoNotepad.ico,0"
  WriteRegStr HKCU "Software\Classes\MangoNotepad.TextDocument\shell\open\command" "" '"$INSTDIR\${APP_EXE}" "%1"'
SectionEnd

LangString DESC_SecMain ${LANG_ENGLISH} "Install MangoNotepad core application, self-contained .NET 10 / WinUI 3 runtime, and Start Menu shortcuts."
LangString DESC_SecAssocMnote ${LANG_ENGLISH} "Open .mnote documents with MangoNotepad by default and add MangoNotepad to 'Open with' for .txt files."

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} $(DESC_SecMain)
  !insertmacro MUI_DESCRIPTION_TEXT ${SecAssocMnote} $(DESC_SecAssocMnote)
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  ; Close running instance safely if launched from this install folder
  nsExec::ExecToStack 'powershell -NoProfile -Command "Get-Process -Name MangoNotepad -ErrorAction SilentlyContinue | Where-Object { $$_.Path -eq \"$INSTDIR\${APP_EXE}\" } | ForEach-Object { $$null = $$_.CloseMainWindow(); if (-not $$_.WaitForExit(3000)) { $$_.Kill() } }"'
  Pop $0
  Pop $1

  ; Remove shortcuts
  Delete "$DESKTOP\${APP_NAME}.lnk"
  RMDir /r "$SMPROGRAMS\${APP_NAME}"

  ; Remove file associations and uninstall registry keys
  DeleteRegKey HKCU "Software\Classes\MangoNotepad.Document"
  DeleteRegValue HKCU "Software\Classes\.mnote" ""
  DeleteRegKey HKCU "Software\Classes\Applications\${APP_EXE}"
  DeleteRegValue HKCU "Software\Classes\.txt\OpenWithProgids" "MangoNotepad.TextDocument"
  DeleteRegKey HKCU "Software\Classes\MangoNotepad.TextDocument"
  DeleteRegKey HKCU "${APP_UNINST_KEY}"
  DeleteRegKey HKCU "Software\${APP_PUBLISHER}\${APP_NAME}"

  ; Remove installed binaries (user data in %LocalAppData%\MangoNotepad\ is PRESERVED safely!)
  RMDir /r "$INSTDIR"
SectionEnd
