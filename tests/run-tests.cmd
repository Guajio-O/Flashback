@echo off
setlocal
pushd "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "DEST=results-%RANDOM%-%RANDOM%"
if exist "%DEST%" goto fail
mkdir "%DEST%" || goto fail
"%CSC%" /nologo /unsafe /optimize+ /platform:x64 /codepage:65001 /define:LIVE /out:"%DEST%\MuxTest.exe" /r:System.Drawing.dll /r:System.Windows.Forms.dll MuxTest.cs ..\src\Model.cs ..\src\Mp4.cs ..\src\Video.cs || goto fail
"%CSC%" /nologo /unsafe /optimize+ /platform:x64 /codepage:65001 /out:"%DEST%\Check.exe" Check.cs || goto fail
cd "%DEST%"
MuxTest.exe || goto fail
for %%V in (test0.mp4 test1.mp4 test2.mp4 test3.mp4 test4.mp4) do (
    echo ==== %%V ====
    Check.exe "%%V" || goto fail
)
echo PASS - all five clips decoded. Results in %CD%.
popd
exit /b 0
:fail
echo Test failed.
popd
exit /b 1
