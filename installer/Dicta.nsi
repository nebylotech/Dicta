; Dicta installer (NSIS 3, per-user, no UAC)
;
; Silent install (built in):   Dicta-Setup.exe /S
;   /D=C:\path        custom install dir (must be the last argument)
;   /R                start Dicta after a silent install (used by the self-updater)
;   /NOAUTOSTART      do not register Dicta in Windows startup
; Silent uninstall:            "%LOCALAPPDATA%\Programs\Dicta\Uninstall.exe" /S
;   /KEEPMODELS       keep downloaded Whisper models (silent uninstall always keeps them unless /DELMODELS)
;   /DELMODELS        also delete %LOCALAPPDATA%\Dicta (models, logs)
; The Whisper model is NOT bundled: Dicta downloads it on first launch into %LOCALAPPDATA%\Dicta\models.

Unicode true
!ifndef ARCH
  !define ARCH "x64"
!endif
!ifndef VERSION
  !define VERSION "0.0.0"
!endif
!define APPNAME "Dicta"
!define EXE "Dicta.exe"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Dicta"
!define RUNKEY "Software\Microsoft\Windows\CurrentVersion\Run"

Name "${APPNAME}"
OutFile "..\dist\Dicta-Setup-${ARCH}.exe"
InstallDir "$LOCALAPPDATA\Programs\Dicta"
InstallDirRegKey HKCU "Software\Dicta" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "Dicta ${VERSION}"
ShowInstDetails nevershow
ShowUninstDetails nevershow

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Dicta"
VIAddVersionKey "FileDescription" "Dicta installer"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"

!include MUI2.nsh
!include FileFunc.nsh
!include LogicLib.nsh
!include WinMessages.nsh

!define MUI_ICON "${NSISDIR}\Contrib\Graphics\Icons\modern-install.ico"
!define MUI_UNICON "${NSISDIR}\Contrib\Graphics\Icons\modern-uninstall.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "sidebar.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "sidebar.bmp"
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_BITMAP "header.bmp"
!define MUI_BGCOLOR "FFFFFF"
!define MUI_ABORTWARNING

!define MUI_WELCOMEPAGE_TITLE "Dicta"
!define MUI_WELCOMEPAGE_TEXT "Голосовой ввод для Windows.$\r$\n$\r$\nЗажми правый Alt, скажи фразу, отпусти — текст появится в активном поле. Распознавание работает локально, без облака.$\r$\n$\r$\nМодель распознавания (~600 МБ) скачается автоматически при первом запуске в %LOCALAPPDATA%\Dicta\models."
!define MUI_FINISHPAGE_TITLE "Готово"
!define MUI_FINISHPAGE_TEXT "Dicta установлена.$\r$\n$\r$\nУдерживай правый Alt для диктовки."
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_TEXT "Запустить Dicta"
!define MUI_FINISHPAGE_RUN_FUNCTION LaunchApp

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "Russian"
!insertmacro MUI_LANGUAGE "English"

Function LaunchApp
  ; Un-elevated launch, detached from the installer.
  Exec '"$INSTDIR\${EXE}"'
FunctionEnd

Function .onInit
  ${GetParameters} $R0
FunctionEnd

; Always install into a folder named "Dicta" so uninstall can never wipe a shared folder
; (e.g. if the user picked Documents).
Function .onVerifyInstDir
FunctionEnd

Function EnsureDictaSubdir
  ${GetFileName} $INSTDIR $R9
  ${If} $R9 != "Dicta"
    StrCpy $INSTDIR "$INSTDIR\Dicta"
  ${EndIf}
FunctionEnd

Section "Install"
  Call EnsureDictaSubdir
  ; Stop a running instance so files can be replaced.
  nsExec::Exec 'taskkill /F /IM ${EXE}'
  Sleep 600

  SetOutPath "$INSTDIR"
  RMDir /r "$INSTDIR\runtimes"
  File /r "publish\*.*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  CreateDirectory "$SMPROGRAMS\Dicta"
  CreateShortCut "$SMPROGRAMS\Dicta\Dicta.lnk" "$INSTDIR\${EXE}"
  CreateShortCut "$SMPROGRAMS\Dicta\Удалить Dicta.lnk" "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "Software\Dicta" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayName" "Dicta"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTKEY}" "Publisher" "Dicta"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoRepair" 1

  ; Autostart (skip with /NOAUTOSTART)
  ${GetParameters} $R0
  ${GetOptions} $R0 "/NOAUTOSTART" $R1
  ${If} ${Errors}
    WriteRegStr HKCU "${RUNKEY}" "Dicta" '"$INSTDIR\${EXE}"'
  ${EndIf}
  ClearErrors

  ; Silent install: only start the app when asked (/R), e.g. after a self-update.
  ${If} ${Silent}
    ${GetOptions} $R0 "/R" $R1
    ${IfNot} ${Errors}
      Exec '"$INSTDIR\${EXE}"'
    ${EndIf}
  ${EndIf}
SectionEnd

Section "Uninstall"
  nsExec::Exec 'taskkill /F /IM ${EXE}'
  Sleep 600

  DeleteRegValue HKCU "${RUNKEY}" "Dicta"
  DeleteRegKey HKCU "${UNINSTKEY}"
  DeleteRegKey HKCU "Software\Dicta"
  Delete "$SMPROGRAMS\Dicta\*.lnk"
  RMDir "$SMPROGRAMS\Dicta"

  ${GetParameters} $R0
  StrCpy $R2 "0"
  ${GetOptions} $R0 "/DELMODELS" $R1
  ${IfNot} ${Errors}
    StrCpy $R2 "1"
  ${EndIf}
  ClearErrors
  ${IfNot} ${Silent}
    MessageBox MB_YESNO|MB_ICONQUESTION "Удалить также скачанные модели и логи?$\r$\n($LOCALAPPDATA\Dicta)" IDNO +2
    StrCpy $R2 "1"
  ${EndIf}
  ${If} $R2 == "1"
    RMDir /r "$LOCALAPPDATA\Dicta"
  ${EndIf}

  ; Safety: only remove the whole folder if it is the dedicated "Dicta" folder.
  ${GetFileName} $INSTDIR $R9
  ${If} $R9 == "Dicta"
    RMDir /r "$INSTDIR"
  ${Else}
    Delete "$INSTDIR\Uninstall.exe"
    Delete "$INSTDIR\${EXE}"
  ${EndIf}
SectionEnd
