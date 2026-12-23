@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "DEST=results-buffer-%RANDOM%-%RANDOM%"
mkdir "%DEST%" || goto fail
"%CSC%" /nologo /optimize+ /platform:x64 /codepage:65001 /out:"%DEST%\BufferTests.exe" /r:System.Drawing.dll /r:System.Windows.Forms.dll BufferTests.cs ..\src\Model.cs || goto fail
"%DEST%\BufferTests.exe" || goto fail
popd
exit /b 0
:fail
popd
exit /b 1
