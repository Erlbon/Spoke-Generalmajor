; Generalmajor's setup. pack.ps1 compiles it: makensis /DVERSION=0.1.0 /DVERSION4=0.1.0.0 /DSRCDIR=<files> /DOUTFILE=<exe>
;
; For one user, without administrator rights, as Roda's own setup. The folder and the record in the registry are the
; ones Roda's Spoke manager looks for (roadmap 2625B, 2673A): it then shows Generalmajor as "Installed by its own setup".
; Generalmajor asks for administrator itself, when a disk is to be changed.

Unicode True
SetCompressor /SOLID lzma
Name "Generalmajor"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\Spoke-Generalmajor"
RequestExecutionLevel user
ManifestDPIAware true

!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Spoke-Generalmajor"
!define RECORD "Software\Spokes\Generalmajor"
!define PUTBY "Spoke-Generalmajor setup"

VIProductVersion "${VERSION4}"
VIAddVersionKey "ProductName" "Generalmajor"
VIAddVersionKey "FileDescription" "Generalmajor setup"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "Apache License 2.0"

!define MUI_ABORTWARNING
!define MUI_ICON "..\src\Generalmajor.App\Generalmajor.ico"
!define MUI_UNICON "..\src\Generalmajor.App\Generalmajor.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\Generalmajor.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Start Disk Generalmajor now"
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "WinVer.nsh"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "..\LICENSE"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

; A program that runs cannot be replaced. It is never closed from here: a disk may be being copied or changed.
!macro WaitForGeneralmajor FILE
  ClearErrors
  ${If} ${FileExists} "$INSTDIR\${FILE}"
    ${Do}
      ClearErrors
      FileOpen $0 "$INSTDIR\${FILE}" a
      ${IfNot} ${Errors}
        FileClose $0
        ${ExitDo}
      ${EndIf}
      ${If} ${Cmd} `MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Generalmajor is running. Close all of its windows, then press Retry." /SD IDCANCEL IDCANCEL`
        SetErrorLevel 2
        Quit
      ${EndIf}
    ${Loop}
  ${EndIf}
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "Generalmajor needs 64-bit Windows 10 or 11." /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
FunctionEnd

Section "Generalmajor (required)" secGeneralmajor
  SectionIn RO
  !insertmacro WaitForGeneralmajor "Generalmajor.exe"
  SetOutPath "$INSTDIR"
  ; The tools of an older version go first, so that none of them is left beside the new ones.
  RMDir /r "$INSTDIR\tools"
  File "${SRCDIR}\Generalmajor.exe"
  File "${SRCDIR}\README.md"
  File "${SRCDIR}\LICENSE"
  File "${SRCDIR}\THIRD-PARTY-NOTICES.md"
  File /r "${SRCDIR}\tools"
  SetOutPath "$INSTDIR\Fonts"
  File "${SRCDIR}\Fonts\*-OFL.txt"
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall Generalmajor.exe"
  CreateShortcut "$SMPROGRAMS\Disk Generalmajor.lnk" "$INSTDIR\Generalmajor.exe"

  WriteRegStr HKCU "${RECORD}" "Folder" "$INSTDIR"
  WriteRegStr HKCU "${RECORD}" "Version" "${VERSION}"
  WriteRegStr HKCU "${RECORD}" "PutBy" "${PUTBY}"

  WriteRegStr HKCU "${UNINSTKEY}" "DisplayName" "Generalmajor"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\Generalmajor.exe"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTKEY}" "Publisher" "Erlbon"
  WriteRegStr HKCU "${UNINSTKEY}" "URLInfoAbout" "https://github.com/Erlbon/Spoke-Generalmajor"
  WriteRegStr HKCU "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Uninstall Generalmajor.exe"'
  WriteRegStr HKCU "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall Generalmajor.exe" /S'
  SectionGetSize ${secGeneralmajor} $0
  WriteRegDWORD HKCU "${UNINSTKEY}" "EstimatedSize" $0
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoRepair" 1
SectionEnd

Section /o "Desktop icon" secDesktop
  CreateShortcut "$DESKTOP\Disk Generalmajor.lnk" "$INSTDIR\Generalmajor.exe"
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${secGeneralmajor} "Disk Generalmajor and its tools, the programs they start (with their licences), a Start menu entry and the uninstaller."
  !insertmacro MUI_DESCRIPTION_TEXT ${secDesktop} "Puts Disk Generalmajor on the desktop too."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; Only what the setup put there. Copies, images, reports and logs are never in this folder, and are never touched.
Section "Uninstall"
  !insertmacro WaitForGeneralmajor "Generalmajor.exe"
  Delete "$INSTDIR\Generalmajor.exe"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\THIRD-PARTY-NOTICES.md"
  Delete "$INSTDIR\Fonts\*-OFL.txt"
  RMDir "$INSTDIR\Fonts"
  RMDir /r "$INSTDIR\tools"
  Delete "$INSTDIR\Uninstall Generalmajor.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\Disk Generalmajor.lnk"
  Delete "$DESKTOP\Disk Generalmajor.lnk"
  DeleteRegKey HKCU "${RECORD}"
  DeleteRegKey /ifempty HKCU "Software\Spokes"
  DeleteRegKey HKCU "${UNINSTKEY}"
SectionEnd
