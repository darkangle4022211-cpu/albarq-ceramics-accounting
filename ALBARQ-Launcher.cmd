@echo off
REM AL-BARQ v1.0 launcher with self-extracting model
REM Extracts the model to %LOCALAPPDATA%\ALBARQ on first run, then launches.

setlocal
set EXTRACT_DIR=%LOCALAPPDATA%\ALBARQ
set EXE_PATH=%EXTRACT_DIR%\publish-singlefile-new\ALBARQ.exe

if not exist "%EXE_PATH%" (
    echo First run: extracting AL-BARQ (about 660 MB)...
    if exist "%EXTRACT_DIR%" rmdir /s /q "%EXTRACT_DIR%"
    mkdir "%EXTRACT_DIR%"
    powershell -NoProfile -Command "Expand-Archive -Path '%~dp0ALBARQ-v1.0-with-model.zip' -DestinationPath '%EXTRACT_DIR%'"
    if errorlevel 1 (
        echo Extraction failed.
        pause
        exit /b 1
    )
    echo Done.
)

REM Launch
start "" "%EXE_PATH%"
endlocal
