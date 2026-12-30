@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "NET=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%NET%\csc.exe" (
    echo Microsoft .NET Framework 4.x x64 compiler is missing.
    goto failed
)
if not exist bin mkdir bin
set "FLAGS=/nologo /target:winexe /platform:x64 /warnaserror+ /optimize+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll"
"%NET%\csc.exe" %FLAGS% /out:bin\F5VoiceTyping.exe /r:"%NET%\WPF\UIAutomationClient.dll" /r:"%NET%\WPF\UIAutomationTypes.dll" /r:"%NET%\WPF\WindowsBase.dll" F5VoiceTyping.cs
if errorlevel 1 goto failed
"%NET%\csc.exe" %FLAGS% /out:bin\F5VoiceTyping-Setup.exe /resource:bin\F5VoiceTyping.exe,F5VoiceTyping.exe Setup.cs
if errorlevel 1 goto failed
echo Built bin\F5VoiceTyping-Setup.exe
popd
exit /b 0
:failed
popd
exit /b 1
