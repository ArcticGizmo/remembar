@echo off
rem Regenerates every raster icon asset from the source-of-truth SVG (remembar.svg).
rem
rem   src/Remembar.App/Assets/icon.png   256x256 PNG  (window icons + in-app logo)
rem   src/Remembar.App/Assets/icon.ico   multi-res ICO (windows + .exe ApplicationIcon)
rem   src/Remembar.App/Assets/tray.png   32x32 PNG    (tray icon)
rem   landing-icon.png                    512x512 PNG  (README header)
rem
rem Run this after editing remembar.svg, then commit the regenerated assets.

dotnet run --project "%~dp0IconGen" -c Release
