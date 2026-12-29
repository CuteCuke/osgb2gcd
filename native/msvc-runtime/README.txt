Microsoft Visual C++ x64 CRT runtime DLLs (app-local deployment)
=================================================================

Source : Visual Studio 18 Insiders VC\Redist\MSVC\14.50.35710\x64\Microsoft.VC145.CRT
Version: 14.50.35710 (MSVC 14.50 / compiler toolset 19.50.35719)

The native engine (osgb2cass_engine.exe) and its vcpkg-built GDAL/PROJ/OSG
libraries were compiled with the MSVC 14.50 toolset.  This directory carries
the matching Microsoft Visual C++ runtime DLLs so the packaged application
works on PCs that do not have a matching (or any) system-wide VC++
Redistributable installed.

CMake copies these DLLs next to osgb2cass_engine.exe during a native build;
the WinForms project copies both the native output and this directory into
its build/publish output, and the installer packages them into the
installation folder (app-local deployment).
